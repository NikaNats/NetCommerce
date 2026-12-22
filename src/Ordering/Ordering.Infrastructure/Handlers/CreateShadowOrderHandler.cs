using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Creates a paid "shadow" order for a ghost charge: money the payment provider
///     captured but no order accounts for. Idempotent per external transaction.
/// </summary>
[WolverineHandler]
public static class CreateShadowOrderHandler
{
    [Transactional]
    public static async Task<Result<Guid>> HandleAsync(
        CreateShadowOrderCommand command,
        OrderingDbContext db,
        ILogger<CreateShadowOrderCommand> logger,
        CancellationToken cancellationToken)
    {
        var idempotencyKey = IdempotencyKeys.ForShadowOrder(command.ExternalTransactionId);

        var existingOrderId = await FindOrderIdAsync(db, idempotencyKey, cancellationToken);
        if (existingOrderId is not null)
        {
            logger.LogWarning(
                "Shadow order already exists for transaction {TxnId}. Returning existing order {OrderId}",
                command.ExternalTransactionId, existingOrderId);
            return existingOrderId.Value;
        }

        var order = Order.CreateShadowOrder(
            command.ExternalTransactionId,
            Money.Create(command.Amount, command.Currency),
            ReconciliationAddress(),
            command.ResolvedBy,
            command.Reason);

        try
        {
            // Save now, not in the pipeline's later SaveChanges, so that a
            // concurrent duplicate fails here, where it can be recovered.
            db.Orders.Add(order);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (OrderHandlerHelpers.IsUniqueViolation(ex))
        {
            // Left tracked, the pipeline would retry this insert and fail again.
            db.Entry(order).State = EntityState.Detached;

            existingOrderId = await FindOrderIdAsync(db, idempotencyKey, cancellationToken);
            if (existingOrderId is null)
            {
                logger.LogError(
                    "Unique constraint hit for shadow key {Key} but no matching order is visible.", idempotencyKey);
                return Result.Failure<Guid>(Error.Conflict(
                    "Duplicate shadow order request is being processed. Please retry."));
            }

            logger.LogWarning(
                "Concurrent shadow order creation for transaction {TxnId}. Returning existing order {OrderId}.",
                command.ExternalTransactionId, existingOrderId);
            return existingOrderId.Value;
        }

        logger.LogCritical(
            "SHADOW ORDER CREATED: OrderId={OrderId}, OrderNumber={OrderNumber}, TxnId={TxnId}, Amount={Amount} {Currency}, ResolvedBy={ResolvedBy}",
            order.Id,
            order.OrderNumber,
            command.ExternalTransactionId,
            command.Amount,
            command.Currency,
            command.ResolvedBy);

        return order.Id;
    }

    private static async Task<Guid?> FindOrderIdAsync(
        OrderingDbContext db, string idempotencyKey, CancellationToken cancellationToken) =>
        await db.Orders
            .AsNoTracking()
            .Where(o => o.IdempotencyKey == idempotencyKey)
            .Select(o => (Guid?)o.Id)
            .FirstOrDefaultAsync(cancellationToken);

    private static ShippingAddress ReconciliationAddress() => ShippingAddress.Create(
        recipientName: "Reconciliation Record",
        street: "N/A - Ghost Charge Resolution",
        city: "N/A",
        state: "N/A",
        country: "N/A",
        postalCode: "00000",
        phone: "N/A");
}
