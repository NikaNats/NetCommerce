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
}
