using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Shipping.Application.Adapters;
using NetCommerce.Shipping.Domain;

namespace NetCommerce.Shipping.Infrastructure.Adapters;

/// <summary>
///     Configuration options for courier integrations.
///     In production, load from Azure Key Vault or environment variables.
/// </summary>
public sealed class CourierOptions
{
    public const string SectionName = "Couriers";

    public DhlOptions Dhl { get; set; } = new();
    public FedExOptions FedEx { get; set; } = new();

    /// <summary>
    ///     The sender printed on every label (the warehouse). Required in real mode.
    /// </summary>
    public ShipperOptions Shipper { get; set; } = new();

    /// <summary>
    ///     Courier used for new labels ("DHL" or "FedEx").
    /// </summary>
    public string DefaultCourier { get; set; } = "DHL";

    /// <summary>
    ///     When true, no courier is called: an admin ships each paid order and types in its
    ///     tracking number. The other courier settings are then ignored.
    /// </summary>
    public bool ManualShipping { get; set; }

    /// <summary>
    ///     When true, use mock responses instead of real API calls.
    ///     Useful for development and testing.
    ///     MUST be false in Production unless <see cref="AllowMockInProduction"/>
    ///     is explicitly enabled (mock labels carry fake tracking numbers).
    /// </summary>
    public bool UseMockMode { get; set; } = true;

    /// <summary>
    ///     Explicit acknowledgment that mock courier responses are acceptable in
    ///     Production (e.g. no courier contract yet). Without this, booting
    ///     Production-like environments with <see cref="UseMockMode"/> fails fast.
    /// </summary>
    public bool AllowMockInProduction { get; set; }

    /// <summary>
    ///     How often the tracking job polls couriers for shipments on the way.
    /// </summary>
    public int TrackingPollMinutes { get; set; } = 30;
}

/// <summary>
///     DHL Express (MyDHL API) for labels and the DHL Shipment Tracking
///     (unified) API for status. Credentials come from the DHL developer
///     portal: an Express API key/secret pair and a tracking API key.
/// </summary>
public sealed class DhlOptions
{
    /// <summary>MyDHL API base. Test: https://express.api.dhl.com/mydhlapi/test/</summary>
    public string ApiUrl { get; set; } = "https://express.api.dhl.com/mydhlapi/";

    /// <summary>MyDHL API username (key).</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>MyDHL API password (secret).</summary>
    public string ApiSecret { get; set; } = string.Empty;

    /// <summary>DHL Express shipper account number billed for labels.</summary>
    public string AccountNumber { get; set; } = string.Empty;

    /// <summary>Global product code (P = Express Worldwide, N = domestic express).</summary>
    public string ProductCode { get; set; } = "P";

    public string TrackingApiUrl { get; set; } = "https://api-eu.dhl.com/track/";

    /// <summary>Key for the DHL Shipment Tracking (unified) API.</summary>
    public string TrackingApiKey { get; set; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ApiKey)
        && !string.IsNullOrWhiteSpace(ApiSecret)
        && !string.IsNullOrWhiteSpace(AccountNumber);
}

/// <summary>
///     FedEx REST APIs (OAuth client credentials, Ship v1, Track v1).
///     Sandbox: https://apis-sandbox.fedex.com/
/// </summary>
public sealed class FedExOptions
{
    public string ApiUrl { get; set; } = "https://apis.fedex.com/";
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string AccountNumber { get; set; } = string.Empty;

    /// <summary>Service for labels, e.g. FEDEX_INTERNATIONAL_PRIORITY or FEDEX_GROUND.</summary>
    public string ServiceType { get; set; } = "FEDEX_INTERNATIONAL_PRIORITY";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(AccountNumber);
}

/// <summary>
///     Sender (warehouse) address and contact printed on labels.
/// </summary>
public sealed class ShipperOptions
{
    public string CompanyName { get; set; } = string.Empty;
    public string ContactName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Street { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string PostalCode { get; set; } = string.Empty;

    /// <summary>ISO 3166-1 alpha-2, e.g. GE.</summary>
    public string Country { get; set; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(CompanyName)
        && !string.IsNullOrWhiteSpace(Phone)
        && !string.IsNullOrWhiteSpace(Street)
        && !string.IsNullOrWhiteSpace(City)
        && !string.IsNullOrWhiteSpace(Country);
}

/// <summary>
///     DHL courier adapter: mock mode for development, MyDHL API otherwise.
/// </summary>
public sealed class DhlCourierAdapter : ICourierAdapter
{
    private readonly CourierOptions _options;
    private readonly DhlApiClient _api;
    private readonly ILogger<DhlCourierAdapter> _logger;

    public DhlCourierAdapter(
        IOptions<CourierOptions> options,
        DhlApiClient api,
        ILogger<DhlCourierAdapter> logger)
    {
        _options = options.Value;
        _api = api;
        _logger = logger;
    }

    public string CourierName => "DHL";

    public async Task<CourierLabelResult> CreateLabelAsync(
        Address shippingAddress,
        decimal weightKg,
        ShipmentDimensions dimensions,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Creating DHL shipping label for {City}, {Country}. MockMode: {MockMode}",
            shippingAddress.City,
            shippingAddress.Country,
            _options.UseMockMode);

        if (_options.UseMockMode)
            return await CreateMockLabelAsync(shippingAddress, weightKg, cancellationToken);

        return await _api.CreateShipmentAsync(shippingAddress, weightKg, dimensions, cancellationToken);
    }

    private static async Task<CourierLabelResult> CreateMockLabelAsync(
        Address shippingAddress,
        decimal weightKg,
        CancellationToken cancellationToken)
    {
        await Task.Delay(100, cancellationToken);

        var trackingNumber = $"DHL{Guid.NewGuid():N}"[..16].ToUpperInvariant();

        return new CourierLabelResult(
            TrackingNumber: trackingNumber,
            LabelUrl: $"https://mock.dhl.example.com/labels/{trackingNumber}.pdf",
            ShippingCost: 10.0m + weightKg * 2.5m + (shippingAddress.Country != "US" ? 15.0m : 0m),
            Currency: "USD",
            EstimatedDeliveryDate: DateTime.UtcNow.AddDays(3));
    }

    public async Task<bool> CancelLabelAsync(
        string trackingNumber,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Cancelling DHL label {TrackingNumber}. MockMode: {MockMode}",
            trackingNumber, _options.UseMockMode);

        if (_options.UseMockMode)
        {
            await Task.Delay(50, cancellationToken);
            return true;
        }

        // MyDHL has no "void shipment" operation: an Express label that is
        // never handed over is not billed. Pickups are booked separately and
        // this integration requests none (pickup.isRequested=false), so there
        // is nothing to cancel at DHL. The shipment is cancelled on our side.
        _logger.LogInformation(
            "DHL label {TrackingNumber} voided locally; unused MyDHL labels are not charged.",
            trackingNumber);
        return true;
    }

    public async Task<CourierTrackingStatus> GetTrackingStatusAsync(
        string trackingNumber,
        CancellationToken cancellationToken = default)
    {
        if (_options.UseMockMode)
        {
            await Task.Delay(50, cancellationToken);
            return new CourierTrackingStatus(
                TrackingNumber: trackingNumber,
                Status: "IN_TRANSIT",
                StatusDescription: "Package is in transit to destination (mock)",
                LastUpdated: DateTime.UtcNow,
                IsDelivered: false);
        }

        return await _api.GetTrackingAsync(trackingNumber, cancellationToken);
    }
}

/// <summary>
///     FedEx courier adapter: mock mode for development, FedEx REST otherwise.
/// </summary>
public sealed class FedExCourierAdapter : ICourierAdapter
{
    private readonly CourierOptions _options;
    private readonly FedExApiClient _api;
    private readonly ILogger<FedExCourierAdapter> _logger;

    public FedExCourierAdapter(
        IOptions<CourierOptions> options,
        FedExApiClient api,
        ILogger<FedExCourierAdapter> logger)
    {
        _options = options.Value;
        _api = api;
        _logger = logger;
    }

    public string CourierName => "FedEx";

    public async Task<CourierLabelResult> CreateLabelAsync(
        Address shippingAddress,
        decimal weightKg,
        ShipmentDimensions dimensions,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Creating FedEx shipping label for {City}, {Country}. MockMode: {MockMode}",
            shippingAddress.City,
            shippingAddress.Country,
            _options.UseMockMode);

        if (!_options.UseMockMode)
            return await _api.CreateShipmentAsync(shippingAddress, weightKg, dimensions, cancellationToken);

        await Task.Delay(100, cancellationToken);

        var trackingNumber = $"FDX{Guid.NewGuid():N}"[..16].ToUpperInvariant();

        return new CourierLabelResult(
            TrackingNumber: trackingNumber,
            LabelUrl: $"https://mock.fedex.example.com/labels/{trackingNumber}.pdf",
            ShippingCost: weightKg * 3.0m + 12.0m,
            Currency: "USD",
            EstimatedDeliveryDate: DateTime.UtcNow.AddDays(2));
    }

    public async Task<bool> CancelLabelAsync(
        string trackingNumber,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Cancelling FedEx label {TrackingNumber}. MockMode: {MockMode}",
            trackingNumber, _options.UseMockMode);

        if (_options.UseMockMode)
        {
            await Task.Delay(50, cancellationToken);
            return true;
        }

        return await _api.CancelShipmentAsync(trackingNumber, cancellationToken);
    }

    public async Task<CourierTrackingStatus> GetTrackingStatusAsync(
        string trackingNumber,
        CancellationToken cancellationToken = default)
    {
        if (_options.UseMockMode)
        {
            await Task.Delay(50, cancellationToken);
            return new CourierTrackingStatus(
                TrackingNumber: trackingNumber,
                Status: "IN_TRANSIT",
                StatusDescription: "In transit (mock)",
                LastUpdated: DateTime.UtcNow,
                IsDelivered: false);
        }

        return await _api.GetTrackingAsync(trackingNumber, cancellationToken);
    }
}
