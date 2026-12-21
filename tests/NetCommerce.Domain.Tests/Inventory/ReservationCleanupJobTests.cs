using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Inventory.Infrastructure.BackgroundJobs;
using NetCommerce.Inventory.Infrastructure.Persistence;
using NSubstitute;
using Shouldly;

namespace NetCommerce.Domain.Tests.Inventory;

public class ReservationCleanupJobTests : IDisposable
{
    private readonly FakeTimeProvider _timeProvider = new();
    private readonly SqliteConnection _connection;
    private readonly ILogger<ReservationCleanupJob> _logger = Substitute.For<ILogger<ReservationCleanupJob>>();

    public ReservationCleanupJobTests()
    {
        // INFRASTRUCTURE FIX:
        // We open a SINGLE connection per test method.
        // SQLite in-memory DBs live as long as the connection is open.
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
    }

    private ServiceProvider CreateServiceProvider()
    {
        var services = new ServiceCollection();

        // Register mock tenant context for testing
        var mockTenantContext = Substitute.For<NetCommerce.Kernel.Application.ITenantContext>();
        mockTenantContext.TenantId.Returns("test-tenant");
        mockTenantContext.HasTenant.Returns(true);
        services.AddSingleton(mockTenantContext);

        // Register mock user context
        var mockUserContext = Substitute.For<NetCommerce.Kernel.Application.IUserContext>();
        services.AddSingleton(mockUserContext);

        // Register mock audit repository
        var mockAuditRepository = Substitute.For<NetCommerce.Kernel.Compliance.Audit.IAuditRepository>();
        services.AddSingleton(mockAuditRepository);

        // Register mock message bus for domain events
        var mockMessageBus = Substitute.For<Wolverine.IMessageBus>();
        services.AddSingleton(mockMessageBus);

        // Register domain event dispatcher
        services.AddSingleton<NetCommerce.Kernel.Application.IDomainEventDispatcher>(
            sp => new NetCommerce.Kernel.Wolverine.WolverineEventDispatcher(
                sp.GetRequiredService<Wolverine.IMessageBus>()));

        // Register interceptors
        services.AddScoped<NetCommerce.Kernel.EfCore.Persistence.TenantSaveInterceptor>();
        services.AddScoped<NetCommerce.Kernel.EfCore.Persistence.AuditInterceptor>();
        services.AddScoped<NetCommerce.Kernel.EfCore.Persistence.DomainEventDispatchInterceptor>();

        // Register DbContext with interceptors
        services.AddDbContext<InventoryDbContext>((sp, options) =>
        {
            options.UseSqlite(_connection);

            var tenantInterceptor = sp.GetRequiredService<NetCommerce.Kernel.EfCore.Persistence.TenantSaveInterceptor>();
            var auditInterceptor = sp.GetRequiredService<NetCommerce.Kernel.EfCore.Persistence.AuditInterceptor>();
            var domainInterceptor = sp.GetRequiredService<NetCommerce.Kernel.EfCore.Persistence.DomainEventDispatchInterceptor>();

            options.AddInterceptors(tenantInterceptor, auditInterceptor, domainInterceptor);
        });

        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task ExecuteAsync_WhenDisabled_ShouldExitImmediately()
    {
        // Arrange
        using var provider = CreateServiceProvider();
        var options = Options.Create(new ReservationCleanupOptions { Enabled = false });

        var job = new ReservationCleanupJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _logger,
            options,
            _timeProvider);

        using var cts = new CancellationTokenSource();

        // Act
        await job.StartAsync(cts.Token);
        await Task.Delay(500);
        await job.StopAsync(CancellationToken.None);

        // Assert
        _logger.Received(1).Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Is<object>(v => v.ToString()!.Contains("disabled")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task Cleanup_ExpiredReservations_ShouldRestoreInventory()
    {
        // Arrange
        using var provider = CreateServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            ctx.Database.EnsureCreated();

            var stock = Stock.Create(Guid.NewGuid(), "SKU-EXPIRE", 100, timeProvider: _timeProvider);
            stock.Reserve(Guid.NewGuid(), 20, _timeProvider);
            ctx.Stocks.Add(stock);
            await ctx.SaveChangesAsync();
        }

        // Advance time past default 15m expiry
        _timeProvider.Advance(TimeSpan.FromMinutes(20));

        var job = CreateJob(provider);
        using var cts = new CancellationTokenSource();

        // Act
        await job.StartAsync(cts.Token);

        // Poll for convergence instead of a fixed delay: on loaded CI agents
        // the background task may need longer than any fixed sleep to run.
        // Times out (and fails) after 10s if the job never processes the row.
        await WaitUntilAsync(async () =>
        {
            using var pollScope = provider.CreateScope();
            var pollCtx = pollScope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            var pollStock = await pollCtx.Stocks.Include(s => s.Reservations).FirstAsync();
            return pollStock.Reservations.First().Status == ReservationStatus.Released;
        }, TimeSpan.FromSeconds(10), "the expired reservation to be released");

        await job.StopAsync(CancellationToken.None);

        // Assert
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            var stock = await ctx.Stocks.Include(s => s.Reservations).FirstAsync();

            stock.GetAvailableQuantity(_timeProvider).ShouldBe(100);
            stock.Reservations.First().Status.ShouldBe(ReservationStatus.Released);
        }
    }

    [Fact]
    public async Task Cleanup_WithMixedStatuses_ShouldOnlyReleaseExpiredActive()
    {
        // Arrange
        using var provider = CreateServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            ctx.Database.EnsureCreated();

            var stock = Stock.Create(Guid.NewGuid(), "MIXED-SKU", 500, timeProvider: _timeProvider);

            // 1. Expired Active (Should Release)
            var r1 = stock.Reserve(Guid.NewGuid(), 10, _timeProvider);

            // 2. Confirmed (Should Stay Confirmed)
            var r2 = stock.Reserve(Guid.NewGuid(), 10, _timeProvider);
            stock.ConfirmReservation(r2.Id, _timeProvider);

            ctx.Stocks.Add(stock);
            await ctx.SaveChangesAsync();
        }

        // Advance time
        _timeProvider.Advance(TimeSpan.FromMinutes(20));

        var job = CreateJob(provider);
        using var cts = new CancellationTokenSource();

        // Act
        await job.StartAsync(cts.Token);
        await Task.Delay(500);
        await job.StopAsync(CancellationToken.None);

        // Assert
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            var reservations = await ctx.StockReservations.ToListAsync();

            reservations.Count(r => r.Status == ReservationStatus.Released).ShouldBe(1); // Only r1
            reservations.Count(r => r.Status == ReservationStatus.Confirmed).ShouldBe(1); // r2 stays confirmed
        }
    }

    [Fact]
    public async Task Cleanup_ShouldRespectBatchSize()
    {
        // Arrange
        using var provider = CreateServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            ctx.Database.EnsureCreated();

            var stock = Stock.Create(Guid.NewGuid(), "BATCH-SKU", 1000, timeProvider: _timeProvider);

            // Create 10 reservations
            for (int i = 0; i < 10; i++)
            {
                stock.Reserve(Guid.NewGuid(), 1, _timeProvider);
            }
            ctx.Stocks.Add(stock);
            await ctx.SaveChangesAsync();
        }

        _timeProvider.Advance(TimeSpan.FromMinutes(20));

        // Configure Batch Size = 3
        var options = Options.Create(new ReservationCleanupOptions
        {
            Enabled = true,
            BatchSize = 3,
            IntervalMs = 10 // Fast interval for testing
        });

        var job = new ReservationCleanupJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _logger,
            options,
            _timeProvider);

        using var cts = new CancellationTokenSource();

        // Act - Run ONCE
        await job.StartAsync(cts.Token);
        await Task.Delay(500); // Fast enough to catch only first tick
        await job.StopAsync(CancellationToken.None);

        // Assert
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            var releasedCount = await ctx.StockReservations.CountAsync(r => r.Status == ReservationStatus.Released);

            // Should only have processed 3, leaving 7 still Active (but expired)
            releasedCount.ShouldBe(3);
        }
    }

    [Fact]
    public async Task Cleanup_ShouldProcessOldestFirst()
    {
        // Arrange
        using var provider = CreateServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            ctx.Database.EnsureCreated();

            var stock = Stock.Create(Guid.NewGuid(), "ORDER-SKU", 100, timeProvider: _timeProvider);

            // Oldest (T=0)
            stock.Reserve(Guid.NewGuid(), 10, _timeProvider);

            // Middle (T=5)
            _timeProvider.Advance(TimeSpan.FromMinutes(5));
            stock.Reserve(Guid.NewGuid(), 10, _timeProvider);

            // Newest (T=10)
            _timeProvider.Advance(TimeSpan.FromMinutes(5));
            stock.Reserve(Guid.NewGuid(), 10, _timeProvider);

            ctx.Stocks.Add(stock);
            await ctx.SaveChangesAsync();
        }

        // Advance to T=30 (All expired)
        _timeProvider.Advance(TimeSpan.FromMinutes(20));

        // Batch Size = 1, so one cycle may release only one of the three
        var options = Options.Create(new ReservationCleanupOptions { Enabled = true, BatchSize = 1, IntervalMs = 10 });
        var job = new ReservationCleanupJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _logger,
            options,
            _timeProvider);

        using var cts = new CancellationTokenSource();

        // Act - Only the initial cycle can run: the fake clock is never advanced, so the
        // periodic timer cannot tick.
        await job.StartAsync(cts.Token);
        await WaitUntilAsync(
            () => Task.FromResult(HasLog(LogLevel.Information, "Cleaned up")),
            TimeSpan.FromSeconds(10),
            "the 'Cleaned up' log of the first cycle");

        await job.StopAsync(CancellationToken.None);

        // Assert
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            var released = await ctx.StockReservations
                .Where(r => r.Status == ReservationStatus.Released)
                .OrderBy(r => r.CreatedAt)
                .ToListAsync();

            released.Count.ShouldBe(1);

            var earliestExpiry = await ctx.StockReservations.MinAsync(r => r.ExpiresAt);
            released[0].ExpiresAt.ShouldBe(earliestExpiry);
        }
    }

    [Fact]
    public async Task Cleanup_WithEmptyDatabase_ShouldCompleteSuccessfully()
    {
        // Arrange
        using var provider = CreateServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            ctx.Database.EnsureCreated();
        }

        var job = CreateJob(provider);
        using var cts = new CancellationTokenSource();

        // Act & Assert
        await Should.NotThrowAsync(async () =>
        {
            await job.StartAsync(cts.Token);
            await Task.Delay(500);
            await job.StopAsync(CancellationToken.None);
        });
    }

    [Fact]
    public async Task Cleanup_ShouldLogStartupInformation()
    {
        // Arrange
        using var provider = CreateServiceProvider();
        var job = CreateJob(provider);
        using var cts = new CancellationTokenSource();

        // Act
        await job.StartAsync(cts.Token);
        await Task.Delay(500);
        await job.StopAsync(CancellationToken.None);

        // Assert
        _logger.Received(1).Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Is<object>(v => v.ToString()!.Contains("started")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task Cleanup_WithMultipleStocks_ShouldProcessAllStocks()
    {
        // Arrange
        using var provider = CreateServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            ctx.Database.EnsureCreated();

            // Create multiple stocks with expired reservations
            var stock1 = Stock.Create(Guid.NewGuid(), "SKU-1", 100, timeProvider: _timeProvider);
            stock1.Reserve(Guid.NewGuid(), 10, _timeProvider);

            var stock2 = Stock.Create(Guid.NewGuid(), "SKU-2", 200, timeProvider: _timeProvider);
            stock2.Reserve(Guid.NewGuid(), 20, _timeProvider);

            var stock3 = Stock.Create(Guid.NewGuid(), "SKU-3", 300, timeProvider: _timeProvider);
            stock3.Reserve(Guid.NewGuid(), 30, _timeProvider);

            ctx.Stocks.AddRange(stock1, stock2, stock3);
            await ctx.SaveChangesAsync();
        }

        _timeProvider.Advance(TimeSpan.FromMinutes(20));

        var job = CreateJob(provider);
        using var cts = new CancellationTokenSource();

        // Act
        await job.StartAsync(cts.Token);

        // Poll for convergence instead of a fixed delay: on loaded CI agents
        // the background task may need longer than any fixed sleep to run.
        // Times out (and fails) after 10s if the job never processes the rows.
        await WaitUntilAsync(async () =>
        {
            using var pollScope = provider.CreateScope();
            var pollCtx = pollScope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            var all = await pollCtx.StockReservations.ToListAsync();
            return all.Count == 3 && all.All(r => r.Status == ReservationStatus.Released);
        }, TimeSpan.FromSeconds(10), "all 3 reservations to be released");

        await job.StopAsync(CancellationToken.None);

        // Assert
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            var allReservations = await ctx.StockReservations.ToListAsync();

            // All 3 reservations should be released
            allReservations.Count.ShouldBe(3);
            allReservations.All(r => r.Status == ReservationStatus.Released).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Cleanup_WithGracefulCancellation_ShouldStopProcessing()
    {
        // Arrange
        using var provider = CreateServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            ctx.Database.EnsureCreated();

            // Create many reservations to ensure processing takes time
            var stock = Stock.Create(Guid.NewGuid(), "CANCEL-SKU", 1000, timeProvider: _timeProvider);
            for (int i = 0; i < 50; i++)
            {
                stock.Reserve(Guid.NewGuid(), 1, _timeProvider);
            }
            ctx.Stocks.Add(stock);
            await ctx.SaveChangesAsync();
        }

        _timeProvider.Advance(TimeSpan.FromMinutes(20));

        var job = CreateJob(provider);
        using var cts = new CancellationTokenSource();

        // Act - Start job, then cancel quickly
        await job.StartAsync(cts.Token);
        await Task.Delay(100); // Very short delay
        cts.Cancel();
        await job.StopAsync(CancellationToken.None);

        // Assert - Job should have stopped gracefully without throwing
        _logger.Received().Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Is<object>(v => v.ToString()!.Contains("started")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task Cleanup_ShouldLogProcessingSummary()
    {
        // Arrange
        using var provider = CreateServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            ctx.Database.EnsureCreated();

            var stock = Stock.Create(Guid.NewGuid(), "LOG-SKU", 100, timeProvider: _timeProvider);
            stock.Reserve(Guid.NewGuid(), 10, _timeProvider);
            stock.Reserve(Guid.NewGuid(), 15, _timeProvider);
            ctx.Stocks.Add(stock);
            await ctx.SaveChangesAsync();
        }

        _timeProvider.Advance(TimeSpan.FromMinutes(20));

        var job = CreateJob(provider);
        using var cts = new CancellationTokenSource();

        // Act
        await job.StartAsync(cts.Token);

        // Poll for the expected log instead of a fixed delay: on loaded CI
        // agents the background task may need longer than any fixed sleep.
        await WaitUntilAsync(
            () => Task.FromResult(HasLog(LogLevel.Information, "Cleaned up")),
            TimeSpan.FromSeconds(10),
            "the 'Cleaned up' processing summary log");

        await job.StopAsync(CancellationToken.None);

        // Assert
        _logger.Received().Log(
            LogLevel.Information,
            Arg.Any<EventId>(),
            Arg.Is<object>(v => v.ToString()!.Contains("Cleaned up")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    /// <summary>
    ///     Polls until <paramref name="condition"/> holds or <paramref name="timeout"/>
    ///     elapses. Replaces fixed <c>Task.Delay</c> waits around background workers,
    ///     which are inherently racy on loaded CI agents.
    ///
    ///     The condition is exception-safe by design: this suite shares ONE SQLite
    ///     in-memory connection per test (required for DB lifetime), and SQLite connections
    ///     reject overlapping operations. When the poll read races the job's write, the
    ///     provider throws (locked/busy) instead of waiting — a transient store-contention
    ///     signal, not a test failure. Swallowing anything broader here would mask real
    ///     arrange/assert bugs, so only data-access contention is retried; anything else
    ///     still fails fast, and persistent contention still trips the timeout below.
    /// </summary>
    private static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout, string description)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            bool satisfied;
            try
            {
                satisfied = await condition();
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException
                || ex is InvalidOperationException)
            {
                satisfied = false;
            }

            if (satisfied)
                return;

            await Task.Delay(50);
        }

        throw new TimeoutException($"Condition not met within {timeout}: {description}.");
    }

    private bool HasLog(LogLevel level, string fragment)
    {
        return _logger.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(ILogger.Log))
            .Select(c => c.GetArguments())
            .Where(a => a.Length > 2 && (LogLevel)a[0] == level && a[2] is not null)
            .Any(a => a[2]!.ToString()!.Contains(fragment, StringComparison.Ordinal));
    }

    // Helper to create the job with standard options
    private ReservationCleanupJob CreateJob(IServiceProvider provider)
    {
        return new ReservationCleanupJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _logger,
            Options.Create(new ReservationCleanupOptions { Enabled = true, BatchSize = 100, IntervalMs = 10 }),
            _timeProvider);
    }

    public void Dispose()
    {
        _connection.Dispose(); // Closes connection, destroying in-memory DB
    }
}
