using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Inventory.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Inventory.Infrastructure.Handlers;

/// <summary>
///     Frees an order's open reservations (Active and PendingPayment) when the order
///     fails, is cancelled, or its payment times out.
/// </summary>
[WolverineHandler]
[LocalQueue("inventory-contention")]
public class PartitionedReleaseInventoryHandler
{
    public static async Task Handle(
        ReleaseInventoryReservationCommand command,
        InventoryDbContext db,
        ILogger<PartitionedReleaseInventoryHandler> logger,
        CancellationToken ct)
    {
        logger.LogWarning(
            "Releasing inventory reservation for Order {OrderId}. Reason: {Reason}",
            command.OrderId, command.Reason);

        await StockTransaction.ExecuteAsync(db, async () =>
        {
            var productIds = await db.Stocks
                .Where(s => s.Reservations.Any(r => r.OrderId == command.OrderId))
                .Select(s => s.ProductId)
                .OrderBy(id => id)
                .ToArrayAsync(ct);

            if (productIds.Length == 0)
            {
                logger.LogInformation("No reservations found to release for Order {OrderId}", command.OrderId);
                await db.Database.RollbackTransactionAsync(ct);
                return;
            }

            var stocks = await StockRowLocks.LockAndLoadAsync(
                db,
                productIds,
                q => q.Include(s => s.Reservations.Where(r =>
                    r.OrderId == command.OrderId &&
                    (r.Status == ReservationStatus.Active || r.Status == ReservationStatus.PendingPayment))),
                ct);

            var releasedCount = 0;
            foreach (var stock in stocks)
            {
                foreach (var reservation in stock.Reservations.ToList())
                {
                    stock.ReleaseReservation(reservation.Id);
                    releasedCount++;
                }
            }

            logger.LogInformation(
                "Inventory reservation released for Order {OrderId}. Released {Count} reservations.",
                command.OrderId, releasedCount);
        }, ct);
    }
}
