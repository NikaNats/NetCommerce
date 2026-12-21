using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Notifications;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Payments.Application.Transactions.Commands;
using Wolverine;
using Wolverine.Attributes;

namespace NetCommerce.Api.Handlers;

/// <summary>
///     Refunds a shipped or delivered order in full. Safe to repeat: the payment side treats
///     an already refunded payment as success, so a retry only finishes the order.
/// </summary>
[WolverineHandler]
public static class RefundReturnedOrderHandler
{
    [Transactional]
    public static async Task<Result> HandleAsync(
        RefundReturnedOrderCommand command,
        OrderingDbContext db,
        IMessageBus bus,
        ILogger<RefundReturnedOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.Reason))
            return Result.Failure(Error.Validation("A refund reason is required."));

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.OrderId, cancellationToken);
        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        if (order.RefundedAt is not null)
            return Result.Success();

        if (order.Status is not (OrderStatus.Shipped or OrderStatus.Delivered))
            return Result.Failure(Error.Conflict(
                $"Order is {order.Status}; only shipped or delivered orders can be refunded here. Cancel it instead."));

        if (string.IsNullOrWhiteSpace(order.PaymentTransactionId))
            return Result.Failure(Error.Conflict("Order has no payment to refund."));

        var refund = await bus.InvokeAsync<Result>(
            new RefundPaymentTransactionCommand(order.PaymentTransactionId, order.TotalAmount, command.Reason),
            cancellationToken);
        if (refund.IsFailure)
            return refund;

        order.MarkAsRefunded();

        if (command.Restock)
            await bus.PublishAsync(new RestockOrderInventoryCommand(order.Id, $"Returned: {command.Reason}"));

        await bus.PublishAsync(new OrderEmailRequested(order.Id, OrderEmailKind.Refunded));

        logger.LogWarning(
            "Order {OrderId} refunded in full ({Amount}) as a return. Restock: {Restock}. Reason: {Reason}",
            order.Id, order.TotalAmount, command.Restock, command.Reason);

        return Result.Success();
    }
}
