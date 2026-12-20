using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Finance.Application.Commands;
using NetCommerce.Finance.Application.Services;
using NetCommerce.Finance.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Finance.Infrastructure.Handlers;

/// <summary>
///     Handler for scheduled daily reconciliation.
///     Runs reconciliation for "yesterday" to ensure PSP settlement is complete.
/// </summary>
[WolverineHandler]
public static class ReconciliationSchedulerHandler
{
    /// <summary>
    ///     Handle daily reconciliation command.
    ///     Scheduled via cron or called manually by admin.
    /// </summary>
    [Transactional(typeof(FinanceDbContext))]
    public static async Task Handle(
        CheckDailyReconciliation command,
        ReconciliationEngine engine,
        FinanceDbContext db,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Processing daily reconciliation for {Date}", command.Date.ToShortDateString());

        try
        {
            // Serialise runs for the same date across replicas: the scheduler runs
            // on every node and the admin endpoint can retrigger. The lock is held
            // until this handler's transaction commits, after which the engine's
            // "already completed" check sees the first run's session and skips.
            if (db.Database.IsRelational())
            {
                var day = command.Date.Date;
                long lockKey = 7_265_000_000_000L + (day.Year * 10_000L) + (day.Month * 100L) + day.Day;
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({lockKey})", cancellationToken);
            }

            await engine.ReconcileDailyAsync(command.Date, cancellationToken);
            logger.LogInformation("Daily reconciliation completed successfully for {Date}", command.Date);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Daily reconciliation failed for {Date}", command.Date);
            throw; // Let Wolverine handle retries/dead letters
        }
    }
}
