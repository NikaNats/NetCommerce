using NetCommerce.Domain.Shared;
using NetCommerce.Ordering.Domain.Orders;
using Shouldly;

namespace NetCommerce.Domain.Tests.Ordering;

public class OrderPartialRefundTests
{
    private static readonly Guid Mug = Guid.NewGuid();
    private static readonly Guid Lamp = Guid.NewGuid();

    [Fact]
    public void UnitsRefundedOneByOne_ReturnExactlyWhatTheLineCost()
    {
        // 3 mugs for 10.00 after a discount: a third of it is not a whole number of tetri.
        var order = ShippedOrder(mugLineTotal: 10.00m);

        var amounts = Enumerable.Range(0, 3).Select(_ => Refund(order, (Mug, 1)).Amount).ToList();

        amounts.ShouldBe([3.33m, 3.34m, 3.33m]);
        amounts.Sum().ShouldBe(10.00m);
        Should.Throw<InvalidOperationException>(() => Refund(order, (Mug, 1)));
    }

    [Fact]
    public void FailedRefund_CanBeRequestedAgain_WithoutLosingATetri()
    {
        var order = ShippedOrder(mugLineTotal: 10.00m);
        var first = Refund(order, (Mug, 1));
        Refund(order, (Mug, 1));

        order.FailPartialRefund(first.Id, "Refused").ShouldBeTrue();
        Refund(order, (Mug, 2));

        order.Refunds.Where(r => r.Status != OrderRefundStatus.Failed).Sum(r => r.Amount).ShouldBe(10.00m);
    }

    [Fact]
    public void SameRefundTwice_IsOneRefund()
    {
        var order = ShippedOrder();
        var id = Guid.NewGuid();

        var first = Refund(order, id, (Mug, 1));
        var second = Refund(order, id, (Mug, 1));

        second.ShouldBeSameAs(first);
        order.RefundedQuantity(Mug).ShouldBe(1);
    }

    [Fact]
    public void DeliveryFee_IsRefundedOnce()
    {
        var order = ShippedOrder();

        order.RequestPartialRefund(Guid.NewGuid(), Units(), true, "Late", false).Amount.ShouldBe(5m);

        order.RefundableShipping.ShouldBe(0m);
        Should.Throw<InvalidOperationException>(() =>
            order.RequestPartialRefund(Guid.NewGuid(), Units(), true, "Late", false));
    }

    [Fact]
    public void OnlyConfirmedMoney_CountsAsRefunded()
    {
        var order = ShippedOrder();
        var refund = Refund(order, (Lamp, 1));
        order.PartlyRefundedAmount.ShouldBe(0m);

        order.CompletePartialRefund(refund.Id).ShouldBeTrue();
        order.CompletePartialRefund(refund.Id).ShouldBeFalse();

        order.PartlyRefundedAmount.ShouldBe(20m);
        order.RefundedAt.ShouldBeNull();
    }

    [Fact]
    public void EverythingRefundedInParts_MarksTheOrderRefunded_UntilOnePartFails()
    {
        var order = ShippedOrder();
        var goods = Refund(order, (Mug, 3), (Lamp, 1));
        var delivery = order.RequestPartialRefund(Guid.NewGuid(), Units(), true, "Return", false);
        order.CompletePartialRefund(goods.Id);
        order.CompletePartialRefund(delivery.Id);
        order.RefundedAt.ShouldNotBeNull();

        // The card network sent the money back.
        order.FailPartialRefund(goods.Id, "Card closed").ShouldBeTrue();

        order.RefundedAt.ShouldBeNull();
        order.PartlyRefundedAmount.ShouldBe(5m);
    }

    [Fact]
    public void PaidOrder_CannotBeRefundedAwayInParts()
    {
        var order = PaidOrder(30m);
        Refund(order, (Mug, 3)).Amount.ShouldBe(30m);

        Should.Throw<InvalidOperationException>(() =>
                order.RequestPartialRefund(Guid.NewGuid(), Units((Lamp, 1)), true, "Out of stock", false))
            .Message.ShouldContain("Cancel the order");
    }

    [Fact]
    public void UnitsBackOnSale_AreTotals_AndLeaveOutTheOnesThatWereNotReturned()
    {
        var order = ShippedOrder();
        var broken = Refund(order, (Mug, 1));
        var returned = order.RequestPartialRefund(Guid.NewGuid(), Units((Mug, 1)), false, "Changed mind", true);
        order.CompletePartialRefund(broken.Id);
        order.UnitsBackOnSale().ShouldBeEmpty();

        order.CompletePartialRefund(returned.Id);

        order.UnitsBackOnSale().ShouldBe(Units((Mug, 1)));
        order.UnitsBackOnSale(withTheRest: true).ShouldBe(Units((Mug, 2), (Lamp, 1)), ignoreOrder: true);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4)]
    public void ImpossibleQuantity_IsRefused(int quantity) =>
        Should.Throw<InvalidOperationException>(() => Refund(ShippedOrder(), (Mug, quantity)));

    private static OrderRefund Refund(Order order, params (Guid, int)[] units) => Refund(order, Guid.NewGuid(), units);

    private static OrderRefund Refund(Order order, Guid id, params (Guid, int)[] units) =>
        order.RequestPartialRefund(id, Units(units), false, "Damaged", false);

    private static Dictionary<Guid, int> Units(params (Guid Product, int Quantity)[] units) =>
        units.ToDictionary(u => u.Product, u => u.Quantity);

    private static Order ShippedOrder(decimal mugLineTotal = 30m)
    {
        var order = PaidOrder(mugLineTotal);
        order.MarkAsShipped("GP1", "Georgian Post");
        return order;
    }

    /// <summary>3 mugs, a lamp for 20 and a delivery fee of 5.</summary>
    private static Order PaidOrder(decimal mugLineTotal)
    {
        var address = ShippingAddress.Create("Nino", "1 Rustaveli Ave", "Tbilisi", "Tbilisi", "GE", "0108", "+995555112233");
        var order = Order.Create(Guid.NewGuid(), address, Guid.NewGuid().ToString());
        order.AddItem(Mug, "Mug", Money.Create(Math.Round(mugLineTotal / 3, 2), "GEL"), 3, 0.3m, LinePrice(mugLineTotal, 3), "MUG");
        order.AddItem(Lamp, "Lamp", Money.Create(20m, "GEL"), 1, 1m, LinePrice(20m, 1), "LAMP");
        order.SetShippingCost(Money.Create(5m, "GEL"));
        order.ConfirmGracePeriod();
        order.MarkAsPaid("pi_1");
        return order;
    }

    private static PriceBreakdown LinePrice(decimal lineTotal, int quantity)
    {
        var unit = Math.Round(lineTotal / quantity, 2, MidpointRounding.ToPositiveInfinity);
        return PriceBreakdown.CreateFromLineTotals(unit, quantity, unit * quantity - lineTotal, 0m, 0m, "NONE");
    }
}
