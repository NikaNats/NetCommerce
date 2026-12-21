using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Inventory.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Inventory.Infrastructure.Handlers;

/// <summary>
///     Turns an order's reservations into a permanent stock deduction once payment succeeded.
/// </summary>
/// <remarks>
///     The outcome depends on WHY a product has no open reservation:
///     <list type="bullet">
///         <item>already Confirmed: a redelivery, so report success (failing would refund a paid order);</item>
///         <item>Released or Expired: the units were given away, so report failure;</item>
///         <item>no reservation at all: nothing was ever reserved, so report failure.</item>
///     </list>
/// </remarks>
[WolverineHandler]
[LocalQueue("inventory-contention")]
public class PartitionedConfirmInventoryHandler
{
    public static async Task<object> Handle(
        ConfirmInventoryCommand command,
        InventoryDbContext db,
        ILogger<PartitionedConfirmInventoryHandler> logger,
        CancellationToken ct)
    {
        logger.LogInformation(
            "Confirming inventory for Order {OrderId}. PaymentTransactionId: {TransactionId}",
            command.OrderId, command.PaymentTransactionId);

        return await StockTransaction.ExecuteAsync(db, async () =>
        {
            var result = await ConfirmAsync(command.OrderId, db, logger, ct);
            await db.SaveChangesAsync(ct);
            return result;
        }, ct);
    }

    private static async Task<object> ConfirmAsync(
        Guid orderId,
        InventoryDbContext db,
        ILogger logger,
        CancellationToken ct)
    {
        var productIds = await db.Stocks
            .Where(s => s.Reservations.Any(r => r.OrderId == orderId))
            .Select(s => s.ProductId)
            .OrderBy(id => id)
            .ToArrayAsync(ct);

        if (productIds.Length == 0)
        {
            logger.LogWarning("No reservations found for Order {OrderId}", orderId);
            return new InventoryConfirmationFailed(orderId, "No reservations found for this order");
        }

        // Every status, not just the open ones: see the class remarks.
        var stocks = await StockRowLocks.LockAndLoadAsync(
            db, productIds, q => q.Include(s => s.Reservations.Where(r => r.OrderId == orderId)), ct);

        // Check every product before deducting any, so a failure never deducts partially.
        var now = DateTime.UtcNow;
        var unconfirmable = stocks.Where(s => !IsConfirmable(s, now)).Select(s => s.ProductId).ToList();
        if (unconfirmable.Count > 0)
        {
            logger.LogWarning(
                "Inventory confirmation failed for Order {OrderId}: no confirmable reservation for product(s) {Products} " +
                "(released/expired before confirm). Nothing was deducted.",
                orderId, string.Join(", ", unconfirmable));

            return new InventoryConfirmationFailed(
                orderId, $"No confirmable reservation for {unconfirmable.Count} product(s)");
        }

        return ConfirmOpenReservations(orderId, stocks, logger);
    }

    private static bool IsConfirmable(Stock stock, DateTime now)
    {
        if (stock.Reservations.Any(r => r.Status == ReservationStatus.Confirmed))
            return true;

        var open = stock.Reservations.Where(ReservationExpiryPolicy.IsOpen).ToList();
        return open.Count > 0 && !open.Exists(r => ReservationExpiryPolicy.IsExpired(r, now));
    }

    private static object ConfirmOpenReservations(Guid orderId, List<Stock> stocks, ILogger logger)
    {
        var confirmedCount = 0;

        try
        {
            foreach (var stock in stocks)
            {
                foreach (var reservation in stock.Reservations.Where(ReservationExpiryPolicy.IsOpen).ToList())
                {
                    stock.ConfirmReservation(reservation.Id);
                    confirmedCount++;
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Inventory confirmation failed for Order {OrderId}: {Error}", orderId, ex.Message);

            // Returning a failure event would commit the partial deduction with it.
            // Rethrow instead: the transaction rolls back and Wolverine redelivers.
            if (confirmedCount > 0)
                throw;

            return new InventoryConfirmationFailed(orderId, ex.Message);
        }

        logger.LogInformation(
            "Inventory confirmed for Order {OrderId}. Newly deducted reservations: {Count} (0 means a replay).",
            orderId, confirmedCount);

        return new InventoryConfirmed(orderId);
    }
}
