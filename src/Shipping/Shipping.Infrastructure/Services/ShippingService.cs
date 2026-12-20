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

    public ShippingService(
        IEnumerable<ICourierAdapter> courierAdapters,
        IShipmentRepository shipmentRepository,
        [Microsoft.Extensions.DependencyInjection.FromKeyedServices("ShippingDbContext")] IUnitOfWork unitOfWork,
        ILogger<ShippingService> logger)
    {
        _courierAdapters = courierAdapters.ToDictionary(a => a.CourierName, StringComparer.OrdinalIgnoreCase);
        _shipmentRepository = shipmentRepository;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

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
        if (existingShipment is not null)
        {
            _logger.LogInformation(
                "Shipment {ShipmentId} already exists for Order {OrderId}; returning it without calling the courier",
                existingShipment.Id, orderId);

            return Result<ShippingLabelDto>.Success(new ShippingLabelDto(
                existingShipment.Id,
                existingShipment.TrackingNumber,
                existingShipment.CourierProvider,
                string.Empty,
                0m,
                existingShipment.EstimatedDeliveryDate));
        }

        // Select courier adapter
        var adapter = SelectCourier(preferredCourier);
        if (adapter == null)
        {
            return Result.Failure<ShippingLabelDto>(
                new Error("Shipping.CourierNotAvailable", $"Courier '{preferredCourier}' not available"));
        }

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

            return Result<ShippingLabelDto>.Success(new ShippingLabelDto(
                shipment.Id,
                labelResult.TrackingNumber,
                adapter.CourierName,
                labelResult.LabelUrl,
                labelResult.ShippingCost,
                labelResult.EstimatedDeliveryDate));
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to create shipping label for Order {OrderId} with courier {Courier}",
                orderId,
                adapter.CourierName);

            return Result.Failure<ShippingLabelDto>(
                new Error("Shipping.LabelCreationFailed", $"Failed to create shipping label: {ex.Message}"));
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

    private ICourierAdapter? SelectCourier(string? preferredCourier)
    {
        if (!string.IsNullOrWhiteSpace(preferredCourier))
        {
            return _courierAdapters.GetValueOrDefault(preferredCourier);
        }

        // Default to first available courier (in production, use smart routing)
        return _courierAdapters.Values.FirstOrDefault();
    }
}
