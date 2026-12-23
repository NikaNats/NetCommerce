using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.BackgroundJobs;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Erases the personal data of orders whose retention period is over, in Ordering and in
///     Shipping. Amounts, items and the town stay, as after an erasure request.
/// </summary>
[WolverineHandler]
public static class EraseExpiredPersonalDataHandler
{
    internal const int BatchSize = 200;

    public static async Task HandleAsync(
        EraseExpiredPersonalDataCommand _,
        OrderingDbContext db,
        IMessageBus messageBus,
        IOptions<PersonalDataRetentionOptions> options,
        ILogger<EraseExpiredPersonalDataCommand> logger,
        CancellationToken cancellationToken)
    {
        var cutoff = options.Value.CutoffAt(DateTime.UtcNow);

        var orders = await db.Orders
            .Where(o => (o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Cancelled)
                && (o.CustomerEmail != null || o.CustomerName != null)
                && o.CreatedAt < cutoff
                && (o.DeliveredAt == null || o.DeliveredAt < cutoff)
                && (o.CancelledAt == null || o.CancelledAt < cutoff)
                && (o.RefundedAt == null || o.RefundedAt < cutoff))
            .OrderBy(o => o.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        if (orders.Count == 0)
            return;

        foreach (var order in orders)
            order.ErasePersonalData();

        foreach (var customer in orders.GroupBy(o => o.CustomerId))
        {
            await messageBus.SendAsync(new EraseShipmentPersonalDataCommand(
                customer.Key, [.. customer.Select(o => o.Id)]));
        }

        logger.LogWarning(
            "PERSONAL DATA ERASED from {OrderCount} order(s) closed before {Cutoff:yyyy-MM-dd}: retention period over.",
            orders.Count, cutoff);

        if (orders.Count == BatchSize)
            await messageBus.PublishAsync(new EraseExpiredPersonalDataCommand());
    }
}
