#pragma warning disable CA5394 // Random is not used for security here

using NetCommerce.Domain.Shared;
using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>
///     Random orders refunded piece by piece in a random order, with refunds that fail on the way.
///     The customer gets back exactly what they paid: never a tetri more, and in the end not less.
/// </summary>
public class OrderRefundInvariantTests
{
    [Theory]
    [MemberData(nameof(Seeds))]
    public void RefundsNeverExceedThePayment_AndAddUpToAllOfIt(int seed)
    {
        var random = new Random(seed);
        var order = RandomShippedOrder(random);
        var total = order.TotalAmount.Amount;

        for (var step = 0; step < 60; step++)
        {
            var item = order.Items[random.Next(order.Items.Count)];
            var left = item.Quantity - order.RefundedQuantity(item.ProductId);
            var asked = random.Next(1, item.Quantity + 2);
            var refund = Try(() => Request(order, item.ProductId, asked, withDelivery: random.Next(6) == 0));
            if (asked > left)
                refund.ShouldBeNull($"step {step}: {asked} of {left} left");

            var open = order.Refunds.Where(r => r.Status != OrderRefundStatus.Failed).ToList();
            if (open.Count > 0 && random.Next(3) == 0)
                order.FailPartialRefund(open[random.Next(open.Count)].Id, "Card closed");
            else if (refund is not null)
                order.CompletePartialRefund(refund.Id);

            Active(order).ShouldBeInRange(0m, total, $"step {step}");
            order.PartlyRefundedAmount.ShouldBeLessThanOrEqualTo(Active(order));
            order.Refunds.ShouldAllBe(r => r.Amount > 0);
        }

        foreach (var item in order.Items)
        {
            var left = item.Quantity - order.RefundedQuantity(item.ProductId);
            if (left > 0)
                Request(order, item.ProductId, left, withDelivery: false);
        }

        if (order.RefundableShipping > 0)
            order.RequestPartialRefund(Guid.NewGuid(), new Dictionary<Guid, int>(), true, "Return", false);
        foreach (var refund in order.Refunds.ToList())
            order.CompletePartialRefund(refund.Id);

        order.PartlyRefundedAmount.ShouldBe(total);
        order.RefundedAt.ShouldNotBeNull();
    }

    public static TheoryData<int> Seeds => [.. Enumerable.Range(1, 40)];

    private static decimal Active(Order order) =>
        order.Refunds.Where(r => r.Status != OrderRefundStatus.Failed).Sum(r => r.Amount);

    private static OrderRefund Request(Order order, Guid product, int quantity, bool withDelivery) =>
        order.RequestPartialRefund(
            Guid.NewGuid(), new Dictionary<Guid, int> { [product] = quantity }, withDelivery, "Damaged", false);

    private static OrderRefund? Try(Func<OrderRefund> request)
    {
        try
        {
            return request();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Discounts are on the whole line, so a unit is rarely worth a round number of tetri.</summary>
    private static Order RandomShippedOrder(Random random)
    {
        var address = ShippingAddress.Create("Nino", "1 Rustaveli Ave", "Tbilisi", "Tbilisi", "GE", "0108", "+995555112233");
        var order = Order.Create(Guid.NewGuid(), address, Guid.NewGuid().ToString());
        for (var line = 0; line < random.Next(1, 4); line++)
        {
            var unit = random.Next(100, 10_000) / 100m;
            var quantity = random.Next(1, 8);
            var discount = random.Next(0, (int)(unit * quantity * 50)) / 100m;
            var price = PriceBreakdown.CreateFromLineTotals(unit, quantity, discount, 0m, 0m, "NONE");
            order.AddItem(Guid.NewGuid(), $"Item {line}", Money.Create(price.FinalPrice, "GEL"), quantity, 1m, price, $"SKU{line}");
        }

        order.SetShippingCost(Money.Create(random.Next(0, 2) * 5m, "GEL"));
        order.ConfirmGracePeriod();
        order.MarkAsPaid("pi_1");
        order.MarkAsShipped("GP1", "Georgian Post");
        return order;
    }
}
