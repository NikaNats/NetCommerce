#nullable enable
using System.Net;

namespace NetCommerce.Api.Extensions;

/// <summary>
///     Resilient rate-limit partition key extractor.
///     Handles ForwardedHeaders, IPv6-mapped IPv4 normalization, and loopback fallbacks.
/// </summary>
public static class RateLimitExtensions
{
    private static readonly IPNetwork[] PrivateNetworks =
    [
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16")
    ];

    public static string GetRateLimitPartitionKey(this HttpContext context)
    {
        // 1. Prefer authenticated User ID (immune to IP spoofing). Available because the
        // rate limiter runs after authentication.
        var userId = context.User.FindFirst("sub")?.Value;
        if (!string.IsNullOrEmpty(userId)) return $"user:{userId}";

        var nameId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!string.IsNullOrEmpty(nameId)) return $"user:{nameId}";

        // 2. Fallback to RemoteIpAddress (populated correctly by ForwardedHeaders middleware)
        var ip = context.Connection.RemoteIpAddress;
        if (ip == null || IPAddress.IsLoopback(ip))
        {
            return "unknown-proxy";
        }

        var normalizedIp = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString() : ip.ToString();
        return $"ip:{normalizedIp}";
    }

    /// <summary>
    ///     True for an anonymous call that comes from inside our own network: the storefront
    ///     server reading the public catalog, or a health probe.
    /// </summary>
    /// <remarks>
    ///     The reverse proxy puts the visitor's public address in X-Forwarded-For, and
    ///     ForwardedHeaders copies it to RemoteIpAddress. So an address that is still private
    ///     here belongs to one of our own machines, which speaks for many visitors at once.
    /// </remarks>
    public static bool IsInternalCaller(this HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true) return false;

        var ip = context.Connection.RemoteIpAddress;
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

        return IPAddress.IsLoopback(ip)
            || ip.IsIPv6UniqueLocal
            || PrivateNetworks.Any(network => network.Contains(ip));
    }
}
