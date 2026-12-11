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
            .Include(s => s.Reservations.Where(r =>
                r.Status == Domain.Stock.ReservationStatus.Active ||
                r.Status == Domain.Stock.ReservationStatus.PendingPayment))
            .FirstOrDefaultAsync(s => s.ProductId == query.ProductId, cancellationToken);

        if (stock is null)
            return Result.Failure<StockDto>(Error.NotFound("Stock", query.ProductId));

        return mapper.MapToDto(stock);
    }
}

/// <summary>
///     Wolverine handler for GetLowStockItemsQuery.
/// </summary>
[WolverineHandler]
public static class GetLowStockItemsHandler
{
    public static async Task<Result<IReadOnlyList<StockDto>>> HandleAsync(
        GetLowStockItemsQuery query,
        InventoryDbContext db,
        IStockMapper mapper,
        CancellationToken cancellationToken)
    {
        // Low-stock is about AVAILABLE quantity (total minus holding reservations),
        // which needs the filtered Reservations navigation loaded; filtering in
        // memory keeps the domain's expiry-aware computation authoritative.
        var stocks = await db.Stocks
            .AsNoTracking()
            .Include(s => s.Reservations.Where(r =>
                r.Status == Domain.Stock.ReservationStatus.Active ||
                r.Status == Domain.Stock.ReservationStatus.PendingPayment))
            .ToListAsync(cancellationToken);

        var lowStock = stocks.Where(s => s.AvailableQuantity <= s.LowStockThreshold).ToList();

        return Result.Success(mapper.MapToDto(lowStock));
    }
}

/// <summary>
///     Wolverine handler for GetStockBySkuQuery.
/// </summary>
[WolverineHandler]
public static class GetStockBySkuHandler
{
    public static async Task<Result<StockDto>> HandleAsync(
        GetStockBySkuQuery query,
        InventoryDbContext db,
        IStockMapper mapper,
        CancellationToken cancellationToken)
    {
        var stock = await db.Stocks
            .AsNoTracking()
            .Include(s => s.Reservations.Where(r =>
                r.Status == Domain.Stock.ReservationStatus.Active ||
                r.Status == Domain.Stock.ReservationStatus.PendingPayment))
            .FirstOrDefaultAsync(s => s.Sku == query.Sku, cancellationToken);

        if (stock is null)
            return Result.Failure<StockDto>(
                Error.NotFound("Stock", $"sku:{query.Sku}"));

        return mapper.MapToDto(stock);
    }
}
