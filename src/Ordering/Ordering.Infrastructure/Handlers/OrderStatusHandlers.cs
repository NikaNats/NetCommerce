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

        // While the courier was making this label the order was cancelled, disputed, or
        // shipped by hand under another number: void the label.
        var shippedByHand = order.Status is OrderStatus.Shipped or OrderStatus.Delivered
            && order.TrackingNumber is not null
            && order.TrackingNumber != command.TrackingNumber;

        if (shippedByHand || order.Status is OrderStatus.Cancelled or OrderStatus.OnHold)
        {
            logger.LogWarning(
                "Shipment {TrackingNumber} created for {Status} Order {OrderId}; requesting cancellation.",
                command.TrackingNumber, order.Status, command.OrderId);

            await messageBus.PublishAsync(new CancelShipmentCommand(
                command.OrderId, $"Label created while the order was {order.Status}"));

            return Result.Failure(Error.Conflict($"Order is {order.Status}; it must not ship."));
        }

        var shipped = OrderHandlerHelpers.TryApply(() => order.MarkAsShipped(command.TrackingNumber, command.Carrier));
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

/// <summary>Marks an order as shipped with the tracking number the shop typed in.</summary>
[WolverineHandler]
public static class ShipOrderManuallyHandler
{
    public static async Task<Result> HandleAsync(
        ShipOrderManuallyCommand command,
        OrderingDbContext db,
        IMessageBus messageBus,
        ILogger<ShipOrderManuallyCommand> logger,
        CancellationToken cancellationToken)
    {
        var carrier = command.Carrier?.Trim() ?? string.Empty;
        var trackingNumber = command.TrackingNumber?.Trim() ?? string.Empty;

        if (carrier.Length is 0 or > Order.MaxCarrierLength
            || trackingNumber.Length is 0 or > Order.MaxTrackingNumberLength)
        {
            return Result.Failure(Error.Validation(
                "Carrier and tracking number are required, up to 100 characters each."));
        }

        var order = await db.Orders.FindAsync([command.OrderId], cancellationToken);
        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        var shipped = OrderHandlerHelpers.TryApply(() => order.MarkAsShipped(trackingNumber, carrier));
        if (shipped.IsFailure)
            return shipped;

        await messageBus.PublishAsync(new OrderEmailRequested(
            command.OrderId, OrderEmailKind.Shipped, $"{trackingNumber} ({carrier})"));

        logger.LogInformation(
            "Order {OrderId} shipped by hand with {Carrier}, tracking {TrackingNumber}",
            command.OrderId, carrier, trackingNumber);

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
