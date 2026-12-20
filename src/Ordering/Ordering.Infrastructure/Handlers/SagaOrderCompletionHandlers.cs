using NetCommerce.Ordering.Infrastructure.Notifications;
using Wolverine;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Domain.Shared.Events;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Handlers for completing or failing orders based on saga outcomes.
///     Note: Wolverine's AutoApplyTransactions policy handles SaveChanges automatically.
/// </summary>
[WolverineHandler]
public static class SagaOrderCompletionHandlers
{
    /// <summary>
    ///     Handles successful order fulfillment.
    ///     Marks the order as paid and hands it to the Shipping module.
    ///     Both effects belong in this one handler: Wolverine runs each handler type of a
    ///     message in its own transaction, so a separate publisher could ship an order whose
    ///     Paid transition failed. The returned message goes through the outbox and is only
    ///     released once SaveChanges has committed the Paid status.
    /// </summary>
    public static async Task<OrderReadyForShipping?> Handle(
        FinalizeOrderCommand command,
        OrderingDbContext dbContext,
        IMessageBus bus,
        ILogger<FinalizeOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Finalizing order {OrderId}. PaymentTransactionId: {TransactionId}",
            command.OrderId,
            command.PaymentTransactionId);

        var order = await dbContext.Orders
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == command.OrderId, cancellationToken);

        if (order is null)
        {
            logger.LogWarning(
                "Order {OrderId} not found for finalization. May have been deleted.",
                command.OrderId);
            return null;
        }

        // Update order status to reflect successful payment and inventory confirmation.
        // Deliberately NO catch-and-swallow: the previous log-and-return persisted
        // partial transitions (e.g. StockConfirmed without Paid) via the pipeline
        // SaveChanges and acked the message as permanently finalized. Letting the
        // exception propagate rolls the transaction back and lets Wolverine retry /
        // dead-letter visibly; the status guards below keep redelivery idempotent.
        // The saga confirms the grace period when its timer fires; if that
        // message is still queued, close the window here so a paid order is
        // never left Submitted (freely cancellable without a refund).
        if (order.Status == OrderStatus.Submitted && order.TryConfirmGracePeriod())
        {
            order.ClearDomainEvents();
        }

        if (order.Status == OrderStatus.AwaitingValidation)
        {
            order.ConfirmStock();
        }

        if (order.Status == OrderStatus.StockConfirmed)
        {
            order.MarkAsPaid(command.PaymentTransactionId);

            // Enlisted in this handler's outbox: sent only if Paid commits.
            await bus.PublishAsync(new OrderEmailRequested(order.Id, OrderEmailKind.PaymentConfirmed));
        }

        // Note: Wolverine handles SaveChangesAsync automatically via AutoApplyTransactions

        // Ship only a paid order. A customer cancel racing finalization, or an order still in
        // its grace period, must not get a label. A redelivery of an already Paid order
        // publishes again; ShippingService returns the existing label for it.
        if (order.Status != OrderStatus.Paid)
        {
            logger.LogWarning(
                "Order {OrderId} is {Status}, not Paid. Not publishing OrderReadyForShipping.",
                command.OrderId,
                order.Status);
            return null;
        }

        logger.LogInformation(
            "Order {OrderId} finalized successfully. Publishing OrderReadyForShipping.",
            command.OrderId);

        return ToOrderReadyForShipping(order);
    }

    /// <summary>
    ///     Handles order failure from the saga.
    ///     Cancels the order with the failure reason.
    /// </summary>
    public static async Task Handle(
        FailOrderCommand command,
        OrderingDbContext dbContext,
        IMessageBus bus,
        ILogger<FailOrderCommand> logger)
    {
        logger.LogWarning(
            "Failing order {OrderId}. Reason: {Reason}",
            command.OrderId,
            command.FailureReason);

        var order = await dbContext.Orders.FindAsync(command.OrderId);

        if (order is null)
        {
            logger.LogWarning(
                "Order {OrderId} not found for failure processing. May have been deleted.",
                command.OrderId);
            return;
        }

        // No catch-and-swallow (see FinalizeOrderCommand above): a failed transition
        // must roll back and surface to Wolverine retry/DLQ, not ack as handled.
        if (order.Status != OrderStatus.Cancelled)
        {
            order.Cancel(command.FailureReason);

            // The saga's reason is technical (PSP codes, timeouts); the email
            // tells the customer the order was cancelled and any charge returned.
            await bus.PublishAsync(new OrderEmailRequested(order.Id, OrderEmailKind.Cancelled));

            // Note: Wolverine handles SaveChangesAsync automatically via AutoApplyTransactions

            logger.LogInformation(
                "Order {OrderId} cancelled due to saga failure. Reason: {Reason}",
                command.OrderId,
                command.FailureReason);
        }
        else
        {
            logger.LogInformation(
                "Order {OrderId} already cancelled. Skipping.",
                command.OrderId);
        }
    }

    internal static OrderReadyForShipping ToOrderReadyForShipping(Order order) => new(
        order.Id,
        order.OrderNumber,
        order.Items.Select(item => new ShippingItem(
            item.ProductId,
            item.AppliedTitle,
            item.Quantity,
            item.AppliedWeightKg)).ToList(),
        new ShippingAddressDto(
            order.ShippingAddress.RecipientName,
            order.ShippingAddress.Street,
            order.ShippingAddress.City,
            order.ShippingAddress.State,
            order.ShippingAddress.Country,
            order.ShippingAddress.PostalCode,
            order.ShippingAddress.Phone));
}
