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
            .Include(s => s.Reservations.Where(r => r.Status == ReservationStatus.Active || r.Status == ReservationStatus.PendingPayment))
            .FirstOrDefaultAsync(s => s.ProductId == productId, cancellationToken);
    }

    /// <summary>
    ///     Gets stock by product ID with pessimistic locking (FOR UPDATE).
    ///     This uses PostgreSQL's row-level locking to prevent concurrent modifications.
    /// </summary>
    public async Task<Stock?> GetByProductIdForUpdateAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        // Lock first, load second, inside the caller's transaction: see StockRowLocks
        // for why folding FOR UPDATE into the Include query reads stale reservations.
        await StockRowLocks.LockAsync(_context, [productId], cancellationToken);

        var stock = await _context.Stocks
            .Where(s => s.ProductId == productId)
            .Include(s => s.Reservations.Where(r => r.Status == ReservationStatus.Active || r.Status == ReservationStatus.PendingPayment))
            .FirstOrDefaultAsync(cancellationToken);

        return stock;
    }

    public async Task<Stock?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default)
    {
        return await DbSet
            .Include(s => s.Reservations.Where(r => r.Status == ReservationStatus.Active || r.Status == ReservationStatus.PendingPayment))
            .FirstOrDefaultAsync(s => s.Sku == sku, cancellationToken);
    }

    public async Task<IReadOnlyList<Stock>> GetLowStockItemsAsync(CancellationToken cancellationToken = default)
    {
        // Low stock is about what can still be sold — available quantity
        // (on-hand minus live holds), not raw on-hand. Fully payment-locked
        // stock is not low in the warehouse sense but IS unavailable to sell.
        var stocks = await DbSet
            .AsNoTracking()
            .Include(s => s.Reservations.Where(r => r.Status == ReservationStatus.Active || r.Status == ReservationStatus.PendingPayment))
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
            .Include(s => s.Reservations.Where(r => r.Status == ReservationStatus.Active || r.Status == ReservationStatus.PendingPayment))
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
    }
}
