using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Shipping.Application.Services;
using Wolverine.Attributes;
using Wolverine.Persistence;

namespace NetCommerce.Shipping.Application.Handlers;

/// <summary>
///     Polls the courier for one shipment (sent by ShipmentTrackingJob) and
///     publishes <see cref="ShipmentDeliveredIntegrationEvent"/> when the parcel
///     is delivered, which moves the order to Delivered. Nothing published
///     that event before, so only an admin force-complete could deliver an order.
/// </summary>
public sealed class RefreshShipmentTrackingHandler
{
    private readonly IShippingService _shippingService;
    private readonly ILogger<RefreshShipmentTrackingHandler> _logger;

    public RefreshShipmentTrackingHandler(IShippingService shippingService, ILogger<RefreshShipmentTrackingHandler> logger)
    {
        _shippingService = shippingService;
        _logger = logger;
    }

    // Lightweight: do not hold a database transaction open during the courier call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public async Task<ShipmentDeliveredIntegrationEvent?> Handle(
        RefreshShipmentTrackingCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _shippingService.RefreshTrackingAsync(command.ShipmentId, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            // A courier outage must not dead-letter tracking; the next poll retries.
            _logger.LogWarning(ex, "Tracking poll failed for shipment {ShipmentId}; will retry next cycle.", command.ShipmentId);
            return null;
        }
    }
}
