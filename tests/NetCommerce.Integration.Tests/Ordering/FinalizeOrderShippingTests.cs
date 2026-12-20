#nullable enable
using Microsoft.EntityFrameworkCore;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Ordering.Domain.Orders;
using Shouldly;
using Wolverine.Tracking;

namespace NetCommerce.Integration.Tests.Ordering;

/// <summary>
///     <c>OrderReadyForShipping</c> must leave the Ordering module only after the order's
///     Paid status has been committed. WolverineFx 7 runs every handler type of a message in
///     its own transaction, so both effects of <c>FinalizeOrderCommand</c> must stay in one handler.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
[Trait("Category", "RequiresDocker")]
public sealed class FinalizeOrderShippingTests : IntegrationTestBase
{
    private const string TransactionId = "pi_finalize_test";

    public FinalizeOrderShippingTests(IntegrationTestFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task PaidSaved_ShouldPublishOrderReadyForShippingOnce()
    {
        var orderId = await CreateOrderAsync(order => order.ConfirmGracePeriod());

        var session = await FinalizeAsync(orderId);

        var message = session.Sent.MessagesOf<OrderReadyForShipping>().ShouldHaveSingleItem();
        message.OrderId.ShouldBe(orderId);
        var item = message.Items.ShouldHaveSingleItem();
        item.Quantity.ShouldBe(2);
        message.Address.City.ShouldBe("Tbilisi");
        (await GetStatusAsync(orderId)).ShouldBe(OrderStatus.Paid);
    }

    [Fact]
    public async Task PaidSaveFails_ShouldNotPublishOrderReadyForShipping()
    {
        var orderId = await CreateOrderAsync(order => order.ConfirmGracePeriod());

        // Make the database itself reject the Paid transition, so the failure happens at SaveChanges.
        await using var db = Fixture.CreateOrderingDbContext();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE ordering.orders ADD CONSTRAINT ck_test_reject_paid CHECK (status <> 'Paid') NOT VALID;");
        ITrackedSession session;
        try
        {
            session = await FinalizeAsync(orderId);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE ordering.orders DROP CONSTRAINT ck_test_reject_paid;");
        }

        session.AllExceptions().ShouldContain(e => e is DbUpdateException);
        session.Sent.MessagesOf<OrderReadyForShipping>().ShouldBeEmpty();
        (await GetStatusAsync(orderId)).ShouldBe(OrderStatus.AwaitingValidation);
    }

    [Fact]
    public async Task CancelledOrder_ShouldNotBecomePaidOrPublishOrderReadyForShipping()
    {
        var orderId = await CreateOrderAsync(order => order.Cancel("Customer changed their mind"));

        var session = await FinalizeAsync(orderId);

        session.Sent.MessagesOf<OrderReadyForShipping>().ShouldBeEmpty();
        (await GetStatusAsync(orderId)).ShouldBe(OrderStatus.Cancelled);
    }

    [Fact]
    public async Task SubmittedOrder_WhoseGraceConfirmIsStillQueued_ShouldBeClosedAndPaid()
    {
        // The saga only charges after its grace timer fired, and that timer also
        // sends ConfirmGracePeriodCommand. If the confirm has not run yet when
        // the charge succeeds, finalization closes the window itself, so a paid
        // order is never left Submitted (cancellable as if nothing was charged).
        var orderId = await CreateOrderAsync(_ => { });

        var session = await FinalizeAsync(orderId);

        session.Sent.MessagesOf<OrderReadyForShipping>().ShouldHaveSingleItem();
        (await GetStatusAsync(orderId)).ShouldBe(OrderStatus.Paid);
    }

    // The fixture registers no IShippingService, so the downstream shipping handler may fail:
    // these tests only assert on what Ordering publishes.
    private Task<ITrackedSession> FinalizeAsync(Guid orderId) =>
        Fixture.Host.TrackActivity()
            .Timeout(TimeSpan.FromSeconds(15))
            .DoNotAssertOnExceptionsDetected()
            .SendMessageAndWaitAsync(new FinalizeOrderCommand(orderId, TransactionId));

    private async Task<Guid> CreateOrderAsync(Action<Order> arrange)
    {
        var address = ShippingAddress.Create("John Doe", "123 Rustaveli Ave", "Tbilisi", "Tbilisi", "GE", "0108", "+995555112233");
        var order = Order.Create(Guid.NewGuid(), address, $"finalize-{Guid.NewGuid():N}");
        order.AddItem(Guid.NewGuid(), "Keyboard", Money.Create(50m, "GEL"), 2, 1.2m, PriceBreakdown.CreateSimple(50m), "SKU-FINALIZE");
        arrange(order);

        await using var db = Fixture.CreateOrderingDbContext();
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }

    private async Task<OrderStatus> GetStatusAsync(Guid orderId)
    {
        await using var db = Fixture.CreateOrderingDbContext();
        return await db.Orders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync();
    }
}
