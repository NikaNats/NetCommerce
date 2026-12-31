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

/// <summary>
///     What a buyer and the shop's staff do, over HTTP, against the whole shop. Each test checks the
///     three things that must agree in the end: the order, the stock and the money at Stripe.
/// </summary>
[Trait("Category", "RequiresDocker")]
public sealed class ShopJourneyTests(ShopFixture shop) : IClassFixture<ShopFixture>, IAsyncLifetime
{
    private const decimal Price = 40m;
    private const int InitialStock = 10;

    // Two pieces and the default delivery fee of 5.00.
    private const decimal Total = 85m;
    private const long TotalSubunits = 8500;

    private readonly Guid _buyerId = Guid.NewGuid();
    private HttpClient _buyer = null!;
    private HttpClient _admin = null!;
    private HttpClient _vendor = null!;
    private Guid _product;

    public async ValueTask InitializeAsync()
    {
        _buyer = shop.SignIn(_buyerId, "customer");
        _admin = shop.SignIn(Guid.NewGuid(), "admin");
        _vendor = shop.SignIn(Guid.NewGuid(), "vendor");
        _product = await AddProductAsync();
    }

    public ValueTask DisposeAsync()
    {
        _buyer.Dispose();
        _admin.Dispose();
        _vendor.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PaidOrder_ShipsAndArrives()
    {
        var order = await OrderAsync();
        (await StockAsync()).ShouldBe((InitialStock, 2));

        await PayAsync(order);

        shop.Stripe.Charges.Where(c => c.OrderId == order).ShouldBe([(order, TotalSubunits, "gel")]);
        (await StockAsync()).ShouldBe((InitialStock - 2, 0));

        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/ship", new { carrier = "Post", trackingNumber = "GE123" });
        var shipped = await ReadAsync(order);
        shipped.Status.ShouldBe(OrderStatus.Shipped);
        shipped.TrackingNumber.ShouldBe("GE123");

        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/deliver");

        // The buyer's own page.
        var page = await JsonAsync(await _buyer.GetAsync($"/api/v1/orders/{order}", TestContext.Current.CancellationToken));
        page.GetProperty("status").GetInt32().ShouldBe((int)OrderStatus.Delivered);
        page.GetProperty("totalAmount").GetDecimal().ShouldBe(Total);

        // Placed, paid, on its way, delivered.
        await MailsAsync(4);
        shop.Stripe.RefundedFor(order).ShouldBe(0);
    }

    [Fact]
    public async Task SameOrderSentTwice_IsPlacedAndChargedOnce()
    {
        var key = Guid.NewGuid();
        var first = await OrderAsync(key: key);
        var second = await OrderAsync(key: key);

        second.ShouldBe(first);
        await PayAsync(first);
        shop.Stripe.Charges.Count(c => c.OrderId == first).ShouldBe(1);
        (await StockAsync()).ShouldBe((InitialStock - 2, 0));
    }

    [Fact]
    public async Task RepeatedPaymentNotification_ChangesNothing()
    {
        var order = await OrderAsync();
        await ChargeAsync(order);
        var eventId = $"evt_{Guid.NewGuid():N}";
        var intent = shop.Stripe.IntentOf(order);

        await NotifyAsync(shop.Stripe.PaymentEvent("payment_intent.succeeded", intent, eventId));
        await StatusAsync(order, OrderStatus.Paid);
        await NotifyAsync(shop.Stripe.PaymentEvent("payment_intent.succeeded", intent, eventId));
        await NotifyAsync(shop.Stripe.PaymentEvent("payment_intent.succeeded", intent));

        // Give a wrong second pass time to show itself.
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Paid);
        (await StockAsync()).ShouldBe((InitialStock - 2, 0));
        shop.Stripe.RefundedFor(order).ShouldBe(0);
    }

    [Fact]
    public async Task ForgedPaymentNotification_DoesNotPayTheOrder()
    {
        var order = await OrderAsync();
        await ChargeAsync(order);
        using var forged = shop.Stripe.PaymentEvent("payment_intent.succeeded", shop.Stripe.IntentOf(order));
        forged.Headers.Remove("Stripe-Signature");
        forged.Headers.Add("Stripe-Signature", $"t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()},v1={new string('0', 64)}");

        using var stranger = shop.Anonymous();
        (await stranger.SendAsync(forged, TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.AwaitingValidation);
    }

    [Theory]
    [InlineData(FakeStripe.DeclinedCard)]
    [InlineData(FakeStripe.CardNeedingConfirmation)]
    public async Task RefusedCard_CancelsTheOrderAndFreesTheStock(string card)
    {
        var order = await OrderAsync(card);
        await EndGracePeriodAsync(order);

        await StatusAsync(order, OrderStatus.Cancelled);
        await StockBecomesAsync(InitialStock, 0);
        shop.Stripe.Charges.ShouldNotContain(c => c.OrderId == order);

        // The buyer tries another card.
        var retry = await OrderAsync();
        await PayAsync(retry);
    }

    [Fact]
    public async Task CancelledBeforePayment_IsNeverCharged()
    {
        var order = await OrderAsync();

        (await _buyer.DeleteAsync($"/api/v1/orders/{order}", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Cancelled);
        await StockBecomesAsync(InitialStock, 0);
        await SendAsync(new GracePeriodTimeout { Id = order });
        shop.Stripe.HasIntentFor(order).ShouldBeFalse();
    }

    [Fact]
    public async Task CancelledByTheShopAfterPayment_IsRefundedAndRestocked()
    {
        var order = await OrderAsync();
        await PayAsync(order);

        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/cancel", new { reason = "Broken in the warehouse" });

        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Cancelled);
        await RefundedAsync(order, TotalSubunits);
        await StockBecomesAsync(InitialStock, 0);
        await LedgerAsync(order, PaymentStatus.Refunded);
    }

    [Fact]
    public async Task ShortStripeOutageDuringARefund_StillReturnsTheMoney()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        shop.Stripe.FailNextRefundCalls(1);

        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/cancel", new { reason = "Out of stock" });

        await RefundedAsync(order, TotalSubunits);
        await LedgerAsync(order, PaymentStatus.Refunded);
    }

    [Fact]
    public async Task RefusedRefund_IsReportedToTheShop()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        shop.Stripe.RefuseNextRefund();

        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/cancel", new { reason = "Out of stock" });

        var number = (await JsonAsync(await _buyer.GetAsync($"/api/v1/orders/{order}", TestContext.Current.CancellationToken)))
            .GetProperty("orderNumber").GetString()!;
        await ShopFixture.EventuallyAsync(
            () => Task.FromResult(shop.Mail.SubjectsTo(ShopFixture.AlertEmail)),
            mails => mails.Any(m => m.Contains(number, StringComparison.Ordinal)),
            "a mail to the shop");
        await LedgerAsync(order, PaymentStatus.Completed);
    }

    [Fact]
    public async Task PaymentThatArrivesAfterTheCancellation_IsReturned()
    {
        var order = await OrderAsync();
        await ChargeAsync(order);
        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/cancel", new { reason = "Buyer called" });
        await StockBecomesAsync(InitialStock, 0);

        await NotifyAsync(shop.Stripe.PaymentEvent("payment_intent.succeeded", shop.Stripe.IntentOf(order)));

        await RefundedAsync(order, TotalSubunits);
        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Cancelled);
    }

    [Fact]
    public async Task LostAnswerToACharge_IsSettledByTheNotification()
    {
        var order = await OrderAsync();
        shop.Stripe.LoseNextChargeAnswer();
        await EndGracePeriodAsync(order);
        await LedgerAsync(order, PaymentStatus.OutcomeUnknown);
        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.AwaitingValidation);

        await NotifyAsync(shop.Stripe.PaymentEvent("payment_intent.succeeded", shop.Stripe.IntentOf(order)));

        await StatusAsync(order, OrderStatus.Paid);
        shop.Stripe.Charges.Count(c => c.OrderId == order).ShouldBe(1);
    }

    [Fact]
    public async Task CardForm_OpensAndSaysSoWhenStripeIsDown()
    {
        using var form = await PostAsync(_buyer, "/api/v1/payments/setup-intents");
        (await JsonAsync(form)).GetProperty("clientSecret").GetString().ShouldBe("seti_1_secret_x");

        shop.Stripe.Unreachable = true;
        try
        {
            using var down = await _buyer.PostAsync("/api/v1/payments/setup-intents", null, TestContext.Current.CancellationToken);
            (await down.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("Payment.SetupFailed");
            down.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            shop.Stripe.Unreachable = false;
        }
    }

    [Fact]
    public async Task PartialThenFullRefund_ReturnsExactlyWhatWasPaid()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/ship", new { carrier = "Post", trackingNumber = "GE1" });

        var partial = new
        {
            refundId = Guid.NewGuid(),
            reason = "One piece came back",
            items = new[] { new { productId = _product, quantity = 1 } },
            restock = true
        };
        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/partial-refund", partial);
        await RefundedAsync(order, 4000);
        await StockBecomesAsync(InitialStock - 1, 0);

        // The same form sent again returns nothing more.
        await _admin.PostAsJsonAsync($"/api/admin/shop/orders/{order}/partial-refund", partial, TestContext.Current.CancellationToken);
        await ShopFixture.EventuallyAsync(
            () => ReadAsync(order), o => o.PartlyRefundedAmount == Price, "40.00 returned on the order");

        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/refund", new { reason = "All came back", restock = true });
        await RefundedAsync(order, TotalSubunits);
        await StockBecomesAsync(InitialStock, 0);
    }

    [Fact]
    public async Task LostDispute_ClosesTheOrderWithoutASecondRefund()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        var intent = shop.Stripe.IntentOf(order);

        await NotifyAsync(FakeStripe.DisputeEvent("charge.dispute.created", intent, "needs_response", TotalSubunits));
        await StatusAsync(order, OrderStatus.OnHold);
        (await _admin.PostAsJsonAsync(
                $"/api/admin/shop/orders/{order}/ship",
                new { carrier = "Post", trackingNumber = "GE1" },
                TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        await NotifyAsync(FakeStripe.DisputeEvent("charge.dispute.closed", intent, "lost", TotalSubunits));
        await StatusAsync(order, OrderStatus.Cancelled);
        await StockBecomesAsync(InitialStock, 0);
        shop.Stripe.RefundedFor(order).ShouldBe(0);
    }

    [Fact]
    public async Task WonDispute_LetsTheOrderShip()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        var intent = shop.Stripe.IntentOf(order);

        await NotifyAsync(FakeStripe.DisputeEvent("charge.dispute.created", intent, "needs_response", TotalSubunits));
        await StatusAsync(order, OrderStatus.OnHold);
        await NotifyAsync(FakeStripe.DisputeEvent("charge.dispute.closed", intent, "won", TotalSubunits));
        await StatusAsync(order, OrderStatus.Paid);

        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/ship", new { carrier = "Post", trackingNumber = "GE1" });
        (await StockAsync()).ShouldBe((InitialStock - 2, 0));
    }

    [Fact]
    public async Task RefundMadeInTheStripeDashboard_ClosesTheOrder()
    {
        var order = await OrderAsync();
        await PayAsync(order);

        await NotifyAsync(FakeStripe.DashboardRefundEvent(shop.Stripe.IntentOf(order), TotalSubunits));

        await StatusAsync(order, OrderStatus.Cancelled);
        await StockBecomesAsync(InitialStock, 0);
        shop.Stripe.RefundedFor(order).ShouldBe(0);
    }

    [Fact]
    public async Task LastPieces_GoToOneBuyerOnly()
    {
        var buyers = Enumerable.Range(0, 6).Select(_ => shop.SignIn(Guid.NewGuid(), "customer")).ToList();
        var orders = await Task.WhenAll(buyers.Select(b => OrderAsync(buyer: b, quantity: 4)));

        // Ten pieces are enough for two orders of four.
        var statuses = await ShopFixture.EventuallyAsync(
            () => Task.WhenAll(orders.Select(ReadAsync)),
            all => all.Count(o => o.Status == OrderStatus.Cancelled) == 4,
            "four of six orders cancelled");
        statuses.Count(o => o.Status == OrderStatus.Submitted).ShouldBe(2);
        await StockBecomesAsync(InitialStock, 8);
        buyers.ForEach(b => b.Dispose());
    }

    [Fact]
    public async Task PhotosAddedToASavedProduct_AreShownWithOneMainPhoto()
    {
        foreach (var key in new[] { "products/front.jpg", "products/back.jpg" })
            await PostAsync(_vendor, $"/api/v1/products/{_product}/images", new { imageKey = key, displayOrder = 0, isPrimary = true });

        using var visitor = shop.Anonymous();
        var product = await visitor.GetFromJsonAsync<JsonElement>(
            $"/api/v1/products/{_product}", TestContext.Current.CancellationToken);

        var photos = product.GetProperty("images").EnumerateArray().ToList();
        photos.Count.ShouldBe(2);
        photos.Single(i => i.GetProperty("isPrimary").GetBoolean()).GetProperty("url").GetString()!.ShouldEndWith("products/back.jpg");
    }

    [Fact]
    public async Task ChangedPrice_IsNotChargedSilently()
    {
        using var newPrice = JsonContent.Create(
            new { amount = 60m, currency = "GEL" }, new MediaTypeHeaderValue("application/merge-patch+json"));
        using var priced = await _vendor.PatchAsync(
            $"/api/v1/products/{_product}/price", newPrice, TestContext.Current.CancellationToken);
        priced.IsSuccessStatusCode.ShouldBeTrue(await priced.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var key = Guid.NewGuid();
        using var response = await PlaceAsync(_buyer, FakeStripe.GoodCard, 2, key, Total);
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await StockAsync()).ShouldBe((InitialStock, 0));

        // The buyer accepts the new price on the same page, so the key is the same.
        using var accepted = await PlaceAsync(_buyer, FakeStripe.GoodCard, 2, key, 125m);
        var order = await IdAsync(accepted);
        await PayAsync(order);
        shop.Stripe.Charges.Where(c => c.OrderId == order).ShouldBe([(order, 12500, "gel")]);
    }

    [Fact]
    public async Task FirstOrderCoupon_LowersTheChargeOnce()
    {
        // 80.00 less ten percent, and 5.00 for the delivery.
        using var first = await PlaceAsync(_buyer, FakeStripe.GoodCard, 2, Guid.NewGuid(), 77m, ShopFixture.WelcomeCoupon);
        var order = await IdAsync(first);
        using var second = await PlaceAsync(_buyer, FakeStripe.GoodCard, 2, Guid.NewGuid(), 77m, ShopFixture.WelcomeCoupon);
        second.IsSuccessStatusCode.ShouldBeFalse();

        await PayAsync(order);
        shop.Stripe.Charges.Where(c => c.OrderId == order).ShouldBe([(order, 7700, "gel")]);

        await PostAsync(_admin, $"/api/admin/shop/orders/{order}/cancel", new { reason = "Broken" });
        await RefundedAsync(order, 7700);
    }

    [Fact]
    public async Task ForceCancelledPaidOrder_IsRefundedInFull()
    {
        var order = await OrderAsync();
        await PayAsync(order);

        // The role alone is not enough here.
        using var refused = await _admin.PostAsJsonAsync(
            $"/api/admin/orders/{order}/force-cancel", new { reason = "Stuck", refundAmount = 1m });
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        _admin.DefaultRequestHeaders.Add("X-Admin-Api-Key", ShopFixture.AdminApiKey);

        // The amount in the form is ignored: the buyer gets back what they paid.
        await PostAsync(_admin, $"/api/admin/orders/{order}/force-cancel", new { reason = "Stuck", refundAmount = 1m });

        await StatusAsync(order, OrderStatus.Cancelled);
        await RefundedAsync(order, TotalSubunits);
        await StockBecomesAsync(InitialStock, 0);
    }

    [Fact]
    public async Task AnotherBuyer_CanNeitherSeeNorCancelTheOrder()
    {
        var order = await OrderAsync();
        using var other = shop.SignIn(Guid.NewGuid(), "customer");

        (await other.GetAsync($"/api/v1/orders/{order}", TestContext.Current.CancellationToken)).IsSuccessStatusCode.ShouldBeFalse();
        (await other.DeleteAsync($"/api/v1/orders/{order}", TestContext.Current.CancellationToken)).IsSuccessStatusCode.ShouldBeFalse();
        (await other.PostAsJsonAsync($"/api/admin/shop/orders/{order}/refund", new { reason = "x" }, TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Submitted);
    }

    // ── Steps ───────────────────────────────────────────────────────────────

    private async Task<Guid> AddProductAsync()
    {
        var sku = $"SKU-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var category = await CreatedAsync(_vendor, "/api/v1/categories",
            new { name = $"Lamps {sku}", description = "Lamps", displayOrder = 1 });
        var product = await CreatedAsync(_vendor, "/api/v1/products",
            new { name = $"Lamp {sku}", description = "A lamp", sku, price = Price, currency = "GEL", categoryId = category });
        await CreatedAsync(_vendor, "/api/v1/inventory", new { productId = product, sku, initialQuantity = InitialStock });
        await PostAsync(_vendor, $"/api/v1/products/{product}/publish");
        return product;
    }

    /// <summary>Basket, price, order: the calls of the checkout page. Returns when the stock is held.</summary>
    private async Task<Guid> OrderAsync(
        string card = FakeStripe.GoodCard, Guid? key = null, HttpClient? buyer = null, int quantity = 2)
    {
        buyer ??= _buyer;
        await PostAsync(buyer, "/api/v1/basket/items", new { productId = _product, quantity });
        using var quoted = await PostAsync(buyer, "/api/v1/orders/quote",
            new { items = new[] { new { productId = _product, quantity } }, country = "GE" });
        var total = (await JsonAsync(quoted)).GetProperty("totalAmount").GetDecimal();
        total.ShouldBe((Price * quantity) + 5m);

        using var response = await PlaceAsync(buyer, card, quantity, key ?? Guid.NewGuid(), total);
        var order = await IdAsync(response);

        if (quantity == 2)
            await ShopFixture.EventuallyAsync(StockAsync, s => s.Reserved == 2, "two pieces held");
        return order;
    }

    private async Task<HttpResponseMessage> PlaceAsync(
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
            items = new[] { new { productId = _product, quantity } },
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
    private async Task EndGracePeriodAsync(Guid order) =>
        await ShopFixture.EventuallyAsync(
            async () =>
            {
                await SendAsync(new GracePeriodTimeout { Id = order });
                return await ReadAsync(order);
            },
            o => o.Status != OrderStatus.Submitted,
            "the grace period to end");

    private async Task ChargeAsync(Guid order)
    {
        await EndGracePeriodAsync(order);
        await ShopFixture.EventuallyAsync(
            async () =>
            {
                using var scope = shop.Services.CreateScope();
                var payment = await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>()
                    .Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.OrderId == order);
                return payment?.ExternalTransactionId;
            },
            id => id is not null,
            "a payment at Stripe");
    }

    private async Task PayAsync(Guid order)
    {
        await ChargeAsync(order);
        await NotifyAsync(shop.Stripe.PaymentEvent("payment_intent.succeeded", shop.Stripe.IntentOf(order)));
        await StatusAsync(order, OrderStatus.Paid);
    }

    private async Task NotifyAsync(HttpRequestMessage notification)
    {
        using var stripe = shop.Anonymous();
        using (notification)
        {
            using var response = await stripe.SendAsync(notification, TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }
    }

    private async Task SendAsync(object message)
    {
        using var scope = shop.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync(message);
    }

    // ── Checks ──────────────────────────────────────────────────────────────

    private sealed record OrderView(OrderStatus Status, string? TrackingNumber, decimal PartlyRefundedAmount);

    private async Task<OrderView> ReadAsync(Guid order)
    {
        using var scope = shop.Services.CreateScope();
        var row = await scope.ServiceProvider
            .GetRequiredService<NetCommerce.Ordering.Infrastructure.Persistence.OrderingDbContext>()
            .Orders.AsNoTracking().Include(o => o.Refunds).SingleAsync(o => o.Id == order);
        return new OrderView(row.Status, row.TrackingNumber, row.PartlyRefundedAmount);
    }

    private async Task StatusAsync(Guid order, OrderStatus expected) =>
        await ShopFixture.EventuallyAsync(() => ReadAsync(order), o => o.Status == expected, $"order {expected}");

    private async Task RefundedAsync(Guid order, long subunits) =>
        await ShopFixture.EventuallyAsync(
            () => Task.FromResult(shop.Stripe.RefundedFor(order)), r => r == subunits, $"{subunits} refunded");

    private async Task LedgerAsync(Guid order, PaymentStatus expected) =>
        await ShopFixture.EventuallyAsync(
            async () =>
            {
                using var scope = shop.Services.CreateScope();
                return (await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>()
                    .Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.OrderId == order))?.Status;
            },
            s => s == expected,
            $"payment {expected}");

    private async Task<(int Quantity, int Reserved)> StockAsync()
    {
        using var visitor = shop.SignIn(Guid.NewGuid(), "vendor");
        var stock = await JsonAsync(await visitor.GetAsync($"/api/v1/inventory/product/{_product}"));
        return (stock.GetProperty("quantity").GetInt32(), stock.GetProperty("reservedQuantity").GetInt32());
    }

    private async Task StockBecomesAsync(int quantity, int reserved) =>
        await ShopFixture.EventuallyAsync(
            StockAsync, s => s == (quantity, reserved), $"stock {quantity} with {reserved} held");

    private async Task MailsAsync(int count)
    {
        var mails = await ShopFixture.EventuallyAsync(
            () => Task.FromResult(shop.Mail.SubjectsTo($"{_buyerId}@example.com")),
            m => m.Count >= count,
            $"{count} mails to the buyer");
        mails.Count.ShouldBe(count, string.Join(" | ", mails));
        shop.Mail.SubjectsTo("someone.else@example.com").ShouldBeEmpty();
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object? body = null)
    {
        var response = await client.PostAsync(url, body is null ? null : JsonContent.Create(body));
        response.IsSuccessStatusCode.ShouldBeTrue(
            $"POST {url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return response;
    }

    private static async Task<Guid> CreatedAsync(HttpClient client, string url, object body)
    {
        using var response = await PostAsync(client, url, body);
        return await IdAsync(response);
    }

    private static async Task<Guid> IdAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await JsonAsync(response);
        return body.ValueKind == JsonValueKind.String ? body.GetGuid() : body.GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonElement.Parse(await response.Content.ReadAsStringAsync());
}
