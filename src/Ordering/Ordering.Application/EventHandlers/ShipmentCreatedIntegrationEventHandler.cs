using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Application.Orders.Commands;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Application.EventHandlers;

/// <summary>
///     Consumes the Shipping context's ShipmentCreatedIntegrationEvent and
///     advances the order Paid → Shipped. Previously nothing consumed this
///     event: labels were created while orders stayed Paid forever (which
///     also left them customer-cancellable long after dispatch).
///     Idempotency belongs to the domain transition (ShipOrderHandler →
///     Order.MarkAsShipped throws unless Paid, surfaced as Conflict), so a
///     redelivered label event cannot double-ship.
/// </summary>
[WolverineHandler]
public static class ShipmentCreatedIntegrationEventHandler
{
    public static ShipOrderCommand? Handle(
        ShipmentCreatedIntegrationEvent @event,
        ILogger<ShipmentCreatedIntegrationEvent> logger)
    {
        if (string.IsNullOrWhiteSpace(@event.TrackingNumber))
        {
            logger.LogWarning(
                "ShipmentCreated for Order {OrderId} has no tracking number; not marking shipped.",
                @event.OrderId);
            return null;
        }

        logger.LogInformation(
            "Shipment {ShipmentId} created for Order {OrderId} (tracking {TrackingNumber} via {Courier}); marking order shipped.",
            @event.ShipmentId, @event.OrderId, @event.TrackingNumber, @event.CourierProvider);

        return new ShipOrderCommand(
            @event.OrderId,
            @event.TrackingNumber,
            @event.CourierProvider);
    }
}
