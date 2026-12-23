#nullable enable
using Microsoft.AspNetCore.Http;
using NetCommerce.Kernel.Core.Results;
using System.Diagnostics;

namespace NetCommerce.Kernel.AspNetCore;

/// <summary>
/// ASP.NET Core HTTP adapter for Kernel Result types.
/// Provides RFC 9457 Problem Details compliant error responses with distributed tracing support.
/// This is the SINGLE SOURCE OF TRUTH for Result-to-HTTP mappings in NetCommerce.
/// </summary>
/// <remarks>
/// Design Principles:
/// - Kernel stays technology-agnostic (no HTTP concerns)
/// - This adapter bridges domain Results to ASP.NET Core HTTP responses
/// - All HTTP status code mapping logic is centralized here
/// - Automatically injects OpenTelemetry TraceId for observability
/// - Problem type URIs are configurable (localhost in dev, docs site in prod)
/// </remarks>
public static class ResultExtensions
{
    /// <summary>
    /// Default base URI for problem type URIs when no configuration is provided.
    /// Can be overridden via ProblemDetailsOptions configuration.
    /// </summary>
    private const string DefaultProblemBaseUri = "https://netcommerce.io/problems";

    /// <summary>
    /// Converts Result&lt;T&gt; to IResult.
    /// Returns 200 OK with value on success, RFC 9457 Problem Details on failure.
    /// </summary>
    public static IResult ToHttpResult<T>(this Result<T> result, HttpContext? httpContext = null)
    {
        if (result.IsSuccess)
        {
            return result.Value is null ? Results.NoContent() : Results.Ok(result.Value);
        }

        return result.Error.ToHttpResult(httpContext);
    }

    /// <summary>
    /// Converts Result to IResult.
    /// Returns 204 No Content on success, RFC 9457 Problem Details on failure.
    /// </summary>
    public static IResult ToHttpResult(this Result result, HttpContext? httpContext = null)
    {
        return result.IsSuccess ? Results.NoContent() : result.Error.ToHttpResult(httpContext);
    }

    /// <summary>
    /// Converts Error to RFC 9457 Problem Details IResult.
    /// Automatically injects TraceId for distributed tracing.
    /// URI generation uses configured base URI (localhost in dev, docs in prod).
    /// </summary>
    public static IResult ToHttpResult(this Error error, HttpContext? httpContext = null)
    {
        var traceId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString();

        var baseUri = GetProblemBaseUri(httpContext);
        var problemType = $"{baseUri}/{error.Code.ToLowerInvariant().Replace('.', '-')}";
        var title = error.Code.Split('.').LastOrDefault() ?? "Error";

        return Results.Problem(
            type: problemType,
            title: title,
            detail: error.Description,
            statusCode: error.StatusCode,
            // "code" is the stable name clients translate by; "detail" is English prose.
            extensions: new Dictionary<string, object?> { ["code"] = error.Code, ["traceId"] = traceId }
        );
    }

    /// <summary>
    /// Gets the configured problem details base URI from options or returns default.
    /// Allows dev/prod environment-specific URIs (e.g., http://localhost:5000/errors vs https://docs.netcommerce.io/errors).
    /// </summary>
    private static string GetProblemBaseUri(HttpContext? httpContext)
    {
        if (httpContext is null) return DefaultProblemBaseUri;

        try
        {
            var generator = httpContext.RequestServices.GetService(typeof(ProblemDetailsUriGenerator)) as ProblemDetailsUriGenerator;
            return generator?.BaseUri ?? DefaultProblemBaseUri;
        }
        catch (ObjectDisposedException)
        {
            // RequestServices disposed during shutdown races: fall back to default URI.
            return DefaultProblemBaseUri;
        }
        catch (InvalidOperationException)
        {
            // Service provider misconfiguration: fall back rather than fail the error response itself.
            return DefaultProblemBaseUri;
        }
    }

    /// <summary>
    /// Alias for ToHttpResult - provides API-friendly naming.
    /// </summary>
    public static IResult ToApiResult<T>(this Result<T> result) => result.ToHttpResult();

    /// <summary>
    /// Alias for ToHttpResult - provides API-friendly naming.
    /// </summary>
    public static IResult ToApiResult(this Result result) => result.ToHttpResult();
}
