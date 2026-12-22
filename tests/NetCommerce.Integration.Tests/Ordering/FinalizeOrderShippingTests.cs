#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Ordering.Domain.Orders;
using Npgsql;
using Shouldly;
using Wolverine;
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
    public async Task PaidSaveFails_ShouldPublishNothing_AndSucceedOnTheRetry()
    {
        var orderId = await CreateOrderAsync(order => order.ConfirmGracePeriod());

        // Make the database itself reject the Paid transition, so the failure happens at SaveChanges.
        await using var db = Fixture.CreateOrderingDbContext();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE ordering.orders ADD CONSTRAINT ck_test_reject_paid CHECK (status <> 'Paid') NOT VALID;");
        try
        {
            using var scope = Fixture.Host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMessageBus>()
                .SendAsync(new FinalizeOrderCommand(orderId, TransactionId));

            await WaitUntilAsync(async () =>
                await CountEnvelopesAsync(nameof(FinalizeOrderCommand), "status = 'Scheduled' AND attempts = 1") == 1);

            (await CountEnvelopesAsync(nameof(OrderReadyForShipping))).ShouldBe(0);
            (await GetStatusAsync(orderId)).ShouldBe(OrderStatus.AwaitingValidation);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE ordering.orders DROP CONSTRAINT ck_test_reject_paid;");
        }

        await WaitUntilAsync(async () => await GetStatusAsync(orderId) == OrderStatus.Paid);
        (await CountEnvelopesAsync(nameof(OrderReadyForShipping))).ShouldBe(1);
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

    private async Task<long> CountEnvelopesAsync(string messageType, string condition = "TRUE")
    {
        await using var connection = new NpgsqlConnection(Fixture.PostgresConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The condition is a constant of this class, never user input
        command.CommandText = $"SELECT count(*) FROM wolverine.wolverine_incoming_envelopes WHERE message_type LIKE '%' || $1 AND {condition}";
#pragma warning restore CA2100
        command.Parameters.Add(new NpgsqlParameter { Value = messageType });
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!await condition())
            await Task.Delay(100, timeout.Token);
    }

    private async Task<OrderStatus> GetStatusAsync(Guid orderId)
    {
        await using var db = Fixture.CreateOrderingDbContext();
        return await db.Orders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync();
    }
}
