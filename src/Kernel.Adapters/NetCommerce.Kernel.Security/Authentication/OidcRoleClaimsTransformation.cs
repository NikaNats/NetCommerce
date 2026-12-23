#nullable enable
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using NetCommerce.Kernel.Security.Authorization;

namespace NetCommerce.Kernel.Security.Authentication;

/// <summary>
///     OIDC RBAC Claims Transformation.
///     Flattens nested JSON role structures (Keycloak, Auth0, etc.) into standard .NET ClaimsPrincipal roles.
///     Supports:
///     - realm_access.roles: Global realm roles
///     - resource_access.{clientId}.roles: Client-specific roles (direct permissions for API client,
///       prefixed for other clients)
///     An administrator who signed in without the required second factor does not get the admin
///     role at all, so no policy or role check can forget to ask for it.
/// </summary>
public sealed class OidcRoleClaimsTransformation : IClaimsTransformation
{
    private const string RealmAccessClaim = "realm_access";
    private const string ResourceAccessClaim = "resource_access";
    private const string RolesProperty = "roles";
    private const string RolesClaim = "roles";
    private const string PermissionsClaim = "permissions";
    private const string DefaultApiClientId = "netcommerce-api";
    private const string AdminRole = "admin";
    private const string AuthenticationMethodsClaim = "amr";

    /// <summary>Set on an administrator whose admin role was withheld for want of a second factor.</summary>
    public const string SecondFactorMissingClaim = "netcommerce:second_factor_missing";

    private readonly string _apiClientId;
    private readonly AdminSecondFactorOptions _secondFactor;

    public OidcRoleClaimsTransformation(string? apiClientId = null)
        : this(Options.Create(new AdminSecondFactorOptions()), apiClientId)
    {
    }

    public OidcRoleClaimsTransformation(IOptions<AdminSecondFactorOptions> secondFactor, string? apiClientId = null)
    {
        _apiClientId = apiClientId ?? DefaultApiClientId;
        _secondFactor = secondFactor.Value;
    }

    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity is not ClaimsIdentity identity)
            return Task.FromResult(principal);

        ExtractRealmRoles(principal, identity);
        ExtractClientRoles(principal, identity);

        if (_secondFactor.Required is true && !UsedSecondFactor(principal))
            WithholdAdminRole(principal);

        return Task.FromResult(principal);
    }

    private bool UsedSecondFactor(ClaimsPrincipal principal) =>
        principal.FindAll(AuthenticationMethodsClaim).Any(method => _secondFactor.AcceptedMethods.Contains(method.Value));

    private static void WithholdAdminRole(ClaimsPrincipal principal)
    {
        foreach (var identity in principal.Identities)
        {
            var adminClaims = identity.Claims
                .Where(c => (c.Type is RolesClaim or ClaimTypes.Role || c.Type == identity.RoleClaimType)
                    && string.Equals(c.Value, AdminRole, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var claim in adminClaims)
                identity.RemoveClaim(claim);

            if (adminClaims.Count > 0 && !identity.HasClaim(c => c.Type == SecondFactorMissingClaim))
                identity.AddClaim(new Claim(SecondFactorMissingClaim, "true"));
        }
    }

    private static void ExtractRealmRoles(ClaimsPrincipal principal, ClaimsIdentity identity)
    {
        var realmAccessClaim = principal.FindFirst(RealmAccessClaim);
        if (realmAccessClaim?.Value is not { Length: > 0 } realmJson)
            return;

        try
        {
            ParseAndAddRoles(identity, realmJson, RolesClaim);
        }
        catch (JsonException)
        {
            // Malformed JSON - log but don't fail authentication
        }
    }

    private void ExtractClientRoles(ClaimsPrincipal principal, ClaimsIdentity identity)
    {
        var resourceAccessClaim = principal.FindFirst(ResourceAccessClaim);
        if (resourceAccessClaim?.Value is not { Length: > 0 } resourceJson)
            return;

        try
        {
            using var doc = JsonDocument.Parse(resourceJson);

            // Extract roles for the primary API client (added WITHOUT prefix)
            if (doc.RootElement.TryGetProperty(_apiClientId, out var clientElement))
                ParseAndAddRoles(identity, clientElement.GetRawText(), PermissionsClaim);

            // Extract roles from other clients (added WITH prefix for namespace separation)
            foreach (var client in doc.RootElement.EnumerateObject())
            {
                if (client.Name == _apiClientId)
                    continue;

                if (client.Value.TryGetProperty(RolesProperty, out var roles))
                {
                    foreach (var role in roles.EnumerateArray())
                    {
                        var roleValue = role.GetString();
                        if (!string.IsNullOrEmpty(roleValue))
                            identity.AddClaim(new Claim(PermissionsClaim, $"{client.Name}:{roleValue}"));
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Malformed JSON - log but don't fail authentication
        }
    }

    private static void ParseAndAddRoles(ClaimsIdentity identity, string json, string claimType)
    {
        using var doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty(RolesProperty, out var roles))
            return;

        foreach (var role in roles.EnumerateArray())
        {
            var roleValue = role.GetString();
            if (!string.IsNullOrEmpty(roleValue))
            {
                // Prevent duplicate claims
                if (!identity.HasClaim(claimType, roleValue))
                    identity.AddClaim(new Claim(claimType, roleValue));

                // Also add as standard Role claim for [Authorize(Roles = "...")]
                if (claimType == RolesClaim && !identity.HasClaim(ClaimTypes.Role, roleValue))
                    identity.AddClaim(new Claim(ClaimTypes.Role, roleValue));
            }
        }
    }
}
