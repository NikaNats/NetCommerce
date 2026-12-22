#nullable enable
using System.Diagnostics;
using System.Net.Mime;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetCommerce.Api.Serialization;
using NetCommerce.Kernel.AspNetCore;

namespace NetCommerce.Api.Middleware;

public sealed class GlobalExceptionHandler(
    ILogger<GlobalExceptionHandler> logger,
    IWebHostEnvironment env,
    ProblemDetailsUriGenerator uriGenerator) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var traceId = Activity.Current?.Id ?? httpContext.TraceIdentifier;

        // 1. Map Exception to status code and Machine-Readable Error Codes.
        // NOTE: DbUpdateConcurrencyException derives from DbUpdateException, which derives
        // DIRECTLY from System.Exception (NOT InvalidOperationException) — without this explicit
        // arm it falls through to 500. An optimistic-concurrency loss is a retryable client
        // conflict (409), verified under burst load: concurrent reserves lose xmin races and
        // must surface as conflicts, not internal errors. Base DbUpdateException stays 500
        // deliberately: unique/FK violations can mask real integrity bugs and must stay loud.
        var (statusCode, errorCode) = exception switch
        {
            ValidationException => (StatusCodes.Status400BadRequest, "VALIDATION_FAILED"),
            // ArgumentException/ArgumentOutOfRangeException are how domain and
            // application guards reject invalid caller input throughout this
            // codebase (e.g. BasketPricer quantity, Money invariants). Without
            // this arm they surfaced as HTTP 500 for a client error.
            ArgumentException => (StatusCodes.Status400BadRequest, "VALIDATION_FAILED"),
            UnauthorizedAccessException => (StatusCodes.Status401Unauthorized, "UNAUTHORIZED"),
            KeyNotFoundException => (StatusCodes.Status404NotFound, "RESOURCE_NOT_FOUND"),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "CONCURRENCY_CONFLICT"),
            InvalidOperationException => (StatusCodes.Status409Conflict, "BUSINESS_RULE_VIOLATION"),
            OperationCanceledException => (StatusCodes.Status408RequestTimeout, "REQUEST_TIMEOUT"),
            _ => (StatusCodes.Status500InternalServerError, "INTERNAL_SERVER_ERROR")
        };

        // InvalidOperationException, ArgumentException and the like are thrown by our own rules
        // ("SKU already exists") and also by .NET, EF Core and Npgsql, whose texts name tables,
        // settings and types. Only our own texts may leave the server.
        var showMessage = env.IsDevelopment() || (statusCode < 500 && IsThrownByOurCode(exception));

        // 2. Categorized Logging (Best Practice #4)
        // Only 5xx errors trigger an 'Error' level log (and subsequent alerts)
        if (statusCode >= 500)
        {
            logger.LogError(exception,
                "[{ErrorCode}] Server error at {Path}. Trace: {TraceId}",
                errorCode, httpContext.Request.Path, traceId);
        }
        else if (!showMessage)
        {
            // The caller gets a general text, so the log must hold everything.
            logger.LogWarning(exception,
                "[{ErrorCode}] Client error from library code at {Path}. Trace: {TraceId}",
                errorCode, httpContext.Request.Path, traceId);
        }
        else
        {
            logger.LogWarning(
                "[{ErrorCode}] Client error: {Message}. Trace: {TraceId}",
                errorCode, exception.Message, traceId);
        }

        // 3. Construct RFC 9457 Problem Details
        ProblemDetails problemDetails;

        if (exception is ValidationException ve)
        {
            var errors = ve.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());

            problemDetails = new ValidationProblemDetails(errors)
            {
                Status = statusCode,
                Title = "Validation Failed",
                Detail = "One or more validation errors occurred.",
                Type = uriGenerator.GenerateTypeUri("VALIDATION_FAILED")
            };
        }
        else
        {
            problemDetails = new ProblemDetails
            {
                Status = statusCode,
                Title = GetTitle(exception),
                // 4. Absolute Sanitization (Best Practice #5)
                Detail = showMessage ? exception.Message : GetGeneralDetail(statusCode),
                Type = uriGenerator.GenerateTypeUri(errorCode)
            };
        }

        // Set Instance for better traceability
        problemDetails.Instance = $"{httpContext.Request.Method} {httpContext.Request.Path}";

        // 5. Extensions for DX (Machine-readable code & Tracing)
        problemDetails.Extensions["code"] = errorCode; // Best Practice #6
        problemDetails.Extensions["traceId"] = traceId; // Best Practice #3

        // 6. Smart Retry Hints (Best Practice #9)
        if (statusCode == StatusCodes.Status503ServiceUnavailable || statusCode == StatusCodes.Status408RequestTimeout)
        {
            problemDetails.Extensions["retryable"] = true;
            if (statusCode == StatusCodes.Status503ServiceUnavailable)
            {
                httpContext.Response.Headers.RetryAfter = "30";
            }
        }

        if (env.IsDevelopment())
        {
            problemDetails.Extensions["stackTrace"] = exception.StackTrace;
        }

        // 7. Final Response (RFC-compliant Content-Type)
        httpContext.Response.StatusCode = statusCode;
        // Note: WriteAsJsonAsync automatically sets the content-type to application/problem+json
        // if the object is ProblemDetails, but being explicit doesn't hurt.
        httpContext.Response.ContentType = "application/problem+json";

        if (problemDetails is ValidationProblemDetails vpd)
        {
            await httpContext.Response.WriteAsJsonAsync(
                vpd, ApiJsonContext.Default.ValidationProblemDetails, cancellationToken: cancellationToken);
        }
        else
        {
            await httpContext.Response.WriteAsJsonAsync(
                problemDetails, ApiJsonContext.Default.ProblemDetails, cancellationToken: cancellationToken);
        }

        return true;
    }

    /// <summary>
    ///     True when the exception was thrown by a NetCommerce assembly. Unknown counts as no.
    /// </summary>
    private static bool IsThrownByOurCode(Exception exception)
    {
        var frame = new StackTrace(exception).GetFrame(0);
        var method = frame is null ? null : DiagnosticMethodInfo.Create(frame);
        return method?.DeclaringAssemblyName is { } assembly && IsOurAssembly(assembly);
    }

    // Module assemblies carry the module name alone ("Ordering.Domain"), the rest "NetCommerce.*".
    private static bool IsOurAssembly(string assemblyName)
    {
        var name = assemblyName.Split(',')[0];
        return OurAssemblyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));
    }

    private static readonly string[] OurAssemblyPrefixes =
    [
        "NetCommerce.", "Basket.", "Catalog.", "Finance.", "Inventory.", "Media.", "Ordering.", "Payments.", "Shipping."
    ];

    private static string GetGeneralDetail(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => "The request is not valid.",
        StatusCodes.Status401Unauthorized => "Sign in to continue.",
        StatusCodes.Status404NotFound => "The requested resource was not found.",
        StatusCodes.Status408RequestTimeout => "The request took too long.",
        StatusCodes.Status409Conflict => "The request conflicts with the current state. Reload and try again.",
        _ => "An unexpected internal error occurred."
    };

    private static string GetTitle(Exception exception) => exception switch
    {
        UnauthorizedAccessException => "Unauthorized Access",
        KeyNotFoundException => "Resource Not Found",
        DbUpdateConcurrencyException => "Concurrency Conflict",
        InvalidOperationException => "Business Rule Violation",
        _ => "Internal Server Error"
    };
}
