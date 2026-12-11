using Microsoft.Extensions.Logging;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Domain.Shared.Events;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Handlers for completing or failing orders based on saga outcomes.
///     Note: Wolverine's AutoApplyTransactions policy handles SaveChanges automatically.
/// </summary>
[WolverineHandler]
public static class SagaOrderCompletionHandlers
{
    /// <summary>
    ///     Handles successful order fulfillment.
    ///     Marks the order as paid in the domain.
    /// </summary>
    public static async Task Handle(
        FinalizeOrderCommand command,
        OrderingDbContext dbContext,
        ILogger<FinalizeOrderCommand> logger)
    {
        logger.LogInformation(
            "Finalizing order {OrderId}. PaymentTransactionId: {TransactionId}",
            command.OrderId,
            command.PaymentTransactionId);

        var order = await dbContext.Orders.FindAsync(command.OrderId);

        if (order is null)
        {
            logger.LogWarning(
                "Order {OrderId} not found for finalization. May have been deleted.",
                command.OrderId);
            return;
        }

        // Update order status to reflect successful payment and inventory confirmation.
        // Deliberately NO catch-and-swallow: the previous log-and-return persisted
        // partial transitions (e.g. StockConfirmed without Paid) via the pipeline
        // SaveChanges and acked the message as permanently finalized. Letting the
        // exception propagate rolls the transaction back and lets Wolverine retry /
        // dead-letter visibly; the status guards below keep redelivery idempotent.
        if (order.Status == OrderStatus.AwaitingValidation)
        {
            order.ConfirmStock();
        }

        if (order.Status == OrderStatus.StockConfirmed)
        {
            order.MarkAsPaid(command.PaymentTransactionId);
        }

        // Note: Wolverine handles SaveChangesAsync automatically via AutoApplyTransactions

        logger.LogInformation(
            "Order {OrderId} finalized successfully. Status: {Status}",
            command.OrderId,
            order.Status);
    }

    /// <summary>
    ///     Handles order failure from the saga.
    ///     Cancels the order with the failure reason.
    /// </summary>
    public static async Task Handle(
        FailOrderCommand command,
        OrderingDbContext dbContext,
        ILogger<FailOrderCommand> logger)
    {
        logger.LogWarning(
            "Failing order {OrderId}. Reason: {Reason}",
            command.OrderId,
            command.FailureReason);

        var order = await dbContext.Orders.FindAsync(command.OrderId);

        if (order is null)
        {
            logger.LogWarning(
                "Order {OrderId} not found for failure processing. May have been deleted.",
                command.OrderId);
            return;
        }

        // No catch-and-swallow (see FinalizeOrderCommand above): a failed transition
        // must roll back and surface to Wolverine retry/DLQ, not ack as handled.
        if (order.Status != OrderStatus.Cancelled)
        {
            order.Cancel(command.FailureReason);

            // Note: Wolverine handles SaveChangesAsync automatically via AutoApplyTransactions

            logger.LogInformation(
                "Order {OrderId} cancelled due to saga failure. Reason: {Reason}",
                command.OrderId,
                command.FailureReason);
        }
        else
        {
            logger.LogInformation(
                "Order {OrderId} already cancelled. Skipping.",
                command.OrderId);
        }
    }
}
