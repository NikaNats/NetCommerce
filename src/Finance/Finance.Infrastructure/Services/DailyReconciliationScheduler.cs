using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Finance.Application.Commands;
using Wolverine;

namespace NetCommerce.Finance.Infrastructure.Services;

/// <summary>
///     Options for the T+1 reconciliation schedule. Section "Finance:Reconciliation".
/// </summary>
public sealed class DailyReconciliationOptions
{
    public const string SectionName = "Finance:Reconciliation";

    /// <summary>Turns the daily run off (for example in tests). Default on.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    ///     UTC hour (0-23) at which yesterday is reconciled. Default 03:00 UTC, by
    ///     which Stripe has finished posting the previous UTC day's charges.
    /// </summary>
    public int RunAtUtcHour { get; set; } = 3;

    /// <summary>
    ///     On startup and on every daily run, days back that are (re)queued, so that a
    ///     run that failed or was missed while the service was down is caught up. The
    ///     engine skips dates that already have a completed session, so this is safe to
    ///     repeat.
    /// </summary>
    public int CatchUpDays { get; set; } = 3;
}

/// <summary>
///     Queues <see cref="CheckDailyReconciliation" /> for yesterday once a day.
/// </summary>
/// <remarks>
///     The command and its handler existed, but nothing ever sent it outside the
///     admin endpoint, so the T+1 reconciliation silently never ran. Every replica
///     runs this loop; the handler takes a per-date advisory lock and the engine
///     skips completed dates, so concurrent replicas produce one session.
/// </remarks>
public sealed class DailyReconciliationScheduler : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly IOptions<DailyReconciliationOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DailyReconciliationScheduler> _logger;
    private readonly IHostEnvironment _environment;

    public DailyReconciliationScheduler(
        IServiceProvider services,
        IOptions<DailyReconciliationOptions> options,
        IHostEnvironment environment,
        ILogger<DailyReconciliationScheduler> logger,
        TimeProvider? timeProvider = null)
    {
        _services = services;
        _environment = environment;
        _options = options;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = _options.Value;
        // Test hosts reconcile dates explicitly; a background run would race them.
        if (!options.Enabled || _environment.IsEnvironment("Testing"))
        {
            _logger.LogInformation("Daily reconciliation scheduler is disabled.");
            return;
        }

        try
        {
            // Let the host (and Wolverine's durability agent) finish starting.
            await Task.Delay(TimeSpan.FromMinutes(1), _timeProvider, stoppingToken);

            var catchUp = Math.Clamp(options.CatchUpDays, 1, 31);
            await QueueDaysBeforeAsync(_timeProvider.GetUtcNow().UtcDateTime.Date, catchUp, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                var now = _timeProvider.GetUtcNow().UtcDateTime;
                var nextRun = NextRunUtc(now, options.RunAtUtcHour);
                await Task.Delay(nextRun - now, _timeProvider, stoppingToken);

                await QueueDaysBeforeAsync(nextRun.Date, catchUp, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    public static DateTime NextRunUtc(DateTime nowUtc, int runAtUtcHour)
    {
        var hour = Math.Clamp(runAtUtcHour, 0, 23);
        var candidate = nowUtc.Date.AddHours(hour);
        return candidate > nowUtc ? candidate : candidate.AddDays(1);
    }

    private async Task QueueDaysBeforeAsync(DateTime today, int days, CancellationToken ct)
    {
        for (var daysBack = days; daysBack >= 1; daysBack--)
            await QueueAsync(today.AddDays(-daysBack), ct);
    }

    private async Task QueueAsync(DateTime businessDate, CancellationToken ct)
    {
        try
        {
            await using var scope = _services.CreateAsyncScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await bus.PublishAsync(new CheckDailyReconciliation(DateTime.SpecifyKind(businessDate, DateTimeKind.Utc)));
            _logger.LogInformation("Queued daily reconciliation for {Date:yyyy-MM-dd}", businessDate);
        }
#pragma warning disable CA1031 // A failed enqueue must not kill the scheduler loop; the next catch-up retries the date
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not queue daily reconciliation for {Date:yyyy-MM-dd}", businessDate);
        }
#pragma warning restore CA1031
    }
}
