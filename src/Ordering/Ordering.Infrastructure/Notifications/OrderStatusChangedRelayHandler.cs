#nullable enable
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.AspNetCore.RealTime;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Notifications;

/// <summary>
///     Relays <see cref="OrderStatusChanged" /> notifications to exactly one SignalR
///     connection group: the ordering customer's. Replaces the Wolverine SignalR
///     transport publish rule, which broadcast every order notification to every
///     connected client (including anonymous ones — the hub required no auth).
///     Delivery is best-effort by design: the web client reconciles against REST on
///     reconnect and on a timer, so a missed frame degrades to a short staleness
///     window, never to silent wrong state. A missing order row is logged and
///     dropped (the notification is an accelerator, not the source of truth).
/// </summary>
[WolverineHandler]
public sealed class OrderStatusChangedRelayHandler(
    OrderingDbContext db,
    IHubContext<OrderNotificationHub> hubContext,
    ILogger<OrderStatusChangedRelayHandler> logger)
{
    public async Task Handle(OrderStatusChanged notification, CancellationToken cancellationToken)
    {
        var customerId = await db.Orders
            .AsNoTracking()
            .Where(o => o.Id == notification.OrderId)
            .Select(o => o.CustomerId)
            .FirstOrDefaultAsync(cancellationToken);

        if (customerId == Guid.Empty)
        {
            logger.LogWarning(
                "OrderStatusChanged relay skipped: order {OrderId} not found (notification dropped).",
                notification.OrderId);
            return;
        }

        var cloudEvent = new OrderStatusChangedCloudEvent(
            SpecVersion: "1.0",
            Type: "order_status_changed",
            Id: Guid.NewGuid().ToString("D"),
            Time: DateTimeOffset.UtcNow.ToString("O"),
            DataContentType: "application/json",
            Data: new OrderStatusChangedEventData(
                notification.OrderId.ToString("D"),
                notification.Status,
                notification.Message));

        var json = JsonSerializer.Serialize(cloudEvent, OrderNotificationJsonContext.Default.OrderStatusChangedCloudEvent);

        await hubContext.Clients
            .Group(OrderNotificationGroups.ForUser(customerId))
            .SendAsync("ReceiveMessage", json, cancellationToken);
    }
}
