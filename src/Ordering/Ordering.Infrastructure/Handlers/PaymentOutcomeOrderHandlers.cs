using NetCommerce.Ordering.Infrastructure.Notifications;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Keeps orders in step with money events that happen outside the saga:
///     card disputes (chargebacks) and full refunds issued from the Stripe
///     dashboard. Before this, a disputed order still shipped, and a refunded
///     order stayed Paid and shipped too.
/// </summary>
[WolverineHandler]
public static class PaymentOutcomeOrderHandlers
{
    /// <summary>
    ///     A dispute opened: hold an unshipped order and void its label so the
    ///     contested goods do not leave the warehouse.
    /// </summary>
    public static async Task Handle(
        DisputeCreatedForOrder @event,
        OrderingDbContext db,
        IMessageBus bus,
        ILogger<DisputeCreatedForOrder> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([@event.OrderId], cancellationToken);
        if (order is null)
        {
            logger.LogWarning("Dispute {DisputeId} references unknown Order {OrderId}.", @event.DisputeId, @event.OrderId);
            return;
        }

        if (!order.PlaceOnHold($"payment dispute {@event.DisputeId} ({@event.Reason})"))
        {
            logger.LogCritical(
                "Dispute {DisputeId} opened for Order {OrderId} in status {Status}; the goods may already be with the customer. " +
                "Respond to the dispute with delivery evidence before {DueBy:u}.",
                @event.DisputeId, @event.OrderId, order.Status, @event.EvidenceDueBy);
            return;
        }

        logger.LogCritical(
            "Order {OrderId} put ON HOLD for dispute {DisputeId}; voiding its shipping label.",
            @event.OrderId, @event.DisputeId);

        await bus.PublishAsync(new CancelShipmentCommand(@event.OrderId, $"Payment dispute {@event.DisputeId}"));
    }

    /// <summary>
    ///     A dispute closed. Won (or an inquiry closed with no chargeback):
    ///     ship again. Lost or refunded: the bank returned the money, so close
    ///     the order without refunding and put the stock back.
    /// </summary>
    public static async Task<object[]> Handle(
        DisputeResolved @event,
        OrderingDbContext db,
        ILogger<DisputeResolved> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([@event.OrderId], cancellationToken);
        if (order is null)
            return [];

        switch (@event.Outcome)
        {
            case DisputeOutcome.Won or DisputeOutcome.WarningClosed:
                if (!order.ReleaseHold())
                    return [];

                await db.Entry(order).Collection(o => o.Items).LoadAsync(cancellationToken);
                logger.LogWarning(
                    "Dispute {DisputeId} for Order {OrderId} closed ({Outcome}); releasing the hold and shipping.",
                    @event.DisputeId, @event.OrderId, @event.Outcome);
                return [SagaOrderCompletionHandlers.ToOrderReadyForShipping(order)];

            case DisputeOutcome.Lost or DisputeOutcome.ChargeRefunded:
                if (!order.CloseAfterMoneyReturned($"Payment dispute {@event.DisputeId}: {@event.Outcome}"))
                    return [];

                order.ClearDomainEvents();
                logger.LogWarning(
                    "Dispute {DisputeId} for Order {OrderId} ended {Outcome}; order closed and stock returned.",
                    @event.DisputeId, @event.OrderId, @event.Outcome);
                return
                [
                    new CancelShipmentCommand(@event.OrderId, $"Payment dispute {@event.DisputeId} lost"),
                    new RestockOrderInventoryCommand(@event.OrderId, $"Payment dispute {@event.DisputeId} {@event.Outcome}"),
                    new OrderEmailRequested(@event.OrderId, OrderEmailKind.Cancelled)
                ];

            default:
                return [];
        }
    }

    /// <summary>
    ///     A full refund was made outside the order flow. An unshipped order is
    ///     closed (no second refund), its label voided and its stock returned.
    /// </summary>
    public static async Task<object[]> Handle(
        OrderRefundedExternally @event,
        OrderingDbContext db,
        ILogger<OrderRefundedExternally> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([@event.OrderId], cancellationToken);
        if (order is null)
            return [];

        if (!order.CloseAfterMoneyReturned($"Refunded outside the shop ({@event.RefundId})"))
        {
            if (order.Status is OrderStatus.Shipped or OrderStatus.Delivered)
            {
                order.MarkAsRefunded();
                logger.LogWarning(
                    "Order {OrderId} was refunded in full ({RefundId}) after it shipped; recorded as a return.",
                    @event.OrderId, @event.RefundId);
            }

            return [];
        }

        order.ClearDomainEvents();
        logger.LogWarning(
            "Order {OrderId} closed after an external full refund {RefundId} of {Amount}.",
            @event.OrderId, @event.RefundId, @event.Amount);

        return
        [
            new CancelShipmentCommand(@event.OrderId, $"Refunded outside the shop ({@event.RefundId})"),
            new RestockOrderInventoryCommand(@event.OrderId, $"Refunded outside the shop ({@event.RefundId})"),
            new OrderEmailRequested(@event.OrderId, OrderEmailKind.Refunded)
        ];
    }
}
