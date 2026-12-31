#pragma warning disable CA5394 // Random is not used for security here

using Microsoft.Extensions.Time.Testing;
using NetCommerce.Inventory.Domain.Stock;

namespace NetCommerce.Domain.Tests.Inventory;

/// <summary>
///     Long random histories of one product: orders come, pay, give up, return things, and holds run
///     out in between. Whatever the order of events, no unit may be sold twice or disappear.
/// </summary>
public class StockInvariantTests
{
    private const int InitialUnits = 20;
    private const int Steps = 400;

    [Theory]
    [MemberData(nameof(Seeds))]
    public void NoUnitIsSoldTwiceOrLost_WhateverHappens(int seed)
    {
        var random = new Random(seed);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var stock = Stock.Create(Guid.NewGuid(), "SKU", InitialUnits, timeProvider: clock);
        var reservations = new List<StockReservation>();
        var unitsInTheWarehouse = InitialUnits;

        for (var step = 0; step < Steps; step++)
        {
            var units = random.Next(1, 8);
            var chosen = reservations.Count == 0 ? null : reservations[random.Next(reservations.Count)];
            var availableBefore = stock.GetAvailableQuantity(clock);
            var action = random.Next(8);

            switch (action)
            {
                case 0 or 1:
                    var reserved = Try(() => reservations.Add(stock.Reserve(Guid.NewGuid(), units, clock)));
                    reserved.ShouldBe(units <= availableBefore, $"step {step}: {units} of {availableBefore}");
                    break;
                case 2 when chosen is not null:
                    Try(() => stock.LockReservationForPayment(chosen.Id, timeProvider: clock));
                    break;
                case 3 when chosen is not null:
                    var held = ReservationExpiryPolicy.HoldsStock(chosen, clock.GetUtcNow().UtcDateTime);
                    var confirmed = Try(() => stock.ConfirmReservation(chosen.Id, clock));
                    confirmed.ShouldBe(held, $"step {step}: only a live hold can be sold");
                    if (confirmed)
                        unitsInTheWarehouse -= chosen.Quantity;
                    break;
                case 4 when chosen is not null:
                    stock.ReleaseReservation(chosen.Id, clock);
                    break;
                case 5 when chosen is not null:
                    unitsInTheWarehouse += stock.RestockConfirmedReservation(chosen.Id, units, clock);
                    chosen.RestockedQuantity.ShouldBeLessThanOrEqualTo(chosen.Quantity);
                    break;
                case 6:
                    if (Try(() => stock.RemoveStock(units, clock)))
                        unitsInTheWarehouse -= units;
                    else
                        units.ShouldBeGreaterThan(availableBefore);
                    break;
                case 7:
                    clock.Advance(TimeSpan.FromMinutes(random.Next(1, 12)));
                    break;
            }

            if (unitsInTheWarehouse < 5)
            {
                stock.AddStock(10, clock);
                unitsInTheWarehouse += 10;
            }

            stock.Quantity.ShouldBe(unitsInTheWarehouse, $"step {step}, action {action}");
            stock.GetAvailableQuantity(clock).ShouldBeInRange(0, stock.Quantity, $"step {step}, action {action}");
        }

        // The history was worth playing: things were really sold, returned and left to expire.
        reservations.ShouldContain(r => r.ConfirmedAt != null);
        reservations.ShouldContain(r => r.RestockedQuantity > 0);
        reservations.ShouldContain(r => r.Status == ReservationStatus.Expired);
    }

    public static TheoryData<int> Seeds => [.. Enumerable.Range(1, 25)];

    private static bool Try(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
