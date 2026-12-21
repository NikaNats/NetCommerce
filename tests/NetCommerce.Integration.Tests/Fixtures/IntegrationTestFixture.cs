#nullable enable
using JasperFx.CodeGeneration.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Catalog.Application.Products.Commands;
using NetCommerce.Catalog.Infrastructure.Handlers;
using NetCommerce.Catalog.Infrastructure.Persistence;
using NetCommerce.Catalog.Infrastructure.Services;
using NetCommerce.Domain.Shared;
using NetCommerce.Finance.Application.Services;
using NetCommerce.Inventory.Application.Stock.Commands;
using NetCommerce.Inventory.Infrastructure.Handlers;
using NetCommerce.Inventory.Infrastructure.Persistence;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Kernel.EfCore;
using NetCommerce.Kernel.Wolverine;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Application.Sagas;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Handlers;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Application.Transactions.Commands;
using NetCommerce.Payments.Infrastructure.Handlers;
using NetCommerce.Payments.Infrastructure.Persistence;
using Npgsql;
using NSubstitute;
using Respawn;
using Respawn.Graph;
using System;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.Persistence;
using Wolverine.Postgresql;
using Wolverine.RDBMS;
using Wolverine.Tracking;

namespace NetCommerce.Integration.Tests.Fixtures;

/// <summary>
///     Shared fixture for integration tests using Testcontainers.
///     Provides PostgreSQL and Redis containers with Respawn for database cleanup.
///     Configured with Wolverine for message tracking and transactional outbox testing.
/// </summary>
public sealed class IntegrationTestFixture : IAsyncLifetime
{
    private PostgreSqlContainer _postgresContainer = null!;
    private RedisContainer _redisContainer = null!;
    private Respawner _respawner = null!;
    private IHost? _host;

    public string PostgresConnectionString => _postgresContainer.GetConnectionString();
    public string RedisConnectionString => _redisContainer.GetConnectionString();

    /// <summary>
    ///     Gets the configured host with Wolverine for tracked session testing.
    /// </summary>
    public IHost Host => _host ?? throw new InvalidOperationException("Host not initialized");

    public async ValueTask InitializeAsync()
    {
        // Declare the test environment explicitly: several production guards
        // (e.g. the payment-handler test-token fail-closed) key off the
        // environment name, and an unset value defaults to Production.
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Testing");
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Testing");

        // Start PostgreSQL container
        _postgresContainer = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("netcommerce_test")
            .WithUsername("test")
            .WithPassword("test")
            .Build();

        // Start Redis container
        _redisContainer = new RedisBuilder("redis:8-alpine")
            .Build();

        await Task.WhenAll(
            _postgresContainer.StartAsync(),
            _redisContainer.StartAsync());

        // Build host with Wolverine configured
        _host = await BuildTestHostAsync();

        // Create schemas and migrate
        await InitializeDatabaseAsync();

        // Initialize Respawner for database cleanup
        await using var connection = new NpgsqlConnection(PostgresConnectionString);
        await connection.OpenAsync();

        _respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.Postgres,
            // Include all schemas to ensure true database cleanup and isolation
            SchemasToInclude = ["catalog", "inventory", "ordering", "payments", "finance", "wolverine", "public"],
            // Never truncate migration history
            TablesToIgnore = ["__EFMigrationsHistory"]
        });
    }

    private static bool IsDockerUnavailable(Exception ex)
    {
        var message = ex.ToString();
        return message.Contains("Docker", StringComparison.OrdinalIgnoreCase)
               || message.Contains("npipe://", StringComparison.OrdinalIgnoreCase)
               || message.Contains("No such host", StringComparison.OrdinalIgnoreCase)
               || message.Contains("connection", StringComparison.OrdinalIgnoreCase)
               || message.Contains("refused", StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host != null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        await _postgresContainer.DisposeAsync();
        await _redisContainer.DisposeAsync();
    }

    /// <summary>
    ///     Builds a test host with Wolverine configured for tracking sessions.
    /// </summary>
    private async Task<IHost> BuildTestHostAsync()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
            .ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddSimpleConsole(options =>
                {
                    options.SingleLine = true;
                    options.TimestampFormat = "HH:mm:ss ";
                });

                logging.SetMinimumLevel(LogLevel.Warning);
                logging.AddFilter("NetCommerce", LogLevel.Error);
                logging.AddFilter("Wolverine", LogLevel.Warning);
                logging.AddFilter("JasperFx", LogLevel.Warning);
                logging.AddFilter("Microsoft", LogLevel.Warning);
                logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Error);
                logging.AddFilter("Npgsql", LogLevel.Warning);
            })
            .ConfigureServices((hostContext, services) =>
            {
                var mockTenantContext = Substitute.For<ITenantContext>();
                mockTenantContext.TenantId.Returns("test-tenant");
                mockTenantContext.HasTenant.Returns(true);
                services.AddSingleton(mockTenantContext);

                var mockUserContext = Substitute.For<IUserContext>();
                mockUserContext.UserId.Returns("test-user");
                services.AddSingleton(mockUserContext);
            })
            .UseWolverine(opts =>
            {
                // CRITICAL FOR WOLVERINE 6.0: Allow service location for factory-registered dependencies
                opts.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;

                // Static codegen (production mode): handlers come from Api's checked-in
                // generated registry instead of Roslyn runtime compilation. Runtime
                // compilation here is order-dependent: if SignalRTransportWiringTests'
                // enterprise host builds first in the process, JasperFx's shared
                // compiled-assembly cache is primed without the Wolverine.Postgresql
                // reference and every saga handler compilation in this host then fails
                // CS0234 on DatabaseSagaSchema (full-suite-only failure). Static mode
                // sidesteps dynamic compilation entirely and also exercises the exact
                // generated code production ships (catching generated-code drift).
                opts.UseRuntimeCompilation();
                opts.CodeGeneration.TypeLoadMode = JasperFx.CodeGeneration.TypeLoadMode.Static;

                // Static registry lives in the Api assembly (Internal.Generated); pin the
                // application assembly there exactly as production does
                // (MessagingExtensions), instead of defaulting to the testhost/test entry.
                opts.ApplicationAssembly = typeof(NetCommerce.Api.Extensions.Hosting.MessagingExtensions).Assembly;

                // Register Saga for PostgreSQL storage (Fixes InvalidSagaException)
                opts.AddSagaType<NetCommerce.Ordering.Application.Sagas.OrderFulfillmentSaga>();

                // Real-time notifications: NO Wolverine SignalR transport (mirrors
                // production MessagingExtensions). OrderStatusChanged is relayed to the
                // owning customer's hub group by OrderStatusChangedRelayHandler, whose
                // IHubContext<OrderNotificationHub> dependency is satisfied by the
                // AddSignalR() registration in ConfigureServices below (this fixture
                // maps no hub endpoint, so sends are no-ops here; live delivery and
                // auth are pinned by SignalRHubSecurityTests instead).

                // Configure Wolverine for testing - include Application assemblies for commands/queries
                opts.Discovery.IncludeAssembly(typeof(CreateProductCommand).Assembly);
                opts.Discovery.IncludeAssembly(typeof(CreateOrderCommand).Assembly);

                // Include Saga and handler assemblies (Application)
                // MUST mirror production discovery in src/Api/Program.cs.
                opts.Discovery.IncludeAssembly(typeof(NetCommerce.Ordering.Application.Sagas.OrderFulfillmentSaga).Assembly);
                opts.Discovery.IncludeAssembly(typeof(NetCommerce.Inventory.Application.Stock.Commands.ReserveStockCommand).Assembly);
                opts.Discovery.IncludeAssembly(typeof(NetCommerce.Payments.Application.Transactions.Commands.RefundPaymentTransactionCommand).Assembly);
                opts.Discovery.IncludeAssembly(typeof(NetCommerce.Finance.Application.Commands.CheckDailyReconciliation).Assembly); // Finance.Application
                opts.Discovery.IncludeAssembly(typeof(NetCommerce.Shipping.Application.Handlers.OrderReadyForShippingHandler).Assembly); // Shipping.Application

                // Include Infrastructure assemblies where Wolverine handlers live
                opts.Discovery.IncludeAssembly(typeof(CreateProductHandler).Assembly); // Catalog.Infrastructure
                opts.Discovery.IncludeAssembly(typeof(CreateOrderHandler).Assembly); // Ordering.Infrastructure
                opts.Discovery.IncludeAssembly(typeof(CreateStockHandler).Assembly); // Inventory.Infrastructure
                opts.Discovery.IncludeAssembly(typeof(RefundPaymentTransactionHandler).Assembly); // Payments.Infrastructure
                opts.Discovery.IncludeAssembly(typeof(NetCommerce.Finance.Infrastructure.Handlers.ReconciliationSchedulerHandler).Assembly); // Finance.Infrastructure

                // Use PostgreSQL persistence with outbox
                opts.PersistMessagesWithPostgresql(PostgresConnectionString, "wolverine");

                // Mirror production defaults (WolverineKernelExtensions.ConfigureKernelDefaults)
                // WITHOUT calling it directly: the fixture configures Wolverine independently
                // (its own discovery/persistence below), so the individual policies are
                // applied here instead. Verified empirically during the fidelity pass:
                // serialization (camelCase), MessageIdentity.IdAndDestination, and
                // UseDurableInboxOnAllListeners are all compatible; the one divergence is
                // UseDurableLocalQueues - combined with an explicit LocalQueue("local")
                // it silently stops local delivery in this host, so the explicit
                // LocalQueue("local").UseDurableInbox() below covers the local queue
                // durably in tests while prod relies on the global policy.
                opts.UseEntityFrameworkCoreTransactions(TransactionMiddlewareMode.Lightweight);
                opts.UseSystemTextJsonForSerialization(o =>
                {
                    o.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
                    o.WriteIndented = false;
                });
                opts.Durability.MessageIdentity = global::Wolverine.MessageIdentity.IdAndDestination;
                opts.Policies.UseDurableInboxOnAllListeners();
                opts.Durability.DeadLetterQueueExpirationEnabled = true;
                opts.Durability.DeadLetterQueueExpiration = TimeSpan.FromDays(30);
                opts.Policies.AddMiddleware(
                    typeof(NetCommerce.Kernel.Wolverine.Middleware.AuditMiddleware),
                    chain => typeof(NetCommerce.Kernel.Compliance.Audit.IAuditableCommand).IsAssignableFrom(chain.MessageType));

                // Auto-apply transactions for handlers (production calls this separately)
                opts.Policies.AutoApplyTransactions();

                // Use durable local queue for reliability
                opts.LocalQueue("local")
                .UseDurableInbox();
            })
            .ConfigureServices(services =>
            {
                // SignalR services for OrderStatusChangedRelayHandler's IHubContext
                // (no hub endpoint is mapped in this fixture host - sends are no-ops).
                services.AddSignalR();

                // Register HttpClientFactory for handlers requiring IHttpClientFactory (e.g. CriticalFinancialAlertHandler)
                services.AddHttpClient();

                // Register Finance Alerting Options
                services.Configure<AlertingOptions>(options =>
                {
                    options.DiscrepancyAlertThreshold = 100.00m;
                    options.SendEmailAlerts = false;
                    options.FinanceAlertEmail = "finance-alerts@test.com";
                });

                // Register DbContexts using KERNEL EXTENSIONS (Wires up Interceptors)
                services.AddKernelEfCore<CatalogDbContext>(opts => opts.UseNpgsql(PostgresConnectionString));
                services.AddKernelEfCore<InventoryDbContext>(opts => opts.UseNpgsql(PostgresConnectionString));
                services.AddKernelEfCore<OrderingDbContext>(opts => opts.UseNpgsql(PostgresConnectionString));
                services.AddKernelEfCore<PaymentsDbContext>(opts => opts.UseNpgsql(PostgresConnectionString));
                services.AddKernelEfCore<NetCommerce.Finance.Infrastructure.Persistence.FinanceDbContext>(opts => opts.UseNpgsql(PostgresConnectionString));
                services.AddKernelEfCore<NetCommerce.Shipping.Infrastructure.Persistence.ShippingDbContext>(opts => opts.UseNpgsql(PostgresConnectionString));

                // Domain Services & Repositories
                services.AddScoped<IPriceLookupService, OrderingPriceLookup>();
                services.AddScoped<NetCommerce.Finance.Domain.Reconciliation.IReconciliationSessionRepository, NetCommerce.Finance.Infrastructure.Persistence.Repositories.ReconciliationSessionRepository>();
                services.AddScoped<NetCommerce.Finance.Domain.Audit.IFinancialAuditRepository, NetCommerce.Finance.Infrastructure.Persistence.Repositories.FinancialAuditRepository>();
                services.AddScoped<NetCommerce.Finance.Domain.Webhooks.IWebhookEventStore, NetCommerce.Finance.Infrastructure.Persistence.Repositories.WebhookEventStore>();
                services.AddScoped<NetCommerce.Payments.Domain.Transactions.IPaymentTransactionRepository, NetCommerce.Payments.Infrastructure.Persistence.Repositories.PaymentTransactionRepository>();
                services.AddScoped<IPaymentTransactionReadService, NetCommerce.Payments.Infrastructure.Services.PaymentTransactionReadService>();
                services.AddScoped<NetCommerce.Ordering.Domain.Orders.IOrderRepository, NetCommerce.Ordering.Infrastructure.Persistence.Repositories.OrderRepository>();
                // IAuditRepository: single Finance-backed registration (mirrors the Api
                // composition root). IUnitOfWork is keyed per context (see
                // AddKernelEfCore) - ReconciliationEngine declares the Finance key.
                services.AddScoped<NetCommerce.Kernel.Compliance.Audit.IAuditRepository>(sp =>
                    new NetCommerce.Kernel.EfCore.Persistence.AuditRepository(sp.GetRequiredService<NetCommerce.Finance.Infrastructure.Persistence.FinanceDbContext>()));
                services.AddScoped<ReconciliationEngine>();
                services.AddSingleton<IPaymentGateway, TestPaymentGateway>();

                services.AddScoped<NetCommerce.Ordering.Application.Orders.Services.IPromotionEngine, NetCommerce.Ordering.Infrastructure.Services.SimplePromotionEngine>();
                services.AddScoped<ITaxProvider, NetCommerce.Ordering.Infrastructure.Services.LocalTaxProvider>();
                // Real tariff (default ShippingRateOptions: 5.00 GEL base + 1.50/kg) for GEL orders; free for other currencies.
                services.AddOptions<NetCommerce.Shipping.Infrastructure.Services.ShippingRateOptions>();
                services.AddScoped<NetCommerce.Domain.Shared.IShippingQuoteService, TestShippingQuoteService>();

                services.AddSingleton<NetCommerce.Catalog.Application.Products.Mappers.IProductMapper, NetCommerce.Catalog.Application.Products.Mappers.ProductMapper>();
                services.AddSingleton(Substitute.For<NetCommerce.Catalog.Application.Products.Queries.ICdnUrlGenerator>());

                // Mocks
                services.AddScoped(_ => Substitute.For<Amazon.S3.IAmazonS3>());
                services.AddScoped(_ => Substitute.For<NetCommerce.Kernel.Application.Notifications.IEmailProvider>());
                services.AddScoped(_ => Substitute.For<NetCommerce.Kernel.Application.Notifications.ITemplateEngine>());
            });

        var host = builder.Build();
        await host.StartAsync();
        return host;
    }

    // Helper to create scopes for initialization
    public ScopedDbContext<T> CreateScopedDbContext<T>() where T : DbContext
    {
        var scope = Host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<T>();
        return new ScopedDbContext<T>(context, scope);
    }

    public CatalogDbContext CreateCatalogDbContext()
    {
        var scope = Host.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
    }

    public InventoryDbContext CreateInventoryDbContext()
    {
        var scope = Host.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
    }

    public OrderingDbContext CreateOrderingDbContext()
    {
        var scope = Host.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
    }

    public PaymentsDbContext CreatePaymentsDbContext()
    {
        var scope = Host.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
    }

    public NetCommerce.Finance.Infrastructure.Persistence.FinanceDbContext CreateFinanceDbContext()
    {
        var scope = Host.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<NetCommerce.Finance.Infrastructure.Persistence.FinanceDbContext>();
    }

    private async Task InitializeDatabaseAsync()
    {
        await using var connection = new NpgsqlConnection(PostgresConnectionString);
        await connection.OpenAsync();

        // Create Schemas
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            CREATE SCHEMA IF NOT EXISTS catalog;
            CREATE SCHEMA IF NOT EXISTS inventory;
            CREATE SCHEMA IF NOT EXISTS ordering;
            CREATE SCHEMA IF NOT EXISTS payments;
            CREATE SCHEMA IF NOT EXISTS finance;
            CREATE SCHEMA IF NOT EXISTS shipping;
            CREATE SCHEMA IF NOT EXISTS wolverine;";
        await cmd.ExecuteNonQueryAsync();

        // Create Tables
        await CreateTablesFor<CatalogDbContext>();
        await CreateTablesFor<InventoryDbContext>();
        await CreateTablesFor<OrderingDbContext>();
        await CreateTablesFor<PaymentsDbContext>();
        await CreateTablesFor<NetCommerce.Finance.Infrastructure.Persistence.FinanceDbContext>();
        await CreateTablesFor<NetCommerce.Shipping.Infrastructure.Persistence.ShippingDbContext>();
    }

    private async Task CreateTablesFor<T>() where T : DbContext
    {
        using var scoped = CreateScopedDbContext<T>();
        await scoped.Context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
    }

    /// <summary>
    ///     Resets the database to a clean state using Respawn.
    ///     Call this before each test.
    ///     Respawn issues multi-table DELETEs while Wolverine background workers
    ///     (saga timeouts, outbox polling, cleanup jobs) may hold locks, so a
    ///     transient 40P01 deadlock / 40001 serialization failure here is a
    ///     test-isolation flake, not an app bug. Retry with backoff.
    /// </summary>
    public async Task ResetDatabaseAsync()
    {
        const int maxAttempts = 3;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = new NpgsqlConnection(PostgresConnectionString);
                await connection.OpenAsync();
                await _respawner.ResetAsync(connection);
                return;
            }
            catch (PostgresException ex) when (ex.SqlState is "40P01" or "40001" && attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt));
            }
        }
    }

    /// <summary>
    ///     Starts a Wolverine tracked session for testing message flows.
    /// </summary>
    public TrackedSessionConfiguration StartTrackedSession() => Host.TrackActivity();
}

public class ScopedDbContext<TContext> : IDisposable where TContext : DbContext
{
    public TContext Context { get; }
    private readonly IServiceScope _scope;

    public ScopedDbContext(TContext context, IServiceScope scope)
    {
        Context = context;
        _scope = scope;
    }

    public void Dispose()
    {
        Context.Dispose();
        _scope.Dispose();
    }
}

/// <summary>
///     Collection definition for sharing IntegrationTestFixture across tests.
/// </summary>
[CollectionDefinition(nameof(IntegrationTestCollection))]
public class IntegrationTestCollection : ICollectionFixture<IntegrationTestFixture>
{
}

/// <summary>
///     Base class for integration tests with automatic database reset.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public abstract class IntegrationTestBase : IAsyncLifetime
{
    protected readonly IntegrationTestFixture Fixture;
    private IServiceScope _scope = null!;

    protected IntegrationTestBase(IntegrationTestFixture fixture)
    {
        Fixture = fixture;
    }

    protected IServiceProvider Services => _scope.ServiceProvider;

    public virtual async ValueTask InitializeAsync()
    {
        await Fixture.ResetDatabaseAsync();
        TestPaymentGateway.Reset();

        _scope = Fixture.Host.Services.CreateScope();
    }

    public virtual async ValueTask DisposeAsync()
    {
        if (_scope is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync();
        else
            _scope.Dispose();
    }

    protected T GetService<T>() where T : notnull
        => Services.GetRequiredService<T>();
}

internal sealed class TestPaymentGateway : IPaymentGateway
{
    public static HashSet<Guid> FailingOrderIds { get; } = [];
    public static HashSet<decimal> FailingAmounts { get; } = [];

    public static void Reset()
    {
        FailingOrderIds.Clear();
        FailingAmounts.Clear();
    }

    public PaymentProvider Provider => PaymentProvider.Stripe;

    public Task<Result<PaymentResult>> ProcessPaymentAsync(
        PaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        if (FailingOrderIds.Contains(request.OrderId))
        {
            return Task.FromResult(Result.Failure<PaymentResult>(
                Error.Failure("Payment.Failed", "Simulated payment failure for testing")));
        }

        if (FailingAmounts.Contains(request.Amount.Amount))
        {
            return Task.FromResult(Result.Failure<PaymentResult>(
                Error.Failure("Payment.DeclinedAmount", $"Payment declined for amount {request.Amount}")));
        }

        var result = new PaymentResult(
            TransactionId: $"test_txn_{Guid.NewGuid():N}",
            Status: PaymentResultStatus.Succeeded);

        return Task.FromResult(Result.Success(result));
    }

    public Task<Result<RefundResult>> ProcessRefundAsync(
        RefundRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = new RefundResult(
            RefundId: $"test_refund_{Guid.NewGuid():N}",
            Success: true);

        return Task.FromResult(Result.Success(result));
    }

    public Task<Result<PaymentResult>> GetPaymentStatusAsync(
        string externalTransactionId,
        CancellationToken cancellationToken = default)
    {
        var result = new PaymentResult(
            TransactionId: externalTransactionId,
            Status: PaymentResultStatus.Succeeded);

        return Task.FromResult(Result.Success(result));
    }
}
