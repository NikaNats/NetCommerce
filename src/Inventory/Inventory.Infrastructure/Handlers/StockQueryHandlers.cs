using Microsoft.EntityFrameworkCore;
using NetCommerce.Inventory.Application.Stock.Mappers;
using NetCommerce.Inventory.Application.Stock.Queries;
using NetCommerce.Inventory.Infrastructure.Persistence;
using NetCommerce.Kernel.Core.Results;
using Wolverine.Attributes;

namespace NetCommerce.Inventory.Infrastructure.Handlers;

/// <summary>
///     Wolverine handler for GetStockByProductIdQuery.
/// </summary>
[WolverineHandler]
[NonTransactional]
public static class GetStockByProductIdHandler
{
    public static async Task<Result<StockDto>> HandleAsync(
        GetStockByProductIdQuery query,
        InventoryDbContext db,
        IStockMapper mapper,
        CancellationToken cancellationToken)
    {
        // Filtered Include: AvailableQuantity/ReservedQuantity are computed from the
        // Reservations navigation, which AsNoTracking leaves empty without it.
        var stock = await db.Stocks
            .AsNoTracking()
            .IncludeOpenReservations()
            .FirstOrDefaultAsync(s => s.ProductId == query.ProductId, cancellationToken);

        if (stock is null)
            return Result.Failure<StockDto>(Error.NotFound("Stock", query.ProductId));

        return mapper.MapToDto(stock);
    }
}

/// <summary>
///     Wolverine handler for GetStockByProductIdsQuery.
/// </summary>
[WolverineHandler]
[NonTransactional]
public static class GetStockByProductIdsHandler
{
    public static async Task<Result<IReadOnlyList<StockDto>>> HandleAsync(
        GetStockByProductIdsQuery query,
        InventoryDbContext db,
        IStockMapper mapper,
        CancellationToken cancellationToken)
    {
        var productIds = query.ProductIds;
        var stocks = await db.Stocks
            .AsNoTracking()
            .IncludeOpenReservations()
            .Where(s => productIds.Contains(s.ProductId))
            .ToListAsync(cancellationToken);

        return Result.Success(mapper.MapToDto(stocks));
    }
}

/// <summary>
///     Wolverine handler for GetLowStockItemsQuery.
/// </summary>
[WolverineHandler]
[NonTransactional]
public static class GetLowStockItemsHandler
{
    public static async Task<Result<IReadOnlyList<StockDto>>> HandleAsync(
        GetLowStockItemsQuery query,
        InventoryDbContext db,
        IStockMapper mapper,
        CancellationToken cancellationToken)
    {
        var lowStock = await db.Stocks
            .AsNoTracking()
            .WhereLowStock(DateTime.UtcNow)
            .IncludeOpenReservations()
            .ToListAsync(cancellationToken);

        return Result.Success(mapper.MapToDto(lowStock));
    }
}

/// <summary>
///     Wolverine handler for GetStockProductQuery.
/// </summary>
[WolverineHandler]
[NonTransactional]
public static class GetStockProductHandler
{
    public static async Task<Result<StockProduct>> HandleAsync(
        GetStockProductQuery query,
        InventoryDbContext db,
        CancellationToken cancellationToken)
    {
        var product = await db.Stocks
            .AsNoTracking()
            .Where(s => s.Id == query.StockId)
            .Select(s => new StockProduct(s.ProductId))
            .FirstOrDefaultAsync(cancellationToken);

        return product is null
            ? Result.Failure<StockProduct>(Error.NotFound("Stock", query.StockId))
            : Result.Success(product);
    }
}
