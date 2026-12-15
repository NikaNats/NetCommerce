using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Inventory.Application.Stock.Commands;
using NetCommerce.Inventory.Infrastructure.Persistence;
using NetCommerce.Kernel.Core.Results;
using Wolverine.Attributes;

namespace NetCommerce.Inventory.Infrastructure.Handlers;

/// <summary>
///     Wolverine handler for CreateStockCommand.
/// </summary>
[WolverineHandler]
public static class CreateStockHandler
{
    public static async Task<Result<Guid>> HandleAsync(
        CreateStockCommand command,
        InventoryDbContext db,
        ILogger<CreateStockCommand> logger,
        CancellationToken cancellationToken)
    {
        // Check if stock already exists for this product
        var exists = await db.Stocks
            .AnyAsync(s => s.ProductId == command.ProductId, cancellationToken);

        if (exists)
            return Result.Failure<Guid>(
                Error.Conflict($"Stock already exists for product {command.ProductId}"));

        var stock = Domain.Stock.Stock.Create(
            command.ProductId,
            command.Sku,
            command.InitialQuantity,
            command.LowStockThreshold,
            command.WarehouseLocation);

        db.Stocks.Add(stock);

        logger.LogInformation(
            "Stock {StockId} created for product {ProductId}",
            stock.Id, command.ProductId);

        return stock.Id;
    }
}

/// <summary>
///     Wolverine handler for ReserveStockCommand.
///     Uses pessimistic locking for concurrency control.
/// </summary>
[WolverineHandler]
public static class ReserveStockHandler
{
    public static async Task<Result<Guid>> HandleAsync(
        ReserveStockCommand command,
        InventoryDbContext db,
        ILogger<ReserveStockCommand> logger,
        CancellationToken cancellationToken)
    {
        // Execution-strategy transaction, mirroring ReserveInventoryHandler. The
        // generated Wolverine pipeline opens NO transaction before this handler, so
        // without one the SELECT ... FOR UPDATE below runs in autocommit and releases
        // its row lock immediately: concurrent reservers for the same product then
        // race on the xmin check and all but one fail with 409 (measured: 30 of 5,000
        // succeeded against ample stock). Inside the transaction they serialize.
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            // A transient-fault retry re-runs this lambda on the same context. Without
            // clearing, the re-query returns the already-tracked stock carrying the
            // failed attempt's reservation, and the retry would persist two.
            db.ChangeTracker.Clear();

            // Not `await using`: the Wolverine pipeline commits this transaction after
            // writing outgoing envelopes (disposing here would roll it back).
            var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            // Lock first, load second: see StockRowLocks for why one statement oversells.
            await StockRowLocks.LockAsync(db, [command.ProductId], cancellationToken);

            var stock = await db.Stocks
                .Where(s => s.ProductId == command.ProductId)
                // Only non-terminal reservations: Reserve never reads Confirmed/Released
                // history, which is never pruned and would otherwise be loaded in full
                // on every reservation of a popular product, under the row lock.
                .Include(s => s.Reservations.Where(r =>
                    r.Status == Domain.Stock.ReservationStatus.Active ||
                    r.Status == Domain.Stock.ReservationStatus.PendingPayment))
                .FirstOrDefaultAsync(cancellationToken);

            if (stock is null)
                return Result.Failure<Guid>(
                    Error.NotFound("Stock", command.ProductId));

            // Replay: this order already holds stock for the product — return
            // the existing hold instead of double-reserving (or tripping the
            // domain's one-hold-per-order guard).
            var existingHold = stock.Reservations.FirstOrDefault(r =>
                r.OrderId == command.OrderId &&
                Domain.Stock.ReservationExpiryPolicy.HoldsStock(r, DateTime.UtcNow));

            if (existingHold is not null)
            {
                return existingHold.Quantity == command.Quantity
                    ? Result.Success(existingHold.Id)
                    : Result.Failure<Guid>(Error.Conflict(
                        $"Order {command.OrderId} already holds {existingHold.Quantity} unit(s) for this product."));
            }

            Domain.Stock.StockReservation reservation;
            try
            {
                reservation = stock.Reserve(command.OrderId, command.Quantity);
            }
            catch (ArgumentException ex)
            {
                // Invalid input (e.g. non-positive quantity): a client-visible
                // validation failure, not an unhandled 500/DLQ poison loop.
                return Result.Failure<Guid>(Error.Validation(ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                // Business rejection (e.g. insufficient stock): nothing to persist; the
                // disposed transaction rolls back and releases the lock.
                return Result.Failure<Guid>(Error.Conflict(ex.Message));
            }

            logger.LogInformation(
                "Reserved {Quantity} units for order {OrderId}, reservation {ReservationId}",
                command.Quantity, command.OrderId, reservation.Id);

            // Flush inside the transaction, but do NOT commit here: the Wolverine
            // pipeline commits this transaction (its CurrentTransaction check) after
            // writing any outgoing envelopes, keeping business write + events atomic.
            // (This handler returns a Result with no cascading messages today, but the
            // pattern must stay uniform with the partitioned handlers.)
            await db.SaveChangesAsync(cancellationToken);

            return Result.Success(reservation.Id);
        });
    }
}

/// <summary>
///     Wolverine handler for UpdateStockQuantityCommand.
/// </summary>
[WolverineHandler]
public static class UpdateStockQuantityHandler
{
    public static async Task<Result> HandleAsync(
        UpdateStockQuantityCommand command,
        InventoryDbContext db,
        CancellationToken cancellationToken)
    {
        if (command.QuantityDelta == 0 || command.QuantityDelta == int.MinValue)
            return Result.Failure(Error.Validation("Quantity delta must be non-zero."));

        // Include holding reservations: RemoveStock's availability check reads
        // the Reservations navigation, and FindAsync left it empty — so a
        // vendor adjustment could delete units held for pending payments and
        // drive availability negative.
        var stock = await db.Stocks
            .Include(s => s.Reservations.Where(r =>
                r.Status == Domain.Stock.ReservationStatus.Active ||
                r.Status == Domain.Stock.ReservationStatus.PendingPayment))
            .FirstOrDefaultAsync(s => s.Id == command.StockId, cancellationToken);

        if (stock is null)
            return Result.Failure(Error.NotFound("Stock", command.StockId));

        try
        {
            if (command.QuantityDelta > 0)
                stock.AddStock(command.QuantityDelta, command.Reason);
            else
                stock.RemoveStock(Math.Abs(command.QuantityDelta), command.Reason);
        }
        catch (InvalidOperationException ex)
        {
            // E.g. removing more than available: a conflict, not a 500.
            return Result.Failure(Error.Conflict(ex.Message));
        }

        return Result.Success();
    }
}

/// <summary>
///     Wolverine handler for ConfirmReservationCommand.
/// </summary>
[WolverineHandler]
public static class ConfirmReservationHandler
{
    public static async Task<Result> HandleAsync(
        ConfirmReservationCommand command,
        InventoryDbContext db,
        ILogger<ConfirmReservationCommand> logger,
        CancellationToken cancellationToken)
    {
        var stock = await db.Stocks
            // Only the target reservation: loading full history per call is unbounded
            // for popular products. A terminal/missing reservation surfaces as the
            // domain Conflict below via ConfirmReservation's guard.
            .Include(s => s.Reservations.Where(r => r.Id == command.ReservationId))
            .FirstOrDefaultAsync(s => s.ProductId == command.ProductId, cancellationToken);

        if (stock is null)
            return Result.Failure(Error.NotFound("Stock", command.ProductId));

        try
        {
            stock.ConfirmReservation(command.ReservationId);

            logger.LogInformation(
                "Reservation {ReservationId} confirmed for product {ProductId}",
                command.ReservationId, command.ProductId);

            return Result.Success();
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict(ex.Message));
        }
    }
}

/// <summary>
///     Wolverine handler for ReleaseReservationCommand.
/// </summary>
[WolverineHandler]
public static class ReleaseReservationHandler
{
    public static async Task<Result> HandleAsync(
        ReleaseReservationCommand command,
        InventoryDbContext db,
        ILogger<ReleaseReservationCommand> logger,
        CancellationToken cancellationToken)
    {
        var stock = await db.Stocks
            .Include(s => s.Reservations.Where(r => r.Id == command.ReservationId))
            .FirstOrDefaultAsync(s => s.ProductId == command.ProductId, cancellationToken);

        if (stock is null)
            return Result.Failure(Error.NotFound("Stock", command.ProductId));

        stock.ReleaseReservation(command.ReservationId);

        logger.LogInformation(
            "Reservation {ReservationId} released for product {ProductId}",
            command.ReservationId, command.ProductId);

        return Result.Success();
    }
}
