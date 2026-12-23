using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared;
using NetCommerce.Finance.Domain.Gateways;
using NetCommerce.Finance.Domain.Reconciliation;
using NetCommerce.Kernel.Application;
using Wolverine;

namespace NetCommerce.Finance.Application.Services;

/// <summary>
///     Compares one day of completed payments in our ledger with the payment provider's
///     ledger, records every difference, and alerts on the serious ones.
/// </summary>
public sealed class ReconciliationEngine
{
    /// <summary>Absorbs rounding differences.</summary>
    private const decimal AmountTolerance = 0.01m;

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
    /// <returns>
    ///     The day's session. A <see cref="ReconciliationStatus.Failed"/> one means nothing was
    ///     compared, and the date must run again.
    /// </returns>
    public async Task<ReconciliationSession> ReconcileDailyAsync(DateTime date, CancellationToken ct = default)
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
            return existingSession;
        }

        var session = ReconciliationSession.Create(date);

        try
        {
            var internalTxns = await _internalRepo.GetCompletedByDateAsync(date, ct);
            _logger.LogInformation("Found {Count} internal completed transactions", internalTxns.Count);

            var externalTxns = await _pspGateway.GetExternalLedgerAsync(date, ct);
            _logger.LogInformation("Found {Count} external PSP transactions", externalTxns.Count);

            session.SetTotals(internalTxns.Sum(t => t.Amount.Amount), externalTxns.Sum(t => t.Amount));

            await CompareWithProviderAsync(internalTxns, externalTxns, session, ct);

            await FindGhostChargesAsync(internalTxns, externalTxns, session, ct);

            session.MarkAsCompleted();

            _logger.LogInformation(
                "Reconciliation completed. Status: {Status}, Discrepancies: {Count}",
                session.Status, session.Discrepancies.Count);

            await PublishCriticalAlertsAsync(session);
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

        // Saved whatever the outcome, for the audit trail.
        await _sessionRepo.AddAsync(session, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return session;
    }

    private async Task CompareWithProviderAsync(
        IReadOnlyList<PaymentTransactionSummary> internalTxns,
        IReadOnlyList<ExternalTransaction> externalTxns,
        ReconciliationSession session,
        CancellationToken ct)
    {
        // One provider charge can settle only one of our payments.
        var settledExternalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var chargesById = externalTxns.ToLookup(x => x.Id);

        foreach (var payment in internalTxns)
        {
            var discrepancy = await FindDiscrepancyAsync(
                payment, chargesById, settledExternalIds, session.CalculatedForDate, ct);

            if (discrepancy is not null)
                session.AddDiscrepancy(discrepancy);
        }
    }

    private async Task<Discrepancy?> FindDiscrepancyAsync(
        PaymentTransactionSummary payment,
        ILookup<string, ExternalTransaction> chargesById,
        HashSet<string> settledExternalIds,
        DateTime businessDate,
        CancellationToken ct)
    {
        var amount = payment.Amount.Amount;
        var currency = payment.Amount.Currency;
        var externalId = payment.ExternalTransactionId;

        if (string.IsNullOrEmpty(externalId))
        {
            return new Discrepancy(
                payment.Id.ToString(),
                DiscrepancyType.MissingExternal,
                amount,
                "Internal transaction has no external ID - possible system error");
        }

        if (!settledExternalIds.Add(externalId))
        {
            return new Discrepancy(
                externalId,
                DiscrepancyType.AmountMismatch,
                amount,
                "Duplicate internal records reference the same external transaction; only one can settle against it.");
        }

        // Our clock and the provider's differ, so a charge made around midnight can
        // sit in the neighbouring day's ledger. Look it up before calling it missing.
        var charge = chargesById[externalId].FirstOrDefault()
            ?? await FindAdjacentDayChargeAsync(externalId, businessDate, ct);

        if (charge is null)
        {
            return new Discrepancy(
                externalId,
                DiscrepancyType.MissingExternal,
                amount,
                "Transaction marked 'Completed' internally but not found in PSP ledger");
        }

        // Amounts are comparable only in the same currency.
        if (!string.Equals(currency, charge.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return new Discrepancy(
                externalId,
                DiscrepancyType.AmountMismatch,
                amount - charge.Amount,
                $"Currency mismatch. Internal: {amount} {currency}, External Gross: {charge.Amount} {charge.Currency}");
        }

        if (Math.Abs(amount - charge.Amount) > AmountTolerance)
        {
            return new Discrepancy(
                externalId,
                DiscrepancyType.AmountMismatch,
                amount - charge.Amount,
                $"Internal: {amount}, External Gross: {charge.Amount}");
        }

        return null;
    }

    /// <summary>
    ///     A ghost charge is money the provider took that no payment of ours accounts for.
    /// </summary>
    private async Task FindGhostChargesAsync(
        IReadOnlyList<PaymentTransactionSummary> internalTxns,
        IReadOnlyList<ExternalTransaction> externalTxns,
        ReconciliationSession session,
        CancellationToken ct)
    {
        // Count repeats: two provider rows with one id need two payments of ours.
        var occurrences = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var paymentsByExternalId = internalTxns.ToLookup(x => x.ExternalTransactionId);

        // Loaded only when needed, for the midnight boundary (see FindDiscrepancyAsync).
        HashSet<string>? adjacentInternalIds = null;

        foreach (var external in externalTxns)
        {
            var occurrence = occurrences[external.Id] = occurrences.GetValueOrDefault(external.Id) + 1;
            var internalCount = paymentsByExternalId[external.Id].Count();

            if (occurrence <= internalCount)
                continue;

            if (internalCount == 0)
            {
                adjacentInternalIds ??= await LoadAdjacentInternalIdsAsync(session.CalculatedForDate, ct);
                if (adjacentInternalIds.Contains(external.Id))
                {
                    _logger.LogInformation(
                        "PSP charge {ExternalId} matched an internal payment on an adjacent day (midnight boundary).",
                        external.Id);
                    continue;
                }
            }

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

    /// <summary>
    ///     Alerts on every ghost charge, and on other differences from the configured threshold up.
    /// </summary>
    private async Task PublishCriticalAlertsAsync(ReconciliationSession session)
    {
        foreach (var discrepancy in session.Discrepancies.Where(IsAlertWorthy))
        {
            _logger.LogWarning(
                "Publishing {Type} alert: {ExternalId}, Difference={Difference}",
                discrepancy.Type, discrepancy.ExternalTxnId, discrepancy.Difference);

            await _bus.PublishAsync(new CriticalFinancialAlert(
                discrepancy.ExternalTxnId,
                discrepancy.Difference,
                DescribeAlert(discrepancy)));
        }
    }

    private bool IsAlertWorthy(Discrepancy discrepancy) => discrepancy.Type switch
    {
        DiscrepancyType.MissingInternal => true,
        DiscrepancyType.AmountMismatch or DiscrepancyType.MissingExternal =>
            Math.Abs(discrepancy.Difference) >= _alertingOptions.DiscrepancyAlertThreshold,
        _ => false
    };

    private string DescribeAlert(Discrepancy discrepancy) => discrepancy.Type switch
    {
        DiscrepancyType.AmountMismatch =>
            $"Amount mismatch exceeds ${_alertingOptions.DiscrepancyAlertThreshold:N2} threshold: {discrepancy.Reason}",
        DiscrepancyType.MissingExternal =>
            $"Transaction marked completed but not in PSP ledger: {discrepancy.Reason}",
        _ => discrepancy.Reason
    };
}
