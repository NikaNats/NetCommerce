using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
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
///     Refunds some of the items of an order. Ordering decides how much the items are worth and
///     holds them; Payments moves the money and reports back.
/// </summary>
[WolverineHandler]
public static class PartialRefundOrderHandlers
{
    public static async Task<Result> Handle(
        RefundOrderItemsCommand command,
        OrderingDbContext db,
        IMessageBus bus,
        ILogger<RefundOrderItemsCommand> logger,
        CancellationToken cancellationToken)
    {
        if (command.RefundId == Guid.Empty)
            return Result.Failure(Error.Validation("A refund id is required."));
        if (command.Items.GroupBy(i => i.ProductId).Any(g => g.Count() > 1))
            return Result.Failure(Error.Validation("Each product may be listed once."));

        var order = await db.Orders
            .Include(o => o.Items)
            .Include(o => o.Refunds)
            .FirstOrDefaultAsync(o => o.Id == command.OrderId, cancellationToken);
        if (order is null)
            return Result.Failure(Error.NotFound("Order", command.OrderId));

        if (order.Refunds.Any(r => r.Id == command.RefundId))
            return Result.Success();

        OrderRefund? refund = null;
        var requested = OrderHandlerHelpers.TryApply(() => refund = order.RequestPartialRefund(
            command.RefundId,
            command.Items.ToDictionary(i => i.ProductId, i => i.Quantity),
            command.IncludeShipping,
            command.Reason,
            command.Restock));
        if (requested.IsFailure)
            return requested;

        LockAgainstOtherRefunds(db, order);

        await bus.PublishAsync(new RefundOrderPartCommand(
            order.Id,
            refund!.Id,
            order.PaymentTransactionId!,
            Money.Create(refund.Amount, order.TotalAmount.Currency),
            refund.Reason));

        logger.LogWarning(
            "Refund {RefundId} of {Amount} {Currency} requested for Order {OrderId}. Reason: {Reason}",
            refund.Id, refund.Amount, order.TotalAmount.Currency, order.Id, refund.Reason);

        return Result.Success();
    }

    public static async Task<object[]> Handle(
        OrderPartRefunded @event,
        OrderingDbContext db,
        ILogger<OrderPartRefunded> logger,
        CancellationToken cancellationToken)
    {
        var order = await FindAsync(db, @event.OrderId, cancellationToken);
        if (order is null || !order.CompletePartialRefund(@event.RefundId))
            return [];

        LockAgainstOtherRefunds(db, order);

        var refund = order.Refunds.Single(r => r.Id == @event.RefundId);
        logger.LogInformation(
            "Refund {RefundId} of {Amount} for Order {OrderId} completed.", refund.Id, refund.Amount, order.Id);

        var amount = string.Create(
            CultureInfo.InvariantCulture, $"{refund.Amount:N2} {order.TotalAmount.Currency}");
        var email = new OrderEmailRequested(order.Id, OrderEmailKind.PartiallyRefunded, amount);

        return refund is { Restock: true, Lines.Count: > 0 }
            ?
            [
                email,
                new RestockRefundedItemsCommand(
                    order.Id,
                    refund.Id,
                    order.UnitsBackOnSale().Select(u => new RefundedItem(u.Key, u.Value)).ToList())
            ]
            : [email];
    }

    public static async Task Handle(
        OrderPartRefundFailed @event,
        OrderingDbContext db,
        ILogger<OrderPartRefundFailed> logger,
        CancellationToken cancellationToken)
    {
        var order = await FindAsync(db, @event.OrderId, cancellationToken);
        if (order is null || !order.FailPartialRefund(@event.RefundId, @event.Reason))
            return;

        LockAgainstOtherRefunds(db, order);

        logger.LogError(
            "Refund {RefundId} for Order {OrderId} failed: {Reason}. The customer has not got this money; " +
            "the order page of the shop shows it.",
            @event.RefundId, @event.OrderId, @event.Reason);
    }

    private static Task<Order?> FindAsync(OrderingDbContext db, Guid orderId, CancellationToken cancellationToken) =>
        db.Orders.Include(o => o.Refunds).FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);

    /// <summary>
    ///     A refund is a row of its own, so two of them saved at once would not notice each other.
    ///     Updating the order row too makes the second one fail and run again on fresh data.
    /// </summary>
    private static void LockAgainstOtherRefunds(OrderingDbContext db, Order order) =>
        db.Entry(order).State = EntityState.Modified;
}
