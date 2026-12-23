using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Application.Orders.Commands;

namespace NetCommerce.Ordering.Application.Sagas;

/// <summary>
///     Timer handlers of the OrderFulfillmentSaga (grace period, reservation/payment/
///     confirmation timeouts, compensation-stall escalation).
/// </summary>
public sealed partial class OrderFulfillmentSaga
{
    /// <summary>A payment without a result for this long needs a person to look at the provider.</summary>
    private static readonly TimeSpan PaymentOutcomeAlertAfter = TimeSpan.FromHours(2);

    /// <summary>
    ///     Handles grace period timeout (5 minutes elapsed).
    ///     If user hasn't cancelled, proceed to lock inventory and process payment.
    ///     This is the "point of no return" - payment will now be captured.
    ///
    ///     STRICT STATE GUARD: only fires from <see cref="OrderFulfillmentState.InGracePeriod"/>.
    ///     A late/duplicate timeout arriving in any other state (e.g. still reserving,
    ///     already paying, or compensating a cancellation) must be ignored —
    ///     otherwise the customer could be charged twice or charged after cancelling.
    /// </summary>
    public (
        LockInventoryForPaymentCommand? LockCommand,
        OrderStatusChanged? Notification,
        ConfirmGracePeriodCommand? ConfirmOrder
        ) Handle(
        GracePeriodTimeout timeout,
        ILogger<OrderFulfillmentSaga> logger)
    {
        // Idempotency: only the grace-period state may advance to payment.
        // Cancellation completes the saga (or moves it to Compensating), so a
        // cancelled order can never fall through to LockInventoryForPayment.
        if (State != OrderFulfillmentState.InGracePeriod)
        {
            logger.LogInformation(
                "Ignoring grace period timeout for Order {OrderId}. " +
                "Current state: {State} (already processed or cancelled)",
                Id,
                State);
            // Return null tuple - Wolverine will not cascade null messages
            return (null, null, null);
        }

        logger.LogInformation(
            "Grace period expired for Order {OrderId}. User did not cancel. " +
            "Locking inventory and proceeding to payment.",
            Id);

        State = OrderFulfillmentState.LockingInventory;

        var lockCommand = new LockInventoryForPaymentCommand(Id, ReservedItems!);
        var notification = new OrderStatusChanged(
            Id,
            "ProcessingPayment",
            $"Grace period ended. Processing payment for order {OrderNumber}.");

        // The saga owns the single cancellation window: when it ends, the
        // order row leaves Submitted (no longer freely cancellable).
        return (lockCommand, notification, new ConfirmGracePeriodCommand(Id));
    }

    /// <summary>
    ///     Handles inventory reservation timeout.
    ///     If inventory wasn't reserved in time, cancel the order.
    /// </summary>
    public (FailOrderCommand, OrderStatusChanged)? Handle(
        InventoryReservationTimeoutMessage timeout,
        ILogger<OrderFulfillmentSaga> logger)
    {
        // Idempotency: If we've already moved past this state, ignore the timeout
        if (State != OrderFulfillmentState.ReservingInventory)
        {
            logger.LogInformation(
                "Ignoring inventory reservation timeout for Order {OrderId}. " +
                "Current state: {State} (already processed)",
                Id,
                State);
            return null;
        }

        logger.LogWarning(
            "Inventory reservation timeout for Order {OrderId}. " +
            "Inventory service did not respond in time.",
            Id);

        const string reason = "Inventory reservation timed out";
        Fail(reason);

        return (
            new FailOrderCommand(Id, reason),
            ErrorNotification("Order processing timed out. Please try again."));
    }

    /// <summary>
    ///     The payment has been open for too long. The order is not cancelled here: silence does not
    ///     mean that the money was not taken. Payments asks the provider and closes the payment
    ///     there, and only the final answer (<see cref="PaymentSucceeded"/> or
    ///     <see cref="PaymentFailed"/>) moves the order on. The timer runs again in case the
    ///     provider cannot be reached now.
    /// </summary>
    public (
        ResolvePaymentOutcomeCommand Resolve,
        PaymentTimeoutMessage AskAgain
        )? Handle(
        PaymentTimeoutMessage timeout,
        ILogger<OrderFulfillmentSaga> logger)
    {
        // Idempotency: If we've already moved past payment, ignore the timeout
        if (State != OrderFulfillmentState.ProcessingPayment)
        {
            logger.LogInformation(
                "Ignoring payment timeout for Order {OrderId}. " +
                "Current state: {State} (already processed)",
                Id,
                State);
            return null;
        }

        logger.Log(
            DateTime.UtcNow - StartedAt > PaymentOutcomeAlertAfter ? LogLevel.Critical : LogLevel.Warning,
            "The payment of Order {OrderId} has no final result yet (order started {StartedAt:u}). " +
            "Asking the payment provider.",
            Id,
            StartedAt);

        return (
            new ResolvePaymentOutcomeCommand(Id, TotalAmount, GiveUp: true),
            new PaymentTimeoutMessage { Id = Id });
    }

    /// <summary>
    ///     Handles inventory confirmation timeout.
    ///     This is critical - payment was taken but confirmation is stuck.
    ///     Uses Guarded Compensation like <see cref="InventoryConfirmationFailed"/>:
    ///     the saga stays in <see cref="OrderFulfillmentState.Compensating"/> until
    ///     RefundCompleted/RefundFailed arrives. It previously completed (and was
    ///     purged) right after emitting the refund, so a failed refund reached no
    ///     saga, never escalated to ManualInterventionRequired, and the customer
    ///     stayed charged for a cancelled order with nobody alerted.
    /// </summary>
    public (
        RefundPaymentCommand? RefundCommand,
        ReleaseInventoryReservationCommand ReleaseCommand,
        FailOrderCommand FailCommand,
        OrderStatusChanged Notification,
        CompensationStalledTimeoutMessage? StallTimeout,
        RestockOrderInventoryCommand Restock
        )? Handle(
        InventoryConfirmationTimeoutMessage timeout,
        ILogger<OrderFulfillmentSaga> logger)
    {
        // Idempotency check
        if (State != OrderFulfillmentState.ConfirmingInventory)
        {
            logger.LogInformation(
                "Ignoring inventory confirmation timeout for Order {OrderId}. " +
                "Current state: {State} (already processed)",
                Id,
                State);
            return null;
        }

        logger.LogCritical(
            "CRITICAL: Inventory confirmation timeout for Order {OrderId}. " +
            "Payment was taken (TransactionId: {TransactionId}) but confirmation is stuck.",
            Id,
            PaymentTransactionId);

        const string reason = "Inventory confirmation timed out";

        RefundPaymentCommand? refundCommand = null;
        CompensationStalledTimeoutMessage? stallTimeout = null;

        if (CanRefund)
            (refundCommand, stallTimeout) = StartRefund(reason);
        else
            Fail(reason);

        // The confirmation may still have deducted stock after the timer fired: release
        // frees unconfirmed reservations, restock returns confirmed ones. Both are idempotent.
        return (
            refundCommand,
            new ReleaseInventoryReservationCommand(Id, reason),
            new FailOrderCommand(Id, reason),
            ErrorNotification("Order processing timed out. Your payment will be refunded."),
            stallTimeout,
            new RestockOrderInventoryCommand(Id, reason));
    }

    /// <summary>
    ///     Fires 4 hours after entering the <see cref="OrderFulfillmentState.Compensating"/> state.
    ///
    ///     Normal path: the saga exits Compensating before this fires because
    ///     RefundCompleted/RefundFailed is received — this handler is a no-op.
    ///
    ///     Stalled path: downstream service permanently rejected compensation commands and they are
    ///     parked in the Wolverine dead-letter table. The saga stays alive indefinitely.
    ///     This handler escalates to ManualInterventionRequired, surfaces the order on the
    ///     Admin Recovery Dashboard, and stops silent data rot.
    ///
    ///     Recovery: use POST /api/admin/orders/{id}/force-cancel to close the saga,
    ///               and POST /api/admin/dlq/{id}/replay to re-queue the stalled DLQ message.
    /// </summary>
    public OrderStatusChanged? Handle(
        CompensationStalledTimeoutMessage timeout,
        ILogger<OrderFulfillmentSaga> logger)
    {
        if (State != OrderFulfillmentState.Compensating)
        {
            logger.LogInformation(
                "Ignoring CompensationStalledTimeout for Order {OrderId}. " +
                "Current state: {State} — compensation already resolved.",
                Id, State);
            return null;
        }

        logger.LogCritical(
            "COMPENSATION STALLED: Order {OrderId} has been in Compensating state for > 4 hours. " +
            "FailureReason: {Reason}. PaymentTransactionId: {TransactionId}. " +
            "Escalating to ManualInterventionRequired. Check DLQ for stalled ReleaseInventory/Refund commands.",
            Id, FailureReason, PaymentTransactionId);

        State = OrderFulfillmentState.ManualInterventionRequired;

        // Do NOT call MarkCompleted() — saga must stay in DB for admin recovery

        return new OrderStatusChanged(
            Id,
            "ManualInterventionRequired",
            "Order compensation is stalled. The operations team has been alerted.");
    }
}
