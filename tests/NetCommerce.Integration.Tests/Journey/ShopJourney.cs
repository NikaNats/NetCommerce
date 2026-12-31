#nullable enable
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Application.Sagas;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Payments.Infrastructure.Persistence;
using Shouldly;
using Wolverine;

namespace NetCommerce.Integration.Tests.Journey;

/// <summary>The steps a buyer, the staff and Stripe can take, and the checks after them.</summary>
[Trait("Category", "RequiresDocker")]
public abstract class ShopJourney(ShopFixture shop) : IAsyncLifetime
{
    protected ShopFixture Shop { get; } = shop;

    protected const decimal Price = 40m;
    protected const int InitialStock = 10;

    // Two pieces and the default delivery fee of 5.00.
    protected const decimal Total = 85m;
    protected const long TotalSubunits = 8500;

    protected Guid BuyerId { get; } = Guid.NewGuid();
    protected HttpClient Buyer { get; private set; } = null!;
    protected HttpClient Admin { get; private set; } = null!;
    protected HttpClient Vendor { get; private set; } = null!;
    protected Guid Product { get; private set; }

    public async ValueTask InitializeAsync()
    {
        Buyer = Shop.SignIn(BuyerId, "customer");
        Admin = Shop.SignIn(Guid.NewGuid(), "admin");
        Vendor = Shop.SignIn(Guid.NewGuid(), "vendor");
        Product = await AddProductAsync();
    }

    public ValueTask DisposeAsync()
    {
        Buyer.Dispose();
        Admin.Dispose();
        Vendor.Dispose();
        return ValueTask.CompletedTask;
    }

    // ── Steps ───────────────────────────────────────────────────────────────

    protected async Task<Guid> AddProductAsync()
    {
        var sku = $"SKU-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var category = await CreatedAsync(Vendor, "/api/v1/categories",
            new { name = $"Lamps {sku}", description = "Lamps", displayOrder = 1 });
        var product = await CreatedAsync(Vendor, "/api/v1/products",
            new { name = $"Lamp {sku}", description = "A lamp", sku, price = Price, currency = "GEL", categoryId = category });
        await CreatedAsync(Vendor, "/api/v1/inventory", new { productId = product, sku, initialQuantity = InitialStock });
        await PostAsync(Vendor, $"/api/v1/products/{product}/publish");
        return product;
    }

    /// <summary>Basket, price, order: the calls of the checkout page. Returns when the stock is held.</summary>
    protected async Task<Guid> OrderAsync(
        string card = FakeStripe.GoodCard, Guid? key = null, HttpClient? buyer = null, int quantity = 2)
    {
        buyer ??= Buyer;
        await PostAsync(buyer, "/api/v1/basket/items", new { productId = Product, quantity });
        using var quoted = await PostAsync(buyer, "/api/v1/orders/quote",
            new { items = new[] { new { productId = Product, quantity } }, country = "GE" });
        var total = (await JsonAsync(quoted)).GetProperty("totalAmount").GetDecimal();
        total.ShouldBe((Price * quantity) + 5m);

        using var response = await PlaceAsync(buyer, card, quantity, key ?? Guid.NewGuid(), total);
        var order = await IdAsync(response);

        if (quantity == 2)
            await ShopFixture.EventuallyAsync(StockAsync, s => s.Reserved == 2, "two pieces held");
        return order;
    }

    protected async Task<HttpResponseMessage> PlaceAsync(
        HttpClient buyer, string card, int quantity, Guid key, decimal expectedTotal, string? couponCode = null)
    {
        var address = new
        {
            street = "5 Rustaveli Ave", city = "Tbilisi", state = "TB", postalCode = "0105",
            country = "GE", recipientName = "Nino Buyer", phoneNumber = "+995500000000"
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders");
        request.Headers.Add("X-Idempotency-Key", key.ToString());
        request.Content = JsonContent.Create(new
        {
            customerId = Guid.Empty,
            customerEmail = "someone.else@example.com",
            customerName = "Someone Else",
            items = new[] { new { productId = Product, quantity } },
            shippingAddress = address,
            billingAddress = address,
            paymentMethod = FakeStripe.SavedBy(Guid.Parse(buyer.DefaultRequestHeaders.GetValues("X-Test-User").Single()), card),
            idempotencyKey = key.ToString(),
            expectedTotal,
            couponCode
        });
        return await buyer.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>The five minutes in which the buyer can still change their mind are over.</summary>
    protected async Task EndGracePeriodAsync(Guid order) =>
        await ShopFixture.EventuallyAsync(
            async () =>
            {
                await SendAsync(new GracePeriodTimeout { Id = order });
                return await ReadAsync(order);
            },
            o => o.Status != OrderStatus.Submitted,
            "the grace period to end");

    protected async Task ChargeAsync(Guid order)
    {
        await EndGracePeriodAsync(order);
        await ShopFixture.EventuallyAsync(
            async () =>
            {
                using var scope = Shop.Services.CreateScope();
                var payment = await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>()
                    .Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.OrderId == order);
                return payment?.ExternalTransactionId;
            },
            id => id is not null,
            "a payment at Stripe");
    }

    protected async Task PayAsync(Guid order)
    {
        await ChargeAsync(order);
        await NotifyAsync(Shop.Stripe.PaymentEvent("payment_intent.succeeded", Shop.Stripe.IntentOf(order)));
        await StatusAsync(order, OrderStatus.Paid);
    }

    protected async Task NotifyAsync(HttpRequestMessage notification)
    {
        using var stripe = Shop.Anonymous();
        using (notification)
        {
            using var response = await stripe.SendAsync(notification, TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }
    }

    protected async Task SendAsync(object message)
    {
        using var scope = Shop.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync(message);
    }

    // ── Checks ──────────────────────────────────────────────────────────────

    protected sealed record OrderView(OrderStatus Status, string? TrackingNumber, decimal PartlyRefundedAmount);

    protected async Task<OrderView> ReadAsync(Guid order)
    {
        using var scope = Shop.Services.CreateScope();
        var row = await scope.ServiceProvider
            .GetRequiredService<NetCommerce.Ordering.Infrastructure.Persistence.OrderingDbContext>()
            .Orders.AsNoTracking().Include(o => o.Refunds).SingleAsync(o => o.Id == order);
        return new OrderView(row.Status, row.TrackingNumber, row.PartlyRefundedAmount);
    }

    protected async Task StatusAsync(Guid order, OrderStatus expected) =>
        await ShopFixture.EventuallyAsync(() => ReadAsync(order), o => o.Status == expected, $"order {expected}");

    protected async Task RefundedAsync(Guid order, long subunits) =>
        await ShopFixture.EventuallyAsync(
            () => Task.FromResult(Shop.Stripe.RefundedFor(order)), r => r == subunits, $"{subunits} refunded");

    protected async Task LedgerAsync(Guid order, PaymentStatus expected) =>
        await ShopFixture.EventuallyAsync(
            async () =>
            {
                using var scope = Shop.Services.CreateScope();
                return (await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>()
                    .Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.OrderId == order))?.Status;
            },
            s => s == expected,
            $"payment {expected}");

    protected async Task<(int Quantity, int Reserved)> StockAsync()
    {
        using var visitor = Shop.SignIn(Guid.NewGuid(), "vendor");
        var stock = await JsonAsync(await visitor.GetAsync($"/api/v1/inventory/product/{Product}"));
        return (stock.GetProperty("quantity").GetInt32(), stock.GetProperty("reservedQuantity").GetInt32());
    }

    protected async Task StockBecomesAsync(int quantity, int reserved) =>
        await ShopFixture.EventuallyAsync(
            StockAsync, s => s == (quantity, reserved), $"stock {quantity} with {reserved} held");

    protected async Task MailsAsync(int count)
    {
        var mails = await ShopFixture.EventuallyAsync(
            () => Task.FromResult(Shop.Mail.SubjectsTo($"{BuyerId}@example.com")),
            m => m.Count >= count,
            $"{count} mails to the buyer");
        mails.Count.ShouldBe(count, string.Join(" | ", mails));
        Shop.Mail.SubjectsTo("someone.else@example.com").ShouldBeEmpty();
    }

    protected static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object? body = null)
    {
        var response = await client.PostAsync(url, body is null ? null : JsonContent.Create(body));
        response.IsSuccessStatusCode.ShouldBeTrue(
            $"POST {url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return response;
    }

    protected static async Task<Guid> CreatedAsync(HttpClient client, string url, object body)
    {
        using var response = await PostAsync(client, url, body);
        return await IdAsync(response);
    }

    protected static async Task<Guid> IdAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await JsonAsync(response);
        return body.ValueKind == JsonValueKind.String ? body.GetGuid() : body.GetProperty("id").GetGuid();
    }

    protected static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonElement.Parse(await response.Content.ReadAsStringAsync());
}
