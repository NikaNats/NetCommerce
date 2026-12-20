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
///     Thin client for the FedEx REST APIs: OAuth (<c>/oauth/token</c>),
///     Ship (<c>/ship/v1/shipments</c>, <c>/ship/v1/shipments/cancel</c>) and
///     Track (<c>/track/v1/trackingnumbers</c>). Tokens are cached until a
///     minute before they expire.
/// </summary>
public sealed class FedExApiClient : IDisposable
{
    public const string HttpClientName = "courier-fedex";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly CourierOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FedExApiClient> _logger;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _token;
    private DateTimeOffset _tokenExpiresAt;

    public FedExApiClient(
        IHttpClientFactory httpClientFactory,
        IOptions<CourierOptions> options,
        ILogger<FedExApiClient> logger,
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
        if (!_options.FedEx.IsConfigured || !_options.Shipper.IsConfigured)
            throw new InvalidOperationException(
                "FedEx is not configured: set Couriers:FedEx:ClientId, ClientSecret, AccountNumber and Couriers:Shipper.");

        var payload = BuildShipmentRequest(receiver, weightKg, dimensions, _timeProvider.GetUtcNow());
        var body = await SendAsync(HttpMethod.Post, "ship/v1/shipments", payload, cancellationToken);
        return ParseShipmentResponse(body);
    }

    public async Task<bool> CancelShipmentAsync(string trackingNumber, CancellationToken cancellationToken)
    {
        var payload = new JsonObject
        {
            ["accountNumber"] = new JsonObject { ["value"] = _options.FedEx.AccountNumber },
            ["trackingNumber"] = trackingNumber,
            ["deletionControl"] = "DELETE_ALL_PACKAGES"
        };

        var body = await SendAsync(HttpMethod.Put, "ship/v1/shipments/cancel", payload, cancellationToken);
        var cancelled = JsonNode.Parse(body)?["output"]?["cancelledShipment"]?.GetValue<bool>() ?? false;
        if (!cancelled)
            _logger.LogWarning("FedEx did not confirm cancellation of {TrackingNumber}.", trackingNumber);
        return cancelled;
    }

    public async Task<CourierTrackingStatus> GetTrackingAsync(string trackingNumber, CancellationToken cancellationToken)
    {
        var payload = new JsonObject
        {
            ["includeDetailedScans"] = false,
            ["trackingInfo"] = new JsonArray(new JsonObject
            {
                ["trackingNumberInfo"] = new JsonObject { ["trackingNumber"] = trackingNumber }
            })
        };

        var body = await SendAsync(HttpMethod.Post, "track/v1/trackingnumbers", payload, cancellationToken);
        return ParseTrackingResponse(trackingNumber, body);
    }

    internal JsonObject BuildShipmentRequest(Address receiver, decimal weightKg, ShipmentDimensions dimensions, DateTimeOffset now)
    {
        var shipper = _options.Shipper;
        return new JsonObject
        {
            ["labelResponseOptions"] = "URL_ONLY",
            ["accountNumber"] = new JsonObject { ["value"] = _options.FedEx.AccountNumber },
            ["requestedShipment"] = new JsonObject
            {
                ["shipDatestamp"] = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["serviceType"] = _options.FedEx.ServiceType,
                ["packagingType"] = "YOUR_PACKAGING",
                ["pickupType"] = "USE_SCHEDULED_PICKUP",
                ["shipper"] = Party(
                    string.IsNullOrWhiteSpace(shipper.ContactName) ? shipper.CompanyName : shipper.ContactName,
                    shipper.CompanyName, shipper.Phone,
                    shipper.Street, shipper.City, shipper.State, shipper.PostalCode, shipper.Country),
                ["recipients"] = new JsonArray(Party(
                    receiver.RecipientName, null, receiver.Phone,
                    receiver.Street, receiver.City, receiver.State, receiver.PostalCode, receiver.Country)),
                ["shippingChargesPayment"] = new JsonObject { ["paymentType"] = "SENDER" },
                ["labelSpecification"] = new JsonObject
                {
                    ["imageType"] = "PDF",
                    ["labelStockType"] = "PAPER_85X11_TOP_HALF_LABEL"
                },
                ["requestedPackageLineItems"] = new JsonArray(new JsonObject
                {
                    ["weight"] = new JsonObject
                    {
                        ["units"] = "KG",
                        ["value"] = Math.Max(0.1m, Math.Round(weightKg, 2))
                    },
                    ["dimensions"] = new JsonObject
                    {
                        ["length"] = (int)Math.Max(1, Math.Ceiling(dimensions.LengthCm)),
                        ["width"] = (int)Math.Max(1, Math.Ceiling(dimensions.WidthCm)),
                        ["height"] = (int)Math.Max(1, Math.Ceiling(dimensions.HeightCm)),
                        ["units"] = "CM"
                    }
                })
            }
        };
    }

    private static JsonObject Party(
        string personName, string? companyName, string phone,
        string street, string city, string? state, string? postalCode, string country)
    {
        var contact = new JsonObject
        {
            ["personName"] = personName,
            ["phoneNumber"] = string.IsNullOrWhiteSpace(phone) ? "0000000000" : phone
        };
        if (!string.IsNullOrWhiteSpace(companyName)) contact["companyName"] = companyName;

        var address = new JsonObject
        {
            ["streetLines"] = new JsonArray(street),
            ["city"] = city,
            ["countryCode"] = country.Trim().ToUpperInvariant()
        };
        if (!string.IsNullOrWhiteSpace(state) && state.Trim().Length <= 2)
            address["stateOrProvinceCode"] = state.Trim().ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(postalCode)) address["postalCode"] = postalCode.Trim();

        return new JsonObject { ["contact"] = contact, ["address"] = address };
    }

    internal static CourierLabelResult ParseShipmentResponse(string body)
    {
        var shipment = JsonNode.Parse(body)?["output"]?["transactionShipments"] is JsonArray shipments && shipments.Count > 0
            ? shipments[0]
            : throw new InvalidOperationException("FedEx response has no transactionShipments.");

        var trackingNumber = shipment?["masterTrackingNumber"]?.GetValue<string>()
            ?? throw new InvalidOperationException("FedEx response has no masterTrackingNumber.");

        var labelUrl = shipment?["pieceResponses"] is JsonArray pieces && pieces.Count > 0
                       && pieces[0]?["packageDocuments"] is JsonArray docs && docs.Count > 0
            ? docs[0]?["url"]?.GetValue<string>() ?? string.Empty
            : string.Empty;

        var rate = shipment?["completedShipmentDetail"]?["shipmentRating"]?["shipmentRateDetails"] is JsonArray rates && rates.Count > 0
            ? rates[0]
            : null;
        var cost = rate?["totalNetCharge"]?.GetValue<decimal>() ?? 0m;
        var currency = rate?["currency"]?.GetValue<string>() ?? "USD";

        DateTime? eta = null;
        var etaText = shipment?["completedShipmentDetail"]?["operationalDetail"]?["deliveryDate"]?.GetValue<string>();
        if (DateTime.TryParse(etaText, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
            eta = parsed;

        return new CourierLabelResult(trackingNumber, labelUrl, cost, currency, eta);
    }

    internal static CourierTrackingStatus ParseTrackingResponse(string trackingNumber, string body)
    {
        var result = JsonNode.Parse(body)?["output"]?["completeTrackResults"] is JsonArray complete && complete.Count > 0
                     && complete[0]?["trackResults"] is JsonArray results && results.Count > 0
            ? results[0]
            : null;

        var latest = result?["latestStatusDetail"];
        // FedEx status codes: DL delivered, OD out for delivery, IT/AR/DP in
        // transit, PU picked up, OC label created, DE/SE exception.
        var code = latest?["code"]?.GetValue<string>() ?? "UN";
        var description = latest?["description"]?.GetValue<string>() ?? code;

        return new CourierTrackingStatus(
            trackingNumber,
            code switch
            {
                "DL" => CourierTrackingCodes.Delivered,
                "OC" => CourierTrackingCodes.LabelCreated,
                "PU" or "IT" or "AR" or "DP" or "OD" or "AF" or "FD" => CourierTrackingCodes.InTransit,
                "DE" or "SE" or "CA" => CourierTrackingCodes.Exception,
                _ => CourierTrackingCodes.Unknown
            },
            description,
            DateTime.UtcNow,
            IsDelivered: code == "DL");
    }

    private async Task<string> SendAsync(HttpMethod method, string path, JsonObject payload, CancellationToken cancellationToken)
    {
        var token = await GetTokenAsync(cancellationToken);

        using var request = new HttpRequestMessage(method, Combine(_options.FedEx.ApiUrl, path))
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-locale", "en_US");

        var client = _httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var detail = ReadErrors(body);
            _logger.LogError("FedEx {Path} failed ({Status}): {Detail}", path, (int)response.StatusCode, detail);
            throw new InvalidOperationException($"FedEx {path} failed ({(int)response.StatusCode}): {detail}");
        }

        return body;
    }

    private async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        if (_token is not null && _timeProvider.GetUtcNow() < _tokenExpiresAt)
            return _token;

        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (_token is not null && _timeProvider.GetUtcNow() < _tokenExpiresAt)
                return _token;

            using var request = new HttpRequestMessage(HttpMethod.Post, Combine(_options.FedEx.ApiUrl, "oauth/token"))
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = _options.FedEx.ClientId,
                    ["client_secret"] = _options.FedEx.ClientSecret
                })
            };

            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"FedEx authentication failed ({(int)response.StatusCode}): {ReadErrors(body)}");

            var node = JsonNode.Parse(body);
            _token = node?["access_token"]?.GetValue<string>()
                ?? throw new InvalidOperationException("FedEx authentication returned no access_token.");
            var expiresIn = node?["expires_in"]?.GetValue<int>() ?? 3600;
            _tokenExpiresAt = _timeProvider.GetUtcNow().AddSeconds(Math.Max(60, expiresIn - 60));
            return _token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private static string ReadErrors(string body)
    {
        try
        {
            if (JsonNode.Parse(body)?["errors"] is JsonArray errors && errors.Count > 0)
                return string.Join("; ", errors.Select(e => $"{e?["code"]}: {e?["message"]}"));
        }
        catch (System.Text.Json.JsonException)
        {
        }

        return body.Length <= 300 ? body : body[..300];
    }

    private static string Combine(string baseUrl, string path) =>
        baseUrl.EndsWith('/') ? baseUrl + path : baseUrl + "/" + path;

    public void Dispose() => _tokenLock.Dispose();
}
