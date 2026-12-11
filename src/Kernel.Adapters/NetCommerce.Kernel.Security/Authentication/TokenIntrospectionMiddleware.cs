#nullable enable
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NetCommerce.Kernel.Security.Authentication;

/// <summary>
///     Zero-Trust Token Introspection Middleware (The "Kill Switch").
///     Purpose: Immediately revoke access when a user is banned/disabled in the identity provider,
///     rather than waiting for JWT expiration (typically 15 minutes).
///     Implements RFC 7662 (OAuth 2.0 Token Introspection) to validate tokens
///     against the identity provider's introspection endpoint on every request.
///     Performance Optimization:
///     - Caches introspection results in Redis for configurable duration (default: 30s)
///     - Uses token hash as cache key (never stores actual token)
///     - Short-circuits if introspection is disabled
///     2025 Security Standard: If a user is banned, they must be blocked within 30 seconds
///     across the entire system (Identity Mesh pattern).
/// </summary>
public sealed class TokenIntrospectionMiddleware
{
    private readonly ILogger<TokenIntrospectionMiddleware> _logger;
    private readonly RequestDelegate _next;

    public TokenIntrospectionMiddleware(
        RequestDelegate next,
        ILogger<TokenIntrospectionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(
        HttpContext context,
        IHttpClientFactory clientFactory,
        IOptions<ZeroTrustAuthOptions> options,
        IDistributedCache? cache = null)
    {
        var authOptions = options.Value;

        // Short-circuit if introspection is disabled
        if (!authOptions.IntrospectionEnabled)
        {
            await _next(context);
            return;
        }

        // The realtime hub authenticates with short-lived BFF-minted HS256 tokens
        // (RealtimeHub scheme), NOT Keycloak tokens. Introspecting them against
        // Keycloak would always report "inactive" and reject every hub connection,
        // so the hub path bypasses introspection entirely - its own scheme
        // validation (issuer/audience/lifetime/signature) is the gate, and the
        // tokens live for minutes, bounding revocation lag by design.
        if (context.Request.Path.StartsWithSegments("/api/messages"))
        {
            await _next(context);
            return;
        }

        // Skip if no token present (let standard AuthN handle 401 later)
        var token = await context.GetTokenAsync("access_token");
        if (string.IsNullOrEmpty(token))
        {
            await _next(context);
            return;
        }

        // Check cache first (performance optimization)
        var cacheKey = $"introspection:{ComputeTokenHash(token)}";
        if (cache is not null)
        {
            var cachedResult = await cache.GetStringAsync(cacheKey);
            if (cachedResult is not null)
            {
                if (cachedResult == "active")
                {
                    await _next(context);
                    return;
                }

                // Token was revoked
                _logger.LogWarning("Cached introspection result: Token revoked for user {User}",
                    context.User.Identity?.Name ?? "unknown");
                await RejectRequest(context, "Token has been revoked");
                return;
            }
        }

        // Perform introspection against identity provider
        var introspectionResult = await IntrospectTokenAsync(token, authOptions, clientFactory);

        // Cache the result
        if (cache is not null && authOptions.IntrospectionCacheSeconds > 0)
        {
            var cacheOptions = new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(authOptions.IntrospectionCacheSeconds)
            };
            await cache.SetStringAsync(cacheKey, introspectionResult.IsActive ? "active" : "revoked", cacheOptions);
        }

        if (!introspectionResult.IsActive)
        {
            _logger.LogWarning(
                "Token introspection failed: Token revoked for user {User}. Reason: {Reason}",
                context.User.Identity?.Name ?? "unknown",
                introspectionResult.Reason);
            await RejectRequest(context, "Token has been revoked");
            return;
        }

        await _next(context);
    }

    private async Task<IntrospectionResult> IntrospectTokenAsync(
        string token,
        ZeroTrustAuthOptions options,
        IHttpClientFactory clientFactory)
    {
        if (string.IsNullOrEmpty(options.IntrospectionEndpoint))
        {
            _logger.LogError("Introspection endpoint not configured");
            return new IntrospectionResult(false, "Introspection endpoint not configured");
        }

        try
        {
            var client = clientFactory.CreateClient("KeycloakIntrospection");

            // RFC 7662 compliant introspection request
            using var request = new HttpRequestMessage(HttpMethod.Post, options.IntrospectionEndpoint);

            var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["token"] = token,
                ["client_id"] = options.ClientId,
                ["client_secret"] = options.ClientSecret
            });
            request.Content = content;

            var response = await client.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Introspection request failed with status {StatusCode}", response.StatusCode);
                // Fail-CLOSED: this middleware exists to enforce revocation (kill
                // switch). Failing open would silently accept revoked tokens whenever
                // the IdP errors - the opposite of its purpose. JWT signature/lifetime
                // validation still bounds the blast radius to the token's lifetime,
                // but revocation must not depend on IdP availability.
                return new IntrospectionResult(false, "Introspection endpoint unavailable - fail-closed");
            }

            var responseContent = await response.Content.ReadAsStringAsync();
            using var jsonDoc = JsonDocument.Parse(responseContent);

            // Identity provider returns { "active": false } if token is revoked/invalid
            if (!jsonDoc.RootElement.TryGetProperty("active", out var active) || !active.GetBoolean())
                return new IntrospectionResult(false, "Token marked as inactive by identity provider");

            return new IntrospectionResult(true, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Introspection request failed with exception");
            // Fail-CLOSED on exception (see non-success branch above).
            return new IntrospectionResult(false, "Introspection failed - fail-closed");
        }
    }

    private static async Task RejectRequest(HttpContext context, string reason)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "application/problem+json";

        var problem = new TokenRejectionProblem
        {
            Type = "https://tools.ietf.org/html/rfc7662",
            Title = "Token Revoked",
            Status = 401,
            Detail = reason
        };

        await context.Response.WriteAsJsonAsync(
            problem, IntrospectionJsonContext.Default.TokenRejectionProblem);
    }

    private static string ComputeTokenHash(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToBase64String(bytes)[..16]; // Use first 16 chars for cache key
    }
}

/// <summary>
///     Result of token introspection operation.
/// </summary>
internal readonly record struct IntrospectionResult(bool IsActive, string? Reason);

/// <summary>
///     Typed model for token rejection response (replaces anonymous type for AOT safety).
/// </summary>
internal sealed class TokenRejectionProblem
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = default!;

    [JsonPropertyName("title")]
    public string Title { get; init; } = default!;

    [JsonPropertyName("status")]
    public int Status { get; init; }

    [JsonPropertyName("detail")]
    public string Detail { get; init; } = default!;
}

/// <summary>
///     Source-generated JSON context for AOT-safe serialization.
/// </summary>
[JsonSerializable(typeof(TokenRejectionProblem))]
internal sealed partial class IntrospectionJsonContext : JsonSerializerContext;
