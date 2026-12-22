using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using NetCommerce.Api.Extensions.Hosting;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Infrastructure.Notifications;

using Shouldly;

using Wolverine;
using Wolverine.Runtime;

namespace NetCommerce.Integration.Tests.Infrastructure;

/// <summary>
///     Pins the realtime notification wiring AFTER the hub security redesign.
///
///     Previously this asserted the Wolverine SignalR transport was registered and
///     routed <see cref="OrderStatusChanged" /> to it. That transport was the
///     vulnerability: its hub required no authorization, broadcast every order
///     notification to all connected clients, and exposed inbound dispatch to any
///     handler via crafted envelopes. Delivery now goes through the authenticated,
///     outbound-only <c>OrderNotificationHub</c> via
///     <see cref="OrderStatusChangedRelayHandler" /> (per-user groups), proven live
///     by <c>SignalRHubSecurityTests</c>. These tests pin the negative space: no
///     Wolverine SignalR transport may be registered by production wiring.
/// </summary>
public sealed class SignalRTransportWiringTests
{
    private static IConfiguration TestConfig() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] =
                    "Host=localhost;Database=unused;Username=u;Password=p",
            })
            .Build();

    private static IHost BuildHost() =>
        new HostBuilder()
            .AddEnterpriseWolverine(TestConfig(), isTestOrDev: false)
            .Build();

    [Fact]
    public void The_wolverine_signalr_transport_should_not_be_registered()
    {
        using var host = BuildHost();

        var options = host.Services.GetRequiredService<WolverineOptions>();

        // The Wolverine SignalR transport (unauthenticated broadcast + inbound
        // dispatch) must never be registered by production wiring again.
        options.Transports
            .Select(t => t.Name)
            .Any(name => name.Contains("signalr", StringComparison.OrdinalIgnoreCase))
            .ShouldBeFalse("production wiring must not register the Wolverine SignalR transport");
    }

    [Fact]
    public void OrderStatusChanged_should_not_route_to_a_signalr_endpoint()
    {
        using var host = BuildHost();

        var explanation = host.Services.GetRequiredService<IWolverineRuntime>()
            .ExplainRoutingFor(typeof(OrderStatusChanged));

        var routes = explanation.FinalRoutes
            .Select(d => d.Endpoint?.ToString() ?? string.Empty)
            .ToList();

        // Locally-handled messages (the relay handler) legitimately have NO endpoint
        // routes - routes only appear for transport-bound messages. The invariant
        // that matters: no route targets a SignalR transport endpoint.
        routes.Any(uri => uri.Contains("signalr", StringComparison.OrdinalIgnoreCase))
            .ShouldBeFalse(
                $"IOrderNotification must not route to a SignalR transport endpoint. Actual routes: {string.Join(", ", routes)}");
    }

    [Fact]
    public void The_order_notification_relay_handler_should_exist()
    {
        // Guard the delivery path's existence: OrderStatusChangedRelayHandler is the
        // [WolverineHandler] that scopes delivery to the owning customer's group.
        // (Live delivery + auth are proven by SignalRHubSecurityTests.)
        typeof(OrderStatusChangedRelayHandler).ShouldNotBeNull();
        typeof(OrderStatusChangedRelayHandler).GetCustomAttributes(
            typeof(global::Wolverine.Attributes.WolverineHandlerAttribute), inherit: false)
            .ShouldNotBeEmpty();
    }
}
