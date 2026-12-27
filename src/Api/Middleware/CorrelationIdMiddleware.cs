#nullable enable
using System.Diagnostics;

namespace NetCommerce.Api.Middleware;

/// <summary>
///     Middleware for tracking requests with a correlation ID.
///     Enables distributed tracing across services.
/// </summary>
public class CorrelationIdMiddleware
{
    private const string CorrelationIdHeader = "X-Correlation-ID";
    private const int MaxLength = 128;
    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = GetOrCreateCorrelationId(context);

        // Add to response headers
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.TryAdd(CorrelationIdHeader, correlationId);
            return Task.CompletedTask;
        });

        // Add to activity for distributed tracing
        Activity.Current?.SetTag("correlation.id", correlationId);

        // Add to logging scope
        using (context.RequestServices.GetRequiredService<ILogger<CorrelationIdMiddleware>>()
                   .BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            await _next(context);
        }
    }

    /// <summary>
    ///     Keeps the caller's id only when it is a plain token. It is echoed in a header and
    ///     written to every log line, so free text would let a caller flood or forge the logs.
    /// </summary>
    internal static string GetOrCreateCorrelationId(HttpContext context)
    {
        var id = context.Request.Headers[CorrelationIdHeader].ToString();
        // A plain token has no line breaks. ReplaceLineEndings changes nothing here: it is what
        // CodeQL recognises as the guard against forged log lines (cs/log-forging).
        return IsPlainToken(id) ? id.ReplaceLineEndings("") : Guid.NewGuid().ToString("D");
    }

    private static bool IsPlainToken(string id) =>
        id.Length is > 0 and <= MaxLength
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');
}
