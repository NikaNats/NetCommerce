#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Kernel.EfCore.Persistence;

namespace NetCommerce.Kernel.EfCore;

/// <summary>
///     Registers a module DbContext on the shared application database.
/// </summary>
/// <remarks>
///     A pod opens at most 90 connections: Catalog 20, Ordering 15, Inventory 15, Payments 10,
///     Finance 5, Shipping 5, dead letter monitor 2 and Wolverine 18. PostgreSQL max_connections
///     must cover that times the maximum number of pods (docs/DEPLOYMENT.md, "Connections").
/// </remarks>
public static class NpgsqlPoolingExtensions
{
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL2075", Justification = "Reflection for Schema field is optional fallback; AOT-safe via direct MigrationsHistoryTable")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "MakeGenericType for DbContext is handled by EF Core source generation")]
    public static IServiceCollection AddPooledKernelDbContext<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)] TContext>(
        this IServiceCollection services,
        IConfiguration configuration,
        int maxPoolSize) where TContext : BaseDbContext
    {
        var connectionString = NetCommerceDatabase.GetConnectionString(
            configuration, typeof(TContext).Name.Replace("DbContext", "").ToLowerInvariant(), maxPoolSize);

        return services.AddKernelEfCore<TContext>(options =>
            options.UseNpgsql(connectionString, npgsqlOptions =>
            {
                npgsqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", typeof(TContext).Name.Replace("DbContext", ""));
                // Need to resolve schema via reflection or use known schema; fallback to default
                // Use extension to set schema from TContext.Schema if available
                try
                {
                    var schemaProp = typeof(TContext).GetField("Schema", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                    var schema = schemaProp?.GetValue(null) as string;
                    if (!string.IsNullOrEmpty(schema))
                        npgsqlOptions.MigrationsHistoryTable("__EFMigrationsHistory", schema);
                }
                catch { /* fallback to default schema */ }

                // Deliberately no EnableRetryOnFailure: its execution strategy refuses the
                // transaction Wolverine opens around every handler. A transient fault retries the
                // whole message instead (MessageRetryPolicy), which is safe because the failed
                // attempt was rolled back.
            }));
    }
}
