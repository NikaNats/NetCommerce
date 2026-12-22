using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Inventory.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Inventory.Infrastructure.Handlers;

/// <summary>
///     Puts the stock of a paid-then-cancelled order back on the shelf. Its reservations are
///     Confirmed (already deducted), so releasing them would not return any units.
/// </summary>
[WolverineHandler]
[LocalQueue("inventory-contention")]
public class RestockOrderInventoryHandler
{
    public static async Task Handle(
        RestockOrderInventoryCommand command,
        InventoryDbContext db,
        ILogger<RestockOrderInventoryHandler> logger,
        CancellationToken ct)
    {
        await StockTransaction.ExecuteAsync(db, async () =>
        {
            var productIds = await db.Stocks
                .Where(s => s.Reservations.Any(r =>
                    r.OrderId == command.OrderId && r.Status == ReservationStatus.Confirmed))
                .Select(s => s.ProductId)
                .OrderBy(id => id)
                .ToArrayAsync(ct);

            if (productIds.Length == 0)
            {
                logger.LogInformation("No confirmed reservations to restock for Order {OrderId}.", command.OrderId);
                await db.Database.RollbackTransactionAsync(ct);
                return;
            }

            var stocks = await StockRowLocks.LockAndLoadAsync(
                db,
                productIds,
                q => q.Include(s => s.Reservations.Where(r =>
                    r.OrderId == command.OrderId && r.Status == ReservationStatus.Confirmed)),
                ct);

            var restocked = 0;
            foreach (var stock in stocks)
            {
                foreach (var reservation in stock.Reservations.ToList())
                {
                    if (stock.RestockConfirmedReservation(reservation.Id, command.Reason))
                        restocked += reservation.Quantity;
                }
            }

            logger.LogInformation(
                "Restocked {Units} units for cancelled Order {OrderId}. Reason: {Reason}",
                restocked, command.OrderId, command.Reason);
        }, ct);
    }
}
