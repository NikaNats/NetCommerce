using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Inventory.Application.Stock.Commands;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Kernel.Core.Results;
using Shouldly;
using Wolverine;

namespace NetCommerce.Integration.Tests.Inventory;

/// <summary>
///     Many orders for the same products at the same moment, sent through the real message
///     pipeline to PostgreSQL. The row locks must let exactly as many through as there is stock.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
[Trait("Category", "RequiresDocker")]
[Trait("Category", "Stress")]
public class ConcurrentInventoryStressTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    [Theory]
    [InlineData(1, 2)]
    [InlineData(5, 20)]
    public async Task OrdersForTheLastUnits_ShouldSellExactlyTheStock(int stock, int orders)
    {
        var productId = await CreateStockAsync(stock);

        var results = await Task.WhenAll(Enumerable.Range(0, orders).Select(_ => ReserveAsync((productId, 1))));

        results.Count(r => r is InventoryReserved).ShouldBe(stock);
        results.Count(r => r is InventoryReservationFailed).ShouldBe(orders - stock);
        (await HeldAsync(productId)).ShouldBe(stock);
    }

    [Fact]
    public async Task OrdersListingTheSameProductsInOppositeOrder_ShouldNotDeadlock()
    {
        var first = await CreateStockAsync(50);
        var second = await CreateStockAsync(50);

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => i % 2 == 0
            ? ReserveAsync((first, 2), (second, 1))
            : ReserveAsync((second, 1), (first, 2))));

        results.ShouldAllBe(r => r is InventoryReserved);
        (await HeldAsync(first)).ShouldBe(40);
        (await HeldAsync(second)).ShouldBe(20);
    }

    [Fact]
    public async Task ReleasedUnits_ShouldBeForSaleAgain()
    {
        var productId = await CreateStockAsync(10);

        var reserved = await InvokeAsync<Result<Guid>>(new ReserveStockCommand(productId, Guid.NewGuid(), 5));
        (await InvokeAsync<Result>(new ReleaseReservationCommand(productId, reserved.Value))).IsSuccess.ShouldBeTrue();

        (await InvokeAsync<Result<Guid>>(new ReserveStockCommand(productId, Guid.NewGuid(), 10))).IsSuccess.ShouldBeTrue();
        (await HeldAsync(productId)).ShouldBe(10);
    }

    private async Task<Guid> CreateStockAsync(int quantity)
    {
        var productId = Guid.NewGuid();
        await using var db = Fixture.CreateInventoryDbContext();
        db.Stocks.Add(Stock.Create(productId, $"SKU-{productId:N}", quantity));
        await db.SaveChangesAsync();
        return productId;
    }

    private Task<object> ReserveAsync(params (Guid ProductId, int Quantity)[] lines) =>
        InvokeAsync<object>(new ReserveInventoryCommand(
            Guid.NewGuid(),
            [.. lines.Select(l => new OrderItemReservation(l.ProductId, l.Quantity, "SKU"))]));

    private async Task<T> InvokeAsync<T>(object message)
    {
        await using var scope = Fixture.Host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<T>(message);
    }

    private async Task<int> HeldAsync(Guid productId)
    {
        await using var db = Fixture.CreateInventoryDbContext();
        var stock = await db.Stocks.Include(s => s.Reservations).SingleAsync(s => s.ProductId == productId);
        return stock.Reservations.Where(r => r.Status == ReservationStatus.Active).Sum(r => r.Quantity);
    }
}
