using NetCommerce.Kernel.Application;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;

namespace NetCommerce.Shipping.Application.Services;

/// <summary>
///     Service interface for shipping operations.
/// </summary>
public interface IShippingService
{
    /// <summary>
    ///     True when the shop ships by hand (no courier integration): paid orders wait for
    ///     an admin to type in a tracking number.
    /// </summary>
    bool ShipsManually { get; }

    /// <summary>
    ///     Creates a shipping label using the specified courier.
    /// </summary>
    Task<Result<ShippingLabelDto>> CreateLabelAsync(
        Guid orderId,
        string orderNumber,
        ShippingAddressDto address,
        IReadOnlyList<ShippingItemDto> items,
        string? preferredCourier = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Voids the order's shipment (label and courier booking) because the
    ///     order was cancelled. No-op when there is no shipment yet or it is
    ///     already terminal.
    /// </summary>
    Task<Result> CancelShipmentAsync(
        Guid orderId,
        string reason,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Erases the recipient's personal data from the shipments of these
    ///     orders (right to erasure). Orders without a shipment are skipped.
    ///     Returns how many shipments were erased.
    /// </summary>
    Task<int> ErasePersonalDataAsync(
        IReadOnlyCollection<Guid> orderIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Polls the courier for one shipment and applies the status. Returns
    ///     the delivery event when this poll saw the parcel delivered.
    /// </summary>
    Task<ShipmentDeliveredIntegrationEvent?> RefreshTrackingAsync(
        Guid shipmentId,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     DTO for shipping label creation result.
/// </summary>
public sealed record ShippingLabelDto(
    Guid ShipmentId,
    string TrackingNumber,
    string CourierProvider,
    string LabelUrl,
    decimal ShippingCost,
    DateTime? EstimatedDeliveryDate);

/// <summary>
///     DTO for shipping items (local to Shipping module).
/// </summary>
public sealed record ShippingItemDto(
    Guid ProductId,
    string ProductName,
    int Quantity,
    decimal WeightKg);
