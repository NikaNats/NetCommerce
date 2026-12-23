using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Inventory.Application.Stock.Commands;
using NetCommerce.Inventory.Domain.Stock;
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

        var stock = Stock.Create(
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
        return await StockTransaction.ExecuteAsync(db, async () =>
        {
            var stocks = await StockRowLocks.LockAndLoadAsync(
                db, [command.ProductId], StockQueryExtensions.IncludeOpenReservations, cancellationToken);
            var stock = stocks.SingleOrDefault();

            if (stock is null)
                return Result.Failure<Guid>(Error.NotFound("Stock", command.ProductId));

            // Replay: this order already holds stock for the product — return
            // the existing hold instead of double-reserving (or tripping the
            // domain's one-hold-per-order guard).
            var existingHold = stock.Reservations.FirstOrDefault(r =>
                r.OrderId == command.OrderId &&
                ReservationExpiryPolicy.HoldsStock(r, DateTime.UtcNow));

            if (existingHold is not null)
            {
                return existingHold.Quantity == command.Quantity
                    ? Result.Success(existingHold.Id)
                    : Result.Failure<Guid>(Error.Conflict(
                        $"Order {command.OrderId} already holds {existingHold.Quantity} unit(s) for this product."));
            }

            StockReservation reservation;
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
                // Business rejection (e.g. insufficient stock): nothing to persist.
                return Result.Failure<Guid>(Error.Conflict(ex.Message));
            }

            logger.LogInformation(
                "Reserved {Quantity} units for order {OrderId}, reservation {ReservationId}",
                command.Quantity, command.OrderId, reservation.Id);

            await db.SaveChangesAsync(cancellationToken);

            return Result.Success(reservation.Id);
        }, cancellationToken);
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
        ILogger<UpdateStockQuantityCommand> logger,
        CancellationToken cancellationToken)
    {
        if (command.QuantityDelta == 0 || command.QuantityDelta == int.MinValue)
            return Result.Failure(Error.Validation("Quantity delta must be non-zero."));

        // Include holding reservations: RemoveStock's availability check reads
        // the Reservations navigation, and FindAsync left it empty — so a
        // vendor adjustment could delete units held for pending payments and
        // drive availability negative.
        var stock = await db.Stocks
            .IncludeOpenReservations()
            .FirstOrDefaultAsync(s => s.Id == command.StockId, cancellationToken);

        if (stock is null)
            return Result.Failure(Error.NotFound("Stock", command.StockId));

        try
        {
            if (command.QuantityDelta > 0)
                stock.AddStock(command.QuantityDelta);
            else
                stock.RemoveStock(Math.Abs(command.QuantityDelta));
        }
        catch (InvalidOperationException ex)
        {
            // E.g. removing more than available: a conflict, not a 500.
            return Result.Failure(Error.Conflict(ex.Message));
        }

        logger.LogInformation(
            "Stock of product {ProductId} changed by {Delta} to {Quantity}. Reason: {Reason}",
            stock.ProductId, command.QuantityDelta, stock.Quantity, command.Reason);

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
