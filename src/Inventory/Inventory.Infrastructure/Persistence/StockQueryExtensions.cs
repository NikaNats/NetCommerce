using Microsoft.EntityFrameworkCore;
using NetCommerce.Inventory.Domain.Stock;

namespace NetCommerce.Inventory.Infrastructure.Persistence;

internal static class StockQueryExtensions
{
    /// <summary>
    ///     Loads only the unsettled reservations of each stock. Availability is computed from
    ///     this navigation, so leaving it out reports reserved units as sellable; settled
    ///     history is never pruned, so loading all of it is unbounded for popular products.
    /// </summary>
    public static IQueryable<Stock> IncludeOpenReservations(this IQueryable<Stock> stocks) =>
        stocks.Include(s => s.Reservations.Where(r =>
            r.Status == ReservationStatus.Active ||
            r.Status == ReservationStatus.PendingPayment));

    /// <summary>
    ///     Stocks whose available quantity is at or below their threshold. The SQL form of
    ///     <see cref="Stock.IsLowStock"/>: keep the condition the same as
    ///     <see cref="ReservationExpiryPolicy.HoldsStock"/>.
    /// </summary>
    public static IQueryable<Stock> WhereLowStock(this IQueryable<Stock> stocks, DateTime now) =>
        stocks.Where(s =>
            s.Quantity - s.Reservations
                .Where(r => r.Status == ReservationStatus.PendingPayment ||
                            (r.Status == ReservationStatus.Active && r.ExpiresAt > now))
                .Sum(r => r.Quantity)
            <= s.LowStockThreshold);
}
