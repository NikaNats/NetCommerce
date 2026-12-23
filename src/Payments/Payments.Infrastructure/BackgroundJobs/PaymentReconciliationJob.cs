#region

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;
using Wolverine;

#endregion

namespace NetCommerce.Payments.Infrastructure.BackgroundJobs;

/// <summary>
///     Background job that reconciles pending payments with payment provider status.
///     WEBHOOK-FIRST PATTERN - SAFETY NET
///     - Webhooks can fail or be delayed
///     - This job polls payment provider API for payments stuck in Pending >10 minutes
///     - If provider shows "succeeded" but webhook never arrived, triggers manual confirmation
///     Prevents permanent "stuck" orders when webhooks are lost.
/// </summary>
public class PaymentReconciliationJob : BackgroundService
{
    private readonly TimeSpan _interval = TimeSpan.FromMinutes(5); // Run every 5 minutes
    private readonly ILogger<PaymentReconciliationJob> _logger;
    private readonly TimeSpan _pendingThreshold = TimeSpan.FromMinutes(10); // Check payments >10 minutes old

    // Pending payments are polled for a week; anything older is beyond what
    // Stripe will still move on its own and is alerted on for a person instead.
    private static readonly TimeSpan PendingWindow = TimeSpan.FromDays(7);

    // A PaymentIntent that succeeds after we recorded Failed does so within
    // minutes or hours (a customer retry on the same intent); two days covers it.
    private static readonly TimeSpan FailedRescanWindow = TimeSpan.FromHours(48);

    private const int PageSize = 100;

    // Hard stop per cycle so a backlog cannot turn one run into thousands of
    // PSP calls; the next cycle continues (newest first, so fresh orders win).
    private const int MaxPagesPerCycle = 10;
    private readonly IServiceProvider _services;

    public PaymentReconciliationJob(
        IServiceProvider services,
        ILogger<PaymentReconciliationJob> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Payment Reconciliation Job started. Running every {Interval} minutes.",
            _interval.TotalMinutes);

        // Wait 30 seconds before first run (give app time to start)
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcilePendingPaymentsAsync(stoppingToken);
            }
            catch (Exception ex) when (!IsShutdown(ex, stoppingToken))
            {
                _logger.LogError(ex, "Error in payment reconciliation job");
            }

            await Task.Delay(_interval, stoppingToken);
        }

        _logger.LogInformation("Payment Reconciliation Job stopped");
    }

    private async Task ReconcilePendingPaymentsAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = _services.CreateScope();
        IPaymentTransactionRepository repository =
            scope.ServiceProvider.GetRequiredService<IPaymentTransactionRepository>();
        IPaymentGateways gateways = scope.ServiceProvider.GetRequiredService<IPaymentGateways>();
        IMessageBus bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        DateTime olderThan = DateTime.UtcNow - _pendingThreshold;

        try
        {
            var stuckCount = 0;
            await ForEachPageAsync(
                (cursor, ct) => repository.GetPendingPaymentsAsync(cursor, olderThan - PendingWindow, PageSize, ct),
                olderThan,
                async (payment, ct) =>
                {
                    stuckCount++;
                    await ReconcilePaymentAsync(payment, gateways, bus, ct);
                },
                cancellationToken);

            if (stuckCount == 0)
                _logger.LogDebug("Reconciliation: No stuck payments found");
            else
                _logger.LogWarning(
                    "Reconciliation: checked {Count} payments stuck in Pending status for >{Threshold} minutes",
                    stuckCount,
                    _pendingThreshold.TotalMinutes);

            var stale = await repository.CountPendingCreatedBeforeAsync(olderThan - PendingWindow, cancellationToken);
            if (stale > 0)
            {
                _logger.LogCritical(
                    "Reconciliation: {Count} payments have been Pending for more than {Days} days and are no longer " +
                    "polled. Review them manually in the Stripe dashboard.",
                    stale,
                    PendingWindow.TotalDays);
            }

            await ResolveOpenRefundsAsync(repository, bus, olderThan, cancellationToken);

            // Ghost-charge rescan: a Succeeded webhook arriving after a
            // recorded Failed is (correctly) ignored by the confirmation
            // handler, but that can mean the customer WAS charged after we
            // released/failed the order. Surface it as critical for manual
            // intervention instead of letting it stay invisible. We do not
            // auto-complete: the saga has already compensated.
            await ForEachPageAsync(
                (cursor, ct) => repository.GetFailedPaymentsAsync(cursor, olderThan - FailedRescanWindow, PageSize, ct),
                olderThan,
                (payment, ct) => ReportGhostChargeAsync(payment, gateways, ct),
                cancellationToken);
        }
        catch (Exception ex) when (!IsShutdown(ex, cancellationToken))
        {
            _logger.LogError(ex, "Error querying pending payments for reconciliation");
        }
    }

    private static bool IsShutdown(Exception exception, CancellationToken stoppingToken) =>
        exception is OperationCanceledException && stoppingToken.IsCancellationRequested;

    private async Task ReportGhostChargeAsync(
        PaymentTransaction payment,
        IPaymentGateways gateways,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(payment.ExternalTransactionId))
            return;

        try
        {
            var statusResult = await gateways.For(payment.Provider)
                .GetPaymentStatusAsync(payment.ExternalTransactionId, cancellationToken);

            if (statusResult.IsSuccess && statusResult.Value.Status == PaymentResultStatus.Succeeded)
            {
                _logger.LogCritical(
                    "GHOST CHARGE AFTER FAILURE: Payment {PaymentId} for Order {OrderId} is Failed locally " +
                    "but Succeeded at the PSP (ExternalId: {ExternalId}). Customer may have been charged " +
                    "for a failed order — manual intervention required.",
                    payment.Id, payment.OrderId, payment.ExternalTransactionId);
            }
        }
        catch (Exception ex) when (!IsShutdown(ex, cancellationToken))
        {
            // One payment that cannot be checked must not hide a ghost charge behind it.
            _logger.LogError(ex, "Error rescanning failed Payment {PaymentId}", payment.Id);
        }
    }

    /// <summary>Partial refunds whose answer was lost, or that the provider had not settled yet.</summary>
    private async Task ResolveOpenRefundsAsync(
        IPaymentTransactionRepository repository,
        IMessageBus bus,
        DateTime olderThan,
        CancellationToken cancellationToken)
    {
        foreach (var refundId in await repository.GetOpenRefundIdsAsync(olderThan, PageSize, cancellationToken) ?? [])
        {
            try
            {
                await bus.InvokeAsync(new ResolveRefundOutcomeCommand(refundId), cancellationToken);
            }
            catch (Exception ex) when (!IsShutdown(ex, cancellationToken))
            {
                _logger.LogError(ex, "Error resolving refund {RefundId}", refundId);
            }
        }
    }

    private static async Task ForEachPageAsync(
        Func<DateTime, CancellationToken, Task<IReadOnlyList<PaymentTransaction>>> fetchPage,
        DateTime start,
        Func<PaymentTransaction, CancellationToken, Task> process,
        CancellationToken cancellationToken)
    {
        var cursor = start;
        for (var page = 0; page < MaxPagesPerCycle; page++)
        {
            var batch = await fetchPage(cursor, cancellationToken) ?? [];
            foreach (var payment in batch)
            {
                if (cancellationToken.IsCancellationRequested)
                    return;

                await process(payment, cancellationToken);
            }

            if (batch.Count < PageSize)
                return;

            var next = batch.Min(p => p.CreatedAt);
            if (next >= cursor)
                return;

            cursor = next;
        }
    }

    private async Task ReconcilePaymentAsync(
        PaymentTransaction payment,
        IPaymentGateways gateways,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrEmpty(payment.ExternalTransactionId))
            {
                _logger.LogWarning(
                    "Payment {PaymentId} for Order {OrderId} has no ExternalTransactionId. " +
                    "Looking for it at the provider by order. Age: {Age} minutes",
                    payment.Id,
                    payment.OrderId,
                    (DateTime.UtcNow - payment.CreatedAt).TotalMinutes);
                await bus.InvokeAsync(
                    new ResolvePaymentOutcomeCommand(payment.OrderId, payment.Amount), cancellationToken);
                return;
            }

            // Query payment provider API for current status
            Result<PaymentResult> statusResult = await gateways.For(payment.Provider).GetPaymentStatusAsync(
                payment.ExternalTransactionId,
                cancellationToken);

            if (statusResult.IsFailure)
            {
                _logger.LogWarning(
                    "Failed to query payment status for Payment {PaymentId}, ExternalId: {ExternalId}. " +
                    "Error: {Error}",
                    payment.Id,
                    payment.ExternalTransactionId,
                    statusResult.Error?.Description);
                return;
            }

            var ageMinutes = (DateTime.UtcNow - payment.CreatedAt).TotalMinutes;

            switch (statusResult.Value.Status)
            {
                // Blocked money still has to be taken, which the outcome handler does.
                case PaymentResultStatus.Authorized:
                    await bus.InvokeAsync(
                        new ResolvePaymentOutcomeCommand(payment.OrderId, payment.Amount), cancellationToken);
                    break;

                // The provider has decided but its webhook never arrived.
                case PaymentResultStatus.Succeeded:
                    await ConfirmMissedWebhookAsync(payment, "Succeeded", bus, cancellationToken);
                    break;
                case PaymentResultStatus.Failed:
                    await ConfirmMissedWebhookAsync(payment, "Failed", bus, cancellationToken);
                    break;

                case PaymentResultStatus.Pending:
                    _logger.LogInformation(
                        "Reconciliation: Payment {PaymentId} for Order {OrderId} still pending at provider. " +
                        "Age: {Age} minutes. Will check again in next cycle.",
                        payment.Id, payment.OrderId, ageMinutes);
                    break;
                case PaymentResultStatus.RequiresAction:
                    _logger.LogInformation(
                        "Reconciliation: Payment {PaymentId} for Order {OrderId} requires customer action (3D Secure). " +
                        "Age: {Age} minutes.",
                        payment.Id, payment.OrderId, ageMinutes);
                    break;
            }
        }
        catch (Exception ex) when (!IsShutdown(ex, cancellationToken))
        {
            _logger.LogError(ex,
                "Error reconciling Payment {PaymentId}, ExternalId: {ExternalId}",
                payment.Id,
                payment.ExternalTransactionId);
        }
    }

    private async Task ConfirmMissedWebhookAsync(
        PaymentTransaction payment,
        string status,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        _logger.LogWarning(
            "Reconciliation: Payment {PaymentId} for Order {OrderId} is {Status} at the provider but the webhook was missed. " +
            "ExternalTransactionId: {ExternalId}. Processing now. Age: {Age} minutes",
            payment.Id, payment.OrderId, status, payment.ExternalTransactionId,
            (DateTime.UtcNow - payment.CreatedAt).TotalMinutes);

        await bus.InvokeAsync(
            new ProcessExternalPaymentConfirmation(
                payment.ExternalTransactionId!, status, $"reconciliation_{DateTime.UtcNow.Ticks}"),
            cancellationToken);
    }
}
