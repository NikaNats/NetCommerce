using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Inventory.Infrastructure.Persistence;
using NetCommerce.Domain.Shared.Events;
using Wolverine.Attributes;

namespace NetCommerce.Inventory.Infrastructure.Handlers;

/// <summary>
///     Inventory reservation handler using deterministic, multi-row pessimistic locking to avoid races.
/// </summary>
[WolverineHandler]
[Transactional]
public class ReserveInventoryHandler
{
    /// <summary>
    ///     Handles inventory reservation from the OrderFulfillmentSaga.
    ///
    ///     <para>
    ///     Thread Safety: comes from <c>SELECT ... FOR UPDATE</c> row locks in
    ///     deterministic product-id order inside an explicit transaction (below),
    ///     NOT from Wolverine partitioning. Saga identity is the OrderId, and this
    ///     handler sits on a shared local queue — two orders for the same product
    ///     routinely execute concurrently. The locks (plus the fail-closed
    ///     all-rows-locked check) are what prevent oversell; do not remove them
    ///     on the assumption that partitioning serializes per product.
    ///     </para>
    /// </summary>
    public static async Task<object> Handle(
        ReserveInventoryCommand command,
        InventoryDbContext db,
        ILogger<ReserveInventoryHandler> logger,
        CancellationToken ct)
    {
        if (command.Items.Count == 0)
        {
            logger.LogWarning(
                "ReserveInventoryCommand for Order {OrderId} has no items",
                command.OrderId);

            return new InventoryReservationFailed(
                command.OrderId,
                "No items to reserve",
                UnavailableProductIds: null);
        }

        // Execution-strategy transaction (NOT Wolverine Eager mode, which is
        // incompatible with EnableRetryOnFailure): the SELECT ... FOR UPDATE
        // below only holds row locks inside an explicit transaction. Without
        // one (autocommit), concurrent reservers for the same product collide
        // on xmin optimistic-concurrency checks instead of serializing.
        // The strategy additionally retries the whole unit on transient faults.
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            // Retry safety: a transient-fault retry re-runs this lambda on the same
            // context. Without clearing, tracked stocks carry the failed attempt's
            // reservations and the retry would persist a duplicate.
            db.ChangeTracker.Clear();

            // Deliberately NOT `await using` and NO CommitAsync here: the Wolverine
            // pipeline writes the outgoing envelope in THIS transaction and commits
            // it (its CurrentTransaction check). Committing here persisted the stock
            // mutation before the saga event was durably queued - a crash in between
            // lost InventoryReserved with stock already reserved. The transaction is
            // disposed with the scoped context at message end.
            var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var result = await ReserveAsync(command, db, logger, ct);
                await db.SaveChangesAsync(ct);
                return result;
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        });
    }

    private static async Task<object> ReserveAsync(
        ReserveInventoryCommand command,
        InventoryDbContext db,
        ILogger<ReserveInventoryHandler> logger,
        CancellationToken ct)
    {
            var reservedItems = new List<ReservedItem>();
            var unavailableProducts = new List<Guid>();

            // Aggregate duplicate product lines BEFORE validation/reservation:
            // validating each line independently against pre-reservation
            // availability let 3+3 pass against 5 units and reserve 6, and
            // the domain now (correctly) refuses a second live hold for the
            // same order+product. Non-positive lines fail cleanly as
            // InventoryReservationFailed instead of throwing into retry/DLQ.
            var aggregatedItems = new List<(Guid ProductId, int Quantity)>();
            var aggregationIndex = new Dictionary<Guid, int>();
            var invalidQuantity = false;

            foreach (var item in command.Items)
            {
                if (item.Quantity <= 0 || item.ProductId == Guid.Empty)
                {
                    invalidQuantity = true;
                    unavailableProducts.Add(item.ProductId);
                    continue;
                }

                if (aggregationIndex.TryGetValue(item.ProductId, out var idx))
                {
                    var combined = (long)aggregatedItems[idx].Quantity + item.Quantity;
                    if (combined > int.MaxValue)
                    {
                        invalidQuantity = true;
                        unavailableProducts.Add(item.ProductId);
                        continue;
                    }

                    aggregatedItems[idx] = (item.ProductId, (int)combined);
                }
                else
                {
                    aggregationIndex[item.ProductId] = aggregatedItems.Count;
                    aggregatedItems.Add((item.ProductId, item.Quantity));
                }
            }

            if (invalidQuantity)
            {
                logger.LogWarning(
                    "Inventory reservation failed for Order {OrderId}: invalid quantity or product on {Count} line(s)",
                    command.OrderId, unavailableProducts.Count);

                return new InventoryReservationFailed(
                    command.OrderId,
                    "Invalid quantity or product in reservation request",
                    unavailableProducts.Distinct().ToList());
            }

            // Deterministic sort to avoid deadlocks when locking multiple rows
            var sortedProductIds = aggregatedItems
                .Select(x => x.ProductId)
                .Distinct()
                .OrderBy(id => id)
                .ToArray();

            // Lock first, load second: see StockRowLocks for why one statement oversells.
            await StockRowLocks.LockAsync(db, sortedProductIds, ct);

            var stocks = await db.Stocks
                .Where(s => sortedProductIds.Contains(s.ProductId))
                .OrderBy(s => s.ProductId)
                // Only non-terminal reservations: Reserve never reads Confirmed/Released
                // history, which is never pruned and would otherwise be loaded in full
                // on every checkout of a popular product, under the row lock.
                .Include(s => s.Reservations.Where(r =>
                    r.Status == Domain.Stock.ReservationStatus.Active ||
                    r.Status == Domain.Stock.ReservationStatus.PendingPayment))
                .ToListAsync(ct);

            // CRITICAL FAIL-CLOSED: Verify we locked ALL requested items
            // If we can't lock all, abort to prevent partial reservations during Redis outages
            if (stocks.Count != sortedProductIds.Length)
            {
                var missingIds = sortedProductIds.Except(stocks.Select(s => s.ProductId)).ToList();
                logger.LogError(
                    "FAIL-CLOSED: Could not lock all requested products for Order {OrderId}. Missing: {MissingIds}. " +
                    "This indicates a critical database consistency issue or missing stock records.",
                    command.OrderId,
                    string.Join(", ", missingIds));

                return new InventoryReservationFailed(
                    command.OrderId,
                    "Locking failed: Not all products could be locked for atomic reservation",
                    UnavailableProductIds: missingIds);
            }

            // ── Pass 1: Validate all items have sufficient stock ──────────────
            // Validation runs before any mutation, and the explicit transaction
            // above commits only on full success — failed validations return
            // without persisting anything (true all-or-nothing semantics).
            // Replay detection: a redelivered reserve for an order that
            // already holds reservations (same aggregated quantities) reuses
            // them instead of double-holding; a mismatched existing hold is
            // a clean reservation failure.
            var existingByProduct = new Dictionary<Guid, List<Domain.Stock.StockReservation>>();

            foreach (var item in aggregatedItems)
            {
                var stock = stocks.FirstOrDefault(s => s.ProductId == item.ProductId);

                if (stock is null)
                {
                    logger.LogWarning(
                        "Stock record not found for Product {ProductId}, Order {OrderId}",
                        item.ProductId,
                        command.OrderId);

                    unavailableProducts.Add(item.ProductId);
                    continue;
                }

                var existingForOrder = stock.Reservations
                    .Where(r => r.OrderId == command.OrderId)
                    .ToList();

                if (existingForOrder.Count > 0)
                {
                    existingByProduct[item.ProductId] = existingForOrder;

                    if (existingForOrder.Sum(r => r.Quantity) != item.Quantity)
                    {
                        logger.LogWarning(
                            "Existing reservation for Order {OrderId}, Product {ProductId} holds {Held} but replay requested {Requested}",
                            command.OrderId, item.ProductId,
                            existingForOrder.Sum(r => r.Quantity), item.Quantity);

                        unavailableProducts.Add(item.ProductId);
                    }

                    continue;
                }

                if (stock.GetAvailableQuantity() < item.Quantity)
                {
                    logger.LogWarning(
                        "Insufficient stock for Product {ProductId}, Order {OrderId}: " +
                        "Requested {Requested}, Available {Available}",
                        item.ProductId,
                        command.OrderId,
                        item.Quantity,
                        stock.GetAvailableQuantity());

                    unavailableProducts.Add(item.ProductId);
                }
            }

            // Fail early — no entities were modified, nothing to roll back
            if (unavailableProducts.Count > 0)
            {
                logger.LogWarning(
                    "Inventory reservation failed for Order {OrderId}. " +
                    "Unavailable products: {Products}",
                    command.OrderId,
                    string.Join(", ", unavailableProducts));

                return new InventoryReservationFailed(
                    command.OrderId,
                    $"Insufficient stock for {unavailableProducts.Count} product(s)",
                    unavailableProducts);
            }

            // ── Pass 2: Reserve all items (all validated as available) ────────
            foreach (var item in aggregatedItems)
            {
                var stock = stocks.First(s => s.ProductId == item.ProductId);

                // Replay: reuse the existing hold(s) instead of reserving again.
                if (existingByProduct.TryGetValue(item.ProductId, out var existingReservations))
                {
                    foreach (var existing in existingReservations)
                    {
                        reservedItems.Add(new ReservedItem(
                            item.ProductId,
                            existing.Id,
                            existing.Quantity));
                    }

                    continue;
                }

                var reservation = stock.Reserve(command.OrderId, item.Quantity);

                reservedItems.Add(new ReservedItem(
                    item.ProductId,
                    reservation.Id,
                    reservation.Quantity));

                logger.LogInformation(
                    "Reserved {Quantity} units of Product {ProductId} for Order {OrderId}. " +
                    "ReservationId: {ReservationId}, Remaining Available: {Available}",
                    item.Quantity,
                    item.ProductId,
                    command.OrderId,
                    reservation.Id,
                    stock.AvailableQuantity);
            }

            logger.LogInformation(
                "Inventory reservation successful for Order {OrderId}. Reserved {Count} items.",
                command.OrderId,
                reservedItems.Count);

            return new InventoryReserved(command.OrderId, reservedItems);
        }
}

/// <summary>
///     Handler that locks previously reserved inventory to prevent cleanup while payment is processed.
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
                "LockInventoryForPaymentCommand for Order {OrderId} has no reserved items",
                command.OrderId);

            return new InventoryReservationFailed(
                command.OrderId,
                "No reserved items to lock",
                UnavailableProductIds: null);
        }

        // Same execution-strategy transaction rationale as ReserveAsync above:
        // SELECT ... FOR UPDATE only serializes inside an explicit transaction.
        // Commit happens solely on full success; partial locks are rolled back
        // rather than persisted (the previous middleware-committed behavior
        // could leave half-locked reservations behind on the failure path).
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            // Retry safety (see ReserveInventoryHandler): clear tracked state first.
            db.ChangeTracker.Clear();

            // No CommitAsync here (see ReserveInventoryHandler): the Wolverine
            // pipeline writes the outgoing envelope in this transaction and commits.
            // On the failure path we roll back explicitly so no half-locked state
            // survives - and detach everything so the pipeline's SaveChanges cannot
            // flush the partial in-memory locks alongside the failure event.
            var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var result = await LockAsync(command, db, logger, ct);

                if (result is InventoryLocked)
                {
                    await db.SaveChangesAsync(ct);
                }
                else
                {
                    db.ChangeTracker.Clear();
                    await transaction.RollbackAsync(ct);
                }

                return result;
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        });
    }

    private static async Task<object> LockAsync(
        LockInventoryForPaymentCommand command,
        InventoryDbContext db,
        ILogger<LockInventoryForPaymentHandler> logger,
        CancellationToken ct)
    {

            var productIds = command.ReservedItems
                .Select(x => x.ProductId)
                .Distinct()
                .OrderBy(id => id)
                .ToArray();

            // Lock first, load second: see StockRowLocks for why one statement oversells.
            await StockRowLocks.LockAsync(db, productIds, ct);

            var stocks = await db.Stocks
                .Where(s => productIds.Contains(s.ProductId))
                .OrderBy(s => s.ProductId)
                // Only holding reservations participate in locking; terminal history
                // (never pruned) must not materialize under the row lock.
                .Include(s => s.Reservations.Where(r =>
                    r.Status == Domain.Stock.ReservationStatus.Active ||
                    r.Status == Domain.Stock.ReservationStatus.PendingPayment))
                .ToListAsync(ct);

            var missing = new List<Guid>();

            foreach (var item in command.ReservedItems)
            {
                var stock = stocks.FirstOrDefault(s => s.ProductId == item.ProductId);

                if (stock is null)
                {
                    logger.LogWarning(
                        "Stock record not found while locking reservation {ReservationId} for Order {OrderId}, Product {ProductId}",
                        item.ReservationId,
                        command.OrderId,
                        item.ProductId);
                    missing.Add(item.ProductId);
                    continue;
                }

                var reservation = stock.Reservations.FirstOrDefault(r => r.Id == item.ReservationId);
                if (reservation is null)
                {
                    logger.LogWarning(
                        "Reservation {ReservationId} not found for Order {OrderId}, Product {ProductId}",
                        item.ReservationId,
                        command.OrderId,
                        item.ProductId);
                    missing.Add(item.ProductId);
                    continue;
                }

                // Idempotent replay: a redelivered lock for an already-locked
                // reservation is success, not failure — the hold is exactly
                // where the first delivery put it.
                if (reservation.Status == Domain.Stock.ReservationStatus.PendingPayment)
                    continue;

                if (reservation.Status != Domain.Stock.ReservationStatus.Active)
                {
                    logger.LogWarning(
                        "Reservation {ReservationId} for Order {OrderId} cannot be locked from status {Status}",
                        reservation.Id,
                        command.OrderId,
                        reservation.Status);
                    missing.Add(item.ProductId);
                    continue;
                }

                // Expired soft holds no longer hold stock; locking one would
                // resurrect units already given away. Fail cleanly (the saga
                // compensates) instead of letting the domain throw into DLQ.
                if (Domain.Stock.ReservationExpiryPolicy.IsExpired(reservation, DateTime.UtcNow))
                {
                    logger.LogWarning(
                        "Reservation {ReservationId} for Order {OrderId} expired at {ExpiresAt} and cannot be locked",
                        reservation.Id,
                        command.OrderId,
                        reservation.ExpiresAt);
                    missing.Add(item.ProductId);
                    continue;
                }

                stock.LockReservationForPayment(item.ReservationId);
            }

            if (missing.Count > 0)
            {
                logger.LogWarning(
                    "Locking reservations failed for Order {OrderId}. Missing or invalid reservations for {Count} product(s)",
                    command.OrderId,
                    missing.Count);

                return new InventoryReservationFailed(
                    command.OrderId,
                    $"Could not lock reservations for {missing.Count} product(s)",
                    missing);
            }

            logger.LogInformation(
                "Locked {Count} reservations for Order {OrderId} to proceed with payment",
                command.ReservedItems.Count,
                command.OrderId);

            return new InventoryLocked(command.OrderId, command.ReservedItems);
    }
}

/// <summary>
///     Partitioned handler for confirming inventory reservations.
///     Converts soft reservations to hard deductions after payment confirmation.
/// </summary>
/// <remarks>
/// DDIA atomicity scope: the read (which reservations are confirmable) and the
/// write (deduction) run inside ONE explicit transaction under
/// <c>SELECT ... FOR UPDATE</c> row locks, mirroring
/// <see cref="ReserveInventoryHandler"/>. Without this, the reservation cleanup
/// job can release a reservation between this handler's read and its
/// SaveChanges, losing the deduction or colliding on the xmin row version.
/// Replay contract: a redelivery after a successful confirm finds the rows
/// but no eligible reservations (all terminal) and still reports
/// <c>InventoryConfirmed</c> — failing here would wrongly compensate an
/// already-paid order. No rows at all means nothing was ever reserved and
/// correctly reports <c>InventoryConfirmationFailed</c>.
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
            command.OrderId,
            command.PaymentTransactionId);

        // Same execution-strategy transaction as ReserveInventoryHandler: row
        // locks only serialize inside an explicit transaction (autocommit would
        // release them immediately), and the strategy retries transient faults.
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            // Retry safety (see ReserveInventoryHandler): clear tracked state first.
            db.ChangeTracker.Clear();

            // No CommitAsync here (see ReserveInventoryHandler): pipeline commits
            // this transaction together with the outgoing InventoryConfirmed envelope.
            var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var result = await ConfirmAsync(command, db, logger, ct);
                await db.SaveChangesAsync(ct);
                return result;
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        });
    }

    private static async Task<object> ConfirmAsync(
        ConfirmInventoryCommand command,
        InventoryDbContext db,
        ILogger<PartitionedConfirmInventoryHandler> logger,
        CancellationToken ct)
    {
        // Lock the affected stock rows BEFORE reading reservation state, in
        // deterministic order, so concurrent cleanup/release serializes here
        // instead of racing the confirm.
        var productIds = await db.Stocks
            .Where(s => s.Reservations.Any(r => r.OrderId == command.OrderId))
            .Select(s => s.ProductId)
            .OrderBy(id => id)
            .ToArrayAsync(ct);

        if (productIds.Length == 0)
        {
            logger.LogWarning(
                "No reservations found for Order {OrderId}",
                command.OrderId);

            return new InventoryConfirmationFailed(
                command.OrderId,
                "No reservations found for this order");
        }

        // Lock first, load second: see StockRowLocks for why one statement oversells.
        await StockRowLocks.LockAsync(db, productIds, ct);

        var stocks = await db.Stocks
            .Where(s => productIds.Contains(s.ProductId))
            .OrderBy(s => s.ProductId)
            // This order's reservations in EVERY status (bounded by the
            // order's own lines): the confirm outcome depends on WHY no
            // holding reservation exists — Confirmed means an idempotent
            // replay to report success, Released/Expired means the hold was
            // given away and success would ship stock that was never
            // deducted. Filtering to holding statuses made those two cases
            // indistinguishable and reported success for both.
            .Include(s => s.Reservations.Where(r => r.OrderId == command.OrderId))
            .ToListAsync(ct);

        // Declared outside try: the catch path below must know whether a
        // mutation already applied before deciding rollback-vs-failure-event.
        var confirmedCount = 0;

        try
        {
            // Two-pass within the lock: collect eligible reservations first, then
            // mutate. The loop body has no throw source beyond the status guard
            // (already filtered), but if a future domain rule throws mid-loop we
            // must not persist a partial deduction alongside a failure event.
            var eligible = new List<(Domain.Stock.Stock Stock, Guid ReservationId)>();
            var unconfirmableProducts = new List<Guid>();
            var now = DateTime.UtcNow;

            foreach (var stock in stocks)
            {
                var orderReservations = stock.Reservations
                    .Where(r => r.OrderId == command.OrderId)
                    .ToList();

                if (orderReservations.Any(r => r.Status == Domain.Stock.ReservationStatus.Confirmed))
                {
                    // Already settled on a previous delivery: replay-safe.
                    // (Any still-holding duplicates for the same order are
                    // confirmed below as well so legacy double-holds drain.)
                }
                else if (!orderReservations.Any(r =>
                             r.Status == Domain.Stock.ReservationStatus.Active ||
                             r.Status == Domain.Stock.ReservationStatus.PendingPayment))
                {
                    // Only Released/Expired holds: the units were given back
                    // or reallocated. Confirming would finalize a paid order
                    // whose stock was never deducted.
                    unconfirmableProducts.Add(stock.ProductId);
                    continue;
                }

                // Confirm EVERY confirmable reservation for this order on the
                // stock (legacy duplicate holds included), not just the first.
                foreach (var reservation in orderReservations.Where(r =>
                             r.Status == Domain.Stock.ReservationStatus.Active ||
                             r.Status == Domain.Stock.ReservationStatus.PendingPayment))
                {
                    // Expired soft holds are unconfirmable (domain guard would
                    // throw mid-loop and force a rollback/redelivery loop);
                    // classify them as failures before any mutation.
                    if (Domain.Stock.ReservationExpiryPolicy.IsExpired(reservation, now)
                        && !orderReservations.Any(r => r.Status == Domain.Stock.ReservationStatus.Confirmed))
                    {
                        unconfirmableProducts.Add(stock.ProductId);
                        continue;
                    }

                    eligible.Add((stock, reservation.Id));
                }
            }

            if (unconfirmableProducts.Count > 0)
            {
                logger.LogWarning(
                    "Inventory confirmation failed for Order {OrderId}: no confirmable reservation for product(s) {Products} " +
                    "(released/expired before confirm). Nothing was deducted.",
                    command.OrderId,
                    string.Join(", ", unconfirmableProducts.Distinct()));

                return new InventoryConfirmationFailed(
                    command.OrderId,
                    $"No confirmable reservation for {unconfirmableProducts.Distinct().Count()} product(s)");
            }

            foreach (var (stock, reservationId) in eligible)
            {
                stock.ConfirmReservation(reservationId);
                confirmedCount++;

                logger.LogDebug(
                    "Confirmed reservation {ReservationId} for Product {ProductId}, Order {OrderId}",
                    reservationId,
                    stock.ProductId,
                    command.OrderId);
            }

            if (confirmedCount == 0)
            {
                // Idempotent replay: every reservation for this order is
                // already Confirmed (unconfirmable products returned above).
                // Report success — failing here would compensate a paid order.
                logger.LogInformation(
                    "Inventory confirm replay for Order {OrderId}: {StockCount} stock row(s) locked, " +
                    "all reservations already confirmed. Returning confirmed (already settled).",
                    command.OrderId,
                    stocks.Count);
            }
            else
            {
                logger.LogInformation(
                    "Inventory confirmed for Order {OrderId}. Confirmed {Count} reservations. " +
                    "Stock has been permanently deducted.",
                    command.OrderId,
                    confirmedCount);
            }

            return new InventoryConfirmed(command.OrderId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Inventory confirmation failed for Order {OrderId}: {Error}",
                command.OrderId,
                ex.Message);

            if (confirmedCount > 0)
            {
                // A mutation already applied: returning a failure event here
                // would persist a PARTIAL deduction (caller commits after this
                // return). Rethrow so the transaction rolls back and Wolverine
                // redelivers; the replay converges via the idempotent path.
                throw;
            }

            return new InventoryConfirmationFailed(command.OrderId, ex.Message);
        }
    }
}

/// <summary>
///     Partitioned handler for releasing inventory reservations.
///     Used as a compensating action when order fails or payment times out.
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
            command.OrderId,
            command.Reason);

        // Execution-strategy transaction + row locks, mirroring Reserve/Lock/Confirm:
        // without them a concurrent confirm can race this release (the old code had
        // neither, swallowed every exception, and released only Active reservations -
        // so PendingPayment holds from saga compensation were skipped here and only
        // freed hours later by the cleanup job's stuck-payment rule). Exceptions now
        // propagate to Wolverine retry/DLQ instead of being acked away after partial
        // in-memory releases were persisted by the pipeline SaveChanges.
        var strategy = db.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            // Retry safety (see ReserveInventoryHandler): clear tracked state first.
            db.ChangeTracker.Clear();

            // No CommitAsync here: the Wolverine pipeline commits this transaction
            // (see ReserveInventoryHandler rationale).
            var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var productIds = await db.Stocks
                    .AsNoTracking()
                    .Where(s => s.Reservations.Any(r => r.OrderId == command.OrderId))
                    .Select(s => s.ProductId)
                    .OrderBy(id => id)
                    .ToArrayAsync(ct);

                if (productIds.Length == 0)
                {
                    logger.LogInformation(
                        "No reservations found to release for Order {OrderId}",
                        command.OrderId);
                    await transaction.RollbackAsync(ct);
                    return;
                }

                // Lock first, load second (see StockRowLocks).
                await StockRowLocks.LockAsync(db, productIds, ct);

                var stocks = await db.Stocks
                    .Where(s => productIds.Contains(s.ProductId))
                    .OrderBy(s => s.ProductId)
                    .Include(s => s.Reservations.Where(r =>
                        r.OrderId == command.OrderId &&
                        (r.Status == Domain.Stock.ReservationStatus.Active ||
                         r.Status == Domain.Stock.ReservationStatus.PendingPayment)))
                    .ToListAsync(ct);

                var releasedCount = 0;

                foreach (var stock in stocks)
                {
                    foreach (var reservation in stock.Reservations.ToList())
                    {
                        stock.ReleaseReservation(reservation.Id);
                        releasedCount++;

                        logger.LogDebug(
                            "Released reservation {ReservationId} for Product {ProductId}, Order {OrderId}",
                            reservation.Id,
                            stock.ProductId,
                            command.OrderId);
                    }
                }

                logger.LogInformation(
                    "Inventory reservation released for Order {OrderId}. Released {Count} reservations. " +
                    "Stock is now available again.",
                    command.OrderId,
                    releasedCount);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        });
    }
}

/// <summary>
///     Puts the stock of a paid-then-cancelled order back on the shelf.
///     Releasing only frees reservations that are still holding stock; a
///     confirmed reservation was already deducted, so cancelling a paid
///     order used to lose those units for good.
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
        var strategy = db.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();

            // Committed by the Wolverine pipeline (see ReserveInventoryHandler).
            var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var productIds = await db.Stocks
                    .AsNoTracking()
                    .Where(s => s.Reservations.Any(r =>
                        r.OrderId == command.OrderId && r.Status == Domain.Stock.ReservationStatus.Confirmed))
                    .Select(s => s.ProductId)
                    .OrderBy(id => id)
                    .ToArrayAsync(ct);

                if (productIds.Length == 0)
                {
                    logger.LogInformation(
                        "No confirmed reservations to restock for Order {OrderId}.", command.OrderId);
                    await transaction.RollbackAsync(ct);
                    return;
                }

                await StockRowLocks.LockAsync(db, productIds, ct);

                var stocks = await db.Stocks
                    .Where(s => productIds.Contains(s.ProductId))
                    .OrderBy(s => s.ProductId)
                    .Include(s => s.Reservations.Where(r =>
                        r.OrderId == command.OrderId && r.Status == Domain.Stock.ReservationStatus.Confirmed))
                    .ToListAsync(ct);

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
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        });
    }
}
