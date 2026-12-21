using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;

namespace NetCommerce.Ordering.Application.Sagas;

/// <summary>
///     Cancellation, failure, and guarded-compensation handlers of the OrderFulfillmentSaga.
/// </summary>
public sealed partial class OrderFulfillmentSaga
{
    /// <summary>
    ///     Handles customer or admin cancellation of a running fulfillment.
    ///     Stops the pipeline before any further charges: releases held inventory
    ///     and, if payment was already captured, issues a refund and parks the
    ///     saga in <see cref="OrderFulfillmentState.Compensating"/> until the
    ///     refund is verified (Guarded Compensation). Otherwise completes
    ///     immediately. Late timeouts arriving afterwards are ignored by the
    ///     strict state guards.
    /// </summary>
    public (
        ReleaseInventoryReservationCommand? ReleaseCommand,
        RefundPaymentCommand? RefundCommand,
        FailOrderCommand FailCommand,
        OrderStatusChanged Notification,
        CompensationStalledTimeoutMessage? StallTimeout,
        RestockOrderInventoryCommand? Restock
        ) Handle(
        CancelOrderFulfillmentCommand command,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogWarning(
            "Order {OrderId} ({OrderNumber}) cancelled: {Reason}. " +
            "Stopping fulfillment. Paid={IsPaid}, State={State}",
            Id,
            OrderNumber,
            command.Reason,
            IsPaid,
            State);

        // Release any inventory this saga may hold. The release handler resolves
        // reservations by OrderId, so this also covers reservations created but
        // not yet reported back when cancellation raced the reservation reply
        // (anything created afterwards expires via the reservation cleanup job).
        ReleaseInventoryReservationCommand? releaseCommand = null;
        if (State is OrderFulfillmentState.InGracePeriod
            or OrderFulfillmentState.LockingInventory
            or OrderFulfillmentState.ProcessingPayment
            or OrderFulfillmentState.ConfirmingInventory
            or OrderFulfillmentState.Compensating)
        {
            releaseCommand = new ReleaseInventoryReservationCommand(
                Id,
                $"Order cancelled: {command.Reason}");
        }

        // Once payment succeeded the stock confirmation (hard deduction) may
        // already have run. Releasing does nothing for confirmed
        // reservations, so the deducted units must be added back explicitly.
        RestockOrderInventoryCommand? restock = State is OrderFulfillmentState.ConfirmingInventory
                or OrderFulfillmentState.Compensating
            ? new RestockOrderInventoryCommand(Id, $"Order cancelled: {command.Reason}")
            : null;

        RefundPaymentCommand? refundCommand = null;
        CompensationStalledTimeoutMessage? stallTimeout = null;

        if (CanRefund)
            (refundCommand, stallTimeout) = StartRefund($"Order cancelled after payment: {command.Reason}");
        else
            Fail($"Order cancelled: {command.Reason}");

        var notification = ErrorNotification("Your order has been cancelled.");

        return (releaseCommand, refundCommand, new FailOrderCommand(Id, command.Reason), notification, stallTimeout, restock);
    }

    /// <summary>
    ///     Handles inventory reservation failure.
    ///     Arrives from two steps: the initial reservation (nothing held yet) and
    ///     the lock-for-payment step after the grace period (a lock failure is
    ///     reported with the same event). In the lock case some lines may already
    ///     be locked as PendingPayment, which holds stock for 30 minutes, so the
    ///     reservation must be released explicitly.
    /// </summary>
    public (
        ReleaseInventoryReservationCommand? ReleaseCommand,
        FailOrderCommand? FailCommand,
        OrderStatusChanged? Notification
        ) Handle(
        InventoryReservationFailed @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        // STRICT STATE GUARD: a stale failure arriving once payment is running
        // (or after a cancellation moved the saga to Compensating) must not fail
        // an order that may already be charged without refunding it.
        if (State is not OrderFulfillmentState.ReservingInventory
            and not OrderFulfillmentState.LockingInventory)
        {
            logger.LogWarning(
                "Ignoring InventoryReservationFailed for Order {OrderId} in state {State}. Reason: {Reason}",
                Id,
                State,
                @event.Reason);
            return (null, null, null);
        }

        logger.LogWarning(
            "Inventory reservation failed for Order {OrderId} in state {State}. Reason: {Reason}. " +
            "Unavailable products: {UnavailableProducts}",
            Id,
            State,
            @event.Reason,
            @event.UnavailableProductIds != null
                ? string.Join(", ", @event.UnavailableProductIds)
                : "N/A");

        // The lock step runs after InventoryReserved: release whatever this
        // order still holds (the release handler resolves reservations by
        // OrderId and is a no-op for terminal ones).
        ReleaseInventoryReservationCommand? releaseCommand = State == OrderFulfillmentState.LockingInventory
            ? new ReleaseInventoryReservationCommand(Id, $"Inventory lock failed: {@event.Reason}")
            : null;

        Fail(@event.Reason);

        return (
            releaseCommand,
            new FailOrderCommand(Id, @event.Reason),
            ErrorNotification("Sorry, some items are out of stock."));
    }

    /// <summary>
    ///     Handles payment failure.
    ///     Compensation: Release inventory reservation.
    /// </summary>
    public (
        ReleaseInventoryReservationCommand? ReleaseCommand,
        FailOrderCommand? FailCommand,
        OrderStatusChanged? Notification
        ) Handle(
        PaymentFailed @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        // STRICT STATE GUARD: PaymentFailed is only meaningful while payment is
        // in flight. A stale/out-of-order failure arriving after PaymentSucceeded
        // previously released stock and cancelled a PAID order with no refund.
        if (State != OrderFulfillmentState.ProcessingPayment)
        {
            logger.LogWarning(
                "Ignoring PaymentFailed for Order {OrderId} in state {State}. Paid={IsPaid}. Reason: {Reason}",
                Id,
                State,
                IsPaid,
                @event.Reason);
            return (null, null, null);
        }

        logger.LogWarning(
            "Payment failed for Order {OrderId}. Reason: {Reason}, ErrorCode: {ErrorCode}. " +
            "Initiating compensating action: releasing inventory.",
            Id,
            @event.Reason,
            @event.ErrorCode);

        Fail(@event.Reason);

        var releaseCommand = new ReleaseInventoryReservationCommand(Id, $"Payment failed: {@event.Reason}");

        var notification = ErrorNotification(
            string.Equals(@event.ErrorCode, "AUTHENTICATION_REQUIRED", StringComparison.Ordinal)
                ? "Your bank asked to confirm this payment. Please place the order again and complete the card check."
                : "Payment failed. Please try again.");

        return (releaseCommand, new FailOrderCommand(Id, @event.Reason), notification);
    }

    /// <summary>
    ///     Handles inventory confirmation failure.
    ///     This is the CRITICAL failure scenario - payment was taken but inventory can't be confirmed.
    ///     Compensation: Refund payment AND release inventory.
    ///
    ///     IMPORTANT: The saga transitions to Compensating state and does NOT complete until the
    ///     refund is verified (GuardedCompensation pattern).
    ///
    ///     Pod-crash safety: the ReleaseInventoryReservation and RefundPayment commands are persisted
    ///     atomically by the Wolverine transactional outbox.  If the pod crashes immediately after
    ///     this handler runs, Wolverine re-delivers the commands on restart — no manual intervention
    ///     required for the normal crash-recovery path.
    ///
    ///     CompensationStalledTimeoutMessage fires after 4 hours to guard against the edge case where
    ///     a downstream service permanently rejects compensation (all retries exhausted → DLQ), leaving
    ///     the saga alive but stuck.
    /// </summary>
    public (
        RefundPaymentCommand? RefundCommand,
        ReleaseInventoryReservationCommand? ReleaseCommand,
        FailOrderCommand? FailCommand,
        OrderStatusChanged? Notification,
        CompensationStalledTimeoutMessage? StallTimeout
        ) Handle(
        InventoryConfirmationFailed @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        // STRICT STATE GUARD: a duplicate failure while already compensating
        // must not issue a second refund + stall timer.
        if (State != OrderFulfillmentState.ConfirmingInventory)
        {
            logger.LogWarning(
                "Ignoring InventoryConfirmationFailed for Order {OrderId} in state {State}. Reason: {Reason}",
                Id,
                State,
                @event.Reason);
            return (null, null, null, null, null);
        }

        logger.LogCritical(
            "CRITICAL: Inventory confirmation failed for Order {OrderId} AFTER payment. " +
            "PaymentTransactionId: {TransactionId}. Reason: {Reason}. " +
            "Transitioning to Compensating state. Saga will remain active until refund is confirmed.",
            Id,
            PaymentTransactionId,
            @event.Reason);

        var reason = $"Inventory confirmation failed: {@event.Reason}";
        var (refundCommand, stallTimeout) = StartRefund(reason);
        FailureReason = @event.Reason;
        var releaseCommand = new ReleaseInventoryReservationCommand(Id, reason);
        var notification = ErrorNotification("Stock confirmation failed. Your payment will be refunded.");

        return (refundCommand, releaseCommand, new FailOrderCommand(Id, @event.Reason), notification, stallTimeout);
    }

    /// <summary>
    ///     Handles successful refund confirmation.
    ///     This is the final step in the compensation workflow - the saga can now safely complete.
    ///     Implements the "Guarded Compensation" pattern by waiting for external system confirmation.
    /// </summary>
    public void Handle(RefundCompleted @event, ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Refund verified for Order {OrderId}. RefundTransactionId: {RefundTransactionId}, " +
            "Amount: {Amount}. Closing Saga state.",
            Id,
            @event.RefundTransactionId,
            @event.Amount);

        // Only now is it safe to delete the saga.
        Finish(OrderFulfillmentState.Failed);
    }

    /// <summary>
    ///     Handles failed refund - the "nightmare scenario".
    ///     Money was charged but cannot be refunded automatically.
    ///     The saga remains in the database for manual intervention.
    /// </summary>
    public void Handle(RefundFailed @event, ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogError(
            "FATAL: Refund failed for Order {OrderId}. Money is stuck! " +
            "Reason: {Reason}. Saga will remain in database for manual intervention.",
            Id,
            @event.Reason);

        State = OrderFulfillmentState.ManualInterventionRequired;
        FailureReason = $"Refund failed: {@event.Reason}";

        // We do NOT call MarkCompleted().
        // This saga stays in the DB and shows up on the Admin Dashboard for human action.
        // StuckSagaAlertService sweeps this state every few minutes and pages on-call.
    }
}
