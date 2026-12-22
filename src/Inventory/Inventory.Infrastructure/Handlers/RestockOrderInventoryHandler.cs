using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Inventory.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Inventory.Infrastructure.Handlers;

/// <summary>
///     Puts the stock of a paid-then-cancelled order back on the shelf. Its reservations are
///     Confirmed (already deducted), so releasing them would not return any units. Also puts back
///     the items of a partial refund.
/// </summary>
[WolverineHandler]
[LocalQueue("inventory-contention")]
public class RestockOrderInventoryHandler
{
    public static Task Handle(
        RestockOrderInventoryCommand command,
        InventoryDbContext db,
        ILogger<RestockOrderInventoryHandler> logger,
        CancellationToken ct) =>
        RestockAsync(db, command.OrderId, command.Reason, items: null, logger, ct);

    public static Task Handle(
        RestockRefundedItemsCommand command,
        InventoryDbContext db,
        ILogger<RestockOrderInventoryHandler> logger,
        CancellationToken ct) =>
        RestockAsync(
            db,
            command.OrderId,
            $"Refund {command.RefundId}",
            command.Items.ToDictionary(i => i.ProductId, i => i.Quantity),
            logger,
            ct);

    /// <param name="db">Inventory database.</param>
    /// <param name="orderId">The order whose units came back.</param>
    /// <param name="reason">Why, for the stock history.</param>
    /// <param name="items">Units by product to have back in total; everything when null.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="ct">Cancellation.</param>
    private static async Task RestockAsync(
        InventoryDbContext db,
        Guid orderId,
        string reason,
        Dictionary<Guid, int>? items,
        ILogger logger,
        CancellationToken ct)
    {
        await StockTransaction.ExecuteAsync(db, async () =>
        {
            var productIds = await db.Stocks
                .Where(s => s.Reservations.Any(r =>
                    r.OrderId == orderId && r.Status == ReservationStatus.Confirmed))
                .Select(s => s.ProductId)
                .OrderBy(id => id)
                .ToArrayAsync(ct);
            if (items is not null)
                productIds = [.. productIds.Where(items.ContainsKey)];

            if (productIds.Length == 0)
            {
                logger.LogInformation("No confirmed reservations to restock for Order {OrderId}.", orderId);
                return;
            }

            var stocks = await StockRowLocks.LockAndLoadAsync(
                db,
                productIds,
                q => q.Include(s => s.Reservations.Where(r => r.OrderId == orderId)),
                ct);

            var restocked = 0;
            foreach (var stock in stocks)
            {
                var missing = items?[stock.ProductId] - stock.Reservations.Sum(r => r.RestockedQuantity);
                foreach (var reservation in stock.Reservations.ToList())
                {
                    var returned = stock.RestockConfirmedReservation(reservation.Id, reason, missing);
                    restocked += returned;
                    missing -= returned;
                }
            }

            logger.LogInformation(
                "Restocked {Units} units for Order {OrderId}. Reason: {Reason}",
                restocked, orderId, reason);
        }, ct);
    }
}
