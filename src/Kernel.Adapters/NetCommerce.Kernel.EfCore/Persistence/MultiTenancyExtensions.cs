#nullable enable
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Kernel.EfCore.Persistence;

public static class MultiTenancyExtensions
{
    private static readonly MethodInfo EfPropertyMethod = typeof(EF)
        .GetMethod(nameof(EF.Property), BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: [typeof(object), typeof(string)],
            modifiers: null)!
        .MakeGenericMethod(typeof(string));

    /// <summary>Adds the tenant filter to every entity that belongs to a tenant.</summary>
    public static void ApplyTenantFilters(this ModelBuilder modelBuilder, BaseDbContext context)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var clrType = entityType.ClrType;

            if (!typeof(IMultiTenant).IsAssignableFrom(clrType))
                continue;

            var parameter = Expression.Parameter(clrType, "e");

            // EF.Property<string>(e, "TenantId") == context.CurrentTenantId.
            // The closure-captured CurrentTenantId is parameterized by EF Core,
            // so the filter value is evaluated fresh on each query execution.
            //
            // NULL-TOLERANT: system scopes without an ambient HTTP request
            // (Wolverine message handlers, IHostedService workers) resolve no
            // tenant. Without the bypass, their filter would evaluate
            // tenant_id = NULL and silently return zero rows — e.g.
            // GracePeriodManagerService would never find orders and sagas
            // would never start. When a tenant IS ambient (HTTP requests
            // carrying the tenant claim), isolation stays strict.
            // NOTE: tenantless HTTP traffic is treated as system traffic;
            // per-customer isolation for those routes still comes from the
            // JWT subject scoping in the endpoints/handlers themselves.
            var tenantId = Expression.Call(
                EfPropertyMethod,
                parameter,
                Expression.Constant(nameof(IMultiTenant.TenantId)));
            var currentTenant = Expression.Property(
                Expression.Constant(context),
                nameof(BaseDbContext.CurrentTenantId));
            var noAmbientTenant = Expression.Equal(
                currentTenant,
                Expression.Constant(null, currentTenant.Type));
            var sameTenant = Expression.Equal(tenantId, currentTenant);
            var tenantFilter = Expression.OrElse(noAmbientTenant, sameTenant);

            modelBuilder.Entity(clrType).HasQueryFilter(Expression.Lambda(tenantFilter, parameter));
        }
    }
}
