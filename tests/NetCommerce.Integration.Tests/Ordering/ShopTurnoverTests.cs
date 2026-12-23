using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Ordering.Application.Orders.Queries;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Handlers;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Ordering.Infrastructure.Services;
using Shouldly;

namespace NetCommerce.Integration.Tests.Ordering;

/// <summary>The sum that tells the shop when it must register as a VAT payer.</summary>
public class ShopTurnoverTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task Turnover_ShouldCountWhatCustomersPaid_AndKept()
    {
        await using var db = Fixture.CreateOrderingDbContext();
        var before = (await TurnoverAsync(db)).Amount;

        var kept = PaidOrder();
        var unpaid = NewOrder();
        var tooOld = PaidOrder();
        var returned = PaidOrder();
        returned.MarkAsShipped("T-1", "Courier");
        returned.MarkAsRefunded();
        var partlyReturned = PaidOrder();
        var refund = partlyReturned.RequestPartialRefund(
            Guid.NewGuid(), new Dictionary<Guid, int> { [partlyReturned.Items[0].ProductId] = 1 },
            includeShipping: false, "damaged", restock: false);
        partlyReturned.CompletePartialRefund(refund.Id);
        db.Orders.AddRange(kept, unpaid, tooOld, returned, partlyReturned);
        await db.SaveChangesAsync();
        await db.Orders.Where(o => o.Id == tooOld.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.PaidAt, DateTime.UtcNow.AddMonths(-12).AddDays(-1)));

        var turnover = await TurnoverAsync(db);

        // 105 kept, and 105 less one of the two 50 GEL units.
        (turnover.Amount - before).ShouldBe(105m + 55m);
        turnover.Currency.ShouldBe("GEL");
        turnover.RegistrationAmount.ShouldBe(100_000m);
        turnover.WarningAmount.ShouldBe(80_000m);
    }

    private static async Task<ShopTurnoverDto> TurnoverAsync(OrderingDbContext db) =>
        (await GetShopTurnoverHandler.HandleAsync(
            new GetShopTurnoverQuery(), db, Options.Create(new TaxTableOptions()), CancellationToken.None)).Value;

    private static Order PaidOrder()
    {
        var order = NewOrder();
        order.ConfirmGracePeriod();
        order.ConfirmStock();
        order.MarkAsPaid($"pi_{Guid.NewGuid():N}");
        return order;
    }

    private static Order NewOrder()
    {
        var order = Order.Create(
            Guid.NewGuid(),
            ShippingAddress.Create("Nino", "1 Rustaveli Ave", "Tbilisi", "", "GE", "0108", ""),
            Guid.NewGuid().ToString());
        order.AddItem(Guid.NewGuid(), "Lamp", Money.Create(50m, "GEL"), 2, 1m,
            PriceBreakdown.CreateFromLineTotals(50m, 2, 0, 0, 0, "None", "GEL"));
        order.SetShippingCost(Money.Create(5m, "GEL"));
        return order;
    }
}
