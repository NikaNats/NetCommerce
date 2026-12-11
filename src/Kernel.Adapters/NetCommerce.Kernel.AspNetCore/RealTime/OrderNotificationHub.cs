#nullable enable
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR;

namespace NetCommerce.Kernel.AspNetCore.RealTime;

/// <summary>
///     Per-user SignalR group naming for order notifications. The hub adds each
///     connection to the group of its token subject (<c>sub</c>), and the relay
///     handler sends only to the ordering customer's group — replacing the previous
///     Wolverine-transport broadcast where every connected client (including
///     anonymous ones) received every order's notifications.
/// </summary>
public static class OrderNotificationGroups
{
    public static string ForUser(string userId) => $"user-{userId}";

    public static string ForUser(Guid userId) => ForUser(userId.ToString("D"));
}

/// <summary>
///     Authenticated, outbound-only realtime hub for order notifications.
///     Security posture (replaces the previous WolverineHub mapping):
///     <list type="bullet">
///     <item>Endpoint requires the "RealtimeHubOnly" policy (BFF-minted hub JWT) —
///     anonymous connections are rejected at negotiate.</item>
///     <item>The hub exposes NO client-callable methods, so inbound dispatch to
///     Wolverine handlers via crafted envelopes is impossible by construction.</item>
///     <item>Each connection joins exactly one group (its token subject); the relay
///     handler addresses only the owning customer's group.</item>
///     </list>
///     Wire format is unchanged for the web client: server→client invocations are
///     named <c>ReceiveMessage</c> carrying one CloudEvents JSON string.
/// </summary>
public sealed class OrderNotificationHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var subject = Context.User?.FindFirst("sub")?.Value
            ?? Context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        if (string.IsNullOrWhiteSpace(subject))
        {
            // Should be unreachable behind RequireAuthorization, but never leave an
            // unauthenticated connection subscribed to anything.
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, OrderNotificationGroups.ForUser(subject));
        await base.OnConnectedAsync();
    }
}

/// <summary>Data payload of an order-status CloudEvent (camelCase on the wire).</summary>
public sealed record OrderStatusChangedEventData(string OrderId, string Status, string Message);

/// <summary>
///     CloudEvents envelope matching the shape the web client's
///     <c>parseCloudEvent</c> already consumes from the previous Wolverine transport
///     (lowercase envelope keys, camelCase data, kebab type name).
/// </summary>
public sealed record OrderStatusChangedCloudEvent(
    [property: JsonPropertyName("specversion")] string SpecVersion,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("time")] string Time,
    [property: JsonPropertyName("datacontenttype")] string DataContentType,
    [property: JsonPropertyName("data")] OrderStatusChangedEventData Data);

/// <summary>Source-generated (de)serialization for hub payloads — AOT-safe.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(OrderStatusChangedCloudEvent))]
[JsonSerializable(typeof(OrderStatusChangedEventData))]
public sealed partial class OrderNotificationJsonContext : JsonSerializerContext;
