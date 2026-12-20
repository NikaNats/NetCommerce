using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Finance.Domain.Gateways;
using NetCommerce.Finance.Domain.Reconciliation;
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Domain.Shared.Events;
using Wolverine;

namespace NetCommerce.Finance.Application.Services;

/// <summary>
///     Configuration options for financial alerting.
///     Bound from configuration section "Finance:Alerting".
/// </summary>
public sealed class AlertingOptions
{
    public const string SectionName = "Finance:Alerting";

    /// <summary>
    ///     PagerDuty Events API routing key. Set to enable PagerDuty alerts.
    /// </summary>
    public string? PagerDutyRoutingKey { get; set; }

    /// <summary>
    ///     Threshold in currency amount above which discrepancies trigger alerts.
    ///     Default: $100.00
    /// </summary>
    public decimal DiscrepancyAlertThreshold { get; set; } = 100.00m;

    /// <summary>
    ///     Whether to send email alerts in addition to PagerDuty.
    /// </summary>
    public bool SendEmailAlerts { get; set; } = true;

    /// <summary>
    ///     Email address for finance team alerts.
    /// </summary>
    public string FinanceAlertEmail { get; set; } = "finance-alerts@company.com";
}

/// <summary>
///     Core reconciliation engine implementing Double-Entry Ledger Verification.
///     Compares Internal Reality (our DB) vs External Reality (PSP).
///     2025 Triple-Lock: Internal Ledger vs PSP API vs Transaction Logs.
/// </summary>
public sealed class ReconciliationEngine
{
    private readonly IPaymentTransactionReadService _internalRepo;
    private readonly IPaymentGateway _pspGateway;
    private readonly IReconciliationSessionRepository _sessionRepo;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMessageBus _bus;
    private readonly AlertingOptions _alertingOptions;
    private readonly ILogger<ReconciliationEngine> _logger;

    public ReconciliationEngine(
        IPaymentTransactionReadService internalRepo,
        IPaymentGateway pspGateway,
        IReconciliationSessionRepository sessionRepo,
        [Microsoft.Extensions.DependencyInjection.FromKeyedServices("FinanceDbContext")] IUnitOfWork unitOfWork,
        IMessageBus bus,
        IOptions<AlertingOptions> alertingOptions,
        ILogger<ReconciliationEngine> logger)
    {
        _internalRepo = internalRepo;
        _pspGateway = pspGateway;
        _sessionRepo = sessionRepo;
        _unitOfWork = unitOfWork;
        _bus = bus;
        _alertingOptions = alertingOptions.Value;
        _logger = logger;
    }

    /// <summary>
    ///     Perform daily reconciliation for the specified date.
    ///     T+1 Rule: Reconcile yesterday to ensure PSP settlement is complete.
    /// </summary>
    public async Task ReconcileDailyAsync(DateTime date, CancellationToken ct = default)
    {
        _logger.LogInformation("Starting daily reconciliation for {Date}", date.ToShortDateString());

        // Idempotent rerun: a completed (Matched/Mismatched) session for this
        // date is authoritative. Scheduler retries / manual retriggers must
        // not duplicate sessions, discrepancies, or pager alerts. A Failed
        // session is not authoritative — retrying the date is the point.
        var existingSession = await _sessionRepo.GetByDateAsync(date, ct);
        if (existingSession is not null
            && existingSession.Status is ReconciliationStatus.Matched or ReconciliationStatus.Mismatched)
        {
            _logger.LogWarning(
                "Reconciliation for {Date} already completed with status {Status}; skipping duplicate run.",
                date.ToShortDateString(), existingSession.Status);
            return;
        }

        var session = ReconciliationSession.Create(date);

        try
        {
            // 1. Fetch internal COMPLETED transactions for the date
            var internalTxns = await _internalRepo.GetCompletedByDateAsync(date, ct);
            _logger.LogInformation("Found {Count} internal completed transactions", internalTxns.Count);

            // 2. Fetch external PSP ledger for the date (The External Truth)
            var externalTxns = await _pspGateway.GetExternalLedgerAsync(date, ct);
            _logger.LogInformation("Found {Count} external PSP transactions", externalTxns.Count);

            // 3. Set totals for audit trail - compare GROSS amounts
            var internalTotal = internalTxns.Sum(t => t.Amount.Amount);
            var externalTotal = externalTxns.Sum(t => t.Amount);
            session.SetTotals(internalTotal, externalTotal);

            // 4. Perform Left-Outer-Join: Check our records against PSP
            await PerformInternalToExternalComparisonAsync(internalTxns, externalTxns, session, ct);

            // 5. Perform Right-Outer-Join: Detect GHOST CHARGES
            await PerformExternalToInternalComparisonAsync(internalTxns, externalTxns, session, ct);

            // 6. Mark session as completed
            session.MarkAsCompleted();

            _logger.LogInformation(
                "Reconciliation completed. Status: {Status}, Discrepancies: {Count}",
                session.Status, session.Discrepancies.Count);

            // 7. Publish critical alerts for ghost charges
            await PublishCriticalAlertsAsync(session, ct);

        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Graceful shutdown: mark failed (not completed) so the next T+1 run picks
            // this date up again. Do NOT rethrow: the session must still be persisted below.
            session.MarkAsFailed("Cancelled during shutdown.");
        }
#pragma warning disable CA1031 // Job boundary: the session audit must persist even on unexpected failure; an unhandled throw would lose the audit trail and poison the schedule
        catch (Exception ex)
        {
            _logger.LogError(ex, "Reconciliation failed for {Date}", date);
            session.MarkAsFailed(ex.Message);
        }
#pragma warning restore CA1031

        // 8. Save session regardless of outcome
        await _sessionRepo.AddAsync(session, ct);
        // When called directly (not through Wolverine handler), save changes explicitly
        // When called through [Transactional] handler, Wolverine will handle this
        await _unitOfWork.SaveChangesAsync(ct);
    }

    private async Task PerformInternalToExternalComparisonAsync(
        IReadOnlyList<PaymentTransactionSummary> internalTxns,
        IReadOnlyList<ExternalTransaction> externalTxns,
        ReconciliationSession session,
        CancellationToken ct)
    {
        // Each external row can settle exactly one internal row. Without
        // consumption tracking, two internal rows sharing one external id
        // (double-completed payment) both "matched" the same PSP row and
        // no discrepancy was raised.
        var consumedExternalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var internalTxn in internalTxns)
        {
            if (string.IsNullOrEmpty(internalTxn.ExternalTransactionId))
            {
                session.AddDiscrepancy(new Discrepancy(
                    internalTxn.Id.ToString(),
                    DiscrepancyType.MissingExternal,
                    internalTxn.Amount.Amount,
                    "Internal transaction has no external ID - possible system error"));
                continue;
            }

            if (!consumedExternalIds.Add(internalTxn.ExternalTransactionId))
            {
                session.AddDiscrepancy(new Discrepancy(
                    internalTxn.ExternalTransactionId!,
                    DiscrepancyType.AmountMismatch,
                    internalTxn.Amount.Amount,
                    "Duplicate internal records reference the same external transaction; only one can settle against it."));
                continue;
            }

            var matchingExternal = externalTxns.FirstOrDefault(
                x => x.Id == internalTxn.ExternalTransactionId);

            // Midnight boundary: our CompletedAt and the PSP's created time are
            // stamped by different clocks at different moments, so a charge made
            // at 23:59:58 can land in the neighbouring day's PSP ledger. Look the
            // charge up directly before calling it missing; a charge the PSP knows
            // about within a day of the business date is the same money.
            matchingExternal ??= await FindAdjacentDayChargeAsync(internalTxn.ExternalTransactionId!, session.CalculatedForDate, ct);

            if (matchingExternal == null)
            {
                session.AddDiscrepancy(new Discrepancy(
                    internalTxn.ExternalTransactionId!,
                    DiscrepancyType.MissingExternal,
                    internalTxn.Amount.Amount,
                    $"Transaction marked 'Completed' internally but not found in PSP ledger"));
                continue;
            }

            // Currency must match before amounts are comparable: 100 GEL and
            // 100 USD are not the same money, and Money carries a per-order
            // currency. Without this check a wrong-currency capture
            // reconciles as perfectly matched.
            if (!string.Equals(internalTxn.Amount.Currency, matchingExternal.Currency, StringComparison.OrdinalIgnoreCase))
            {
                session.AddDiscrepancy(new Discrepancy(
                    internalTxn.ExternalTransactionId!,
                    DiscrepancyType.AmountMismatch,
                    internalTxn.Amount.Amount - matchingExternal.Amount,
                    $"Currency mismatch. Internal: {internalTxn.Amount.Amount} {internalTxn.Amount.Currency}, External Gross: {matchingExternal.Amount} {matchingExternal.Currency}"));
                continue;
            }

            // Check amount mismatch (account for rounding differences)
            // Compare GROSS amounts - internal payment amount vs external PSP gross amount
            var amountDiff = Math.Abs(internalTxn.Amount.Amount - matchingExternal.Amount);
            if (amountDiff > 0.01m) // Allow 1 cent tolerance
            {
                session.AddDiscrepancy(new Discrepancy(
                    internalTxn.ExternalTransactionId!,
                    DiscrepancyType.AmountMismatch,
                    internalTxn.Amount.Amount - matchingExternal.Amount,
                    $"Internal: {internalTxn.Amount.Amount}, External Gross: {matchingExternal.Amount}"));
            }
        }
    }

    private async Task PerformExternalToInternalComparisonAsync(
        IReadOnlyList<PaymentTransactionSummary> internalTxns,
        IReadOnlyList<ExternalTransaction> externalTxns,
        ReconciliationSession session,
        CancellationToken ct)
    {
        // Occurrence counting: N external rows with the same id need N
        // internal rows to be fully matched. The plain Any() check let a
        // duplicated PSP row hide behind a single internal record.
        var externalOccurrences = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Lazily loaded internal rows of the neighbouring days, for the midnight
        // boundary: a payment we completed at 00:00:01 belongs to tomorrow's
        // internal set while Stripe stamped it 23:59:59 today. Without this the
        // same honest payment was reported as a ghost charge AND, tomorrow, as
        // missing in the PSP.
        HashSet<string>? adjacentInternalIds = null;

        foreach (var external in externalTxns)
        {
            externalOccurrences.TryGetValue(external.Id, out var occurrence);
            occurrence++;
            externalOccurrences[external.Id] = occurrence;

            var internalCount = internalTxns.Count(
                x => x.ExternalTransactionId == external.Id);

            var hasMatchingInternal = occurrence <= internalCount;

            if (!hasMatchingInternal && internalCount == 0)
            {
                adjacentInternalIds ??= await LoadAdjacentInternalIdsAsync(session.CalculatedForDate, ct);
                hasMatchingInternal = adjacentInternalIds.Contains(external.Id);

                if (hasMatchingInternal)
                {
                    _logger.LogInformation(
                        "PSP charge {ExternalId} matched an internal payment on an adjacent day (midnight boundary).",
                        external.Id);
                }
            }

            if (!hasMatchingInternal)
            {
                // CRITICAL: Ghost Charge detected!
                session.AddDiscrepancy(new Discrepancy(
                    external.Id,
                    DiscrepancyType.MissingInternal,
                    external.Amount,
                    $"CRITICAL: Customer charged {external.Amount} {external.Currency} in PSP but no order exists in our system!"));

                _logger.LogCritical(
                    "GHOST CHARGE DETECTED: ExternalTxnId={ExternalId}, Amount={Amount} {Currency}",
                    external.Id, external.Amount, external.Currency);
            }
        }
    }

    private async Task<ExternalTransaction?> FindAdjacentDayChargeAsync(
        string externalTransactionId,
        DateTime businessDate,
        CancellationToken ct)
    {
        ExternalTransaction? charge;
        try
        {
            charge = await _pspGateway.GetTransactionDetailsAsync(externalTransactionId, ct);
        }
#pragma warning disable CA1031 // A failed lookup must degrade to "missing" (which alerts), never abort the whole run
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Could not look up PSP charge {ExternalId} for the midnight-boundary check; reporting it as missing.",
                externalTransactionId);
            return null;
        }
#pragma warning restore CA1031

        if (charge is null)
            return null;

        var dayDistance = Math.Abs((charge.ProcessedAt.Date - businessDate.Date).TotalDays);
        return dayDistance <= 1 ? charge : null;
    }

    private async Task<HashSet<string>> LoadAdjacentInternalIdsAsync(DateTime businessDate, CancellationToken ct)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var day in new[] { businessDate.Date.AddDays(-1), businessDate.Date.AddDays(1) })
        {
            var rows = await _internalRepo.GetCompletedByDateAsync(day, ct);
            if (rows is null)
                continue;

            foreach (var row in rows)
            {
                if (!string.IsNullOrEmpty(row.ExternalTransactionId))
                    ids.Add(row.ExternalTransactionId);
            }
        }

        return ids;
    }

    private async Task PublishCriticalAlertsAsync(ReconciliationSession session, CancellationToken ct)
    {
        // 1. Always alert for ghost charges (money taken without order)
        var ghostCharges = session.Discrepancies
            .Where(d => d.Type == DiscrepancyType.MissingInternal)
            .ToList();

        foreach (var ghostCharge in ghostCharges)
        {
            _logger.LogCritical(
                "Publishing GHOST CHARGE alert: {ExternalId}, Amount={Amount}",
                ghostCharge.ExternalTxnId, ghostCharge.Difference);

            await _bus.PublishAsync(new CriticalFinancialAlert(
                ghostCharge.ExternalTxnId,
                ghostCharge.Difference,
                ghostCharge.Reason));
        }

        // 2. Alert for amount mismatches above threshold
        var significantMismatches = session.Discrepancies
            .Where(d => d.Type == DiscrepancyType.AmountMismatch &&
                        Math.Abs(d.Difference) >= _alertingOptions.DiscrepancyAlertThreshold)
            .ToList();

        foreach (var mismatch in significantMismatches)
        {
            _logger.LogWarning(
                "Publishing amount mismatch alert: {ExternalId}, Difference={Difference} (threshold: {Threshold})",
                mismatch.ExternalTxnId, mismatch.Difference, _alertingOptions.DiscrepancyAlertThreshold);

            await _bus.PublishAsync(new CriticalFinancialAlert(
                mismatch.ExternalTxnId,
                mismatch.Difference,
                $"Amount mismatch exceeds ${_alertingOptions.DiscrepancyAlertThreshold:N2} threshold: {mismatch.Reason}"));
        }

        // 3. Alert for missing external records above threshold (possible failed captures)
        var missingExternal = session.Discrepancies
            .Where(d => d.Type == DiscrepancyType.MissingExternal &&
                        Math.Abs(d.Difference) >= _alertingOptions.DiscrepancyAlertThreshold)
            .ToList();

        foreach (var missing in missingExternal)
        {
            _logger.LogWarning(
                "Publishing missing PSP record alert: {ExternalId}, Amount={Amount}",
                missing.ExternalTxnId, missing.Difference);

            await _bus.PublishAsync(new CriticalFinancialAlert(
                missing.ExternalTxnId,
                missing.Difference,
                $"Transaction marked completed but not in PSP ledger: {missing.Reason}"));
        }

        // 4. Log summary metrics
        var alertCount = ghostCharges.Count + significantMismatches.Count + missingExternal.Count;
        if (alertCount > 0)
        {
            _logger.LogWarning(
                "Reconciliation completed with {AlertCount} alerts: {GhostCharges} ghost charges, " +
                "{AmountMismatches} amount mismatches, {MissingExternal} missing PSP records",
                alertCount, ghostCharges.Count, significantMismatches.Count, missingExternal.Count);
        }
    }
}

/// <summary>
///     Domain event for critical financial alerts (ghost charges, etc.)
/// </summary>
public record CriticalFinancialAlert(
    string ExternalTransactionId,
    decimal Amount,
    string Reason) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredOn { get; } = DateTime.UtcNow;
}
