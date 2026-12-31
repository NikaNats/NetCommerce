#nullable enable
using System.Net;
using System.Net.Http.Json;
using NetCommerce.Api.Endpoints.Admin;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Payments.Domain.Transactions;
using Shouldly;

namespace NetCommerce.Integration.Tests.Journey;

/// <summary>
///     The staff steps in when an order is stuck. These buttons skip the normal path, so each test
///     checks again that the order, the stock and the money at Stripe agree in the end.
/// </summary>
public sealed class ShopRecoveryTests(ShopFixture shop) : ShopJourney(shop), IClassFixture<ShopFixture>
{
    [Fact]
    public async Task PaymentConfirmedByHand_PaysTheOrderOnce()
    {
        var order = await OrderAsync();
        await ChargeAsync(order);
        var intent = Shop.Stripe.IntentOf(order);

        await RecoverAsync(order, "override-payment-status",
            new { paymentStatus = "Succeeded", stripeChargeId = intent, reason = "Seen at Stripe" });

        await StatusAsync(order, OrderStatus.Paid);
        await StockBecomesAsync(InitialStock - 2, 0);

        // Stripe's own notification comes after all.
        await NotifyAsync(Shop.Stripe.PaymentEvent("payment_intent.succeeded", intent));
        await LedgerAsync(order, PaymentStatus.Completed);
        await StaysAsync(order, OrderStatus.Paid, InitialStock - 2);
        Shop.Stripe.Charges.Count(c => c.OrderId == order).ShouldBe(1);
        Shop.Stripe.RefundedFor(order).ShouldBe(0);
    }

    [Fact]
    public async Task PaymentRejectedByHand_FreesTheStock_AndMoneyThatWasTakenGoesBack()
    {
        var order = await OrderAsync();
        await ChargeAsync(order);

        await RecoverAsync(order, "override-payment-status",
            new { paymentStatus = "Failed", stripeChargeId = (string?)null, reason = "Not found at Stripe" });
        await StatusAsync(order, OrderStatus.Cancelled);
        await StockBecomesAsync(InitialStock, 0);

        // The operator was wrong: Stripe did take the money.
        await NotifyAsync(Shop.Stripe.PaymentEvent("payment_intent.succeeded", Shop.Stripe.IntentOf(order)));
        await RefundedAsync(order, TotalSubunits);
        await StaysAsync(order, OrderStatus.Cancelled, InitialStock);
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("Canceled")]
    [InlineData("Suceeded")]
    public async Task PaidOrder_IsNotUndoneByAWrongPaymentStatus(string status)
    {
        var order = await OrderAsync();
        await PayAsync(order);
        await StockBecomesAsync(InitialStock - 2, 0);

        await Should.ThrowAsync<InvalidOperationException>(
            () => SendAsync(new OverridePaymentStatusCommand(order, status, null, "Mistake", "nino")));

        await StaysAsync(order, OrderStatus.Paid, InitialStock - 2);
    }

    [Fact]
    public async Task ForceCompletedPaidOrder_IsDelivered_AndNotChargedAgain()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        await StockBecomesAsync(InitialStock - 2, 0);

        await RecoverAsync(order, "force-complete", new { reason = "Handed over in the shop" });
        await StatusAsync(order, OrderStatus.Delivered);

        await StaysAsync(order, OrderStatus.Delivered, InitialStock - 2);
        Shop.Stripe.Charges.Count(c => c.OrderId == order).ShouldBe(1);
        Shop.Stripe.RefundedFor(order).ShouldBe(0);
    }

    [Fact]
    public async Task OrderThatWasNeverPaid_CannotBeForceCompleted_AndCanStillBePaid()
    {
        var order = await OrderAsync();

        await Should.ThrowAsync<InvalidOperationException>(
            () => SendAsync(new ForceCompleteOrderSagaCommand(order, "Mistake", "nino", DateTimeOffset.UtcNow)));
        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Submitted);

        await PayAsync(order);
        await StockBecomesAsync(InitialStock - 2, 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetryWhileThePaymentIsOpen_NeitherCancelsNorChargesAgain(bool allStuckOrders)
    {
        var order = await OrderAsync();
        await ChargeAsync(order);

        if (allStuckOrders)
            await PostAsync(Elevated(), "/api/admin/orders/bulk-retry-stuck", new { sagaState = "ProcessingPayment" });
        else
            await RecoverAsync(order, "retry-step", new { step = "ProcessingPayment" });

        // Two held pieces: the order still waits for its payment.
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.AwaitingValidation);
        (await StockAsync()).ShouldBe((InitialStock, 2));

        await PayAsync(order);
        await StockBecomesAsync(InitialStock - 2, 0);
        Shop.Stripe.Charges.Count(c => c.OrderId == order).ShouldBe(1);
    }

    [Theory]
    [InlineData("force-complete")]
    [InlineData("override-payment-status")]
    [InlineData("force-cancel")]
    [InlineData("retry-step")]
    public async Task RecoveryButtons_NeedTheAdminRoleAndTheKey(string button)
    {
        var order = await OrderAsync();
        var form = new
        {
            reason = "Please", refundAmount = Total, paymentStatus = "Succeeded", step = "InGracePeriod"
        };

        using var stranger = Shop.Anonymous();
        using var buyerWithKey = Shop.SignIn(Guid.NewGuid(), "customer");
        using var vendorWithKey = Shop.SignIn(Guid.NewGuid(), "vendor");
        using var adminWithWrongKey = Shop.SignIn(Guid.NewGuid(), "admin");
        stranger.DefaultRequestHeaders.Add("X-Admin-Api-Key", ShopFixture.AdminApiKey);
        buyerWithKey.DefaultRequestHeaders.Add("X-Admin-Api-Key", ShopFixture.AdminApiKey);
        vendorWithKey.DefaultRequestHeaders.Add("X-Admin-Api-Key", ShopFixture.AdminApiKey);
        adminWithWrongKey.DefaultRequestHeaders.Add("X-Admin-Api-Key", ShopFixture.AdminApiKey + "x");

        (await PressAsync(stranger)).ShouldBe(HttpStatusCode.Unauthorized);
        foreach (var person in new[] { buyerWithKey, vendorWithKey, adminWithWrongKey, Admin })
            (await PressAsync(person)).ShouldBe(HttpStatusCode.Forbidden);

        await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        (await ReadAsync(order)).Status.ShouldBe(OrderStatus.Submitted);

        async Task<HttpStatusCode> PressAsync(HttpClient person)
        {
            using var response = await person.PostAsJsonAsync(
                $"/api/admin/orders/{order}/{button}", form, TestContext.Current.CancellationToken);
            return response.StatusCode;
        }
    }

    [Fact]
    public async Task PartialRefundSentBackByTheBank_IsReported_AndCanBeMadeAgain()
    {
        var order = await OrderAsync();
        await PayAsync(order);
        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/ship", new { carrier = "Post", trackingNumber = "GE1" });
        await RefundOnePieceAsync();
        await RefundedAsync(order, 4000);
        await ShopFixture.EventuallyAsync(
            () => ReadAsync(order), o => o.PartlyRefundedAmount == Price, "40.00 returned on the order");
        var alerts = Shop.Mail.SubjectsTo(ShopFixture.FinanceEmail).Count;

        await NotifyAsync(Shop.Stripe.RefundFailedEvent(Shop.Stripe.IntentOf(order)));

        await ShopFixture.EventuallyAsync(
            () => ReadAsync(order), o => o.PartlyRefundedAmount == 0m, "nothing returned on the order");
        await ShopFixture.EventuallyAsync(
            () => Task.FromResult(Shop.Mail.SubjectsTo(ShopFixture.FinanceEmail).Count), n => n > alerts, "a mail about the money");
        Shop.Stripe.RefundedFor(order).ShouldBe(0);

        await RefundOnePieceAsync();
        await RefundedAsync(order, 4000);
        await PostAsync(Admin, $"/api/admin/shop/orders/{order}/refund", new { reason = "All came back", restock = false });
        await RefundedAsync(order, TotalSubunits);
        await LedgerAsync(order, PaymentStatus.Refunded);

        async Task RefundOnePieceAsync() => await PostAsync(Admin, $"/api/admin/shop/orders/{order}/partial-refund", new
        {
            refundId = Guid.NewGuid(),
            reason = "Damaged",
            items = new[] { new { productId = Product, quantity = 1 } },
            restock = false
        });
    }

    /// <summary>The admin with the second factor.</summary>
    private HttpClient Elevated()
    {
        if (!Admin.DefaultRequestHeaders.Contains("X-Admin-Api-Key"))
            Admin.DefaultRequestHeaders.Add("X-Admin-Api-Key", ShopFixture.AdminApiKey);
        return Admin;
    }

    private async Task RecoverAsync(Guid order, string button, object form)
    {
        using var accepted = await PostAsync(Elevated(), $"/api/admin/orders/{order}/{button}", form);
        accepted.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    /// <summary>Gives a wrong late step time to show itself.</summary>
    private async Task StaysAsync(Guid order, OrderStatus status, int stock)
    {
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        (await ReadAsync(order)).Status.ShouldBe(status);
        (await StockAsync()).ShouldBe((stock, 0));
    }
}
