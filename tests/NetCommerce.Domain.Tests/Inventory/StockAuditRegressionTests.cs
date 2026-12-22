using Microsoft.Extensions.Time.Testing;
using NetCommerce.Inventory.Domain.Stock;

namespace NetCommerce.Domain.Tests.Inventory;

/// <summary>
///     Regression tests for the functional audit stock-lifecycle fixes:
///     confirm-after-expiry oversell, release-after-confirm rewriting
///     history, and duplicate live holds for one order.
/// </summary>
public class StockAuditRegressionTests
{
    [Fact]
    public void ConfirmReservation_AfterSoftExpiry_ShouldThrowExpireAndNotDeduct()
    {
        // Arrange: 5 units, A reserves all 5 and lets the hold lapse.
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var stock = Stock.Create(Guid.NewGuid(), "SKU-EXPIRY", 5, 0, timeProvider: time);
        var reservationA = stock.Reserve(Guid.NewGuid(), 5, time);

        // Act: 16 minutes pass (soft expiry is 15) — the units are available
        // again and B reserves them; then A's late confirm must be refused.
        time.Advance(TimeSpan.FromMinutes(16));
        var reservationB = stock.Reserve(Guid.NewGuid(), 5, time);

        // Assert
        Should.Throw<InvalidOperationException>(() => stock.ConfirmReservation(reservationA.Id, time))
            .Message.ShouldContain("expired");

        reservationA.Status.ShouldBe(ReservationStatus.Expired);
        stock.Quantity.ShouldBe(5); // Nothing deducted by the refused confirm.

        // B's legitimate confirm still works and lands at exactly zero.
        stock.ConfirmReservation(reservationB.Id, time);
        stock.Quantity.ShouldBe(0);
    }

    [Fact]
    public void LockReservationForPayment_AfterSoftExpiry_ShouldThrow()
    {
        // Arrange
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var stock = Stock.Create(Guid.NewGuid(), "SKU-LOCK", 10, 0, timeProvider: time);
        var reservation = stock.Reserve(Guid.NewGuid(), 3, time);

        // Act
        time.Advance(TimeSpan.FromMinutes(20));

        // Assert: locking must not resurrect an expired hold.
        Should.Throw<InvalidOperationException>(() => stock.LockReservationForPayment(reservation.Id, timeProvider: time))
            .Message.ShouldContain("expired");
        reservation.Status.ShouldBe(ReservationStatus.Expired);
    }

    [Fact]
    public void ReleaseReservation_AfterConfirm_ShouldBeNoOpAndKeepConfirmedStatus()
    {
        // Arrange
        var stock = Stock.Create(Guid.NewGuid(), "SKU-REL", 10, 0);
        var reservation = stock.Reserve(Guid.NewGuid(), 4);
        stock.ConfirmReservation(reservation.Id);
        stock.Quantity.ShouldBe(6);

        // Act: compensation releases an already-confirmed reservation.
        stock.ReleaseReservation(reservation.Id);

        // Assert: status and deduction history are preserved (no flip to
        // Released, no phantom StockReleased deduction reversal).
        reservation.Status.ShouldBe(ReservationStatus.Confirmed);
        stock.Quantity.ShouldBe(6);
    }

    [Fact]
    public void RestockConfirmedReservation_InParts_ShouldNeverReturnMoreThanWasSold()
    {
        var stock = Stock.Create(Guid.NewGuid(), "SKU-PART", 10, 0);
        var reservation = stock.Reserve(Guid.NewGuid(), 4);
        stock.ConfirmReservation(reservation.Id);

        stock.RestockConfirmedReservation(reservation.Id, "Refund", 1).ShouldBe(1);
        stock.Quantity.ShouldBe(7);
        reservation.Status.ShouldBe(ReservationStatus.Confirmed);

        stock.RestockConfirmedReservation(reservation.Id, "Cancelled").ShouldBe(3);
        stock.RestockConfirmedReservation(reservation.Id, "Cancelled").ShouldBe(0);
        stock.Quantity.ShouldBe(10);
        reservation.Status.ShouldBe(ReservationStatus.Restocked);
    }

    [Fact]
    public void Reserve_SameOrderTwiceWhileHoldLive_ShouldThrow()
    {
        // Arrange
        var stock = Stock.Create(Guid.NewGuid(), "SKU-DUP", 10, 0);
        var orderId = Guid.NewGuid();
        stock.Reserve(orderId, 3);

        // Act + Assert: a second live hold for the same order is refused
        // instead of double-holding (handler-level replay reuses the first).
        Should.Throw<InvalidOperationException>(() => stock.Reserve(orderId, 3));
        stock.GetReservedQuantity().ShouldBe(3);
    }

    [Fact]
    public void ReleaseReservation_DoubleRelease_ShouldNotReRaiseOrChangeState()
    {
        // Arrange
        var stock = Stock.Create(Guid.NewGuid(), "SKU-REL2", 10, 0);
        var reservation = stock.Reserve(Guid.NewGuid(), 2);
        stock.ReleaseReservation(reservation.Id);
        var eventsAfterFirst = stock.DomainEvents.Count;

        // Act
        stock.ReleaseReservation(reservation.Id);

        // Assert: second release is a no-op — no duplicate StockReleased event.
        reservation.Status.ShouldBe(ReservationStatus.Released);
        stock.DomainEvents.Count.ShouldBe(eventsAfterFirst);
        stock.AvailableQuantity.ShouldBe(10);
    }
}
