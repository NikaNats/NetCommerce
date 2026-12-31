#nullable enable
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace NetCommerce.Integration.Tests.Journey;

/// <summary>
///     Stripe's side of the wire, kept in memory. The real Stripe SDK and the real gateway talk to
///     it, so what the shop sends (amounts in subunits, idempotency keys, metadata) is tested too.
///     Like Stripe, it answers a repeated idempotency key with the first answer.
/// </summary>
internal sealed class FakeStripe : HttpMessageHandler
{
    public const string WebhookSecret = "whsec_test_secret";

    /// <summary>A card saved at checkout and attached to a customer.</summary>
    public const string GoodCard = "pm_good";
    public const string DeclinedCard = "pm_declined";

    /// <summary>The bank wants the buyer to confirm, but nobody is on the page.</summary>
    public const string CardNeedingConfirmation = "pm_needs_confirmation";

    /// <summary>The id Stripe gives a card when this customer saves it at checkout.</summary>
    public static string SavedBy(Guid customerId, string card = GoodCard) => $"{card}_{customerId:N}";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, JsonObject> _intents = [];
    private readonly Dictionary<string, JsonObject> _refunds = [];
    private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _answers = [];
    private int _failingRefundCalls;
    private int _refusedRefunds;
    private int _lostAnswers;

    /// <summary>No connection to Stripe at all.</summary>
    public bool Unreachable { get; set; }

    /// <summary>Every charge that took money, by order.</summary>
    public ConcurrentBag<(Guid OrderId, long Subunits, string Currency)> Charges { get; } = [];

    public ConcurrentBag<(string IntentId, long Subunits)> Refunds { get; } = [];

    public string IntentOf(Guid orderId)
    {
        lock (_gate)
            return _intents.Values.Single(i => (string?)i["metadata"]!["order_id"] == orderId.ToString())["id"]!.ToString();
    }

    public bool HasIntentFor(Guid orderId)
    {
        lock (_gate)
            return _intents.Values.Any(i => (string?)i["metadata"]!["order_id"] == orderId.ToString());
    }

    public long RefundedFor(Guid orderId)
    {
        var intent = IntentOf(orderId);
        return Refunds.Where(r => r.IntentId == intent).Sum(r => r.Subunits);
    }

    /// <summary>The next refund calls get a server error, as in a Stripe outage.</summary>
    public void FailNextRefundCalls(int count) => Interlocked.Exchange(ref _failingRefundCalls, count);

    /// <summary>Stripe says no to the next refund, for example because the account has no money left.</summary>
    public void RefuseNextRefund() => Interlocked.Exchange(ref _refusedRefunds, 1);

    /// <summary>Stripe does the next charge, but the connection breaks before its answer arrives.</summary>
    public void LoseNextChargeAnswer() => Interlocked.Exchange(ref _lostAnswers, 1);

    /// <summary>A signed payment notification, exactly as Stripe posts it.</summary>
    public HttpRequestMessage PaymentEvent(string type, string intentId, string? eventId = null)
    {
        lock (_gate)
            return SignedEvent(type, _intents[intentId], eventId);
    }

    public static HttpRequestMessage DisputeEvent(string type, string intentId, string status, long subunits) =>
        SignedEvent(type, new JsonObject
        {
            ["id"] = $"dp_{intentId}",
            ["object"] = "dispute",
            ["amount"] = subunits,
            ["currency"] = "gel",
            ["charge"] = $"ch_{intentId}",
            ["payment_intent"] = intentId,
            ["reason"] = "fraudulent",
            ["status"] = status
        });

    /// <summary>What Stripe posts when the shop owner refunds a payment in the Stripe dashboard.</summary>
    public static HttpRequestMessage DashboardRefundEvent(string intentId, long subunits) =>
        SignedEvent("charge.refunded", new JsonObject
        {
            ["id"] = $"ch_{intentId}",
            ["object"] = "charge",
            ["amount"] = subunits,
            ["amount_refunded"] = subunits,
            ["currency"] = "gel",
            ["payment_intent"] = intentId,
            ["refunded"] = true
        });

    /// <summary>The card network sends back a refund that Stripe had already reported as done.</summary>
    public HttpRequestMessage RefundFailedEvent(string intentId)
    {
        lock (_gate)
        {
            var refund = _refunds.Values.Single(
                r => (string?)r["payment_intent"] == intentId && (string?)r["status"] == "succeeded");
            refund["status"] = "failed";
            refund["failure_reason"] = "expired_or_canceled_card";
            Refunds.Add((intentId, -(long)refund["amount"]!));
            return SignedEvent("refund.failed", refund);
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Unreachable)
            throw new HttpRequestException("Connection refused");

        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var form = QueryHelpers.ParseQuery(body).ToDictionary(p => p.Key, p => p.Value.ToString());
        var key = request.Headers.TryGetValues("Idempotency-Key", out var values) ? values.First() : null;

        (HttpStatusCode Status, string Body) answer;
        lock (_gate)
        {
            if (key is null || !_answers.TryGetValue(key, out answer))
            {
                answer = Answer(request.Method, request.RequestUri!, form);
                if (key is not null && answer.Status < HttpStatusCode.InternalServerError)
                    _answers[key] = answer;
            }
        }

        if (request.Method == HttpMethod.Post
            && request.RequestUri!.AbsolutePath == "/v1/payment_intents"
            && Interlocked.Exchange(ref _lostAnswers, 0) == 1)
            throw new HttpRequestException("Connection reset by peer");

        return new HttpResponseMessage(answer.Status)
        {
            Content = new StringContent(answer.Body, Encoding.UTF8, "application/json"),
            RequestMessage = request
        };
    }

    private (HttpStatusCode, string) Answer(HttpMethod method, Uri uri, Dictionary<string, string> form)
    {
        var path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)[1..];
        return (method.Method, path) switch
        {
            ("GET", ["payment_methods", var id]) when Guid.TryParseExact(id.Split('_')[^1], "N", out var owner) =>
                Ok(new JsonObject
                {
                    ["id"] = id, ["object"] = "payment_method", ["type"] = "card",
                    ["customer"] = uri.Query.Contains("expand", StringComparison.Ordinal)
                        ? new JsonObject
                        {
                            ["id"] = $"cus_{owner:N}", ["object"] = "customer",
                            ["metadata"] = new JsonObject { ["netcommerce_customer_id"] = owner.ToString() }
                        }
                        : $"cus_{owner:N}"
                }),
            ("POST", ["payment_intents"]) => CreateIntent(form),
            ("GET", ["payment_intents"]) => List(_intents.Values),
            ("GET", ["payment_intents", var id]) when _intents.TryGetValue(id, out var intent) => Ok(intent),
            ("POST", ["payment_intents", var id, "cancel"]) when _intents.TryGetValue(id, out var intent) => Cancel(intent),
            ("POST", ["refunds"]) => CreateRefund(form),
            ("GET", ["refunds"]) => List(_refunds.Values),
            ("GET", ["customers", "search"]) => List([]),
            ("POST", ["customers"]) => Ok(new JsonObject { ["id"] = "cus_1", ["object"] = "customer" }),
            ("POST", ["setup_intents"]) => Ok(new JsonObject
            {
                ["id"] = "seti_1", ["object"] = "setup_intent", ["client_secret"] = "seti_1_secret_x",
                ["customer"] = form["customer"], ["usage"] = form["usage"]
            }),
            _ => Refuse(HttpStatusCode.NotFound, "invalid_request_error", "resource_missing", $"No such resource: {uri.AbsolutePath}")
        };
    }

    private (HttpStatusCode, string) CreateIntent(Dictionary<string, string> form)
    {
        var orderId = Guid.Parse(form["metadata[order_id]"]);
        var amount = long.Parse(form["amount"], System.Globalization.CultureInfo.InvariantCulture);
        var intent = new JsonObject
        {
            ["id"] = $"pi_{Guid.NewGuid():N}",
            ["object"] = "payment_intent",
            ["amount"] = amount,
            ["amount_received"] = 0,
            ["currency"] = form["currency"],
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["metadata"] = new JsonObject { ["order_id"] = orderId.ToString() },
            ["status"] = "requires_payment_method"
        };
        _intents[intent["id"]!.ToString()] = intent;

        var card = form["payment_method"];
        switch (card[..card.LastIndexOf('_')])
        {
            case DeclinedCard:
                return Refuse(HttpStatusCode.PaymentRequired, "card_error", "card_declined", "Your card was declined.");
            case CardNeedingConfirmation:
                return Refuse(HttpStatusCode.PaymentRequired, "card_error", "authentication_required", "Authentication required.");
            default:
                intent["status"] = "succeeded";
                intent["amount_received"] = amount;
                Charges.Add((orderId, amount, form["currency"]));
                return Ok(intent);
        }
    }

    private static (HttpStatusCode, string) Cancel(JsonObject intent)
    {
        if ((string?)intent["status"] == "succeeded")
            return Refuse(HttpStatusCode.BadRequest, "invalid_request_error", "payment_intent_unexpected_state", "Already succeeded.");
        intent["status"] = "canceled";
        return Ok(intent);
    }

    private (HttpStatusCode, string) CreateRefund(Dictionary<string, string> form)
    {
        if (Interlocked.Decrement(ref _failingRefundCalls) >= 0)
            return Refuse(HttpStatusCode.InternalServerError, "api_error", null, "Stripe is having a bad day.");

        if (Interlocked.Exchange(ref _refusedRefunds, 0) == 1)
            return Refuse(HttpStatusCode.BadRequest, "invalid_request_error", "balance_insufficient", "Insufficient funds in your account.");

        var intentId = form["payment_intent"];
        var amount = long.Parse(form["amount"], System.Globalization.CultureInfo.InvariantCulture);
        var left = (long)_intents[intentId]["amount_received"]!
                   - Refunds.Where(r => r.IntentId == intentId).Sum(r => r.Subunits);
        if (amount > left)
            return Refuse(HttpStatusCode.BadRequest, "invalid_request_error", null, "Refund amount is greater than unrefunded amount.");

        var refund = new JsonObject
        {
            ["id"] = $"re_{Guid.NewGuid():N}",
            ["object"] = "refund",
            ["amount"] = amount,
            ["currency"] = _intents[intentId]["currency"]!.ToString(),
            ["payment_intent"] = intentId,
            ["status"] = "succeeded",
            ["metadata"] = new JsonObject { ["refund_key"] = form.GetValueOrDefault("metadata[refund_key]") }
        };
        _refunds[refund["id"]!.ToString()] = refund;
        Refunds.Add((intentId, amount));
        return Ok(refund);
    }

    private static (HttpStatusCode, string) Ok(JsonObject body) => (HttpStatusCode.OK, body.ToJsonString());

    private static (HttpStatusCode, string) List(IEnumerable<JsonObject> items) => Ok(new JsonObject
    {
        ["object"] = "list",
        ["has_more"] = false,
        ["data"] = new JsonArray([.. items.Select(i => i.DeepClone())])
    });

    private static (HttpStatusCode, string) Refuse(HttpStatusCode status, string type, string? code, string message) =>
        (status, new JsonObject
        {
            ["error"] = new JsonObject { ["type"] = type, ["code"] = code, ["message"] = message }
        }.ToJsonString());

    private static HttpRequestMessage SignedEvent(string type, JsonObject subject, string? eventId = null)
    {
        var payload = new JsonObject
        {
            ["id"] = eventId ?? $"evt_{Guid.NewGuid():N}",
            ["object"] = "event",
            ["type"] = type,
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["data"] = new JsonObject { ["object"] = subject.DeepClone() }
        }.ToJsonString();

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(WebhookSecret), Encoding.UTF8.GetBytes($"{timestamp}.{payload}")));

        return new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/stripe")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            Headers = { { "Stripe-Signature", $"t={timestamp},v1={signature}" } }
        };
    }
}
