using NetCommerce.Domain.Shared;
using NetCommerce.Ordering.Domain.Orders;
using static NetCommerce.Ordering.Domain.Orders.OrderStatus;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>
///     Every step of an order tried from every status. The table is the whole rule: a step that is
///     not in it must be refused and must leave the order as it was.
/// </summary>
public class OrderStatusRulesTests
{
    private static readonly Guid Product = Guid.NewGuid();

    private static readonly Dictionary<string, Func<Order, bool>> Steps = new()
    {
        ["end the grace period"] = o => o.TryConfirmGracePeriod(),
        ["confirm the stock"] = Done(o => o.ConfirmStock()),
        ["pay"] = Done(o => o.MarkAsPaid("pi_1")),
        ["ship"] = Done(o => o.MarkAsShipped("GP1", "Georgian Post")),
        ["deliver"] = Done(o => o.MarkAsDelivered()),
        ["cancel"] = Done(o => o.Cancel("Changed mind")),
        ["hold for a dispute"] = o => o.PlaceOnHold("dispute"),
        ["release the hold"] = o => o.ReleaseHold(),
        ["close after the bank took the money back"] = o => o.CloseAfterMoneyReturned("Dispute lost"),
        ["refund as a return"] = Done(o => o.MarkAsRefunded()),
        ["refund one piece"] = Done(o => o.RequestPartialRefund(
            Guid.NewGuid(), new Dictionary<Guid, int> { [Product] = 1 }, false, "Damaged", false))
    };

    private static readonly Dictionary<(OrderStatus From, string Step), OrderStatus> Allowed = new()
    {
        [(Submitted, "end the grace period")] = AwaitingValidation,
        [(AwaitingValidation, "confirm the stock")] = StockConfirmed,
        [(AwaitingValidation, "pay")] = Paid,
        [(StockConfirmed, "pay")] = Paid,
        [(Paid, "ship")] = Shipped,
        [(Shipped, "deliver")] = Delivered,

        [(Submitted, "cancel")] = Cancelled,
        [(AwaitingValidation, "cancel")] = Cancelled,
        [(StockConfirmed, "cancel")] = Cancelled,
        [(Paid, "cancel")] = Cancelled,

        [(Paid, "hold for a dispute")] = OnHold,
        [(OnHold, "release the hold")] = Paid,
        [(OnHold, "close after the bank took the money back")] = Cancelled,
        [(Paid, "close after the bank took the money back")] = Cancelled,

        [(Shipped, "refund as a return")] = Shipped,
        [(Delivered, "refund as a return")] = Delivered,
        [(Paid, "refund one piece")] = Paid,
        [(Shipped, "refund one piece")] = Shipped,
        [(Delivered, "refund one piece")] = Delivered
    };

    [Theory]
    [MemberData(nameof(EveryStatusAndStep))]
    public void Step_IsAllowedOnlyWhereTheTableSaysSo(OrderStatus from, string step)
    {
        var order = OrderIn(from);

        var done = Steps[step](order);

        done.ShouldBe(Allowed.ContainsKey((from, step)));
        order.Status.ShouldBe(Allowed.GetValueOrDefault((from, step), from));
    }

    public static TheoryData<OrderStatus, string> EveryStatusAndStep()
    {
        var data = new TheoryData<OrderStatus, string>();
        foreach (var status in Enum.GetValues<OrderStatus>())
        {
            foreach (var step in Steps.Keys)
                data.Add(status, step);
        }

        return data;
    }

    private static Func<Order, bool> Done(Action<Order> step) => order =>
    {
        try
        {
            step(order);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    };

    private static Order OrderIn(OrderStatus status)
    {
        var address = ShippingAddress.Create("Nino", "1 Rustaveli Ave", "Tbilisi", "Tbilisi", "GE", "0108", "+995555112233");
        var order = Order.Create(Guid.NewGuid(), address, Guid.NewGuid().ToString());
        order.AddItem(Product, "Mug", Money.Create(10m, "GEL"), 3, 0.3m, PriceBreakdown.CreateSimple(10m), "MUG");

        string[] path = status switch
        {
            Submitted => [],
            AwaitingValidation => ["end the grace period"],
            StockConfirmed => ["end the grace period", "confirm the stock"],
            Paid => ["end the grace period", "pay"],
            Shipped => ["end the grace period", "pay", "ship"],
            Delivered => ["end the grace period", "pay", "ship", "deliver"],
            Cancelled => ["cancel"],
            OnHold => ["end the grace period", "pay", "hold for a dispute"],
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Add the new status to the table.")
        };
        foreach (var step in path)
            Steps[step](order).ShouldBeTrue();

        order.Status.ShouldBe(status);
        return order;
    }
}
