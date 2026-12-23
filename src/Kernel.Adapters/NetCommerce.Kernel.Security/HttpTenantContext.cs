#nullable enable
using Microsoft.AspNetCore.Http;
using NetCommerce.Kernel.Application;

namespace NetCommerce.Kernel.Security;

/// <summary>
///     The tenant of the signed-in user. It comes only from the token: a request header can be
///     set by anyone, and would let a caller read or place orders in another tenant.
/// </summary>
public sealed class HttpTenantContext(IHttpContextAccessor httpContextAccessor) : ITenantContext
{
    private const string TenantClaim = "tenant_id";

    public string? TenantId =>
        httpContextAccessor.HttpContext?.User.FindFirst(TenantClaim)?.Value is { Length: > 0 } tenant ? tenant : null;

    public bool HasTenant => TenantId is not null;
}
