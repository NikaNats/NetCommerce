#nullable enable
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace NetCommerce.Integration.Tests.Journey;

/// <summary>
///     Rules that hold for the whole API, checked over HTTP against the whole shop: who may call
///     what, what an error looks like, and which answers may be reused.
/// </summary>
[Trait("Category", "RequiresDocker")]
public sealed class ApiRulesTests(ShopFixture shop) : IClassFixture<ShopFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ── Who may call what ───────────────────────────────────────────────────

    /// <summary>Everything a stranger can call. A new entry here is a decision, not an accident.</summary>
    private static readonly string[] OpenToEveryone =
    [
        "GET /api/v{version:apiVersion}/categories",
        "GET /api/v{version:apiVersion}/categories/slug/{slug}",
        "GET /api/v{version:apiVersion}/categories/{id:guid}",
        "GET /api/v{version:apiVersion}/categories/{id:guid}/children",
        "GET /api/v{version:apiVersion}/inventory/product/{productId:guid}",
        "GET /api/v{version:apiVersion}/inventory/products",
        "GET /api/v{version:apiVersion}/media/url",
        "GET /api/v{version:apiVersion}/products",
        "GET /api/v{version:apiVersion}/products/slug/{slug}",
        "GET /api/v{version:apiVersion}/products/{id:guid}",
        "GET /api/v{version:apiVersion}/shop",
        "POST /api/v{version:apiVersion}/auth/logout",
        "POST /api/v{version:apiVersion}/auth/refresh",
        "POST /api/v{version:apiVersion}/auth/revoke",
        "POST /api/v{version:apiVersion}/auth/token",
        "POST /api/webhooks/stripe"
    ];

    [Fact]
    public void OnlyTheListedEndpoints_AreOpenToEveryone()
    {
        var open = ApiEndpoints()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null || Policies(e).Count == 0)
            .Select(Describe)
            .Distinct()
            .Order(StringComparer.Ordinal);

        open.ShouldBe(OpenToEveryone.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AdminEndpoints_NeedAnAdminPolicy()
    {
        var endpoints = ApiEndpoints().Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/admin", StringComparison.Ordinal)).ToList();

        endpoints.ShouldNotBeEmpty();
        endpoints.Where(e => !Policies(e).Any(p => p.StartsWith("Admin", StringComparison.Ordinal)))
            .Select(Describe)
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task Vendor_CannotTouchTheStockOfAnotherVendor()
    {
        using var owner = shop.SignIn(Guid.NewGuid(), "vendor");
        using var other = shop.SignIn(Guid.NewGuid(), "vendor");
        var (product, sku) = await AddProductAsync(owner, "Lamp");
        var stock = new { productId = product, sku, initialQuantity = 10 };

        (await other.PostAsJsonAsync("/api/v1/inventory", stock, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var created = await owner.PostAsJsonAsync("/api/v1/inventory", stock, Ct);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        created.Headers.Location!.ToString().ShouldBe($"/api/v1/inventory/product/{product}");
        var change = $"/api/v1/inventory/{await IdAsync(created)}/quantity";
        var body = new { quantityDelta = -5, reason = "Stocktake" };

        (await SendJsonAsync(other, change, body)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendJsonAsync(owner, change, body)).IsSuccessStatusCode.ShouldBeTrue();
    }

    [Fact]
    public async Task OpenStockList_TellsOnlyWhatAShopperNeeds()
    {
        using var vendor = shop.SignIn(Guid.NewGuid(), "vendor");
        var (product, sku) = await AddProductAsync(vendor, "Lamp");
        using var created = await vendor.PostAsJsonAsync(
            "/api/v1/inventory", new { productId = product, sku, initialQuantity = 10 }, Ct);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var stranger = shop.Anonymous();
        using var response = await stranger.GetAsync($"/api/v1/inventory/products?id={product}&id={Guid.NewGuid()}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var line = (await JsonAsync(response)).EnumerateArray().ShouldHaveSingleItem();
        line.GetProperty("availableQuantity").GetInt32().ShouldBe(10);
        line.EnumerateObject().Select(p => p.Name)
            .ShouldBe(["productId", "availableQuantity", "isLowStock"], ignoreOrder: true);

        var tooMany = string.Join('&', Enumerable.Range(0, 101).Select(_ => $"id={Guid.NewGuid()}"));
        (await stranger.GetAsync($"/api/v1/inventory/products?{tooMany}", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("GET", "/api/v1/inventory/low-stock")]
    [InlineData("POST", "/api/v1/inventory/reserve")]
    [InlineData("DELETE", "/api/v1/media?key=products/20260101/photo.png")]
    [InlineData("PUT", "/api/v1/categories/11111111-1111-1111-1111-111111111111")]
    [InlineData("DELETE", "/api/v1/categories/11111111-1111-1111-1111-111111111111")]
    public async Task Vendor_CannotUseWhatConcernsTheWholeShop(string method, string path)
    {
        using var vendor = shop.SignIn(Guid.NewGuid(), "vendor");
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
            request.Content = JsonContent.Create(new { productId = Guid.NewGuid(), orderId = Guid.NewGuid(), quantity = 1 });

        (await vendor.SendAsync(request, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ── What an answer looks like ───────────────────────────────────────────

    [Fact]
    public async Task MissingThings_AreReportedAsProblemDetails()
    {
        using var buyer = shop.SignIn(Guid.NewGuid(), "customer");
        string[] paths =
        [
            $"/api/v1/products/{Guid.NewGuid()}", $"/api/v1/orders/{Guid.NewGuid()}", $"/api/v1/categories/{Guid.NewGuid()}"
        ];

        foreach (var path in paths)
        {
            using var response = await buyer.GetAsync(path, Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
            response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json", path);
            (await JsonAsync(response)).GetProperty("status").GetInt32().ShouldBe(404);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    public async Task OrderWithoutAUsableIdempotencyKey_IsRefused(string? key)
    {
        using var buyer = shop.SignIn(Guid.NewGuid(), "customer");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders");
        if (key is not null) request.Headers.Add("X-Idempotency-Key", key);
        request.Content = JsonContent.Create(OrderBody(Guid.NewGuid(), 40m, FakeStripe.GoodCard));

        using var response = await buyer.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task SameIdempotencyKey_OfTwoBuyers_GivesTwoOrders()
    {
        using var vendor = shop.SignIn(Guid.NewGuid(), "vendor");
        var (product, sku) = await AddProductAsync(vendor, "Lamp");
        (await vendor.PostAsJsonAsync("/api/v1/inventory", new { productId = product, sku, initialQuantity = 10 }, Ct))
            .EnsureSuccessStatusCode();
        (await vendor.PostAsync($"/api/v1/products/{product}/publish", null, Ct)).EnsureSuccessStatusCode();
        var key = Guid.NewGuid().ToString();

        var orders = new List<Guid>();
        for (var i = 0; i < 2; i++)
        {
            var buyerId = Guid.NewGuid();
            using var buyer = shop.SignIn(buyerId, "customer");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders");
            request.Headers.Add("X-Idempotency-Key", key);
            request.Content = JsonContent.Create(OrderBody(product, 45m, FakeStripe.SavedBy(buyerId)));
            using var response = await buyer.SendAsync(request, Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
            orders.Add(await IdAsync(response));
            (await buyer.GetAsync($"/api/v1/orders/{orders[i]}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        orders[0].ShouldNotBe(orders[1]);
    }

    // ── Stock cannot be held for nothing ────────────────────────────────────

    [Fact]
    public async Task CardThatTheBuyerDidNotSave_HoldsNoStock()
    {
        var product = await SellAsync();
        var buyerId = Guid.NewGuid();
        using var buyer = shop.SignIn(buyerId, "customer");

        foreach (var card in new[] { "pm_made_up", "card", FakeStripe.SavedBy(Guid.NewGuid()) })
        {
            using var response = await OrderAsync(buyer, product, card);
            response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, card);
            (await JsonAsync(response)).GetProperty("code").GetString().ShouldBe("Payment.CardNotSaved", card);
        }

        var orders = await JsonAsync(await buyer.GetAsync("/api/v1/orders", Ct));
        orders.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task OrderWhileStripeIsDown_AsksToTryAgain()
    {
        var product = await SellAsync();
        var buyerId = Guid.NewGuid();
        using var buyer = shop.SignIn(buyerId, "customer");

        shop.Stripe.Unreachable = true;
        try
        {
            using var response = await OrderAsync(buyer, product, FakeStripe.SavedBy(buyerId));
            response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            shop.Stripe.Unreachable = false;
        }
    }

    [Fact]
    public async Task OrdersSentAtTheSameMoment_CannotPassTheLimitOfUnpaidOrders()
    {
        var product = await SellAsync();
        var buyerId = Guid.NewGuid();
        using var buyer = shop.SignIn(buyerId, "customer");

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 9).Select(_ => OrderAsync(buyer, product, FakeStripe.SavedBy(buyerId))));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(5);
        foreach (var refused in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await JsonAsync(refused)).GetProperty("code").GetString().ShouldBe("Order.TooManyUnpaid");
        }
    }

    /// <summary>
    ///     The site keeps answers itself and asks again at the moment something changes. An old
    ///     answer at that moment would stay on its pages for minutes.
    /// </summary>
    [Fact]
    public async Task Visitors_SeeAChangeAtOnce()
    {
        using var vendor = shop.SignIn(Guid.NewGuid(), "vendor");
        using var visitor = shop.Anonymous();
        var (product, _) = await AddProductAsync(vendor, "Lamp");
        (await vendor.PostAsync($"/api/v1/products/{product}/publish", null, Ct)).EnsureSuccessStatusCode();
        string[] paths = [$"/api/v1/products/{product}", "/api/v1/categories", "/health/ready"];
        foreach (var path in paths)
            (await visitor.GetAsync(path, Ct)).EnsureSuccessStatusCode();

        using var change = await vendor.PatchAsync($"/api/v1/products/{product}/price",
            JsonContent.Create(new { amount = 55m, currency = "GEL" },
                new MediaTypeHeaderValue("application/merge-patch+json")), Ct);
        change.IsSuccessStatusCode.ShouldBeTrue(await change.Content.ReadAsStringAsync(Ct));
        var name = $"New {Guid.NewGuid():N}";
        using var category = await vendor.PostAsJsonAsync("/api/v1/categories", new { name, description = name, displayOrder = 1 }, Ct);
        category.StatusCode.ShouldBe(HttpStatusCode.Created);

        (await JsonAsync(await visitor.GetAsync(paths[0], Ct))).GetProperty("price").GetDecimal().ShouldBe(55m);
        (await visitor.GetStringAsync(paths[1], Ct)).ShouldContain(name);
        (await visitor.GetAsync(paths[2], Ct)).Headers.Age.ShouldBeNull();
    }

    [Fact]
    public void StripeWebhook_LimitsTheBodyAStrangerCanSend()
    {
        var webhook = ApiEndpoints().Single(e => e.RoutePattern.RawText!.Contains("webhook", StringComparison.OrdinalIgnoreCase));
        webhook.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize!.Value.ShouldBeLessThanOrEqualTo(1024 * 1024);
    }

    // ── Georgian names ──────────────────────────────────────────────────────

    [Fact]
    public async Task GeorgianCategories_GetTheirOwnReadableAddress()
    {
        using var vendor = shop.SignIn(Guid.NewGuid(), "vendor");
        using var visitor = shop.Anonymous();

        foreach (var (name, slug) in new[] { ("ქურთუკები", "kurtukebi"), ("ფეხსაცმელი", "pekhsatsmeli") })
        {
            using var created = await vendor.PostAsJsonAsync("/api/v1/categories", new { name, description = name, displayOrder = 1 }, Ct);
            created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));

            var found = await JsonAsync(await visitor.GetAsync($"/api/v1/categories/slug/{slug}", Ct));
            found.GetProperty("name").GetString().ShouldBe(name);
        }
    }

    [Fact]
    public async Task ProductsWithOneName_HaveTheirOwnPages()
    {
        using var vendor = shop.SignIn(Guid.NewGuid(), "vendor");
        using var visitor = shop.Anonymous();

        for (var i = 0; i < 2; i++)
        {
            var (product, _) = await AddProductAsync(vendor, "მაისური");
            (await vendor.PostAsync($"/api/v1/products/{product}/publish", null, Ct)).EnsureSuccessStatusCode();
            var slug = (await JsonAsync(await visitor.GetAsync($"/api/v1/products/{product}", Ct))).GetProperty("slug").GetString();
            slug!.ShouldStartWith("maisuri-");

            var page = await JsonAsync(await visitor.GetAsync($"/api/v1/products/slug/{slug}", Ct));
            page.GetProperty("id").GetGuid().ShouldBe(product);
        }
    }

    // ── Steps ───────────────────────────────────────────────────────────────

    private IEnumerable<RouteEndpoint> ApiEndpoints() =>
        shop.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/", StringComparison.Ordinal));

    private static List<string> Policies(Endpoint endpoint) =>
        [.. endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy ?? "SignedIn")];

    private static string Describe(RouteEndpoint endpoint) =>
        $"{endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods[0]} /{endpoint.RoutePattern.RawText!.Trim('/')}";

    private static async Task<(Guid Product, string Sku)> AddProductAsync(HttpClient vendor, string name)
    {
        var sku = $"SKU-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        using var category = await vendor.PostAsJsonAsync("/api/v1/categories",
            new { name = $"Things {sku}", description = "Things", displayOrder = 1 }, Ct);
        using var product = await vendor.PostAsJsonAsync("/api/v1/products",
            new { name, description = "A thing", sku, price = 40m, currency = "GEL", categoryId = await IdAsync(category) }, Ct);
        product.StatusCode.ShouldBe(HttpStatusCode.Created, await product.Content.ReadAsStringAsync(Ct));
        var id = await IdAsync(product);
        product.Headers.Location!.ToString().ShouldBe($"/api/v1/products/{id}");
        return (id, sku);
    }

    private async Task<Guid> SellAsync()
    {
        using var vendor = shop.SignIn(Guid.NewGuid(), "vendor");
        var (product, sku) = await AddProductAsync(vendor, "Lamp");
        (await vendor.PostAsJsonAsync("/api/v1/inventory", new { productId = product, sku, initialQuantity = 10 }, Ct))
            .EnsureSuccessStatusCode();
        (await vendor.PostAsync($"/api/v1/products/{product}/publish", null, Ct)).EnsureSuccessStatusCode();
        return product;
    }

    private static async Task<HttpResponseMessage> OrderAsync(HttpClient buyer, Guid product, string card)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders");
        request.Headers.Add("X-Idempotency-Key", Guid.NewGuid().ToString());
        request.Content = JsonContent.Create(OrderBody(product, 45m, card));
        return await buyer.SendAsync(request, Ct);
    }

    private static object OrderBody(Guid product, decimal expectedTotal, string card)
    {
        var address = new
        {
            street = "5 Rustaveli Ave", city = "Tbilisi", state = "TB", postalCode = "0105",
            country = "GE", recipientName = "Nino Buyer", phoneNumber = "+995500000000"
        };
        return new
        {
            customerId = Guid.Empty, customerEmail = "nino@example.com", customerName = "Nino Buyer",
            items = new[] { new { productId = product, quantity = 1 } },
            shippingAddress = address, billingAddress = address, paymentMethod = card, expectedTotal
        };
    }

    private static Task<HttpResponseMessage> SendJsonAsync(HttpClient client, string path, object body) =>
        client.PatchAsJsonAsync(path, body, Ct);

    private static async Task<Guid> IdAsync(HttpResponseMessage response) =>
        (await JsonAsync(response)).GetProperty("id").GetGuid();

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
}
