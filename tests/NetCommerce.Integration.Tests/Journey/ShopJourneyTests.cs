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
///     What a buyer and the shop's staff do, over HTTP, against the whole Shop. Each test checks the
///     three things that must agree in the end: the order, the stock and the money at Stripe.
/// </summary>
public sealed class ShopJourneyTests(ShopFixture shop) : ShopJourney(shop), IClassFixture<ShopFixture>
{
    [Fact]
    public async Task PaidOrder_ShipsAndArrives()
    {
        var order = await OrderAsync();
        (await StockAsync()).ShouldBe((InitialStock, 2));

        await PayAsync(order);

        Shop.Stripe.Charges.Where(c => c.OrderId == order).ShouldBe([(order, TotalSubunits, "gel")]);
        (await StockAsync()).ShouldBe((InitialStock - 2, 0));

        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/ship", new { carrier = "Post", trackingNumber = "GE123" });
        var shipped = await ReadAsync(order);
        shipped.Status.ShouldBe(OrderStatus.Shipped);
        shipped.TrackingNumber.ShouldBe("GE123");

        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/deliver");

        // The buyer's own page.
        var page = await JsonAsync(await Buyer.GetAsync($"/api/v1/orders/{order}", TestContext.Current.CancellationToken));
        page.GetProperty("status").GetInt32().ShouldBe((int)OrderStatus.Delivered);
        page.GetProperty("totalAmount").GetDecimal().ShouldBe(Total);

        // Placed, paid, on its way, delivered.
        await MailsAsync(4);
        Shop.Stripe.RefundedFor(order).ShouldBe(0);
    }

    [Fact]
    public async Task SameOrderSentTwice_IsPlacedAndChargedOnce()
    {
        var key = Guid.NewGuid();
        var first = await OrderAsync(key: key);
        var second = await OrderAsync(key: key);

        second.ShouldBe(first);
        await PayAsync(first);
        Shop.Stripe.Charges.Count(c => c.OrderId == first).ShouldBe(1);
        (await StockAsync()).ShouldBe((InitialStock - 2, 0));
    }

    [Fact]
    public async Task RepeatedPaymentNotification_ChangesNothing()
    {
        var order = await OrderAsync();
        await ChargeAsync(order);
        var eventId = $"evt_{Guid.NewGuid():N}";
        var intent = Shop.Stripe.IntentOf(order);

        await NotifyAsync(Shop.Stripe.PaymentEvent("payment_intent.succeeded", intent, eventId));
        await StatusAsync(order, OrderStatus.Paid);
        await NotifyAsync(Shop.Stripe.PaymentEvent("payment_intent.succeeded", intent, eventId));
        await NotifyAsync(Shop.Stripe.PaymentEvent("payment_intent.succeeded", intent));

        // Give a wrong second pass time to show itself.
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Paid);
        (await StockAsync()).ShouldBe((InitialStock - 2, 0));
        Shop.Stripe.RefundedFor(order).ShouldBe(0);
    }

    [Fact]
    public async Task ForgedPaymentNotification_DoesNotPayTheOrder()
    {
        var order = await OrderAsync();
        await ChargeAsync(order);
        using var forged = Shop.Stripe.PaymentEvent("payment_intent.succeeded", Shop.Stripe.IntentOf(order));
        forged.Headers.Remove("Stripe-Signature");
        forged.Headers.Add("Stripe-Signature", $"t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()},v1={new string('0', 64)}");

        using var stranger = Shop.Anonymous();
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
        Shop.Stripe.Charges.ShouldNotContain(c => c.OrderId == order);

        // The buyer tries another card.
        var retry = await OrderAsync();
        await PayAsync(retry);
    }

    [Fact]
    public async Task CancelledBeforePayment_IsNeverCharged()
    {
        var order = await OrderAsync();

        (await Buyer.DeleteAsync($"/api/v1/orders/{order}", TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Cancelled);
        await StockBecomesAsync(InitialStock, 0);
        await SendAsync(new GracePeriodTimeout { Id = order });
        Shop.Stripe.HasIntentFor(order).ShouldBeFalse();
    }

    [Fact]
    public async Task CancelledByTheShopAfterPayment_IsRefundedAndRestocked()
    {
        var order = await OrderAsync();
        await PayAsync(order);

        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/cancel", new { reason = "Broken in the warehouse" });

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
        Shop.Stripe.FailNextRefundCalls(1);

        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/cancel", new { reason = "Out of stock" });

        await RefundedAsync(order, TotalSubunits);
        await LedgerAsync(order, PaymentStatus.Refunded);
    }

    [Fact]
    public async Task RefusedRefund_IsReportedToTheShop()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        Shop.Stripe.RefuseNextRefund();

        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/cancel", new { reason = "Out of stock" });

        var number = (await JsonAsync(await Buyer.GetAsync($"/api/v1/orders/{order}", TestContext.Current.CancellationToken)))
            .GetProperty("orderNumber").GetString()!;
        await ShopFixture.EventuallyAsync(
            () => Task.FromResult(Shop.Mail.SubjectsTo(ShopFixture.AlertEmail)),
            mails => mails.Any(m => m.Contains(number, StringComparison.Ordinal)),
            "a mail to the shop");
        await LedgerAsync(order, PaymentStatus.Completed);
    }

    [Fact]
    public async Task PaymentThatArrivesAfterTheCancellation_IsReturned()
    {
        var order = await OrderAsync();
        await ChargeAsync(order);
        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/cancel", new { reason = "Buyer called" });
        await StockBecomesAsync(InitialStock, 0);

        await NotifyAsync(Shop.Stripe.PaymentEvent("payment_intent.succeeded", Shop.Stripe.IntentOf(order)));

        await RefundedAsync(order, TotalSubunits);
        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Cancelled);
    }

    [Fact]
    public async Task LostAnswerToACharge_IsSettledByTheNotification()
    {
        var order = await OrderAsync();
        Shop.Stripe.LoseNextChargeAnswer();
        await EndGracePeriodAsync(order);
        await LedgerAsync(order, PaymentStatus.OutcomeUnknown);
        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.AwaitingValidation);

        await NotifyAsync(Shop.Stripe.PaymentEvent("payment_intent.succeeded", Shop.Stripe.IntentOf(order)));

        await StatusAsync(order, OrderStatus.Paid);
        Shop.Stripe.Charges.Count(c => c.OrderId == order).ShouldBe(1);
    }

    [Fact]
    public async Task CardForm_OpensAndSaysSoWhenStripeIsDown()
    {
        using var form = await PostAsync(Buyer, "/api/v1/payments/setup-intents");
        (await JsonAsync(form)).GetProperty("clientSecret").GetString().ShouldBe("seti_1_secret_x");

        Shop.Stripe.Unreachable = true;
        try
        {
            using var down = await Buyer.PostAsync("/api/v1/payments/setup-intents", null, TestContext.Current.CancellationToken);
            (await down.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("Payment.SetupFailed");
            down.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            Shop.Stripe.Unreachable = false;
        }
    }

    [Fact]
    public async Task PartialThenFullRefund_ReturnsExactlyWhatWasPaid()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/ship", new { carrier = "Post", trackingNumber = "GE1" });

        var partial = new
        {
            refundId = Guid.NewGuid(),
            reason = "One piece came back",
            items = new[] { new { productId = Product, quantity = 1 } },
            restock = true
        };
        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/partial-refund", partial);
        await RefundedAsync(order, 4000);
        await StockBecomesAsync(InitialStock - 1, 0);

        // The same form sent again returns nothing more.
        await Admin.PostAsJsonAsync($"/api/admin/shop/orders/{order}/partial-refund", partial, TestContext.Current.CancellationToken);
        await ShopFixture.EventuallyAsync(
            () => ReadAsync(order), o => o.PartlyRefundedAmount == Price, "40.00 returned on the order");

        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/refund", new { reason = "All came back", restock = true });
        await RefundedAsync(order, TotalSubunits);
        await StockBecomesAsync(InitialStock, 0);
    }

    [Fact]
    public async Task LostDispute_ClosesTheOrderWithoutASecondRefund()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        var intent = Shop.Stripe.IntentOf(order);

        await NotifyAsync(FakeStripe.DisputeEvent("charge.dispute.created", intent, "needs_response", TotalSubunits));
        await StatusAsync(order, OrderStatus.OnHold);
        (await Admin.PostAsJsonAsync(
                $"/api/admin/shop/orders/{order}/ship",
                new { carrier = "Post", trackingNumber = "GE1" },
                TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        await NotifyAsync(FakeStripe.DisputeEvent("charge.dispute.closed", intent, "lost", TotalSubunits));
        await StatusAsync(order, OrderStatus.Cancelled);
        await StockBecomesAsync(InitialStock, 0);
        Shop.Stripe.RefundedFor(order).ShouldBe(0);
    }

    [Fact]
    public async Task WonDispute_LetsTheOrderShip()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        var intent = Shop.Stripe.IntentOf(order);

        await NotifyAsync(FakeStripe.DisputeEvent("charge.dispute.created", intent, "needs_response", TotalSubunits));
        await StatusAsync(order, OrderStatus.OnHold);
        await NotifyAsync(FakeStripe.DisputeEvent("charge.dispute.closed", intent, "won", TotalSubunits));
        await StatusAsync(order, OrderStatus.Paid);

        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/ship", new { carrier = "Post", trackingNumber = "GE1" });
        (await StockAsync()).ShouldBe((InitialStock - 2, 0));
    }

    [Fact]
    public async Task RefundMadeInTheStripeDashboard_ClosesTheOrder()
    {
        var order = await OrderAsync();
        await PayAsync(order);

        await NotifyAsync(FakeStripe.DashboardRefundEvent(Shop.Stripe.IntentOf(order), TotalSubunits));

        await StatusAsync(order, OrderStatus.Cancelled);
        await StockBecomesAsync(InitialStock, 0);
        Shop.Stripe.RefundedFor(order).ShouldBe(0);
    }

    [Fact]
    public async Task LastPieces_GoToOneBuyerOnly()
    {
        var buyers = Enumerable.Range(0, 6).Select(_ => Shop.SignIn(Guid.NewGuid(), "customer")).ToList();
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
            await PostAsync(Vendor, $"/api/v1/products/{Product}/images", new { imageKey = key, displayOrder = 0, isPrimary = true });

        using var visitor = Shop.Anonymous();
        var product = await visitor.GetFromJsonAsync<JsonElement>(
            $"/api/v1/products/{Product}", TestContext.Current.CancellationToken);

        var photos = product.GetProperty("images").EnumerateArray().ToList();
        photos.Count.ShouldBe(2);
        photos.Single(i => i.GetProperty("isPrimary").GetBoolean()).GetProperty("url").GetString()!.ShouldEndWith("products/back.jpg");
    }

    [Fact]
    public async Task ChangedPrice_IsNotChargedSilently()
    {
        using var newPrice = JsonContent.Create(
            new { amount = 60m, currency = "GEL" }, new MediaTypeHeaderValue("application/merge-patch+json"));
        using var priced = await Vendor.PatchAsync(
            $"/api/v1/products/{Product}/price", newPrice, TestContext.Current.CancellationToken);
        priced.IsSuccessStatusCode.ShouldBeTrue(await priced.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var key = Guid.NewGuid();
        using var response = await PlaceAsync(Buyer, FakeStripe.GoodCard, 2, key, Total);
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await StockAsync()).ShouldBe((InitialStock, 0));

        // The buyer accepts the new price on the same page, so the key is the same.
        using var accepted = await PlaceAsync(Buyer, FakeStripe.GoodCard, 2, key, 125m);
        var order = await IdAsync(accepted);
        await PayAsync(order);
        Shop.Stripe.Charges.Where(c => c.OrderId == order).ShouldBe([(order, 12500, "gel")]);
    }

    [Fact]
    public async Task FirstOrderCoupon_LowersTheChargeOnce()
    {
        // 80.00 less ten percent, and 5.00 for the delivery.
        using var first = await PlaceAsync(Buyer, FakeStripe.GoodCard, 2, Guid.NewGuid(), 77m, ShopFixture.WelcomeCoupon);
        var order = await IdAsync(first);
        using var second = await PlaceAsync(Buyer, FakeStripe.GoodCard, 2, Guid.NewGuid(), 77m, ShopFixture.WelcomeCoupon);
        second.IsSuccessStatusCode.ShouldBeFalse();

        await PayAsync(order);
        Shop.Stripe.Charges.Where(c => c.OrderId == order).ShouldBe([(order, 7700, "gel")]);

        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/cancel", new { reason = "Broken" });
        await RefundedAsync(order, 7700);
    }

    [Fact]
    public async Task ForceCancelledPaidOrder_IsRefundedInFull()
    {
        var order = await OrderAsync();
        await PayAsync(order);

        // The role alone is not enough here.
        using var refused = await Admin.PostAsJsonAsync(
            $"/api/admin/orders/{order}/force-cancel", new { reason = "Stuck", refundAmount = 1m });
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        Admin.DefaultRequestHeaders.Add("X-Admin-Api-Key", ShopFixture.AdminApiKey);

        // The amount in the form is ignored: the buyer gets back what they paid.
        await PostAsync(Admin, $"/api/admin/orders/{order}/force-cancel", new { reason = "Stuck", refundAmount = 1m });

        await StatusAsync(order, OrderStatus.Cancelled);
        await RefundedAsync(order, TotalSubunits);
        await StockBecomesAsync(InitialStock, 0);
    }

    [Fact]
    public async Task AnotherBuyer_CanNeitherSeeNorCancelTheOrder()
    {
        var order = await OrderAsync();
        using var other = Shop.SignIn(Guid.NewGuid(), "customer");

        (await other.GetAsync($"/api/v1/orders/{order}", TestContext.Current.CancellationToken)).IsSuccessStatusCode.ShouldBeFalse();
        (await other.DeleteAsync($"/api/v1/orders/{order}", TestContext.Current.CancellationToken)).IsSuccessStatusCode.ShouldBeFalse();
        (await other.PostAsJsonAsync($"/api/admin/shop/orders/{order}/refund", new { reason = "x" }, TestContext.Current.CancellationToken))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Submitted);
    }
}
