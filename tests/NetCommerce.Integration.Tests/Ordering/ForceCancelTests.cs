#nullable enable
using Microsoft.Extensions.Logging.Abstractions;
using NetCommerce.Api.Endpoints.Admin;
using NetCommerce.Api.Handlers;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Ordering.Infrastructure.Notifications;
using NetCommerce.Ordering.Domain.Orders;
using NSubstitute;
using Shouldly;
using Wolverine;

namespace NetCommerce.Integration.Tests.Ordering;

/// <summary>What the "force cancel" button asks the other modules to do for a paid order.</summary>
[Collection(nameof(IntegrationTestCollection))]
[Trait("Category", "RequiresDocker")]
public class ForceCancelTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PaidOrder_ReturnsTheMoneyAndTheGoods_AndStopsTheParcel(bool notifyCustomer)
    {
        var order = PaidOrder();
        await using var db = Fixture.CreateOrderingDbContext();
        db.Orders.Add(order);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var bus = Substitute.For<IMessageBus>();

        await AdminRecoveryCommandHandlers.Handle(
            new ForceCancelOrderCommand(order.Id, "Stuck", RefundAmount: 1m, notifyCustomer, "nino"),
            db, bus, NullLogger<ForceCancelOrderCommand>.Instance, TestContext.Current.CancellationToken);

        var sent = bus.ReceivedCalls().Select(c => c.GetArguments()[0]).ToList();
        order.Status.ShouldBe(OrderStatus.Cancelled);
        sent.OfType<RefundPaymentCommand>().ShouldHaveSingleItem().Amount.ShouldBe(order.TotalAmount);
        sent.OfType<RestockOrderInventoryCommand>().ShouldHaveSingleItem();
        sent.OfType<CancelShipmentCommand>().ShouldHaveSingleItem().OrderId.ShouldBe(order.Id);
        sent.OfType<OrderEmailRequested>().Count(m => m.OrderId == order.Id).ShouldBe(notifyCustomer ? 1 : 0);
    }

    private static Order PaidOrder()
    {
        var address = ShippingAddress.Create("Nino", "1 Rustaveli Ave", "Tbilisi", "Tbilisi", "GE", "0108", "+995555112233");
        var order = Order.Create(Guid.NewGuid(), address, Guid.NewGuid().ToString());
        order.AddItem(Guid.NewGuid(), "Lamp", Money.Create(40m, "GEL"), 2, 1m, PriceBreakdown.CreateSimple(40m), "LAMP");
        order.ConfirmGracePeriod();
        order.MarkAsPaid("pi_1");
        return order;
    }
}
