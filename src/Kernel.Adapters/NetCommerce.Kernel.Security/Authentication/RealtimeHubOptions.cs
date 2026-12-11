#nullable enable

namespace NetCommerce.Kernel.Security.Authentication;

/// <summary>
///     Configuration for the authenticated realtime (SignalR) hub.
///     The browser never sees Keycloak tokens (BFF holds them server-side), so the
///     BFF instead mints short-lived hub JWTs signed with <see cref="SigningKey" />
///     (HS256) and the API validates them with the dedicated
///     <see cref="SchemeName" /> JwtBearer scheme. The hub endpoint additionally
///     requires the "RealtimeHubOnly" authorization policy, and delivery is scoped
///     per user via SignalR groups — replacing the previous anonymous broadcast hub.
/// </summary>
public sealed class RealtimeHubOptions
{
    public const string SectionName = "RealtimeHub";

    /// <summary>Authentication scheme name for hub-token validation.</summary>
    public const string SchemeName = "RealtimeHub";

    /// <summary>Authorization policy that requires an authenticated hub token.</summary>
    public const string PolicyName = "RealtimeHubOnly";

    /// <summary>Expected <c>iss</c> of BFF-minted hub tokens.</summary>
    public string Issuer { get; set; } = "netcommerce-bff";

    /// <summary>Expected <c>aud</c> of BFF-minted hub tokens.</summary>
    public string Audience { get; set; } = "netcommerce-realtime";

    /// <summary>
    ///     Shared HMAC signing key (must match the BFF's REALTIME_HUB_SIGNING_KEY).
    ///     Minimum 32 characters. Supplied via secret store / environment only —
    ///     never commit a production value. The Development appsettings carries a
    ///     clearly-marked dev-only value so local runs work end-to-end.
    /// </summary>
    public string SigningKey { get; set; } = string.Empty;

    /// <summary>Hub token lifetime the BFF mints (informational; validation uses exp).</summary>
    public int LifetimeMinutes { get; set; } = 5;
}
