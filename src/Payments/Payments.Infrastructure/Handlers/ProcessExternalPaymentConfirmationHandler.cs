#region

using Microsoft.Extensions.Logging;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Domain.Shared.Events;
using Wolverine;
using Wolverine.Attributes;

#endregion

namespace NetCommerce.Payments.Infrastructure.Handlers;

/// <summary>
///     Handler for external payment confirmations from payment provider webhooks.
///     WEBHOOK-FIRST PATTERN (2025 Gold Standard)
///     - ProcessPaymentAsync returns "Pending" (not "Succeeded")
///     - Webhook calls this handler with actual payment status
///     - Handler is idempotent (safe to process duplicate webhooks)
///     - Uses [Transactional] for exactly-once processing
///     Prevents "Ghost Charge" vulnerability where customer is charged but order is lost.
/// </summary>
[WolverineHandler]
public static class ProcessExternalPaymentConfirmationHandler
{
    /// <summary>
    ///     Process payment confirmation from external provider webhook.
    ///     Idempotency Strategy:
    ///     - If payment already Completed, ignore (duplicate webhook)
    ///     - If payment not found, log warning (webhook for old deployment)
    ///     - Uses ExternalTransactionId as natural idempotency key
    ///     Flow:
    ///     1. Find PaymentTransaction by ExternalTransactionId
    ///     2. Check if already completed (idempotency)
    ///     3. Update status based on webhook event
    ///     4. PaymentCompletedDomainEvent triggers saga continuation
    /// </summary>
    [Transactional] // Wolverine ensures exactly-once processing
    public static async Task Handle(
        ProcessExternalPaymentConfirmation command,
        IPaymentTransactionRepository repository,
        IMessageBus bus,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Processing external payment confirmation for ExternalTransactionId: {ExternalId}, Status: {Status}, WebhookEventId: {WebhookEventId}",
            command.ExternalTransactionId,
            command.Status,
            command.WebhookEventId);

        // Find payment by ExternalTransactionId
        PaymentTransaction? payment =
            await repository.GetByExternalIdAsync(command.ExternalTransactionId, cancellationToken)
            ?? await FindByOrderAsync(command, repository, cancellationToken);

        if (payment == null)
        {
            // Do NOT ack-and-drop: a webhook can legitimately arrive before
            // the initiating transaction commits (charge created at the PSP,
            // row not yet visible). Throwing fails the endpoint claim (500 →
            // Stripe retries, and Wolverine redelivers bus-invoked calls), so
            // the event converges once the row lands instead of being lost.
            // A truly unknown PaymentIntent exhausts retries into the DLQ —
            // visible and auditable, unlike a silently swallowed charge.
            logger.LogWarning(
                "Payment not found for ExternalTransactionId: {ExternalId}, WebhookEventId: {WebhookEventId}. " +
                "Throwing so the event is retried rather than lost.",
                command.ExternalTransactionId,
                command.WebhookEventId);
            throw new InvalidOperationException(
                $"No payment transaction for external id {command.ExternalTransactionId} (event {command.WebhookEventId}).");
        }

        // IDEMPOTENCY: If already completed, ignore (duplicate webhook)
        if (payment.Status == PaymentStatus.Completed)
        {
            logger.LogInformation(
                "Payment {PaymentId} for Order {OrderId} already completed. " +
                "Ignoring duplicate webhook. WebhookEventId: {WebhookEventId}",
                payment.Id,
                payment.OrderId,
                command.WebhookEventId);
            return;
        }

        // We gave up on the payment without ever learning its id, and now the provider says that
        // it took the money. The order is cancelled by then, so recording the money makes
        // Ordering refund it.
        if (command.Status == "Succeeded"
            && payment is { Status: PaymentStatus.Failed, ExternalTransactionId: null })
        {
            logger.LogCritical(
                "Payment {PaymentId} for Order {OrderId} was captured after it had been given up. " +
                "Recording it so that it is refunded. WebhookEventId: {WebhookEventId}",
                payment.Id, payment.OrderId, command.WebhookEventId);

            payment.RecordLateCapture(command.ExternalTransactionId);
            repository.Update(payment);
            await PublishDomainEventsAsync(payment, bus);
            return;
        }

        // IDEMPOTENCY: If already failed, ignore
        if (payment.Status == PaymentStatus.Failed)
        {
            logger.LogInformation(
                "Payment {PaymentId} for Order {OrderId} already failed. " +
                "Ignoring duplicate webhook. WebhookEventId: {WebhookEventId}",
                payment.Id,
                payment.OrderId,
                command.WebhookEventId);
            return;
        }

        // IDEMPOTENCY: If already refunded, ignore. A webhook arriving after
        // compensation is stale news; without this the guarded transitions on
        // the aggregate below would throw and poison the message.
        if (payment.Status == PaymentStatus.Refunded)
        {
            logger.LogInformation(
                "Payment {PaymentId} for Order {OrderId} already refunded. " +
                "Ignoring stale webhook. WebhookEventId: {WebhookEventId}",
                payment.Id,
                payment.OrderId,
                command.WebhookEventId);
            return;
        }

        // Update status based on webhook event
        if (command.Status == "Succeeded")
        {
            // Captured-amount verification: a PaymentIntent captured for the
            // wrong amount/currency must never mark the full ledger payment
            // (and therefore the order) as paid. Leave the payment Pending
            // for the reconciliation poll/manual review and alert loudly.
            if (command.AmountSubunits.HasValue
                && (command.AmountSubunits.Value != payment.Amount.ToSubunits()
                    || !string.Equals(command.Currency, payment.Amount.Currency, StringComparison.OrdinalIgnoreCase)))
            {
                logger.LogCritical(
                    "CRITICAL: Webhook amount mismatch for Payment {PaymentId}, Order {OrderId}. " +
                    "Captured {Captured} {CapturedCurrency}, ledger expects {Expected} {ExpectedCurrency}. " +
                    "Refusing to complete; payment left Pending for investigation. WebhookEventId: {WebhookEventId}",
                    payment.Id, payment.OrderId,
                    command.AmountSubunits.Value, command.Currency,
                    payment.Amount.ToSubunits(), payment.Amount.Currency,
                    command.WebhookEventId);
                return;
            }

            payment.MarkAsCompleted(command.ExternalTransactionId);

            logger.LogInformation(
                "Payment {PaymentId} for Order {OrderId} marked as completed via webhook confirmation. " +
                "ExternalTransactionId: {ExternalId}, WebhookEventId: {WebhookEventId}",
                payment.Id,
                payment.OrderId,
                command.ExternalTransactionId,
                command.WebhookEventId);
        }
        else if (command.Status == "Failed" || command.Status == "Canceled")
        {
            payment.MarkAsFailed($"Webhook status: {command.Status}, WebhookEventId: {command.WebhookEventId}");

            logger.LogWarning(
                "Payment {PaymentId} for Order {OrderId} marked as failed via webhook. " +
                "Status: {Status}, WebhookEventId: {WebhookEventId}",
                payment.Id,
                payment.OrderId,
                command.Status,
                command.WebhookEventId);
        }
        else
        {
            logger.LogWarning(
                "Unknown webhook status for Payment {PaymentId}: {Status}. Ignoring. WebhookEventId: {WebhookEventId}",
                payment.Id,
                command.Status,
                command.WebhookEventId);
            return;
        }

        // Save changes
        repository.Update(payment);

        // Drain domain events into Wolverine's transactional outbox so the
        // saga continuation (PaymentCompletedDomainEvent -> PaymentSucceeded)
        // is published atomically with the state change. Without this, the
        // events raised by MarkAsCompleted/MarkAsFailed are silently lost
        // because DomainEventDispatchInterceptor is not registered.
        var published = await PublishDomainEventsAsync(payment, bus);

        logger.LogInformation(
            "Payment {PaymentId} status updated. Published {Count} domain event(s) to trigger saga continuation.",
            payment.Id,
            published);
    }

    /// <summary>
    ///     The answer that carried the external id may have been lost, but the notification names the
    ///     order. A payment that already has another external id is a different charge.
    /// </summary>
    private static async Task<PaymentTransaction?> FindByOrderAsync(
        ProcessExternalPaymentConfirmation command,
        IPaymentTransactionRepository repository,
        CancellationToken cancellationToken)
    {
        if (command.OrderId is not { } orderId)
            return null;

        var payment = await repository.GetByOrderIdAsync(orderId, cancellationToken);
        return payment is { ExternalTransactionId: null } ? payment : null;
    }

    private static async Task<int> PublishDomainEventsAsync(PaymentTransaction payment, IMessageBus bus)
    {
        var domainEvents = ((IHasDomainEvents)payment).DomainEvents.ToList();
        ((IHasDomainEvents)payment).ClearDomainEvents();
        foreach (var domainEvent in domainEvents)
            await bus.PublishAsync(domainEvent);

        return domainEvents.Count;
    }
}
