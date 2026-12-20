using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Application.Orders.Commands;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Application.EventHandlers;

/// <summary>
///     Moves the order Shipped → Delivered when the courier reports delivery
///     (Shipping's tracking job). Before, Delivered was reachable only through
///     the admin force-complete. Idempotent: DeliverOrderHandler refuses a
///     second transition (Conflict) instead of re-delivering.
/// </summary>
[WolverineHandler]
public static class ShipmentDeliveredIntegrationEventHandler
{
    public static DeliverOrderCommand Handle(
        ShipmentDeliveredIntegrationEvent @event,
        ILogger<ShipmentDeliveredIntegrationEvent> logger)
    {
        logger.LogInformation(
            "Shipment {ShipmentId} ({TrackingNumber}) delivered at {DeliveredAt:u}; marking Order {OrderId} delivered.",
            @event.ShipmentId, @event.TrackingNumber, @event.DeliveredAt, @event.OrderId);

        return new DeliverOrderCommand(@event.OrderId);
    }
}
