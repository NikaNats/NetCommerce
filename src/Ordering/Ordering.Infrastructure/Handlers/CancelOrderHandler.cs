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

/// <summary>
///     Cancels an order and undoes what already happened for it: stops the running saga or
///     refunds the payment, voids the shipping label and returns the stock.
/// </summary>
[WolverineHandler]
public static class CancelOrderHandler
{
    public static async Task<Result> HandleAsync(
        CancelOrderCommand command,
        OrderingDbContext db,
        IMessageBus messageBus,
        ILogger<CancelOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FindAsync([command.OrderId], cancellationToken);
        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        var wasPaid = order.Status == OrderStatus.Paid;

        var cancelled = OrderHandlerHelpers.TryApply(() => order.Cancel(command.Reason, command.ShowReasonToCustomer));
        if (cancelled.IsFailure)
            return cancelled;

        // A live saga must be told to stop, or it would still charge the customer when
        // its grace period ends. It also owns the refund. Once it has completed and been
        // purged, nobody else would refund a paid order, so that is requested here.
        if (await WolverineSagaStateReader.IsSagaAliveAsync(db, command.OrderId, logger, cancellationToken))
            await messageBus.PublishAsync(new CancelOrderFulfillmentCommand(command.OrderId, command.Reason));
        else if (wasPaid)
            await RefundAsync(order, command.Reason, messageBus, logger);

        if (wasPaid)
        {
            // The parcel may be booked already, and the units were already deducted.
            await messageBus.PublishAsync(new CancelShipmentCommand(
                command.OrderId, $"Order cancelled: {command.Reason}"));
            await messageBus.PublishAsync(new RestockOrderInventoryCommand(
                command.OrderId, $"Order cancelled after payment: {command.Reason}"));
        }

        await messageBus.PublishAsync(new OrderEmailRequested(
            command.OrderId, OrderEmailKind.Cancelled, command.ShowReasonToCustomer ? command.Reason : null));

        logger.LogInformation("Order {OrderId} cancelled. Reason: {Reason}", command.OrderId, command.Reason);

        return Result.Success();
    }

    private static async Task RefundAsync(Order order, string reason, IMessageBus messageBus, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(order.PaymentTransactionId))
        {
            logger.LogCritical(
                "Order {OrderId} cancelled after payment but carries no payment transaction id; refund requires manual intervention.",
                order.Id);
            return;
        }

        logger.LogWarning(
            "Order {OrderId} cancelled after payment with no live saga; issuing ledger refund for {Amount}.",
            order.Id, order.TotalAmount);

        // Payments turns this event into a refund of the captured payment.
        await messageBus.PublishAsync(new OrderInventoryConfirmationFailedIntegrationEvent(
            order.Id,
            order.PaymentTransactionId,
            order.TotalAmount,
            "Order cancelled after payment",
            reason));
    }
}
