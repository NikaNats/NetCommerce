#nullable enable

using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Shipping.Application.Adapters;
using NetCommerce.Shipping.Application.Repositories;
using NetCommerce.Shipping.Application.Services;
using NetCommerce.Shipping.Domain;

namespace NetCommerce.Shipping.Infrastructure.Services;

/// <summary>
///     Implementation of the shipping service.
///     Orchestrates courier adapters and manages shipment creation.
///     Persists shipments to database for tracking and audit.
/// </summary>
public sealed class ShippingService : IShippingService
{
    private readonly Dictionary<string, ICourierAdapter> _courierAdapters;
    private readonly IShipmentRepository _shipmentRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<ShippingService> _logger;
    private readonly string _defaultCourier;

    public ShippingService(
        IEnumerable<ICourierAdapter> courierAdapters,
        IShipmentRepository shipmentRepository,
        [Microsoft.Extensions.DependencyInjection.FromKeyedServices("ShippingDbContext")] IUnitOfWork unitOfWork,
        ILogger<ShippingService> logger,
        Microsoft.Extensions.Options.IOptions<NetCommerce.Shipping.Infrastructure.Adapters.CourierOptions>? courierOptions = null)
    {
        _defaultCourier = courierOptions?.Value.DefaultCourier ?? "DHL";
        ShipsManually = courierOptions?.Value.ManualShipping ?? false;
        _courierAdapters = courierAdapters.ToDictionary(a => a.CourierName, StringComparer.OrdinalIgnoreCase);
        _shipmentRepository = shipmentRepository;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public bool ShipsManually { get; }

    public async Task<Result<ShippingLabelDto>> CreateLabelAsync(
        Guid orderId,
        string orderNumber,
        ShippingAddressDto address,
        IReadOnlyList<ShippingItemDto> items,
        string? preferredCourier = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Creating shipping label for Order {OrderId} with courier {Courier}",
            orderId,
            preferredCourier ?? "auto-select");

        // Idempotency: a redelivered OrderReadyForShipping must return the
        // existing label, not mint a second courier label (the unique index
        // on OrderId previously turned redelivery into an orphan-label +
        // poison-loop, since the courier was charged before the insert).
        var existingShipment = await _shipmentRepository.GetByOrderIdAsync(orderId, cancellationToken);
        if (existingShipment is { Status: ShipmentStatus.Cancelled })
        {
            // Voided earlier (e.g. held for a payment dispute that was then
            // won): book a fresh label on the same shipment row.
            return await RebookAsync(existingShipment, preferredCourier, cancellationToken);
        }

        if (existingShipment is not null)
        {
            _logger.LogInformation(
                "Shipment {ShipmentId} already exists for Order {OrderId}; returning it without calling the courier",
                existingShipment.Id, orderId);

            return new ShippingLabelDto(
                existingShipment.Id,
                existingShipment.TrackingNumber,
                existingShipment.CourierProvider,
                string.Empty,
                0m,
                existingShipment.EstimatedDeliveryDate);
        }

        // Select courier adapter
        var adapter = SelectCourier(preferredCourier);
        if (adapter is null)
            return CourierNotAvailable(preferredCourier);

        try
        {
            // Calculate total weight
            var totalWeight = items.Sum(i => i.WeightKg * i.Quantity);

            // Estimate dimensions (mock logic - in production, use product catalog)
            var dimensions = new ShipmentDimensions(30, 20, 15);

            // Map DTO to domain Address
            var domainAddress = new Address(
                address.RecipientName,
                address.Street,
                address.City,
                address.State,
                address.Country,
                address.PostalCode,
                address.Phone);

            // Call courier API
            var labelResult = await adapter.CreateLabelAsync(
                domainAddress,
                totalWeight,
                dimensions,
                cancellationToken);

            // Create shipment entity
            var shipment = Shipment.Create(
                orderId,
                labelResult.TrackingNumber,
                adapter.CourierName,
                domainAddress,
                totalWeight,
                dimensions,
                labelResult.EstimatedDeliveryDate);

            // Persist shipment to database
            await _shipmentRepository.AddAsync(shipment, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Shipment {ShipmentId} created for Order {OrderId} with tracking {TrackingNumber}",
                shipment.Id,
                orderId,
                labelResult.TrackingNumber);

            return ToLabelDto(shipment.Id, adapter, labelResult);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                ex,
                "Failed to create shipping label for Order {OrderId} with courier {Courier}",
                orderId,
                adapter.CourierName);

            return LabelCreationFailed(ex);
        }
    }

    public async Task<Result> CancelShipmentAsync(
        Guid orderId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var shipment = await _shipmentRepository.GetByOrderIdAsync(orderId, cancellationToken);
        if (shipment is null)
        {
            // No label yet. If OrderReadyForShipping is still queued, the label
            // it creates is cancelled when Ordering sees the order is Cancelled.
            _logger.LogInformation("No shipment for cancelled Order {OrderId}; nothing to void.", orderId);
            return Result.Success();
        }

        switch (shipment.Status)
        {
            case ShipmentStatus.Cancelled or ShipmentStatus.Failed:
                return Result.Success();

            case ShipmentStatus.InTransit or ShipmentStatus.Delivered:
                // Too late to void: the customer was refunded but the parcel left.
                _logger.LogCritical(
                    "Order {OrderId} was cancelled and refunded but shipment {ShipmentId} ({TrackingNumber}, {Courier}) " +
                    "is already {Status}. Request a courier intercept/return.",
                    orderId, shipment.Id, shipment.TrackingNumber, shipment.CourierProvider, shipment.Status);
                return Result.Failure(new Error(
                    "Shipping.CannotCancel", $"Shipment is already {shipment.Status}."));
        }

        var adapter = _courierAdapters.GetValueOrDefault(shipment.CourierProvider);
        var voided = false;
        try
        {
            voided = adapter is not null
                && await adapter.CancelLabelAsync(shipment.TrackingNumber, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Courier {Courier} failed to void label {TrackingNumber} for cancelled Order {OrderId}.",
                shipment.CourierProvider, shipment.TrackingNumber, orderId);
        }

        if (!voided)
        {
            // Still stop the parcel on our side; ops must void the booking by hand.
            _logger.LogCritical(
                "Courier label {TrackingNumber} ({Courier}) for cancelled Order {OrderId} could not be voided automatically. " +
                "Void it in the courier portal.",
                shipment.TrackingNumber, shipment.CourierProvider, orderId);
        }

        shipment.Cancel(reason);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogWarning(
            "Shipment {ShipmentId} for Order {OrderId} cancelled ({Reason}). Courier label voided: {Voided}.",
            shipment.Id, orderId, reason, voided);

        return Result.Success();
    }

    public async Task<int> ErasePersonalDataAsync(
        IReadOnlyCollection<Guid> orderIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(orderIds);

        var erased = 0;
        foreach (var orderId in orderIds.Distinct())
        {
            var shipment = await _shipmentRepository.GetByOrderIdAsync(orderId, cancellationToken);
            if (shipment is null)
                continue;

            shipment.ErasePersonalData();
            erased++;
        }

        if (erased > 0)
            await _unitOfWork.SaveChangesAsync(cancellationToken);

        return erased;
    }

    private async Task<Result<ShippingLabelDto>> RebookAsync(
        Shipment shipment,
        string? preferredCourier,
        CancellationToken cancellationToken)
    {
        var adapter = SelectCourier(preferredCourier);
        if (adapter is null)
            return CourierNotAvailable(preferredCourier);

        try
        {
            var label = await adapter.CreateLabelAsync(
                shipment.ShippingAddress, shipment.WeightKg, shipment.Dimensions, cancellationToken);

            shipment.Rebook(label.TrackingNumber, adapter.CourierName, label.EstimatedDeliveryDate);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Shipment {ShipmentId} for Order {OrderId} rebooked with tracking {TrackingNumber}",
                shipment.Id, shipment.OrderId, label.TrackingNumber);

            return ToLabelDto(shipment.Id, adapter, label);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to rebook shipment {ShipmentId} for Order {OrderId}", shipment.Id, shipment.OrderId);
            return LabelCreationFailed(ex);
        }
    }

    public async Task<ShipmentDeliveredIntegrationEvent?> RefreshTrackingAsync(
        Guid shipmentId,
        CancellationToken cancellationToken = default)
    {
        var shipment = await _shipmentRepository.GetByIdAsync(shipmentId, cancellationToken);
        if (shipment is null
            || shipment.Status is not (ShipmentStatus.LabelCreated or ShipmentStatus.InTransit))
            return null;

        var adapter = _courierAdapters.GetValueOrDefault(shipment.CourierProvider);
        if (adapter is null)
        {
            _logger.LogWarning(
                "No courier adapter '{Courier}' for shipment {ShipmentId}; cannot track it.",
                shipment.CourierProvider, shipment.Id);
            return null;
        }

        var status = await adapter.GetTrackingStatusAsync(shipment.TrackingNumber, cancellationToken);

        var inTransit = status.Status == CourierTrackingCodes.InTransit;
        if (status.Status == CourierTrackingCodes.Exception)
        {
            _logger.LogWarning(
                "Courier reports an exception for shipment {ShipmentId} ({TrackingNumber}): {Description}",
                shipment.Id, shipment.TrackingNumber, status.StatusDescription);
        }

        // Not saved here: the handler pipeline saves it together with the event returned below.
        // Saving first would lose the event if the process stopped in between, because a repeat
        // skips a shipment that is already delivered.
        var delivered = shipment.ApplyTrackingUpdate(inTransit, status.IsDelivered);

        if (!delivered)
            return null;

        _logger.LogInformation(
            "Shipment {ShipmentId} for Order {OrderId} delivered ({TrackingNumber}).",
            shipment.Id, shipment.OrderId, shipment.TrackingNumber);

        return new ShipmentDeliveredIntegrationEvent(
            shipment.OrderId,
            shipment.Id,
            shipment.TrackingNumber,
            shipment.DeliveredAt ?? DateTime.UtcNow);
    }

    private ICourierAdapter? SelectCourier(string? preferredCourier)
    {
        if (!string.IsNullOrWhiteSpace(preferredCourier))
        {
            return _courierAdapters.GetValueOrDefault(preferredCourier);
        }

        return _courierAdapters.GetValueOrDefault(_defaultCourier)
            ?? _courierAdapters.Values.FirstOrDefault();
    }

    private static ShippingLabelDto ToLabelDto(Guid shipmentId, ICourierAdapter adapter, CourierLabelResult label) => new(
        shipmentId,
        label.TrackingNumber,
        adapter.CourierName,
        label.LabelUrl,
        label.ShippingCost,
        label.EstimatedDeliveryDate);

    private static Result<ShippingLabelDto> CourierNotAvailable(string? courier) =>
        Result.Failure<ShippingLabelDto>(
            new Error("Shipping.CourierNotAvailable", $"Courier '{courier}' not available"));

    private static Result<ShippingLabelDto> LabelCreationFailed(Exception exception) =>
        Result.Failure<ShippingLabelDto>(
            new Error("Shipping.LabelCreationFailed", $"Failed to create shipping label: {exception.Message}"));
}
