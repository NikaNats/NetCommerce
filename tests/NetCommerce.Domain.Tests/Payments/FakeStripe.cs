using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using Stripe;

namespace NetCommerce.Domain.Tests.Payments;

/// <summary>
///     The part of Stripe's HTTP API that the shop uses, kept in memory. The real gateway and the
///     real Stripe library run against it, so the tests cover what is actually sent and read.
/// </summary>
internal sealed class FakeStripe : HttpMessageHandler
{
    private readonly Dictionary<string, string> _answersByKey = [];
    private readonly List<JsonObject> _payments = [];
    private readonly List<JsonObject> _refunds = [];

    public bool RefusesTheKey { get; init; }
    public bool DeclinesCards { get; set; }
    public bool IsDown { get; set; }

    /// <summary>The next change is made, but the connection drops before the answer arrives.</summary>
    public bool LosesNextAnswer { get; set; }

    public int Requests { get; private set; }

    public decimal Taken => _payments.Sum(p => (long)p["amount_received"]!) / 100m;
    public decimal Refunded => _refunds.Sum(r => (long)r["amount"]!) / 100m;

    // Lost answers must reach the gateway instead of being retried inside the library.
    public IStripeClient CreateClient() => new StripeClient(
        "sk_test_placeholder",
        httpClient: new SystemNetHttpClient(new HttpClient(this), maxNetworkRetries: 0));

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests++;
        if (IsDown)
            throw new HttpRequestException("Connection refused");
        if (RefusesTheKey)
            return Answer(HttpStatusCode.Unauthorized, Error("invalid_request_error", null, "Invalid API Key provided"));

        var form = HttpUtility.ParseQueryString(
            request.Method == HttpMethod.Post && request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : request.RequestUri!.Query);
        var path = request.RequestUri!.AbsolutePath["/v1/".Length..].Split('/');

        var key = request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null;
        if (key is not null && _answersByKey.TryGetValue(key, out var earlier))
            return Answer(HttpStatusCode.OK, earlier);

        var (status, body) = Handle(request.Method, path, form);
        if (key is not null && status == HttpStatusCode.OK)
            _answersByKey[key] = body;

        if (LosesNextAnswer && request.Method == HttpMethod.Post)
        {
            LosesNextAnswer = false;
            throw new HttpRequestException("Connection dropped");
        }

        return Answer(status, body);
    }

    private (HttpStatusCode, string) Handle(
        HttpMethod method, string[] path, System.Collections.Specialized.NameValueCollection form)
    {
        var post = method == HttpMethod.Post;
        return path switch
        {
            ["payment_methods", var id] => Ok(new JsonObject
            {
                ["id"] = id, ["object"] = "payment_method", ["customer"] = "cus_1"
            }),
            ["payment_intents"] when post => CreatePayment(form),
            ["payment_intents"] => Ok(List(_payments)),
            ["payment_intents", var id] => Ok(Payment(id)),
            ["payment_intents", var id, "capture"] => Change(Payment(id), "requires_capture", "succeeded"),
            ["payment_intents", var id, "cancel"] => Change(Payment(id), "requires_capture", "canceled"),
            ["refunds"] when post => CreateRefund(form),
            ["refunds"] => Ok(List(_refunds.Where(r => (string?)r["payment_intent"] == form["payment_intent"]))),
            _ => (HttpStatusCode.NotFound, Error("invalid_request_error", null, "Unrecognized request URL"))
        };
    }

    private (HttpStatusCode, string) CreatePayment(System.Collections.Specialized.NameValueCollection form)
    {
        if (DeclinesCards)
            return (HttpStatusCode.PaymentRequired, Error("card_error", "card_declined", "Your card was declined."));

        var amount = long.Parse(form["amount"]!, System.Globalization.CultureInfo.InvariantCulture);
        var held = form["capture_method"] == "manual";
        var payment = new JsonObject
        {
            ["id"] = $"pi_{_payments.Count + 1}",
            ["object"] = "payment_intent",
            ["amount"] = amount,
            ["amount_received"] = held ? 0 : amount,
            ["amount_capturable"] = held ? amount : 0,
            ["currency"] = form["currency"],
            ["status"] = held ? "requires_capture" : "succeeded",
            ["metadata"] = new JsonObject { ["order_id"] = form["metadata[order_id]"] }
        };
        _payments.Insert(0, payment);
        return Ok(payment);
    }

    private static (HttpStatusCode, string) Change(JsonObject payment, string from, string to)
    {
        if ((string?)payment["status"] != from)
            return (HttpStatusCode.BadRequest, Error(
                "invalid_request_error", "payment_intent_unexpected_state", $"The payment is {payment["status"]}."));

        payment["status"] = to;
        payment["amount_received"] = to == "succeeded" ? (long)payment["amount"]! : 0;
        payment["amount_capturable"] = 0;
        return Ok(payment);
    }

    private (HttpStatusCode, string) CreateRefund(System.Collections.Specialized.NameValueCollection form)
    {
        var id = form["payment_intent"]!;
        var amount = long.Parse(form["amount"]!, System.Globalization.CultureInfo.InvariantCulture);
        var left = (long)Payment(id)["amount_received"]!
                   - _refunds.Where(r => (string?)r["payment_intent"] == id).Sum(r => (long)r["amount"]!);
        if (amount > left)
            return (HttpStatusCode.BadRequest, Error(
                "invalid_request_error", null, "Refund amount is greater than unrefunded amount on charge."));

        var refund = new JsonObject
        {
            ["id"] = $"re_{_refunds.Count + 1}",
            ["object"] = "refund",
            ["amount"] = amount,
            ["payment_intent"] = id,
            ["status"] = "succeeded",
            ["metadata"] = new JsonObject { ["refund_key"] = form["metadata[refund_key]"] }
        };
        _refunds.Add(refund);
        return Ok(refund);
    }

    private JsonObject Payment(string id) => _payments.Single(p => (string?)p["id"] == id);

    private static JsonObject List(IEnumerable<JsonObject> items) => new()
    {
        ["object"] = "list",
        ["has_more"] = false,
        ["data"] = new JsonArray([.. items.Select(i => i.DeepClone())])
    };

    private static (HttpStatusCode, string) Ok(JsonObject body) => (HttpStatusCode.OK, body.ToJsonString());

    private static string Error(string type, string? code, string message) =>
        JsonSerializer.Serialize(new { error = new { type, code, message } });

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
}
