#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Inventory.Infrastructure.Persistence;

namespace NetCommerce.Inventory.Infrastructure.BackgroundJobs;

/// <summary>
///     Background service that periodically cleans up expired stock reservations.
///     Health-aware with circuit breaker: after 3 consecutive failures it marks
///     CleanupJobHealthState.IsDegraded = true, causing /health/ready to fail
///     and K8s to remove the pod from rotation. Exponential backoff prevents
///     log spam and DB hammering. Uses TimeProvider for deterministic testing.
/// </summary>
public class ReservationCleanupJob : BackgroundService
{
    private readonly ILogger<ReservationCleanupJob> _logger;
    private readonly ReservationCleanupOptions _options;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly CleanupJobHealthState _healthState;
    private int _consecutiveFailures;
    private const int MaxFailuresBeforeDegraded = 3;
    private const int MaxBackoffExponent = 7;

    /// <summary>A payment lock this old belongs to a payment nobody is waiting for any more.</summary>
    private static readonly TimeSpan StuckPaymentAge = TimeSpan.FromHours(2);

    public ReservationCleanupJob(
        IServiceScopeFactory scopeFactory,
        ILogger<ReservationCleanupJob> logger,
        IOptions<ReservationCleanupOptions> options,
        TimeProvider? timeProvider = null,
        CleanupJobHealthState? healthState = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options.Value;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _healthState = healthState ?? new CleanupJobHealthState();
    }

    // Test-visible for assertions
    internal int ConsecutiveFailures => _consecutiveFailures;
    internal CleanupJobHealthState HealthState => _healthState;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("ReservationCleanupJob is disabled");
            return;
        }

        var interval = TimeSpan.FromMilliseconds(_options.IntervalMs);

        _logger.LogInformation(
            "ReservationCleanupJob started. Interval: {Interval}ms, BatchSize: {BatchSize}",
            _options.IntervalMs, _options.BatchSize);

        if (!await RunCycleAsync(stoppingToken))
            return;

        using var timer = new PeriodicTimer(interval, _timeProvider);

        while (await timer.WaitForNextTickAsync(stoppingToken) && await RunCycleAsync(stoppingToken))
        {
        }

        _logger.LogInformation("ReservationCleanupJob stopped");
    }

    /// <summary>
    ///     Runs one cleanup and records the outcome for the health check.
    ///     Returns false when the host is shutting down.
    /// </summary>
    private async Task<bool> RunCycleAsync(CancellationToken stoppingToken)
    {
        try
        {
            await CleanupExpiredReservationsAsync(stoppingToken);
            RecordSuccess();
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            HandleFailure(ex);
            return !_healthState.IsDegraded || await BackOffAsync(stoppingToken);
        }
    }

    /// <summary>Waits 2^failures seconds (at most 128). Returns false when the host is shutting down.</summary>
    private async Task<bool> BackOffAsync(CancellationToken stoppingToken)
    {
        var backoff = TimeSpan.FromSeconds(Math.Pow(2, Math.Min(_consecutiveFailures, MaxBackoffExponent)));
        _logger.LogWarning("Cleanup job backing off for {Backoff}s before next attempt", backoff.TotalSeconds);

        try
        {
            await Task.Delay(backoff, _timeProvider, stoppingToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void RecordSuccess()
    {
        _consecutiveFailures = 0;
        _healthState.IsDegraded = false;
        _healthState.ConsecutiveFailures = 0;
        _healthState.LastSuccessUtc = _timeProvider.GetUtcNow();
        _healthState.LastError = null;
    }

    private void HandleFailure(Exception ex)
    {
        _consecutiveFailures++;
        _healthState.ConsecutiveFailures = _consecutiveFailures;
        _healthState.LastError = ex.Message;
        _logger.LogError(ex, "Cleanup cycle failed. Consecutive failures: {Count}", _consecutiveFailures);

        if (_consecutiveFailures >= MaxFailuresBeforeDegraded)
        {
            _healthState.IsDegraded = true;
            _logger.LogCritical("Cleanup job entering degraded state. ConsecutiveFailures={Count}, LastError={Error}. Pod will fail readiness probes.", _consecutiveFailures, ex.Message);
        }
    }

    private async Task CleanupExpiredReservationsAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var expired = await SelectBatchAsync(
            context.StockReservations
                .Where(r => r.Status == ReservationStatus.Active && r.ExpiresAt <= now)
                .OrderBy(r => r.ExpiresAt),
            cancellationToken);

        var stuckPayments = await SelectBatchAsync(
            context.StockReservations
                .Where(r => r.Status == ReservationStatus.PendingPayment && r.UpdatedAt <= now - StuckPaymentAge)
                .OrderBy(r => r.UpdatedAt),
            cancellationToken);

        var toRelease = expired.Concat(stuckPayments).ToLookup(r => r.StockId);
        if (toRelease.Count == 0) return;

        var stockIds = toRelease.Select(g => g.Key).ToList();
        var stocks = await context.Stocks
            .IncludeOpenReservations()
            .Where(s => stockIds.Contains(s.Id))
            .ToListAsync(cancellationToken);

        var totalReleased = 0;

        foreach (var stock in stocks)
        {
            foreach (var reservation in toRelease[stock.Id])
            {
                stock.ReleaseReservation(reservation.Id);
                totalReleased++;

                _logger.Log(
                    reservation.Status == ReservationStatus.PendingPayment ? LogLevel.Warning : LogLevel.Debug,
                    "Released overdue {Status} reservation {ReservationId} for Stock {StockId}, OrderId: {OrderId}, Quantity: {Quantity}",
                    reservation.Status, reservation.Id, stock.Id, reservation.OrderId, reservation.Quantity);
            }
        }

        if (totalReleased > 0)
        {
            await context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Cleaned up {Count} expired reservations from {StockCount} stock items",
                totalReleased, stocks.Count);
        }
    }

    private Task<List<OverdueReservation>> SelectBatchAsync(
        IQueryable<StockReservation> overdue, CancellationToken cancellationToken) =>
        overdue
            .Take(_options.BatchSize)
            .Select(r => new OverdueReservation(r.Id, r.StockId, r.OrderId, r.Quantity, r.Status))
            .ToListAsync(cancellationToken);

    private sealed record OverdueReservation(
        Guid Id, Guid StockId, Guid OrderId, int Quantity, ReservationStatus Status);
}
