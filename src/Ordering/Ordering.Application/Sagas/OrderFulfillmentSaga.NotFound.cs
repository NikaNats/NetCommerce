using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Ordering.Application.Sagas;

/// <summary>
///     Late-message handlers of the OrderFulfillmentSaga for completed/purged sagas.
///     Moved verbatim from OrderFulfillmentSaga.cs (NotFound Handlers region, all 12).
///     Wolverine routes messages for unknown saga instances here instead of crashing,
///     which is the normal race when a reply lands after MarkCompleted purged the row.
/// </summary>
public sealed partial class OrderFulfillmentSaga
{
    /// <summary>
    ///     Handles late inventory reservation messages for completed/deleted sagas.
    ///     Prevents crashes when messages arrive after saga is purged.
    /// </summary>
    public static void NotFound(
        InventoryReserved @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received late InventoryReserved for Order {OrderId}. Saga already completed, ignoring.",
            @event.OrderId);
    }

    public static void NotFound(
        InventoryLocked @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received late InventoryLocked for Order {OrderId}. Saga already completed, ignoring.",
            @event.OrderId);
    }

    public static void NotFound(
        InventoryReservationFailed @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received late InventoryReservationFailed for Order {OrderId}. Saga already completed, ignoring.",
            @event.OrderId);
    }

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

    public static void NotFound(
        PaymentFailed @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received late PaymentFailed for Order {OrderId}. Saga already completed, ignoring.",
            @event.OrderId);
    }

    public static void NotFound(
        InventoryConfirmed @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received late InventoryConfirmed for Order {OrderId}. Saga already completed, ignoring.",
            @event.OrderId);
    }

    public static void NotFound(
        InventoryConfirmationFailed @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received late InventoryConfirmationFailed for Order {OrderId}. Saga already completed, ignoring.",
            @event.OrderId);
    }

    public static void NotFound(
        InventoryReservationTimeoutMessage timeout,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received late InventoryReservationTimeout for Order {OrderId}. Saga already completed, ignoring.",
            timeout.Id);
    }

    public static void NotFound(
        PaymentTimeoutMessage timeout,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received late PaymentTimeout for Order {OrderId}. Saga already completed, ignoring.",
            timeout.Id);
    }

    public static void NotFound(
        InventoryConfirmationTimeoutMessage timeout,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received late InventoryConfirmationTimeout for Order {OrderId}. Saga already completed, ignoring.",
            timeout.Id);
    }

    public static void NotFound(
        CompensationStalledTimeoutMessage timeout,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogInformation(
            "Received late CompensationStalledTimeout for Order {OrderId}. Saga already completed, ignoring.",
            timeout.Id);
    }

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
    ///     nobody tracking it: alert loudly so on-call refunds manually.
    /// </summary>
    public static void NotFound(
        RefundFailed @event,
        ILogger<OrderFulfillmentSaga> logger)
    {
        logger.LogCritical(
            "CRITICAL: Refund FAILED for Order {OrderId} with no live saga. Reason: {Reason}. " +
            "Customer is still charged; refund manually via the payment provider.",
            @event.OrderId,
            @event.Reason);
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
}
