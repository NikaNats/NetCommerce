using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Notifications;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>Marks an order as paid.</summary>
[WolverineHandler]
public static class ConfirmOrderHandler
{
    public static async Task<Result> HandleAsync(
        ConfirmOrderCommand command,
        OrderingDbContext db,
        ILogger<ConfirmOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([command.OrderId], cancellationToken);
        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        var paid = OrderHandlerHelpers.TryApply(() => order.MarkAsPaid(command.PaymentTransactionId));
        if (paid.IsFailure)
            return paid;

        logger.LogInformation(
            "Order {OrderId} confirmed with payment {PaymentTransactionId}",
            command.OrderId, command.PaymentTransactionId);

        return Result.Success();
    }
}

/// <summary>Marks an order as shipped once its label exists.</summary>
[WolverineHandler]
public static class ShipOrderHandler
{
    public static async Task<Result> HandleAsync(
        ShipOrderCommand command,
        OrderingDbContext db,
        IMessageBus messageBus,
        ILogger<ShipOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([command.OrderId], cancellationToken);
        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        // The order was cancelled or disputed while its label was being created:
        // void the label instead of letting the parcel go out.
        if (order.Status is OrderStatus.Cancelled or OrderStatus.OnHold)
        {
            logger.LogWarning(
                "Shipment {TrackingNumber} created for {Status} Order {OrderId}; requesting cancellation.",
                command.TrackingNumber, order.Status, command.OrderId);

            await messageBus.PublishAsync(new CancelShipmentCommand(
                command.OrderId, $"Label created while the order was {order.Status}"));

            return Result.Failure(Error.Conflict($"Order is {order.Status}; it must not ship."));
        }

        var shipped = OrderHandlerHelpers.TryApply(() => order.MarkAsShipped(command.TrackingNumber));
        if (shipped.IsFailure)
            return shipped;

        await messageBus.PublishAsync(new OrderEmailRequested(
            command.OrderId, OrderEmailKind.Shipped, command.TrackingNumber));

        logger.LogInformation(
            "Order {OrderId} shipped with tracking {TrackingNumber}",
            command.OrderId, command.TrackingNumber);

        return Result.Success();
    }
}

/// <summary>Marks an order as delivered.</summary>
[WolverineHandler]
public static class DeliverOrderHandler
{
    public static async Task<Result> HandleAsync(
        DeliverOrderCommand command,
        OrderingDbContext db,
        IMessageBus messageBus,
        ILogger<DeliverOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([command.OrderId], cancellationToken);
        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        var delivered = OrderHandlerHelpers.TryApply(order.MarkAsDelivered);
        if (delivered.IsFailure)
            return delivered;

        await messageBus.PublishAsync(new OrderEmailRequested(command.OrderId, OrderEmailKind.Delivered));

        logger.LogInformation("Order {OrderId} delivered", command.OrderId);

        return Result.Success();
    }
}
