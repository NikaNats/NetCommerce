using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Inventory.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Inventory.Infrastructure.Handlers;

/// <summary>
///     Locks an order's reservations so the cleanup job cannot release them while payment runs.
///     Locks all of them or none.
/// </summary>
[WolverineHandler]
[Transactional]
[LocalQueue("inventory-contention")]
public class LockInventoryForPaymentHandler
{
    public static async Task<object> Handle(
        LockInventoryForPaymentCommand command,
        InventoryDbContext db,
        ILogger<LockInventoryForPaymentHandler> logger,
        CancellationToken ct)
    {
        if (command.ReservedItems.Count == 0)
        {
            logger.LogWarning(
                "LockInventoryForPaymentCommand for Order {OrderId} has no reserved items", command.OrderId);
            return new InventoryReservationFailed(
                command.OrderId, "No reserved items to lock", UnavailableProductIds: null);
        }

        return await StockTransaction.ExecuteAsync(db, async () =>
        {
            var failedProducts = await LockReservationsAsync(command, db, logger, ct);

            if (failedProducts.Count > 0)
            {
                logger.LogWarning(
                    "Locking reservations failed for Order {OrderId}. Missing or invalid reservations for {Count} product(s)",
                    command.OrderId, failedProducts.Count);

                // Drop the partial locks: the pipeline's own SaveChanges would
                // otherwise persist them next to the failure event.
                db.ChangeTracker.Clear();
                await db.Database.RollbackTransactionAsync(ct);

                return (object)new InventoryReservationFailed(
                    command.OrderId,
                    $"Could not lock reservations for {failedProducts.Count} product(s)",
                    failedProducts);
            }

            await db.SaveChangesAsync(ct);

            logger.LogInformation(
                "Locked {Count} reservations for Order {OrderId} to proceed with payment",
                command.ReservedItems.Count, command.OrderId);

            return new InventoryLocked(command.OrderId, command.ReservedItems);
        }, ct);
    }

    /// <returns>Products whose reservation could not be locked.</returns>
    private static async Task<List<Guid>> LockReservationsAsync(
        LockInventoryForPaymentCommand command,
        InventoryDbContext db,
        ILogger logger,
        CancellationToken ct)
    {
        var productIds = command.ReservedItems.Select(x => x.ProductId).Distinct().Order().ToArray();
        var stocks = await StockRowLocks.LockAndLoadAsync(
            db, productIds, StockQueryExtensions.IncludeOpenReservations, ct);

        var failedProducts = new List<Guid>();

        foreach (var item in command.ReservedItems)
        {
            var stock = stocks.Find(s => s.ProductId == item.ProductId);
            var reservation = stock?.Reservations.FirstOrDefault(r => r.Id == item.ReservationId);

            // A redelivered command finds the reservation already locked: success.
            if (reservation?.Status == ReservationStatus.PendingPayment)
                continue;

            // An expired hold may already belong to someone else, so it must not be revived.
            if (stock is null || reservation is null
                || ReservationExpiryPolicy.IsExpired(reservation, DateTime.UtcNow))
            {
                logger.LogWarning(
                    "Reservation {ReservationId} for Order {OrderId}, Product {ProductId} cannot be locked: " +
                    "not found, already settled, or expired (ExpiresAt: {ExpiresAt})",
                    item.ReservationId, command.OrderId, item.ProductId, reservation?.ExpiresAt);
                failedProducts.Add(item.ProductId);
                continue;
            }

            stock.LockReservationForPayment(item.ReservationId);
        }

        return failedProducts;
    }
}
