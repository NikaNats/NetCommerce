#nullable enable
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace NetCommerce.Kernel.EfCore;

/// <summary>
///     The one PostgreSQL database of the application. Every module owns a schema in it, and
///     Wolverine owns <see cref="MessagingSchema"/>.
/// </summary>
/// <remarks>
///     One database is what makes messaging reliable: a handler commits its own rows, the messages
///     it publishes and the "handled" mark of the message it received in a single transaction.
///     Wolverine recovers undelivered messages only from its own schema, so envelopes written to
///     any other place are lost when a pod dies before it sends them.
/// </remarks>
public static class NetCommerceDatabase
{
    public const string ConnectionStringName = "DefaultConnection";

    /// <summary>Schema of the Wolverine inbox, outbox, dead letters, nodes and sagas.</summary>
    public const string MessagingSchema = "wolverine";

    /// <summary>Names used while every module had a database of its own.</summary>
    private static readonly string[] RetiredConnectionStringNames =
        ["CatalogDb", "OrderingDb", "InventoryDb", "PaymentsDb", "FinanceDb", "ShippingDb"];

    /// <summary>
    ///     The application connection string with a connection pool of its own, named after its
    ///     user (visible as <c>application_name</c> in <c>pg_stat_activity</c>).
    /// </summary>
    /// <remarks>
    ///     Pools are separate on purpose. A handler holds its transaction's connection while it
    ///     reads from another module; if both came from one pool, enough concurrent checkouts
    ///     would take every connection and then wait for each other.
    /// </remarks>
    public static string GetConnectionString(IConfiguration configuration, string poolName, int maxPoolSize)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Ignoring a leftover setting would silently start on an empty database.
        var retired = RetiredConnectionStringNames
            .Where(name => !string.IsNullOrWhiteSpace(configuration.GetConnectionString(name)))
            .ToArray();
        if (retired.Length > 0)
        {
            throw new InvalidOperationException(
                $"Per-module connection strings are no longer supported: {string.Join(", ", retired)}. " +
                $"All modules share one database. Set only ConnectionStrings:{ConnectionStringName} " +
                "(see docs/DEPLOYMENT.md, \"One database\").");
        }

        // Empty counts as missing: appsettings.Production.json ships "" for secrets.
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException($"Missing connection string: {ConnectionStringName}");

        return new NpgsqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = $"netcommerce-{poolName}",
            MaxPoolSize = maxPoolSize,
            MinPoolSize = Math.Min(2, maxPoolSize),
            ConnectionIdleLifetime = 300,
            ConnectionPruningInterval = 60,
            Timeout = 15
        }.ConnectionString;
    }
}
