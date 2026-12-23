using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Domain.Tests.Fakers;
using NetCommerce.Ordering.Application.Sagas;
using NetCommerce.Ordering.Domain.Orders;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>
///     Money-losing saga races: late payments after cancellation/timeouts,
///     out-of-order events re-running finished steps, and lock failures that
///     kept stock held.
/// </summary>
public class OrderFulfillmentSagaBusinessGuardTests
{
    private readonly ILogger<OrderFulfillmentSaga> _logger = Substitute.For<ILogger<OrderFulfillmentSaga>>();

    private static OrderFulfillmentSaga Saga(OrderFulfillmentState state) => new()
    {
        Id = Guid.NewGuid(),
        CustomerId = Guid.NewGuid(),
        OrderNumber = "ORD-TEST",
        TotalAmount = Money.Create(149.99m, "USD"),
        Items = [new OrderItemReservation(Guid.NewGuid(), 2, "TEST-SKU")],
        ReservedItems = [new ReservedItem(Guid.NewGuid(), Guid.NewGuid(), 2)],
        State = state,
        StartedAt = DateTime.UtcNow
    };

    [Fact]
    public async Task LatePaymentSucceeded_ForCancelledOrder_ShouldIssueRefund()
    {
        // Payment timed out (or the customer cancelled while the intent was
        // pending): the saga is gone and the order cancelled. The charge that
        // lands afterwards used to be ignored, leaving the customer charged.
        var order = Order.Create(Guid.NewGuid(), ShippingAddressFaker.Generate(), Guid.NewGuid().ToString());
        order.Cancel("Payment processing timed out");
        var orders = Substitute.For<IOrderRepository>();
        orders.GetByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);
        var payment = new PaymentSucceeded(order.Id, "pi_late", Money.Create(80m, "GEL"));

        var refund = await OrderFulfillmentSaga.NotFound(payment, orders, _logger, CancellationToken.None);

        refund.ShouldNotBeNull();
        refund.OrderId.ShouldBe(order.Id);
        refund.PaymentTransactionId.ShouldBe("pi_late");
        refund.Amount.ShouldBe(payment.Amount);
    }

    [Fact]
    public async Task DuplicatePaymentSucceeded_ForLiveOrder_ShouldNotRefund()
    {
        // A redelivered PaymentSucceeded after a successful saga must not
        // refund an order that is being fulfilled.
        var order = Order.Create(Guid.NewGuid(), ShippingAddressFaker.Generate(), Guid.NewGuid().ToString());
        order.ConfirmGracePeriod();
        order.MarkAsPaid("pi_dup");
        var orders = Substitute.For<IOrderRepository>();
        orders.GetByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);

        var refund = await OrderFulfillmentSaga.NotFound(
            new PaymentSucceeded(order.Id, "pi_dup", Money.Create(80m, "GEL")), orders, _logger, CancellationToken.None);

        refund.ShouldBeNull();
    }

    [Fact]
    public async Task PaymentSucceeded_WhileTheFailureOfTheOrderIsStillQueued_ShouldWaitAndThenRefund()
    {
        // The fulfilment gave up and ended, but the order is not cancelled yet. Dropping the
        // message here kept the money of an order that was cancelled a moment later.
        var order = Order.Create(Guid.NewGuid(), ShippingAddressFaker.Generate(), Guid.NewGuid().ToString());
        order.ConfirmGracePeriod();
        var orders = Substitute.For<IOrderRepository>();
        orders.GetByIdAsync(order.Id, Arg.Any<CancellationToken>()).Returns(order);
        var payment = new PaymentSucceeded(order.Id, "pi_race", Money.Create(80m, "GEL"));

        await Should.ThrowAsync<OrderOutcomePendingException>(
            OrderFulfillmentSaga.NotFound(payment, orders, _logger, CancellationToken.None));

        order.Cancel("Payment did not arrive");
        var refund = await OrderFulfillmentSaga.NotFound(payment, orders, _logger, CancellationToken.None);
        refund.ShouldNotBeNull().PaymentTransactionId.ShouldBe("pi_race");
    }

    [Fact]
    public void PaymentFailed_AfterPaymentSucceeded_ShouldNotCancelPaidOrder()
    {
        // Out-of-order PaymentFailed used to release stock and fail a PAID
        // order with no refund.
        var saga = Saga(OrderFulfillmentState.ConfirmingInventory);
        saga.IsPaid = true;
        saga.PaymentTransactionId = "pi_paid";

        var (release, fail, notification) = saga.Handle(new PaymentFailed(saga.Id, "stale", null), _logger);

        release.ShouldBeNull();
        fail.ShouldBeNull();
        notification.ShouldBeNull();
        saga.State.ShouldBe(OrderFulfillmentState.ConfirmingInventory);
    }

    [Fact]
    public void PaymentSucceeded_WhileCompensating_ShouldNotResumeFulfilment()
    {
        // Customer cancelled after payment; refund in flight. A duplicate
        // PaymentSucceeded must not flip the saga back to confirming stock.
        var saga = Saga(OrderFulfillmentState.Compensating);
        saga.IsPaid = true;
        saga.PaymentTransactionId = "pi_paid";

        var (confirm, timeout) = saga.Handle(new PaymentSucceeded(saga.Id, "pi_paid", saga.TotalAmount), _logger);

        confirm.ShouldBeNull();
        timeout.ShouldBeNull();
        saga.State.ShouldBe(OrderFulfillmentState.Compensating);
    }

    [Fact]
    public void InventoryReserved_Redelivered_DuringPayment_ShouldNotRestartGracePeriod()
    {
        var saga = Saga(OrderFulfillmentState.ProcessingPayment);

        var (notification, timer) = saga.Handle(new InventoryReserved(saga.Id, saga.ReservedItems!), _logger);

        notification.ShouldBeNull();
        timer.ShouldBeNull();
        saga.State.ShouldBe(OrderFulfillmentState.ProcessingPayment);
    }

    [Fact]
    public void InventoryLocked_Duplicate_ShouldNotRequestSecondPayment()
    {
        var saga = Saga(OrderFulfillmentState.ProcessingPayment);

        var (payment, timeout) = saga.Handle(new InventoryLocked(saga.Id, saga.ReservedItems!), _logger);

        payment.ShouldBeNull();
        timeout.ShouldBeNull();
    }

    [Fact]
    public void InventoryConfirmed_WhileCompensating_ShouldNotCompleteSaga()
    {
        var saga = Saga(OrderFulfillmentState.Compensating);
        saga.IsPaid = true;

        var (finalize, notification) = saga.Handle(new InventoryConfirmed(saga.Id), _logger);

        finalize.ShouldBeNull();
        notification.ShouldBeNull();
        saga.State.ShouldBe(OrderFulfillmentState.Compensating);
        saga.CompletedAt.ShouldBeNull();
    }

    [Fact]
    public void LockFailure_ShouldReleaseHeldInventory()
    {
        // The lock step reports failure as InventoryReservationFailed; lines
        // already locked as PendingPayment held stock for 30 minutes.
        var saga = Saga(OrderFulfillmentState.LockingInventory);

        var (release, fail, _) = saga.Handle(
            new InventoryReservationFailed(saga.Id, "Reservation expired", null), _logger);

        release.ShouldNotBeNull();
        release.OrderId.ShouldBe(saga.Id);
        fail.ShouldNotBeNull();
        saga.State.ShouldBe(OrderFulfillmentState.Failed);
    }

    [Fact]
    public void InventoryReservationFailed_WhilePaying_ShouldBeIgnored()
    {
        var saga = Saga(OrderFulfillmentState.ProcessingPayment);

        var (release, fail, notification) = saga.Handle(
            new InventoryReservationFailed(saga.Id, "stale", null), _logger);

        release.ShouldBeNull();
        fail.ShouldBeNull();
        notification.ShouldBeNull();
        saga.State.ShouldBe(OrderFulfillmentState.ProcessingPayment);
    }

    [Fact]
    public void RefundFailed_AfterConfirmationTimeout_ShouldEscalateToManualIntervention()
    {
        // The confirmation-timeout path used to purge the saga right after
        // emitting the refund, so a failed refund escalated nowhere.
        var saga = Saga(OrderFulfillmentState.ConfirmingInventory);
        saga.IsPaid = true;
        saga.PaymentTransactionId = "pi_paid";

        saga.Handle(new InventoryConfirmationTimeoutMessage { Id = saga.Id }, _logger);
        saga.State.ShouldBe(OrderFulfillmentState.Compensating);

        saga.Handle(new RefundFailed(saga.Id, "card closed"), _logger);

        saga.State.ShouldBe(OrderFulfillmentState.ManualInterventionRequired);
    }

    [Fact]
    public void NotFound_RefundOutcomes_ShouldNotThrow()
    {
        Record.Exception(() => OrderFulfillmentSaga.NotFound(
            new RefundCompleted(Guid.NewGuid(), Guid.NewGuid(), Money.Create(1m)), _logger)).ShouldBeNull();
        Record.Exception(() => OrderFulfillmentSaga.NotFound(
            new RefundFailed(Guid.NewGuid(), "declined"), _logger)).ShouldBeNull();
    }
}
