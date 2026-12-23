using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Ordering.Application.Sagas;

/// <summary>
///     Late-message handlers of the OrderFulfillmentSaga for completed/purged sagas.
/// </summary>
public sealed partial class OrderFulfillmentSaga
{
    /// <summary>
    ///     Handles late inventory reservation messages for completed/deleted sagas.
    ///     Prevents crashes when messages arrive after saga is purged.
    /// </summary>
    public static void NotFound(InventoryReserved @event, ILogger<OrderFulfillmentSaga> logger) =>
        LogLateMessage(logger, nameof(InventoryReserved), @event.OrderId);

    public static void NotFound(InventoryLocked @event, ILogger<OrderFulfillmentSaga> logger) =>
        LogLateMessage(logger, nameof(InventoryLocked), @event.OrderId);

    public static void NotFound(InventoryReservationFailed @event, ILogger<OrderFulfillmentSaga> logger) =>
        LogLateMessage(logger, nameof(InventoryReservationFailed), @event.OrderId);

    /// <summary>
    ///     A PaymentSucceeded with no live saga means the charge landed AFTER the
    ///     saga gave up on it: the payment timed out (webhook later than 30 min),
    ///     or the customer cancelled while the PaymentIntent was still pending.
    ///     Either way the order is cancelled and the stock released, so silently
    ///     ignoring the event (the previous behavior) left the customer charged
    ///     for an order that will never ship. Refund it.
    ///     <para>
    ///     A duplicate PaymentSucceeded for a successfully completed saga also
    ///     lands here; the order is then Paid/Shipped/Delivered (or about to be
    ///     finalized) and must NOT be refunded, so only a Cancelled order is.
    ///     The refund key is per order, so a refund already issued by the cancel
    ///     path is deduplicated by the PSP and by the ledger status check.
    ///     </para>
    /// </summary>
    public static async Task<RefundPaymentCommand?> NotFound(
        PaymentSucceeded @event,
        IOrderRepository orderRepository,
        ILogger<OrderFulfillmentSaga> logger,
        CancellationToken cancellationToken)
    {
        var order = await orderRepository.GetByIdAsync(@event.OrderId, cancellationToken);

        if (order is null)
        {
            logger.LogCritical(
                "CRITICAL: PaymentSucceeded for unknown Order {OrderId} (TransactionId {TransactionId}, {Amount}). " +
                "No saga and no order: investigate as a possible ghost charge.",
                @event.OrderId,
                @event.ExternalTransactionId,
                @event.Amount);
            return null;
        }

        // The saga has ended, but its last command (finalize or fail) is still queued, so it is not
        // known yet whether the money must go back. The retries of the message wait for it.
        if (order.Status is OrderStatus.Submitted or OrderStatus.AwaitingValidation or OrderStatus.StockConfirmed)
            throw new OrderOutcomePendingException(@event.OrderId, order.Status);

        if (order.Status != OrderStatus.Cancelled)
        {
            logger.LogInformation(
                "Received late PaymentSucceeded for Order {OrderId} in status {Status}. Saga already completed, ignoring.",
                @event.OrderId,
                order.Status);
            return null;
        }

        logger.LogCritical(
            "Payment {TransactionId} for {Amount} succeeded after Order {OrderId} was cancelled ({Reason}). " +
            "Issuing automatic refund.",
            @event.ExternalTransactionId,
            @event.Amount,
            @event.OrderId,
            order.CancellationReason);

        return new RefundPaymentCommand(
            @event.OrderId,
            @event.ExternalTransactionId,
            @event.Amount,
            "Payment captured after the order was cancelled");
    }

    public static void NotFound(PaymentFailed @event, ILogger<OrderFulfillmentSaga> logger) =>
        LogLateMessage(logger, nameof(PaymentFailed), @event.OrderId);

    public static void NotFound(InventoryConfirmed @event, ILogger<OrderFulfillmentSaga> logger) =>
        LogLateMessage(logger, nameof(InventoryConfirmed), @event.OrderId);

    public static void NotFound(InventoryConfirmationFailed @event, ILogger<OrderFulfillmentSaga> logger) =>
        LogLateMessage(logger, nameof(InventoryConfirmationFailed), @event.OrderId);

    public static void NotFound(InventoryReservationTimeoutMessage timeout, ILogger<OrderFulfillmentSaga> logger) =>
        LogLateMessage(logger, nameof(InventoryReservationTimeoutMessage), timeout.Id);

    public static void NotFound(PaymentTimeoutMessage timeout, ILogger<OrderFulfillmentSaga> logger) =>
        LogLateMessage(logger, nameof(PaymentTimeoutMessage), timeout.Id);

    public static void NotFound(InventoryConfirmationTimeoutMessage timeout, ILogger<OrderFulfillmentSaga> logger) =>
        LogLateMessage(logger, nameof(InventoryConfirmationTimeoutMessage), timeout.Id);

    public static void NotFound(CompensationStalledTimeoutMessage timeout, ILogger<OrderFulfillmentSaga> logger) =>
        LogLateMessage(logger, nameof(CompensationStalledTimeoutMessage), timeout.Id);

    public static void NotFound(
        CancelOrderFulfillmentCommand command,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received CancelOrderFulfillmentCommand for Order {OrderId} with no live saga. " +
            "Order was already finalized or failed; nothing to stop.",
            command.OrderId);
    }

    /// <summary>
    ///     Refund outcome for a saga that is already gone (refunds issued by the
    ///     late-payment path above, or by legacy completed sagas). Without a
    ///     NotFound handler Wolverine treated these as unknown-saga errors and
    ///     dead-lettered them.
    /// </summary>
    public static void NotFound(
        RefundCompleted @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Refund {RefundTransactionId} for {Amount} completed for Order {OrderId} with no live saga.",
            @event.RefundTransactionId,
            @event.Amount,
            @event.OrderId);
    }

    /// <summary>
    ///     A failed refund with no saga to escalate means money is stuck with
    ///     nobody tracking it, for example after the shop cancelled a paid order:
    ///     tell the shop, so that a person refunds it.
    /// </summary>
    public static RefundNeedsPerson NotFound(
        RefundFailed @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogCritical(
            "CRITICAL: Refund FAILED for Order {OrderId} with no live saga. Reason: {Reason}. " +
            "Customer is still charged; refund manually via the payment provider.",
            @event.OrderId,
            @event.Reason);
        return new RefundNeedsPerson(@event.OrderId, @event.Reason);
    }

    public static void NotFound(
        RetryOrderFulfillmentStep command,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogWarning(
            "Retry requested by {User} for Order {OrderId}, but its fulfilment saga is no longer running; nothing to retry.",
            command.RequestedBy,
            command.OrderId);
    }

    private static void LogLateMessage(ILogger logger, string messageName, Guid orderId) =>
        logger.LogInformation(
            "Received late {MessageName} for Order {OrderId}. Saga already completed, ignoring.",
            messageName, orderId);
}

/// <summary>The money of an ended order could not be returned automatically.</summary>
public sealed record RefundNeedsPerson(Guid OrderId, string Reason);

/// <summary>A payment arrived between the end of the fulfilment and its result on the order.</summary>
public sealed class OrderOutcomePendingException(Guid orderId, OrderStatus status)
    : Exception($"Order {orderId} is still {status} although its fulfilment has ended.");
