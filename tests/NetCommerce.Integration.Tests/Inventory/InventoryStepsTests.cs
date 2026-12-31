#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Inventory.Domain.Stock;
using Shouldly;
using Wolverine;

namespace NetCommerce.Integration.Tests.Inventory;

/// <summary>
///     Reserve, lock, confirm, release and restock of one order, on PostgreSQL. An order has two
///     products, because the danger is a step that works for one of them and not for the other.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
[Trait("Category", "RequiresDocker")]
public class InventoryStepsTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    private const int Initial = 10;
    private readonly Guid _order = Guid.NewGuid();
    private Guid _lamp;
    private Guid _table;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _lamp = await StockedAsync();
        _table = await StockedAsync();
    }

    [Fact]
    public async Task EveryStepRepeated_CountsOnce()
    {
        var held = await ReserveAsync();
        (await ReserveAsync()).ReservedItems.Select(i => i.ReservationId).ShouldBe(
            held.ReservedItems.Select(i => i.ReservationId), ignoreOrder: true);
        await ShouldHaveAsync(Initial, available: Initial - 2);

        for (var i = 0; i < 2; i++)
            (await LockAsync(held)).ShouldBeOfType<InventoryLocked>();
        await ShouldHaveAsync(Initial, available: Initial - 2);

        for (var i = 0; i < 2; i++)
            (await ConfirmAsync()).ShouldBeOfType<InventoryConfirmed>();
        await ShouldHaveAsync(Initial - 2, available: Initial - 2);

        for (var i = 0; i < 2; i++)
            await SendAsync(new RestockOrderInventoryCommand(_order, "Cancelled"));
        await ShouldHaveAsync(Initial, available: Initial);
    }

    [Fact]
    public async Task HoldThatRanOutOnOneProduct_LocksNothing()
    {
        var held = await ReserveAsync();
        await RunOutAsync(_table);

        var failed = (await LockAsync(held)).ShouldBeOfType<InventoryReservationFailed>();

        failed.UnavailableProductIds.ShouldBe([_table]);
        (await StatusesAsync(_lamp)).ShouldBe([ReservationStatus.Active]);
    }

    [Fact]
    public async Task HoldThatRanOutOnOneProduct_SellsNothing()
    {
        await ReserveAsync();
        await RunOutAsync(_table);

        (await ConfirmAsync()).ShouldBeOfType<InventoryConfirmationFailed>().OrderId.ShouldBe(_order);

        (await QuantityAsync(_lamp)).ShouldBe(Initial);
        (await QuantityAsync(_table)).ShouldBe(Initial);
    }

    [Fact]
    public async Task ReleasedOrder_CanBeNeitherLockedNorSold()
    {
        var held = await ReserveAsync();
        await SendAsync(new ReleaseInventoryReservationCommand(_order, "Cancelled"));
        await ShouldHaveAsync(Initial, available: Initial);

        (await LockAsync(held)).ShouldBeOfType<InventoryReservationFailed>();
        (await ConfirmAsync()).ShouldBeOfType<InventoryConfirmationFailed>();

        await ShouldHaveAsync(Initial, available: Initial);
    }

    [Fact]
    public async Task OrderWithoutReservations_IsNotSold() =>
        (await ConfirmAsync()).ShouldBeOfType<InventoryConfirmationFailed>();

    [Fact]
    public async Task LockedOrder_KeepsItsPiecesWhileThePaymentRuns()
    {
        await LockAsync(await ReserveAsync(quantity: Initial));
        await RunOutAsync(_lamp);

        (await InvokeAsync(new ReserveInventoryCommand(Guid.NewGuid(), [new OrderItemReservation(_lamp, 1, "SKU")])))
            .ShouldBeOfType<InventoryReservationFailed>();
        (await ConfirmAsync()).ShouldBeOfType<InventoryConfirmed>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(int.MaxValue)]
    public async Task ImpossibleQuantity_ReservesNothing(int quantity)
    {
        var lines = new List<OrderItemReservation>
        {
            new(_lamp, 1, "SKU"), new(_table, quantity, "SKU"), new(_table, 1, "SKU")
        };

        (await InvokeAsync(new ReserveInventoryCommand(_order, lines)))
            .ShouldBeOfType<InventoryReservationFailed>().UnavailableProductIds.ShouldBe([_table]);
        (await InvokeAsync(new ReserveInventoryCommand(_order, []))).ShouldBeOfType<InventoryReservationFailed>();

        await ShouldHaveAsync(Initial, available: Initial);
    }

    [Fact]
    public async Task SameProductOnTwoLines_IsCountedTogether()
    {
        (await InvokeAsync(new ReserveInventoryCommand(
            _order, [new OrderItemReservation(_lamp, 6, "SKU"), new OrderItemReservation(_lamp, 6, "SKU")])))
            .ShouldBeOfType<InventoryReservationFailed>();

        await ShouldHaveAsync(Initial, available: Initial);
    }

    private async Task<Guid> StockedAsync()
    {
        var product = Guid.NewGuid();
        await using var db = Fixture.CreateInventoryDbContext();
        db.Stocks.Add(Stock.Create(product, $"SKU-{product:N}", Initial));
        await db.SaveChangesAsync();
        return product;
    }

    private async Task<InventoryReserved> ReserveAsync(int quantity = 2) =>
        (await InvokeAsync(new ReserveInventoryCommand(_order,
            [new OrderItemReservation(_lamp, quantity, "SKU"), new OrderItemReservation(_table, quantity, "SKU")])))
        .ShouldBeOfType<InventoryReserved>();

    private Task<object> LockAsync(InventoryReserved held) =>
        InvokeAsync(new LockInventoryForPaymentCommand(_order, held.ReservedItems));

    private Task<object> ConfirmAsync() => InvokeAsync(new ConfirmInventoryCommand(_order, "pi_1"));

    private async Task<object> InvokeAsync(object message)
    {
        await using var scope = Fixture.Host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<object>(message);
    }

    private async Task SendAsync(object message)
    {
        await using var scope = Fixture.Host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync(message);
    }

    private async Task RunOutAsync(Guid product)
    {
        await using var db = Fixture.CreateInventoryDbContext();
        var stock = await db.Stocks.SingleAsync(s => s.ProductId == product);
        (await db.Set<StockReservation>()
            .Where(r => r.OrderId == _order && r.StockId == stock.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ExpiresAt, DateTime.UtcNow.AddMinutes(-1))))
            .ShouldBe(1);
    }

    private async Task<Stock> ReadAsync(Guid product)
    {
        await using var db = Fixture.CreateInventoryDbContext();
        return await db.Stocks.AsNoTracking().Include(s => s.Reservations).SingleAsync(s => s.ProductId == product);
    }

    private async Task<int> QuantityAsync(Guid product) => (await ReadAsync(product)).Quantity;

    private async Task<List<ReservationStatus>> StatusesAsync(Guid product) =>
        [.. (await ReadAsync(product)).Reservations.Select(r => r.Status)];

    private async Task ShouldHaveAsync(int quantity, int available)
    {
        foreach (var product in new[] { _lamp, _table })
        {
            var stock = await ReadAsync(product);
            (stock.Quantity, stock.GetAvailableQuantity()).ShouldBe((quantity, available));
        }
    }
}
