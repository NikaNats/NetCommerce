using Microsoft.Extensions.Logging.Abstractions;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Application.Sagas;
using static NetCommerce.Ordering.Application.Sagas.OrderFulfillmentState;

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>
///     The "Retry" button of a stuck order repeats the step it waits for. It once cancelled and
///     refunded the order instead, so the exact messages matter.
/// </summary>
public class SagaStepRetryTests
{
    private readonly OrderFulfillmentSaga _saga = new()
    {
        Id = Guid.NewGuid(),
        CustomerId = Guid.NewGuid(),
        OrderNumber = "ORD-1",
        TotalAmount = Money.Create(85m, "GEL"),
        PaymentMethodId = "pm_1",
        Items = [new OrderItemReservation(Guid.NewGuid(), 2, "SKU")],
        ReservedItems = [new ReservedItem(Guid.NewGuid(), Guid.NewGuid(), 2)]
    };

    [Fact]
    public void Reserving_AsksForTheStockAgain()
    {
        var messages = Retry(ReservingInventory);

        messages.Length.ShouldBe(2);
        messages[0].ShouldBeOfType<ReserveInventoryCommand>().Items.ShouldBe(_saga.Items);
        messages[1].ShouldBeOfType<InventoryReservationTimeoutMessage>().Id.ShouldBe(_saga.Id);
    }

    [Fact]
    public void GracePeriod_OnlyStartsItsTimerAgain() =>
        Retry(InGracePeriod).ShouldHaveSingleItem().ShouldBeOfType<GracePeriodTimeout>().Id.ShouldBe(_saga.Id);

    [Fact]
    public void Locking_LocksTheSameReservations() =>
        Retry(LockingInventory).ShouldHaveSingleItem()
            .ShouldBeOfType<LockInventoryForPaymentCommand>().ReservedItems.ShouldBe(_saga.ReservedItems);

    [Fact]
    public void Paying_AsksForTheSamePaymentWithTheSameCard()
    {
        var messages = Retry(ProcessingPayment);

        messages.Length.ShouldBe(2);
        messages[0].ShouldBe(new RequestPaymentCommand(_saga.Id, _saga.CustomerId, _saga.TotalAmount, "ORD-1", "pm_1"));
        messages[1].ShouldBeOfType<PaymentTimeoutMessage>().Id.ShouldBe(_saga.Id);
    }

    [Fact]
    public void Confirming_ConfirmsTheStockOfThePaidOrder()
    {
        _saga.PaymentTransactionId = "pi_1";

        var messages = Retry(ConfirmingInventory);

        messages.Length.ShouldBe(2);
        messages[0].ShouldBe(new ConfirmInventoryCommand(_saga.Id, "pi_1"));
        messages[1].ShouldBeOfType<InventoryConfirmationTimeoutMessage>().Id.ShouldBe(_saga.Id);
    }

    [Theory]
    [InlineData(Compensating)]
    [InlineData(ManualInterventionRequired)]
    [InlineData(Completed)]
    [InlineData(Failed)]
    public void StepsThatReturnMoneyOrAreOver_AreNotRepeated(OrderFulfillmentState state) =>
        Retry(state).ShouldBeEmpty();

    [Fact]
    public void OrderThatMovedOnSinceTheOperatorLooked_IsLeftAlone()
    {
        _saga.State = ConfirmingInventory;

        Send(ProcessingPayment).ShouldBeEmpty();
        _saga.State.ShouldBe(ConfirmingInventory);
    }

    private object[] Retry(OrderFulfillmentState state)
    {
        _saga.State = state;
        var messages = Send(state);
        _saga.State.ShouldBe(state);
        return messages;
    }

    private object[] Send(OrderFulfillmentState expected) => _saga.Handle(
        new RetryOrderFulfillmentStep(_saga.Id, expected.ToString(), "nino"),
        NullLogger<OrderFulfillmentSaga>.Instance);
}
