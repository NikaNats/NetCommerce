#nullable enable
using NetCommerce.Kernel.Application;

namespace NetCommerce.Kernel.EfCore.Persistence;

/// <summary>
///     Design-time tenant context for <c>dotnet ef</c> migrations: schema generation
///     must not depend on ambient tenant state or a running host. Tenantless by
///     design (HasTenant = false) — query filters are irrelevant at design time.
///     Never register this in a runtime composition root.
/// </summary>
public sealed class DesignTimeTenantContext : ITenantContext
{
    public string? TenantId => null;

    public bool HasTenant => false;
}
