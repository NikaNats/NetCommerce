using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Tests.Fakers;
using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>
///     Money-critical checkout invariants on the Order aggregate: the shipping
///     fee is part of what the customer is charged, the payment method the saga
///     charges is captured exactly once at checkout, and coupons (FIRSTORDER in
///     particular) are recorded so reuse can be enforced.
/// </summary>
public class OrderCheckoutInvariantsTests
{
    private static Order NewOrder() =>
        Order.Create(Guid.NewGuid(), ShippingAddressFaker.Generate(), Guid.NewGuid().ToString());

    private static void AddLine(Order order, decimal unitPrice, int quantity = 1, string currency = "GEL")
    {
        var price = Money.Create(unitPrice, currency);
        var breakdown = PriceBreakdown.CreateFromLineTotals(unitPrice, quantity, 0, 0, 0, "None", currency);
        order.AddItem(Guid.NewGuid(), "Item", price, quantity, 1m, breakdown);
    }

    private static Order PaidOrder()
    {
        var order = NewOrder();
        AddLine(order, 100m);
        order.ConfirmGracePeriod();
        order.MarkAsPaid("pi_123");
        return order;
    }

    #region Shipping cost

    [Fact]
    public void NewOrder_ShouldStartWithZeroShippingCost()
    {
        NewOrder().ShippingCost.Amount.ShouldBe(0m);
    }

    [Fact]
    public void SetShippingCost_ShouldBeIncludedInTotal()
    {
        var order = NewOrder();
        AddLine(order, 50m, quantity: 2);

        order.SetShippingCost(Money.Create(7.50m, "GEL"));

        order.ShippingCost.Amount.ShouldBe(7.50m);
        order.TotalAmount.Amount.ShouldBe(107.50m);
        order.TotalAmount.Currency.ShouldBe("GEL");
    }

    [Fact]
    public void SetShippingCost_Twice_ShouldReplaceNotAccumulate()
    {
        var order = NewOrder();
        AddLine(order, 40m);

        order.SetShippingCost(Money.Create(10m, "GEL"));
        order.SetShippingCost(Money.Create(5m, "GEL"));

        order.TotalAmount.Amount.ShouldBe(45m);
    }

    [Fact]
    public void FreeShipping_ShouldLeaveTotalEqualToItems()
    {
        var order = NewOrder();
        AddLine(order, 250m);

        order.SetShippingCost(Money.Zero("GEL"));

        order.TotalAmount.Amount.ShouldBe(250m);
    }

    [Fact]
    public void AddingItemAfterShipping_ShouldKeepShippingInTotal()
    {
        var order = NewOrder();
        AddLine(order, 20m);
        order.SetShippingCost(Money.Create(5m, "GEL"));

        AddLine(order, 30m);

        order.TotalAmount.Amount.ShouldBe(55m);
    }

    [Fact]
    public void SetShippingCost_InDifferentCurrency_ShouldThrowAndLeaveTotalUnchanged()
    {
        var order = NewOrder();
        AddLine(order, 100m, currency: "GEL");

        Should.Throw<InvalidOperationException>(() => order.SetShippingCost(Money.Create(5m, "USD")));

        order.ShippingCost.Amount.ShouldBe(0m);
        order.TotalAmount.Amount.ShouldBe(100m);
    }

    [Fact]
    public void SetShippingCost_Null_ShouldThrow()
    {
        Should.Throw<ArgumentNullException>(() => NewOrder().SetShippingCost(null!));
    }

    [Fact]
    public void SetShippingCost_AfterGracePeriod_ShouldThrow()
    {
        var order = NewOrder();
        AddLine(order, 100m);
        order.ConfirmGracePeriod();

        Should.Throw<InvalidOperationException>(() => order.SetShippingCost(Money.Create(5m, "GEL")));
        order.TotalAmount.Amount.ShouldBe(100m);
    }

    [Fact]
    public void SetShippingCost_OnPaidOrder_ShouldThrow()
    {
        var order = PaidOrder();

        Should.Throw<InvalidOperationException>(() => order.SetShippingCost(Money.Create(5m, "GEL")));
    }

    [Fact]
    public void SetShippingCost_OnShadowOrder_ShouldThrow()
    {
        var shadow = Order.CreateShadowOrder(
            "pi_ghost", Money.Create(80m, "GEL"), ShippingAddressFaker.Generate(), "finance@test", "ghost charge");

        shadow.ShippingCost.Amount.ShouldBe(0m);
        Should.Throw<InvalidOperationException>(() => shadow.SetShippingCost(Money.Create(5m, "GEL")));
        shadow.TotalAmount.Amount.ShouldBe(80m);
    }

    #endregion

    #region Payment method

    [Fact]
    public void SetPaymentMethod_ShouldStoreTrimmedToken()
    {
        var order = NewOrder();

        order.SetPaymentMethod("  pm_card_visa  ");

        order.PaymentMethodToken.ShouldBe("pm_card_visa");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void SetPaymentMethod_Blank_ShouldThrow(string? token)
    {
        var order = NewOrder();

        Should.Throw<ArgumentException>(() => order.SetPaymentMethod(token!));
        order.PaymentMethodToken.ShouldBeNull();
    }

    [Fact]
    public void SetPaymentMethod_AfterGracePeriod_ShouldThrow()
    {
        var order = NewOrder();
        AddLine(order, 10m);
        order.SetPaymentMethod("pm_original");
        order.ConfirmGracePeriod();

        Should.Throw<InvalidOperationException>(() => order.SetPaymentMethod("pm_swapped"));
        order.PaymentMethodToken.ShouldBe("pm_original");
    }

    [Fact]
    public void SetPaymentMethod_OnCancelledOrder_ShouldThrow()
    {
        var order = NewOrder();
        order.Cancel("changed my mind");

        Should.Throw<InvalidOperationException>(() => order.SetPaymentMethod("pm_card_visa"));
    }

    #endregion

    #region Coupons

    [Fact]
    public void ApplyCoupon_ShouldNormaliseCodeAndFlagFirstOrder()
    {
        var order = NewOrder();

        order.ApplyCoupon("  firstorder ", firstOrderOnly: true);

        order.CouponCode.ShouldBe("FIRSTORDER");
        order.UsedFirstOrderCoupon.ShouldBeTrue();
    }

    [Fact]
    public void ApplyCoupon_RegularCoupon_ShouldNotFlagFirstOrder()
    {
        var order = NewOrder();

        order.ApplyCoupon("SUMMER10", firstOrderOnly: false);

        order.CouponCode.ShouldBe("SUMMER10");
        order.UsedFirstOrderCoupon.ShouldBeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void ApplyCoupon_Blank_ShouldThrow(string? code)
    {
        var order = NewOrder();

        Should.Throw<ArgumentException>(() => order.ApplyCoupon(code!, firstOrderOnly: true));
        order.CouponCode.ShouldBeNull();
        order.UsedFirstOrderCoupon.ShouldBeFalse();
    }

    [Fact]
    public void ApplyCoupon_AfterPayment_ShouldThrow()
    {
        var order = PaidOrder();

        Should.Throw<InvalidOperationException>(() => order.ApplyCoupon("FIRSTORDER", firstOrderOnly: true));
        order.UsedFirstOrderCoupon.ShouldBeFalse();
    }

    #endregion
}
