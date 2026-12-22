using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Shipping.Application.Services;

namespace NetCommerce.Shipping.Application.Handlers;

/// <summary>
///     Shipping half of the right to erasure: after Ordering erased a
///     customer's closed orders, erase recipient name, street and phone from
///     the shipments of those orders. Idempotent, so a redelivered command is
///     harmless.
/// </summary>
public sealed class EraseShipmentPersonalDataHandler
{
    private readonly IShippingService _shippingService;
    private readonly ILogger<EraseShipmentPersonalDataHandler> _logger;

    public EraseShipmentPersonalDataHandler(
        IShippingService shippingService,
        ILogger<EraseShipmentPersonalDataHandler> logger)
    {
        _shippingService = shippingService;
        _logger = logger;
    }

    public async Task Handle(EraseShipmentPersonalDataCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var erased = await _shippingService.ErasePersonalDataAsync(command.OrderIds, cancellationToken);

        _logger.LogWarning(
            "PERSONAL DATA ERASED from {ShipmentCount} shipment(s) of customer {CustomerId}.",
            erased, command.CustomerId);
    }
}
