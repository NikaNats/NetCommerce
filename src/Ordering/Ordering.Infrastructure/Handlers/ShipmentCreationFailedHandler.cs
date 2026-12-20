using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Consumes the Shipping context's <see cref="ShipmentCreationFailedEvent"/>.
///     Nothing handled it before: when the courier rejected or timed out on a
///     label, the customer had paid, the order stayed Paid with no shipment,
///     and nobody was told. The handler raises a critical alert and schedules
///     the hand-off again, so a transient courier outage heals by itself and a
///     permanent one keeps paging until someone fixes it.
///     <para>
///     Only a still-Paid order is retried: a cancelled (refunded) order must
///     not get a label, and Shipped means another attempt already succeeded.
///     Shipping's own idempotency (one shipment per order) makes a duplicate
///     retry return the existing label.
///     </para>
/// </summary>
[WolverineHandler]
public static class ShipmentCreationFailedHandler
{
    /// <summary>Delay between label attempts for a paid order.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(30);

    public static async Task<object?> Handle(
        ShipmentCreationFailedEvent @event,
        OrderingDbContext db,
        ILogger<ShipmentCreationFailedEvent> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders
            .AsNoTracking()
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == @event.OrderId, cancellationToken);

        if (order is null)
        {
            logger.LogError(
                "Shipment creation failed for unknown Order {OrderId} ({ErrorCode}: {Error}).",
                @event.OrderId, @event.ErrorCode, @event.ErrorMessage);
            return null;
        }

        if (order.Status != OrderStatus.Paid)
        {
            logger.LogWarning(
                "Shipment creation failed for Order {OrderId} in status {Status} ({ErrorCode}: {Error}); not retrying.",
                order.Id, order.Status, @event.ErrorCode, @event.ErrorMessage);
            return null;
        }

        logger.LogCritical(
            "SHIPMENT FAILED: paid Order {OrderId} ({OrderNumber}) has no shipping label. {ErrorCode}: {Error}. " +
            "Retrying in {Delay}.",
            order.Id, order.OrderNumber, @event.ErrorCode, @event.ErrorMessage, RetryDelay);

        return SagaOrderCompletionHandlers.ToOrderReadyForShipping(order).DelayedFor(RetryDelay);
    }
}
