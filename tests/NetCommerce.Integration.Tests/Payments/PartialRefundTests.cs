#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Notifications;
using NetCommerce.Payments.Domain.Transactions;
using Shouldly;
using Wolverine;
using Wolverine.Tracking;

namespace NetCommerce.Integration.Tests.Payments;

/// <summary>
///     Refunding some items of an order, from the staff's request to the money, the stock and the
///     email. One order: 3 mugs for 10 GEL each and a delivery fee of 5.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
[Trait("Category", "RequiresDocker")]
public sealed class PartialRefundTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    private readonly Guid _mug = Guid.NewGuid();
    private readonly string _paymentId = $"pi_{Guid.NewGuid():N}";

    [Fact]
    public async Task RefundedUnit_ShouldReturnItsMoneyRestockItAndTellTheCustomer()
    {
        var orderId = await SeedShippedOrderAsync();
        var command = Refund(orderId, 1, restock: true);

        var (messages, result) = await Fixture.Host.InvokeMessageAndWaitAsync<Result>(command);
        result!.IsSuccess.ShouldBeTrue();
        (await InvokeAsync(command)).IsSuccess.ShouldBeTrue();

        var order = await ReloadAsync(orderId);
        order.Refunds.ShouldHaveSingleItem().Status.ShouldBe(OrderRefundStatus.Completed);
        order.PartlyRefundedAmount.ShouldBe(10m);
        order.RefundedAt.ShouldBeNull();

        TestPaymentGateway.RefundsOf(_paymentId).ShouldHaveSingleItem().Amount.ShouldBe(Money.Create(10m, "GEL"));
        var payment = await PaymentAsync(orderId);
        payment.Status.ShouldBe(PaymentStatus.Completed);
        payment.RefundedAmount.ShouldBe(10m);

        (await StockAsync()).ShouldBe(8);
        messages.Executed.MessagesOf<OrderEmailRequested>()
            .ShouldHaveSingleItem().ShouldBe(new OrderEmailRequested(orderId, OrderEmailKind.PartiallyRefunded, "10.00 GEL"));
    }

    [Fact]
    public async Task StockMessageDeliveredTwice_ShouldAddTheUnitsOnce()
    {
        var orderId = await SeedShippedOrderAsync();
        await Fixture.Host.InvokeMessageAndWaitAsync(Refund(orderId, 1, restock: true));

        var repeated = new RestockRefundedItemsCommand(orderId, Guid.NewGuid(), [new RefundedItem(_mug, 1)]);
        await Fixture.Host.InvokeMessageAndWaitAsync(repeated);

        (await StockAsync()).ShouldBe(8);
    }

    [Fact]
    public async Task RefusedRefund_ShouldBeShownAndCanBeRepeated()
    {
        var orderId = await SeedShippedOrderAsync();
        TestPaymentGateway.RefusedRefunds.Add(_paymentId);
        await Fixture.Host.InvokeMessageAndWaitAsync(Refund(orderId, 3));

        var refused = (await ReloadAsync(orderId)).Refunds.ShouldHaveSingleItem();
        refused.Status.ShouldBe(OrderRefundStatus.Failed);
        refused.FailureReason.ShouldBe("Simulated refusal");

        TestPaymentGateway.RefusedRefunds.Clear();
        await Fixture.Host.InvokeMessageAndWaitAsync(Refund(orderId, 3));

        (await ReloadAsync(orderId)).PartlyRefundedAmount.ShouldBe(30m);
        (await PaymentAsync(orderId)).RefundedAmount.ShouldBe(30m);
    }

    [Fact]
    public async Task LostRefundAnswer_ShouldStayOpenUntilTheProviderIsAsked()
    {
        var orderId = await SeedShippedOrderAsync();
        TestPaymentGateway.LostRefundAnswers.Add(_paymentId);
        var command = Refund(orderId, 1);
        await Fixture.Host.InvokeMessageAndWaitAsync(command);
        (await ReloadAsync(orderId)).Refunds.ShouldHaveSingleItem().Status.ShouldBe(OrderRefundStatus.Requested);

        // The full refund has to wait: how much is left is not known yet.
        (await InvokeAsync(new RefundReturnedOrderCommand(orderId, "Return", false))).IsSuccess.ShouldBeFalse();

        await Fixture.Host.InvokeMessageAndWaitAsync(new ResolveRefundOutcomeCommand(command.RefundId));

        (await ReloadAsync(orderId)).PartlyRefundedAmount.ShouldBe(10m);
        TestPaymentGateway.RefundsOf(_paymentId).Count().ShouldBe(1);
    }

    [Fact]
    public async Task FullRefundAfterAPartialOne_ShouldReturnOnlyTheRest()
    {
        var orderId = await SeedShippedOrderAsync();
        await Fixture.Host.InvokeMessageAndWaitAsync(Refund(orderId, 1));

        await Fixture.Host.InvokeMessageAndWaitAsync(new RefundReturnedOrderCommand(orderId, "Return", Restock: true));

        (await ReloadAsync(orderId)).RefundedAt.ShouldNotBeNull();
        (await PaymentAsync(orderId)).Status.ShouldBe(PaymentStatus.Refunded);
        TestPaymentGateway.RefundsOf(_paymentId).Sum(r => r.Amount.Amount).ShouldBe(35m);
        // The unit refunded first did not come back.
        (await StockAsync()).ShouldBe(9);
    }

    [Fact]
    public async Task SimultaneousRefunds_ShouldNotReturnMoreUnitsThanWereSold()
    {
        var orderId = await SeedShippedOrderAsync();

        await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            try
            {
                await InvokeAsync(Refund(orderId, 2));
            }
            catch (DbUpdateConcurrencyException)
            {
                // Lost the race; the staff member sees an error and tries again.
            }
        }));

        (await ReloadAsync(orderId)).Refunds.Count.ShouldBe(1);
    }

    [Fact]
    public async Task LostChargeAnswer_ShouldBeSettledByTheNotificationOfTheProvider()
    {
        var orderId = Guid.NewGuid();
        var amount = Money.Create(35m, "GEL");
        TestPaymentGateway.LostAnswerOrderIds.Add(orderId);
        await Fixture.Host.InvokeMessageAndWaitAsync(
            new RequestPaymentCommand(orderId, Guid.NewGuid(), amount, "ORD-LOST", "pm_card"));
        var waiting = await PaymentAsync(orderId);
        waiting.Status.ShouldBe(PaymentStatus.OutcomeUnknown);
        waiting.ExternalTransactionId.ShouldBeNull();

        var notification = new ProcessExternalPaymentConfirmation(
            _paymentId, "Succeeded", "evt_1", 3500, "gel", OrderId: orderId);
        await InvokeWithoutResultAsync(notification);
        await InvokeWithoutResultAsync(notification);

        var payment = await PaymentAsync(orderId);
        payment.Status.ShouldBe(PaymentStatus.Completed);
        payment.ExternalTransactionId.ShouldBe(_paymentId);
    }

    private RefundOrderItemsCommand Refund(Guid orderId, int units, bool restock = false) => new(
        orderId, Guid.NewGuid(), [new RefundItemRequest(_mug, units)], IncludeShipping: false, "Damaged", restock);

    private async Task<Guid> SeedShippedOrderAsync()
    {
        var address = ShippingAddress.Create("Nino", "1 Rustaveli Ave", "Tbilisi", "Tbilisi", "GE", "0108", "+995555112233");
        var order = Order.Create(Guid.NewGuid(), address, Guid.NewGuid().ToString());
        order.AddItem(_mug, "Mug", Money.Create(10m, "GEL"), 3, 0.3m, PriceBreakdown.CreateSimple(10m), "MUG");
        order.SetShippingCost(Money.Create(5m, "GEL"));
        order.SetCustomerContact("customer@example.com", "Nino");
        order.ConfirmGracePeriod();
        order.MarkAsPaid(_paymentId);
        order.MarkAsShipped("GP1", "Georgian Post");
        ((IHasDomainEvents)order).ClearDomainEvents();

        var payment = PaymentTransaction.Create(order.Id, order.TotalAmount, PaymentProvider.Stripe, $"key-{order.Id:N}");
        payment.MarkAsCompleted(_paymentId);
        ((IHasDomainEvents)payment).ClearDomainEvents();

        var stock = Stock.Create(_mug, "MUG", 10, 0);
        stock.ConfirmReservation(stock.Reserve(order.Id, 3).Id);
        ((IHasDomainEvents)stock).ClearDomainEvents();

        await using var ordering = Fixture.CreateOrderingDbContext();
        ordering.Orders.Add(order);
        await ordering.SaveChangesAsync();
        await using var payments = Fixture.CreatePaymentsDbContext();
        payments.Transactions.Add(payment);
        await payments.SaveChangesAsync();
        await using var inventory = Fixture.CreateInventoryDbContext();
        inventory.Stocks.Add(stock);
        await inventory.SaveChangesAsync();
        return order.Id;
    }

    private async Task<Result> InvokeAsync(object command)
    {
        using var scope = Fixture.Host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<Result>(command);
    }

    private async Task InvokeWithoutResultAsync(object command)
    {
        using var scope = Fixture.Host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync(command);
    }

    private async Task<Order> ReloadAsync(Guid orderId)
    {
        await using var db = Fixture.CreateOrderingDbContext();
        return await db.Orders.AsNoTracking().Include(o => o.Refunds).SingleAsync(o => o.Id == orderId);
    }

    private async Task<PaymentTransaction> PaymentAsync(Guid orderId)
    {
        await using var db = Fixture.CreatePaymentsDbContext();
        return await db.Transactions.AsNoTracking().SingleAsync(t => t.OrderId == orderId);
    }

    private async Task<int> StockAsync()
    {
        await using var db = Fixture.CreateInventoryDbContext();
        return (await db.Stocks.AsNoTracking().SingleAsync(s => s.ProductId == _mug)).Quantity;
    }
}
