using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Shipping.Application.Adapters;
using NetCommerce.Shipping.Domain;

namespace NetCommerce.Shipping.Infrastructure.Adapters;

/// <summary>
///     Thin client for DHL Express (MyDHL API, <c>POST /shipments</c>) and the
///     DHL Shipment Tracking unified API (<c>GET /track/shipments</c>).
///     JSON is built with <see cref="JsonNode"/> so the client stays
///     trim/AOT-safe without reflection serialization.
/// </summary>
public sealed class DhlApiClient
{
    public const string HttpClientName = "courier-dhl";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly CourierOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DhlApiClient> _logger;

    public DhlApiClient(
        IHttpClientFactory httpClientFactory,
        IOptions<CourierOptions> options,
        ILogger<DhlApiClient> logger,
        TimeProvider? timeProvider = null)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<CourierLabelResult> CreateShipmentAsync(
        Address receiver,
        decimal weightKg,
        ShipmentDimensions dimensions,
        CancellationToken cancellationToken)
    {
        var dhl = _options.Dhl;
        if (!dhl.IsConfigured || !_options.Shipper.IsConfigured)
            throw new InvalidOperationException(
                "DHL is not configured: set Couriers:Dhl:ApiKey, ApiSecret, AccountNumber and Couriers:Shipper.");

        var payload = BuildShipmentRequest(receiver, weightKg, dimensions, _timeProvider.GetUtcNow());

        using var request = new HttpRequestMessage(HttpMethod.Post, Combine(dhl.ApiUrl, "shipments"))
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{dhl.ApiKey}:{dhl.ApiSecret}")));

        var client = _httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var detail = TryReadProblem(body);
            _logger.LogError("DHL rejected the shipment ({Status}): {Detail}", (int)response.StatusCode, detail);
            throw new InvalidOperationException($"DHL rejected the shipment ({(int)response.StatusCode}): {detail}");
        }

        return ParseShipmentResponse(body);
    }

    public async Task<CourierTrackingStatus> GetTrackingAsync(string trackingNumber, CancellationToken cancellationToken)
    {
        var dhl = _options.Dhl;
        if (string.IsNullOrWhiteSpace(dhl.TrackingApiKey))
            throw new InvalidOperationException("DHL tracking is not configured: set Couriers:Dhl:TrackingApiKey.");

        var url = Combine(dhl.TrackingApiUrl, $"shipments?trackingNumber={Uri.EscapeDataString(trackingNumber)}&service=express");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("DHL-API-Key", dhl.TrackingApiKey);

        var client = _httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"DHL tracking failed ({(int)response.StatusCode}): {TryReadProblem(body)}");

        return ParseTrackingResponse(trackingNumber, body);
    }

    internal JsonObject BuildShipmentRequest(Address receiver, decimal weightKg, ShipmentDimensions dimensions, DateTimeOffset now)
    {
        var shipper = _options.Shipper;

        // MyDHL wants local planned time with a GMT offset, e.g.
        // "2026-12-21T10:00:00 GMT+00:00". Ship the next working hour.
        var planned = now.AddHours(1);
        var plannedText = planned.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + " GMT+00:00";
        var domestic = string.Equals(shipper.Country, receiver.Country, StringComparison.OrdinalIgnoreCase);

        return new JsonObject
        {
            ["plannedShippingDateAndTime"] = plannedText,
            ["pickup"] = new JsonObject { ["isRequested"] = false },
            ["productCode"] = domestic ? "N" : _options.Dhl.ProductCode,
            ["accounts"] = new JsonArray(new JsonObject
            {
                ["typeCode"] = "shipper",
                ["number"] = _options.Dhl.AccountNumber
            }),
            ["outputImageProperties"] = new JsonObject
            {
                ["encodingFormat"] = "pdf",
                ["imageOptions"] = new JsonArray(new JsonObject
                {
                    ["typeCode"] = "label",
                    ["templateName"] = "ECOM26_84_001"
                })
            },
            ["customerDetails"] = new JsonObject
            {
                ["shipperDetails"] = Party(
                    shipper.Street, shipper.City, shipper.State, shipper.PostalCode, shipper.Country,
                    shipper.CompanyName, string.IsNullOrWhiteSpace(shipper.ContactName) ? shipper.CompanyName : shipper.ContactName,
                    shipper.Phone, shipper.Email),
                ["receiverDetails"] = Party(
                    receiver.Street, receiver.City, receiver.State, receiver.PostalCode, receiver.Country,
                    receiver.RecipientName, receiver.RecipientName, receiver.Phone, null)
            },
            ["content"] = new JsonObject
            {
                ["packages"] = new JsonArray(new JsonObject
                {
                    ["weight"] = Math.Max(0.1m, Math.Round(weightKg, 3)),
                    ["dimensions"] = new JsonObject
                    {
                        ["length"] = Math.Max(1m, Math.Round(dimensions.LengthCm, 1)),
                        ["width"] = Math.Max(1m, Math.Round(dimensions.WidthCm, 1)),
                        ["height"] = Math.Max(1m, Math.Round(dimensions.HeightCm, 1))
                    }
                }),
                ["isCustomsDeclarable"] = false,
                ["description"] = "Merchandise",
                ["incoterm"] = "DAP",
                ["unitOfMeasurement"] = "metric"
            }
        };
    }

    private static JsonObject Party(
        string street, string city, string? state, string? postalCode, string country,
        string companyName, string fullName, string phone, string? email)
    {
        var address = new JsonObject
        {
            ["addressLine1"] = Truncate(street, 45),
            ["cityName"] = Truncate(city, 45),
            ["countryCode"] = country.Trim().ToUpperInvariant()
        };
        if (!string.IsNullOrWhiteSpace(postalCode)) address["postalCode"] = postalCode.Trim();
        if (!string.IsNullOrWhiteSpace(state)) address["provinceCode"] = Truncate(state, 35);

        var contact = new JsonObject
        {
            ["companyName"] = Truncate(companyName, 100),
            ["fullName"] = Truncate(fullName, 255),
            ["phone"] = Truncate(string.IsNullOrWhiteSpace(phone) ? "0000000" : phone, 70)
        };
        if (!string.IsNullOrWhiteSpace(email)) contact["email"] = email;

        return new JsonObject { ["postalAddress"] = address, ["contactInformation"] = contact };
    }

    internal static CourierLabelResult ParseShipmentResponse(string body)
    {
        var root = JsonNode.Parse(body) ?? throw new InvalidOperationException("DHL returned an empty response.");
        var trackingNumber = root["shipmentTrackingNumber"]?.GetValue<string>()
            ?? throw new InvalidOperationException("DHL response has no shipmentTrackingNumber.");

        decimal cost = 0m;
        string currency = "EUR";
        if (root["shipmentCharges"] is JsonArray charges && charges.Count > 0)
        {
            cost = charges[0]?["price"]?.GetValue<decimal>() ?? 0m;
            currency = charges[0]?["priceCurrency"]?.GetValue<string>() ?? currency;
        }

        DateTime? eta = null;
        var etaText = root["estimatedDeliveryDate"]?["estimatedDeliveryDate"]?.GetValue<string>();
        if (DateTime.TryParse(etaText, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
            eta = parsed;

        // The label is returned inline as base64 PDF (no hosted URL).
        var labelBase64 = root["documents"] is JsonArray docs && docs.Count > 0
            ? docs[0]?["content"]?.GetValue<string>()
            : null;
        var labelUrl = string.IsNullOrEmpty(labelBase64) ? string.Empty : $"data:application/pdf;base64,{labelBase64}";

        return new CourierLabelResult(trackingNumber, labelUrl, cost, currency, eta);
    }

    internal static CourierTrackingStatus ParseTrackingResponse(string trackingNumber, string body)
    {
        var root = JsonNode.Parse(body);
        var status = root?["shipments"] is JsonArray shipments && shipments.Count > 0
            ? shipments[0]?["status"]
            : null;

        // Unified tracking statusCode: pre-transit | transit | delivered | failure | unknown
        var code = status?["statusCode"]?.GetValue<string>() ?? "unknown";
        var description = status?["description"]?.GetValue<string>()
            ?? status?["status"]?.GetValue<string>()
            ?? code;
        var timestampText = status?["timestamp"]?.GetValue<string>();
        var timestamp = DateTime.TryParse(timestampText, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var ts)
            ? ts
            : DateTime.UtcNow;

        return new CourierTrackingStatus(
            trackingNumber,
            code switch
            {
                "delivered" => CourierTrackingCodes.Delivered,
                "transit" => CourierTrackingCodes.InTransit,
                "pre-transit" => CourierTrackingCodes.LabelCreated,
                "failure" => CourierTrackingCodes.Exception,
                _ => CourierTrackingCodes.Unknown
            },
            description,
            timestamp,
            IsDelivered: code == "delivered");
    }

    private static string TryReadProblem(string body)
    {
        try
        {
            var node = JsonNode.Parse(body);
            return node?["detail"]?.GetValue<string>()
                ?? node?["title"]?.GetValue<string>()
                ?? Truncate(body, 300);
        }
        catch (System.Text.Json.JsonException)
        {
            return Truncate(body, 300);
        }
    }

    private static string Combine(string baseUrl, string path) =>
        baseUrl.EndsWith('/') ? baseUrl + path : baseUrl + "/" + path;

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value.Trim() : value[..max].Trim();
}
