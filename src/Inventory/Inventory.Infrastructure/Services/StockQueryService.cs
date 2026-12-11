#nullable enable

using Microsoft.EntityFrameworkCore;
using NetCommerce.Domain.Shared;
using NetCommerce.Inventory.Infrastructure.Persistence;

namespace NetCommerce.Inventory.Infrastructure.Services;

/// <summary>
///     Implementation of IStockQueryService.
///     Provides read-only stock queries for cross-module communication.
/// </summary>
public sealed class StockQueryService : IStockQueryService
{
    private readonly InventoryDbContext _context;

    public StockQueryService(InventoryDbContext context)
    {
        _context = context;
    }

    public async Task<int> GetAvailableQuantityAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        // AvailableQuantity is computed from the Reservations navigation (EF-ignored
        // computed property): without this filtered Include it silently returned the
        // TOTAL quantity, advertising fully-reserved stock as available.
        var stock = await _context.Stocks
            .AsNoTracking()
            .Include(s => s.Reservations.Where(r =>
                r.Status == Domain.Stock.ReservationStatus.Active ||
                r.Status == Domain.Stock.ReservationStatus.PendingPayment))
            .FirstOrDefaultAsync(s => s.ProductId == productId, cancellationToken);

        return stock?.AvailableQuantity ?? 0;
    }

    public async Task<IReadOnlyDictionary<Guid, int>> GetAvailableQuantitiesAsync(
        IEnumerable<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        var productIdList = productIds.ToList();

        if (productIdList.Count == 0)
            return new Dictionary<Guid, int>();

        // Project the reserved sum in SQL (mirrors ReservationExpiryPolicy.HoldsStock:
        // PendingPayment always holds; Active holds until ExpiresAt). Projecting the
        // EF-ignored AvailableQuantity directly returned total quantity.
        var now = DateTime.UtcNow;
        var stocks = await _context.Stocks
            .AsNoTracking()
            .Where(s => productIdList.Contains(s.ProductId))
            .Select(s => new
            {
                s.ProductId,
                s.Quantity,
                Reserved = s.Reservations
                    .Where(r => r.Status == Domain.Stock.ReservationStatus.PendingPayment ||
                                (r.Status == Domain.Stock.ReservationStatus.Active && r.ExpiresAt > now))
                    .Sum(r => (int?)r.Quantity) ?? 0,
            })
            .ToListAsync(cancellationToken);

        // Create dictionary with all requested IDs, defaulting to 0 for missing
        var result = productIdList.ToDictionary(id => id, _ => 0);

        foreach (var stock in stocks)
        {
            result[stock.ProductId] = stock.Quantity - stock.Reserved;
        }

        return result;
    }
}
