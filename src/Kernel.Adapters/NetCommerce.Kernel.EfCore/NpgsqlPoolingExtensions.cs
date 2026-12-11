#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NetCommerce.Kernel.EfCore.Persistence;

namespace NetCommerce.Kernel.EfCore;

/// <summary>
/// Centralized Npgsql pooling configuration.
/// Prevents Postgres max_connections exhaustion (6 contexts × 100 default = 600 per pod).
/// Formula: Total App Connections = PodCount × Σ(MaxPoolSize per DbContext). For 3 pods × (6×20)=360 → set max_connections ≥400 or use PgBouncer.
/// </summary>
public static class NpgsqlPoolingExtensions
{
    /// <summary>
    /// Configures EF Core with strict Npgsql connection pooling to prevent Postgres exhaustion.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL2075", Justification = "Reflection for Schema field is optional fallback; AOT-safe via direct MigrationsHistoryTable")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "MakeGenericType for DbContext is handled by EF Core source generation")]
    public static IServiceCollection AddPooledKernelDbContext<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)] TContext>(
        this IServiceCollection services,
        IConfiguration configuration,
        string connectionStringName,
        int maxPoolSize = 20) where TContext : BaseDbContext
    {
        // Empty counts as missing: an appsettings.json that ships "" for a secret
        // must fail here with a naming message, not limp into Npgsql laconic
        // failures on the first query. ?? alone would not catch "".
        static string? Candidate(IConfiguration configuration, string name)
        {
            var value = configuration.GetConnectionString(name);
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        var rawConnectionString = Candidate(configuration, connectionStringName)
            ?? Candidate(configuration, "DefaultConnection")
            ?? throw new InvalidOperationException($"Missing connection string: {connectionStringName} or DefaultConnection");

        var builder = new NpgsqlConnectionStringBuilder(rawConnectionString)
        {
            MaxPoolSize = maxPoolSize,
            MinPoolSize = 2,
            ConnectionIdleLifetime = 300, // 5 minutes
            ConnectionPruningInterval = 60, // 1 minute
            Timeout = 15,
            // Keep other builder values from raw string (Host, Database, etc.)
        };

        // Preserve additional tuning if already present in raw string, but enforce strict limits above
        return services.AddKernelEfCore<TContext>(options =>
            options.UseNpgsql(builder.ConnectionString, npgsqlOptions =>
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

                // NOTE: deliberately NO EnableRetryOnFailure here. Wolverine 6.68's
                // saga/EF transaction handling begins user-initiated transactions, which
                // a retrying execution strategy rejects outright ("does not support
                // user-initiated transactions") - verified by making the integration
                // fixture mirror prod pooling: saga handlers failed en masse. Transient
                // faults are retried at the MESSAGE level by Wolverine (handler
                // redelivery with backoff, then DLQ), which is the correct granularity:
                // the whole handler re-runs idempotently instead of EF retrying a
                // half-applied unit. Handlers that need row locks still wrap their work
                // in CreateExecutionStrategy().ExecuteAsync (a no-op wrapper without a
                // retrying strategy, kept for the lock/transaction shape).
            }));
    }
}
