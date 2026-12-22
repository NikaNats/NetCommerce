using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Inventory.Domain.Stock;
using NetCommerce.Inventory.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Inventory.Infrastructure.Handlers;

/// <summary>
///     Reserves stock for every line of an order, or for none of them.
/// </summary>
/// <remarks>
///     Oversell protection comes from the row locks (<see cref="StockRowLocks"/>), NOT from
///     Wolverine partitioning: orders for the same product routinely run concurrently here.
///     Do not remove the locks on the assumption that a queue serializes per product.
/// </remarks>
[WolverineHandler]
[Transactional]
public class ReserveInventoryHandler
{
    public static async Task<object> Handle(
        ReserveInventoryCommand command,
        InventoryDbContext db,
        ILogger<ReserveInventoryHandler> logger,
        CancellationToken ct)
    {
        if (command.Items.Count == 0)
        {
            logger.LogWarning("ReserveInventoryCommand for Order {OrderId} has no items", command.OrderId);
            return new InventoryReservationFailed(command.OrderId, "No items to reserve", UnavailableProductIds: null);
        }

        var (quantities, invalidProducts) = SumQuantitiesByProduct(command.Items);
        if (invalidProducts.Count > 0)
        {
            logger.LogWarning(
                "Inventory reservation failed for Order {OrderId}: invalid quantity or product on {Count} line(s)",
                command.OrderId, invalidProducts.Count);

            return new InventoryReservationFailed(
                command.OrderId,
                "Invalid quantity or product in reservation request",
                invalidProducts.Distinct().ToList());
        }

        return await StockTransaction.ExecuteAsync(db, async () =>
        {
            var result = await ReserveAsync(command.OrderId, quantities, db, logger, ct);
            await db.SaveChangesAsync(ct);
            return result;
        }, ct);
    }

    /// <summary>
    ///     Merges duplicate product lines. Checking them one by one would let 3+3 pass
    ///     against 5 available units. Lines that cannot be reserved at all are reported
    ///     as invalid instead of throwing into the retry/dead-letter loop.
    /// </summary>
    private static (Dictionary<Guid, int> Quantities, List<Guid> InvalidProducts) SumQuantitiesByProduct(
        IReadOnlyList<OrderItemReservation> items)
    {
        var quantities = new Dictionary<Guid, int>();
        var invalidProducts = new List<Guid>();

        foreach (var item in items)
        {
            var total = (long)quantities.GetValueOrDefault(item.ProductId) + item.Quantity;

            if (item.Quantity <= 0 || item.ProductId == Guid.Empty || total > int.MaxValue)
                invalidProducts.Add(item.ProductId);
            else
                quantities[item.ProductId] = (int)total;
        }

        return (quantities, invalidProducts);
    }

    private static async Task<object> ReserveAsync(
        Guid orderId,
        Dictionary<Guid, int> quantities,
        InventoryDbContext db,
        ILogger logger,
        CancellationToken ct)
    {
        var productIds = quantities.Keys.Order().ToArray();
        var stocks = (await StockRowLocks.LockAndLoadAsync(
                db, productIds, StockQueryExtensions.IncludeOpenReservations, ct))
            .ToDictionary(s => s.ProductId);

        // Fail closed: without a lock on every product the reservation would be partial.
        var missingIds = productIds.Where(id => !stocks.ContainsKey(id)).ToList();
        if (missingIds.Count > 0)
        {
            logger.LogError(
                "FAIL-CLOSED: Could not lock all requested products for Order {OrderId}. Missing: {MissingIds}. " +
                "This indicates a critical database consistency issue or missing stock records.",
                orderId, string.Join(", ", missingIds));

            return new InventoryReservationFailed(
                orderId,
                "Locking failed: Not all products could be locked for atomic reservation",
                missingIds);
        }

        // Check every product before changing any, so a failure leaves nothing to undo.
        var unavailableProducts = quantities
            .Where(q => !CanReserve(stocks[q.Key], orderId, q.Value, logger))
            .Select(q => q.Key)
            .ToList();

        if (unavailableProducts.Count > 0)
        {
            logger.LogWarning(
                "Inventory reservation failed for Order {OrderId}. Unavailable products: {Products}",
                orderId, string.Join(", ", unavailableProducts));

            return new InventoryReservationFailed(
                orderId,
                $"Insufficient stock for {unavailableProducts.Count} product(s)",
                unavailableProducts);
        }

        var reservedItems = quantities
            .SelectMany(q => ReserveOrReuse(stocks[q.Key], orderId, q.Value, logger)
                .Select(r => new ReservedItem(q.Key, r.Id, r.Quantity)))
            .ToList();

        logger.LogInformation(
            "Inventory reservation successful for Order {OrderId}. Reserved {Count} items.",
            orderId, reservedItems.Count);

        return new InventoryReserved(orderId, reservedItems);
    }

    private static bool CanReserve(Stock stock, Guid orderId, int quantity, ILogger logger)
    {
        // A redelivered command finds the order's own hold. The same quantity is a
        // replay and reuses it; a different quantity is a conflict.
        var held = HeldBy(stock, orderId);
        if (held.Count > 0)
        {
            var heldQuantity = held.Sum(r => r.Quantity);
            if (heldQuantity == quantity)
                return true;

            logger.LogWarning(
                "Existing reservation for Order {OrderId}, Product {ProductId} holds {Held} but replay requested {Requested}",
                orderId, stock.ProductId, heldQuantity, quantity);
            return false;
        }

        var available = stock.GetAvailableQuantity();
        if (available >= quantity)
            return true;

        logger.LogWarning(
            "Insufficient stock for Product {ProductId}, Order {OrderId}: Requested {Requested}, Available {Available}",
            stock.ProductId, orderId, quantity, available);
        return false;
    }

    private static List<StockReservation> ReserveOrReuse(Stock stock, Guid orderId, int quantity, ILogger logger)
    {
        var held = HeldBy(stock, orderId);
        if (held.Count > 0)
            return held;

        var reservation = stock.Reserve(orderId, quantity);

        logger.LogInformation(
            "Reserved {Quantity} units of Product {ProductId} for Order {OrderId}. " +
            "ReservationId: {ReservationId}, Remaining Available: {Available}",
            quantity, stock.ProductId, orderId, reservation.Id, stock.AvailableQuantity);

        return [reservation];
    }

    private static List<StockReservation> HeldBy(Stock stock, Guid orderId) =>
        stock.Reservations.Where(r => r.OrderId == orderId).ToList();
}
