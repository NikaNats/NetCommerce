using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Finance.Application.Commands;
using NetCommerce.Finance.Application.Services;
using NetCommerce.Finance.Domain.Reconciliation;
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

            var session = await engine.ReconcileDailyAsync(command.Date, cancellationToken);

            // The engine records a failed run instead of throwing, so that the audit trail is kept.
            if (session.Status == ReconciliationStatus.Failed)
            {
                logger.LogError(
                    "Daily reconciliation for {Date:yyyy-MM-dd} FAILED: payments of that day are not checked. " +
                    "The scheduler tries the date again on its next daily run.",
                    command.Date);
                return;
            }

            logger.LogInformation(
                "Daily reconciliation for {Date:yyyy-MM-dd} finished with status {Status}", command.Date, session.Status);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Daily reconciliation failed for {Date}", command.Date);
            throw; // Let Wolverine handle retries/dead letters
        }
    }
}
