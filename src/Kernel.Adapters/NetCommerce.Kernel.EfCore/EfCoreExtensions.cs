#nullable enable
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.EfCore.Persistence;

namespace NetCommerce.Kernel.EfCore;

public static class EfCoreExtensions
{
    /// <summary>
    ///     Registers EF Core with Wolverine transactional outbox integration.
    ///     Domain events are handled via Wolverine's outbox pattern.
    /// </summary>
    public static IServiceCollection AddKernelEfCore<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties)] TContext>(
        this IServiceCollection services,
        Action<DbContextOptionsBuilder> configureOptions)
        where TContext : BaseDbContext
    {
        // 1. Core Services
        // IUnitOfWork is KEYED by context type name: registering it unkeyed per module
        // made single-service resolution return the LAST module's context (Shipping in
        // prod), silently saving other modules' changes through the wrong context.
        // Consumers declare [FromKeyedServices("FinanceDbContext")] etc.
        // IAuditRepository/AuditService are intentionally NOT registered here: audit
        // writes go through one explicit registration in the composition root
        // (FinanceDbContext - Finance is the internal auditor), not per-module
        // last-wins. AuditMiddleware constructs AuditService directly.
        services.AddKeyedScoped<IUnitOfWork>(typeof(TContext).Name, (sp, _) => sp.GetRequiredService<TContext>());

        // 2. The tenant of new rows. Domain events need no interceptor: Wolverine's outbox picks them up.
        services.AddScoped<TenantSaveInterceptor>();

        // 3. Register DbContext with the interceptor
        services.AddDbContext<TContext>((sp, options) =>
        {
            options.AddInterceptors(sp.GetRequiredService<TenantSaveInterceptor>());

            // Apply specific provider config (Npgsql, Sqlite, etc.)
            configureOptions(options);
        });

        return services;
    }
}
