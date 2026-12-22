using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Shipping.Application.Services;
using Wolverine.Attributes;
using Wolverine.Persistence;

namespace NetCommerce.Shipping.Application.Handlers;

/// <summary>
///     Voids the shipment of an order that was cancelled after payment.
///     Before this, a paid order cancelled once its label existed was refunded
///     while the parcel still went out.
/// </summary>
public sealed class CancelShipmentHandler
{
    private readonly IShippingService _shippingService;
    private readonly ILogger<CancelShipmentHandler> _logger;

    public CancelShipmentHandler(IShippingService shippingService, ILogger<CancelShipmentHandler> logger)
    {
        _shippingService = shippingService;
        _logger = logger;
    }

    // Lightweight: do not hold a database transaction open during the courier call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public async Task Handle(CancelShipmentCommand command, CancellationToken cancellationToken)
    {
        var result = await _shippingService.CancelShipmentAsync(command.OrderId, command.Reason, cancellationToken);

        if (!result.IsSuccess)
        {
            // Terminal (already shipped): alerted inside the service; retrying cannot help.
            _logger.LogWarning(
                "Shipment for Order {OrderId} could not be cancelled: {Error}",
                command.OrderId, result.Error.Description);
        }
    }
}
