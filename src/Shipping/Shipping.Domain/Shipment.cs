using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Shipping.Domain;

/// <summary>
///     Shipment aggregate root - manages the physical delivery process.
///     Tracks the lifecycle from label creation to final delivery.
/// </summary>
public sealed class Shipment : AggregateRoot<Guid>
{
    private Shipment()
    {
    }

    /// <summary>
    ///     The Order this shipment belongs to.
    /// </summary>
    public Guid OrderId { get; private set; }

    /// <summary>
    ///     Tracking number from the courier (DHL, FedEx, etc.).
    /// </summary>
    public string TrackingNumber { get; private set; } = string.Empty;

    /// <summary>
    ///     Courier provider handling this shipment.
    /// </summary>
    public string CourierProvider { get; private set; } = string.Empty;

    /// <summary>
    ///     Package weight in kilograms.
    /// </summary>
    public decimal WeightKg { get; private set; }

    /// <summary>
    ///     Package dimensions in centimeters.
    /// </summary>
    public ShipmentDimensions Dimensions { get; private set; } = default!;

    /// <summary>
    ///     Current status of the shipment.
    /// </summary>
    public ShipmentStatus Status { get; private set; }

    /// <summary>
    ///     Shipping address.
    /// </summary>
    public Address ShippingAddress { get; private set; } = default!;

    /// <summary>
    ///     When the shipment label was created.
    /// </summary>
    public DateTime CreatedAt { get; private set; }

    /// <summary>
    ///     When the shipment was picked up by courier.
    /// </summary>
    public DateTime? PickedUpAt { get; private set; }

    /// <summary>
    ///     When the shipment was delivered.
    /// </summary>
    public DateTime? DeliveredAt { get; private set; }

    /// <summary>
    ///     Estimated delivery date provided by courier.
    /// </summary>
    public DateTime? EstimatedDeliveryDate { get; private set; }

    /// <summary>
    ///     Failure reason if shipment failed.
    /// </summary>
    public string? FailureReason { get; private set; }

    public static Shipment Create(
        Guid orderId,
        string trackingNumber,
        string courierProvider,
        Address shippingAddress,
        decimal weightKg,
        ShipmentDimensions dimensions,
        DateTime? estimatedDeliveryDate = null)
    {
        var shipment = new Shipment
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            TrackingNumber = trackingNumber,
            CourierProvider = courierProvider,
            ShippingAddress = shippingAddress,
            WeightKg = weightKg,
            Dimensions = dimensions,
            Status = ShipmentStatus.LabelCreated,
            CreatedAt = DateTime.UtcNow,
            EstimatedDeliveryDate = estimatedDeliveryDate
        };

        shipment.RaiseDomainEvent(new ShipmentCreatedDomainEvent(
            shipment.Id,
            orderId,
            trackingNumber,
            courierProvider));

        return shipment;
    }

    /// <summary>
    ///     Erases the recipient's name, street and phone (right to erasure).
    ///     Country, city, state and postal code stay for customs and tax
    ///     records. Idempotent.
    /// </summary>
    public void ErasePersonalData()
    {
        ShippingAddress = ShippingAddress with
        {
            RecipientName = RedactedValue,
            Street = RedactedValue,
            Phone = string.Empty
        };
    }

    /// <summary>Placeholder written over erased personal fields.</summary>
    public const string RedactedValue = "[erased]";

    public void MarkPickedUp()
    {
        if (Status != ShipmentStatus.LabelCreated)
            throw new InvalidOperationException($"Cannot mark as picked up from status {Status}");

        Status = ShipmentStatus.InTransit;
        PickedUpAt = DateTime.UtcNow;

        RaiseDomainEvent(new ShipmentPickedUpDomainEvent(Id, OrderId));
    }

    public void MarkDelivered()
    {
        if (Status != ShipmentStatus.InTransit)
            throw new InvalidOperationException($"Cannot mark as delivered from status {Status}");

        Status = ShipmentStatus.Delivered;
        DeliveredAt = DateTime.UtcNow;

        RaiseDomainEvent(new ShipmentDeliveredDomainEvent(Id, OrderId, TrackingNumber));
    }

    public void MarkFailed(string reason)
    {
        // Delivered is terminal success and Failed is terminal failure:
        // failing a delivered parcel (or re-failing a failed one) would
        // rewrite history and re-raise ShipmentFailed for downstream
        // compensation. Other transitions (MarkPickedUp/MarkDelivered)
        // already guard their source states the same way.
        if (Status is ShipmentStatus.Delivered or ShipmentStatus.Failed)
            throw new InvalidOperationException($"Cannot mark as failed from status {Status}");

        Status = ShipmentStatus.Failed;
        FailureReason = reason;

        RaiseDomainEvent(new ShipmentFailedDomainEvent(Id, OrderId, reason));
    }

    /// <summary>
    ///     Voids the shipment before the courier picks it up. Only a label that
    ///     has not left the warehouse can be cancelled; a parcel in transit
    ///     needs a courier intercept/return instead.
    /// </summary>
    public void Cancel(string reason)
    {
        if (Status != ShipmentStatus.LabelCreated)
            throw new InvalidOperationException($"Cannot cancel shipment from status {Status}");

        Status = ShipmentStatus.Cancelled;
        FailureReason = reason;
    }

    /// <summary>
    ///     Books a new label for a shipment that was cancelled before pickup
    ///     (e.g. held for a payment dispute that the shop then won).
    /// </summary>
    public void Rebook(string trackingNumber, string courierProvider, DateTime? estimatedDeliveryDate)
    {
        if (Status != ShipmentStatus.Cancelled)
            throw new InvalidOperationException($"Only a cancelled shipment can be rebooked, not {Status}.");

        TrackingNumber = trackingNumber;
        CourierProvider = courierProvider;
        EstimatedDeliveryDate = estimatedDeliveryDate;
        FailureReason = null;
        Status = ShipmentStatus.LabelCreated;
        CreatedAt = DateTime.UtcNow;

        RaiseDomainEvent(new ShipmentCreatedDomainEvent(Id, OrderId, trackingNumber, courierProvider));
    }

    /// <summary>
    ///     Applies a courier tracking update. A delivery scan seen while the
    ///     shipment is still LabelCreated (the pickup scan was missed between
    ///     polls) passes through InTransit first.
    /// </summary>
    /// <returns>True when the shipment became Delivered with this update.</returns>
    public bool ApplyTrackingUpdate(bool inTransit, bool delivered)
    {
        if (Status is ShipmentStatus.Delivered or ShipmentStatus.Cancelled or ShipmentStatus.Failed)
            return false;

        if ((inTransit || delivered) && Status == ShipmentStatus.LabelCreated)
            MarkPickedUp();

        if (delivered && Status == ShipmentStatus.InTransit)
        {
            MarkDelivered();
            return true;
        }

        return false;
    }

    public void UpdateEstimatedDelivery(DateTime newEstimate)
    {
        EstimatedDeliveryDate = newEstimate;
    }
}

/// <summary>
///     Shipment status.
/// </summary>
public enum ShipmentStatus
{
    LabelCreated = 0,
    InTransit = 1,
    Delivered = 2,
    Failed = 3,

    /// <summary>Label voided before pickup because the order was cancelled.</summary>
    Cancelled = 4
}

/// <summary>
///     Package dimensions value object.
/// </summary>
public sealed record ShipmentDimensions(
    decimal LengthCm,
    decimal WidthCm,
    decimal HeightCm)
{
    public decimal VolumeCubicCm => LengthCm * WidthCm * HeightCm;
}

/// <summary>
///     Address value object for shipping.
/// </summary>
public sealed record Address(
    string RecipientName,
    string Street,
    string City,
    string State,
    string Country,
    string PostalCode,
    string Phone);
