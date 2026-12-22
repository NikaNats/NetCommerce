#nullable enable
using Microsoft.EntityFrameworkCore;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Kernel.EfCore.Persistence;

namespace NetCommerce.Inventory.Infrastructure.Persistence.Repositories;

/// <summary>
///     Stock repository implementation.
///     Uses AsNoTracking for read-only queries to improve performance.
/// </summary>
public class StockRepository : BaseRepository<Stock, Guid>, IStockRepository
{
    private readonly InventoryDbContext _context;

    public StockRepository(InventoryDbContext dbContext) : base(dbContext)
    {
        _context = dbContext;
    }

    public async Task<Stock?> GetByProductIdAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .IncludeOpenReservations()
            .FirstOrDefaultAsync(s => s.ProductId == productId, cancellationToken);
    }

    /// <summary>
    ///     Gets stock by product ID with pessimistic locking (FOR UPDATE).
    ///     Must run inside the caller's transaction, which holds the lock.
    /// </summary>
    public async Task<Stock?> GetByProductIdForUpdateAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var stocks = await StockRowLocks.LockAndLoadAsync(
            _context, [productId], StockQueryExtensions.IncludeOpenReservations, cancellationToken);

        return stocks.SingleOrDefault();
    }

    public async Task<Stock?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .IncludeOpenReservations()
            .FirstOrDefaultAsync(s => s.Sku == sku, cancellationToken);
    }

    public async Task<IReadOnlyList<Stock>> GetLowStockItemsAsync(CancellationToken cancellationToken = default)
    {
        // Low stock is about what can still be sold — available quantity
        // (on-hand minus live holds), not raw on-hand. Fully payment-locked
        // stock is not low in the warehouse sense but IS unavailable to sell.
        var stocks = await DbSet
            .AsNoTracking()
            .IncludeOpenReservations()
            .ToListAsync(cancellationToken);

        return stocks
            .Where(s => s.AvailableQuantity <= s.LowStockThreshold)
            .ToList();
    }

    public async Task<StockReservation?> GetReservationByOrderIdAsync(Guid orderId,
        CancellationToken cancellationToken = default)
    {
        return await _context.StockReservations
            .FirstOrDefaultAsync(r => r.OrderId == orderId, cancellationToken);
    }

    public override async Task<Stock?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .IncludeOpenReservations()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
    }
}
