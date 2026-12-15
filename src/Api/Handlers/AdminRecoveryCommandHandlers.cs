#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Api.Endpoints.Admin;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Application.Sagas;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine;
using Wolverine.Attributes;

namespace NetCommerce.Api.Handlers;

/// <summary>
///     Wolverine handlers for the admin order-recovery commands published by
///     <see cref="AdminOrderRecoveryEndpoints"/>. Without these, every admin
///     recovery endpoint publishes a message that no handler subscribes to.
/// </summary>
[WolverineHandler]
public static class AdminRecoveryCommandHandlers
{
    [Transactional]
    public static async Task Handle(
        ForceCompleteOrderSagaCommand command,
        OrderingDbContext db,
        IMessageBus bus,
        ILogger<ForceCompleteOrderSagaCommand> logger,
        CancellationToken ct)
    {
        logger.LogWarning(
            "Admin {User} force-completing Order {OrderId}: {Reason}",
            command.ProcessedByUserId, command.OrderId, command.Reason);

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.OrderId, ct);
        if (order is null)
        {
            // Previously this still deleted the saga row and published "Success" for
            // a nonexistent order. Fail visibly (DLQ) instead of fabricating success.
            logger.LogError(
                "Force-complete requested for unknown order {OrderId} by {User}; refusing.",
                command.OrderId,
                command.ProcessedByUserId);
            throw new InvalidOperationException($"Order {command.OrderId} not found for force-complete.");
        }

        var advanced = AdvanceOrderToDelivered(order, logger, command.OrderId);

        if (!advanced && order.Status != OrderStatus.Delivered)
        {
            // Previously this deleted the saga and published "Success" even
            // when the order never moved (Submitted/Cancelled), fabricating
            // completion. Fail visibly instead: transaction rolls back, the
            // saga row survives, and the message dead-letters for ops review.
            throw new InvalidOperationException(
                $"Order {command.OrderId} in status {order.Status} cannot be force-completed; refusing to fabricate success.");
        }

        // Saga state lives in Wolverine's own store table, not in the EF model
        // (see WolverineSagaStateReader): delete the saga row directly. Late
        // messages for it land in the saga's NotFound handlers by design.
        await WolverineSagaStateReader.DeleteSagaAsync(db, command.OrderId, ct);

        await bus.PublishAsync(
            new OrderStatusChanged(command.OrderId, "Success", "Order marked complete by administrator."));
    }

    [Transactional]
    public static async Task Handle(
        OverridePaymentStatusCommand command,
        OrderingDbContext db,
        IMessageBus bus,
        ILogger<OverridePaymentStatusCommand> logger,
        CancellationToken ct)
    {
        logger.LogWarning(
            "Admin {User} overriding payment for Order {OrderId} to {Status}",
            command.ProcessedByUserId, command.OrderId, command.PaymentStatus);

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.OrderId, ct);
        if (order is null)
        {
            logger.LogWarning("Order {OrderId} not found for payment override.", command.OrderId);
            return;
        }

        if (string.Equals(command.PaymentStatus, "Succeeded", StringComparison.OrdinalIgnoreCase))
        {
            var advanced = AdvanceOrderToPaid(order, command.StripeChargeId ?? "MANUAL_OVERRIDE", logger);

            if (!advanced
                && order.Status is not (OrderStatus.Paid or OrderStatus.Shipped or OrderStatus.Delivered))
            {
                // Publishing PaymentSucceeded for an order that did not move
                // to Paid (e.g. still Submitted) made the saga continue from
                // a payment that was never recorded. Fail visibly instead.
                throw new InvalidOperationException(
                    $"Order {command.OrderId} in status {order.Status} cannot be marked paid; refusing to fabricate PaymentSucceeded.");
            }

            await bus.PublishAsync(
                new PaymentSucceeded(
                    command.OrderId,
                    command.StripeChargeId ?? "OVERRIDE",
                    order.TotalAmount));
        }
        else if (string.Equals(command.PaymentStatus, "Failed", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(command.PaymentStatus, "Canceled", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(command.PaymentStatus, "Cancelled", StringComparison.OrdinalIgnoreCase))
        {
            TryCancel(order, $"Payment overridden to failed by admin: {command.Reason}", logger);
            await bus.PublishAsync(
                new PaymentFailed(command.OrderId, command.Reason, "ADMIN_OVERRIDE"));
        }
        else
        {
            // Any other string previously fell into the failure branch and
            // cancelled the order — a typo must not cancel a paid order.
            throw new InvalidOperationException(
                $"Unknown payment override status '{command.PaymentStatus}' for Order {command.OrderId}.");
        }
    }

    [Transactional]
    public static async Task Handle(
        ForceCancelOrderCommand command,
        OrderingDbContext db,
        IMessageBus bus,
        ILogger<ForceCancelOrderCommand> logger,
        CancellationToken ct)
    {
        logger.LogWarning(
            "Admin {User} force-cancelling Order {OrderId}",
            command.ProcessedByUserId, command.OrderId);

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.OrderId, ct);
        var previousStatus = order?.Status;
        var paymentTransactionId = order?.PaymentTransactionId;

        if (order is not null && order.Status != OrderStatus.Cancelled)
        {
            TryCancel(order, command.Reason, logger);
        }

        // Route release + refund decisions through the saga: it knows whether
        // inventory is actually held and whether payment was captured. Publishing
        // RefundPaymentCommand directly here would double-refund whenever the
        // saga also compensates. Saga-path refunds now carry a deterministic
        // PSP idempotency key (IdempotencyKeys.ForOrderRefund), but two
        // DIFFERENT intents for one order (admin action + saga compensation)
        // carry different keys by design, so the saga must stay the single
        // refund decision-maker.
        // The release is ALSO sent directly as belt-and-braces: if the saga is
        // already gone, its NotFound path does nothing and stock would leak
        // until the reservation cleanup job. The release handler is a no-op
        // when no active reservation exists, so duplicates are harmless.
        await bus.PublishAsync(
            new CancelOrderFulfillmentCommand(
                command.OrderId,
                $"Admin force cancel: {command.Reason}"));

        await bus.PublishAsync(
            new ReleaseInventoryReservationCommand(
                command.OrderId,
                $"Admin force cancel: {command.Reason}"));

        // Purged-saga refund (mirrors CancelOrderHandler): if the saga is
        // gone its NotFound path cannot refund a captured payment. The
        // refunded amount is the order's actual total — command.RefundAmount
        // is client-supplied and was previously ignored while the API
        // response echoed it back as if honored.
        if (order is not null && previousStatus == OrderStatus.Paid)
        {
#pragma warning disable CA1031 // Liveness probe: failure falls back to saga-command-only behavior
            var sagaAlive = true;
            try
            {
                var liveSagas = await WolverineSagaStateReader.QuerySagasAsync(db, cancellationToken: ct);
                sagaAlive = liveSagas.Any(s => s.OrderId == command.OrderId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Could not determine saga liveness for Order {OrderId} during force-cancel; assuming alive.",
                    command.OrderId);
            }
#pragma warning restore CA1031

            if (!sagaAlive && !string.IsNullOrWhiteSpace(paymentTransactionId))
            {
                if (command.RefundAmount != order.TotalAmount.Amount)
                {
                    logger.LogWarning(
                        "Force-cancel RefundAmount {Requested} differs from order total {Actual} for Order {OrderId}; refunding the actual total.",
                        command.RefundAmount, order.TotalAmount.Amount, command.OrderId);
                }

                await bus.PublishAsync(
                    new OrderInventoryConfirmationFailedIntegrationEvent(
                        command.OrderId,
                        paymentTransactionId,
                        order.TotalAmount,
                        "Admin force cancel after payment",
                        command.Reason));
            }
            else if (!sagaAlive)
            {
                logger.LogCritical(
                    "Order {OrderId} force-cancelled after payment but carries no payment transaction id; refund requires manual intervention.",
                    command.OrderId);
            }
        }
    }

    public static async Task Handle(
        RetrySagaStepCommand command,
        IMessageBus bus,
        ILogger<RetrySagaStepCommand> logger,
        CancellationToken ct)
    {
        logger.LogInformation(
            "Retrying step {Step} for Order {OrderId}", command.Step, command.OrderId);

        object retryMessage = command.Step switch
        {
            nameof(OrderFulfillmentState.ReservingInventory) =>
                new InventoryReservationTimeoutMessage { Id = command.OrderId },
            nameof(OrderFulfillmentState.ProcessingPayment) =>
                new PaymentTimeoutMessage { Id = command.OrderId },
            nameof(OrderFulfillmentState.ConfirmingInventory) =>
                new InventoryConfirmationTimeoutMessage { Id = command.OrderId },
            nameof(OrderFulfillmentState.InGracePeriod) or nameof(OrderFulfillmentState.LockingInventory) =>
                new GracePeriodTimeout { Id = command.OrderId },
            _ => new InventoryReservationTimeoutMessage { Id = command.OrderId }
        };

        await bus.PublishAsync(retryMessage);
    }

    public static async Task Handle(
        BulkRetrySagasCommand command,
        OrderingDbContext db,
        IMessageBus bus,
        ILogger<BulkRetrySagasCommand> logger,
        CancellationToken ct)
    {
        logger.LogWarning("Executing bulk retry for state {State}", command.SagaState);

        if (!Enum.TryParse<OrderFulfillmentState>(command.SagaState, out var targetState))
        {
            logger.LogWarning("Unknown saga state '{State}' in bulk retry request.", command.SagaState);
            return;
        }

        var stuckIds = (await WolverineSagaStateReader.QuerySagasAsync(
                db,
                targetState,
                command.MaxOrdersToRetry,
                ct))
            .OrderBy(s => s.StartedAt)
            .Select(s => s.OrderId)
            .ToList();

        foreach (var orderId in stuckIds)
        {
            await bus.PublishAsync(
                new RetrySagaStepCommand(orderId, command.SagaState, command.ProcessedByUserId));
        }
    }

    // NOTE: no catch-and-swallow in these helpers. They previously logged a warning
    // and returned normally, after which callers published success events
    // (PaymentSucceeded / OrderStatusChanged "Success") and deleted saga state even
    // when the transition had failed. Exceptions now propagate: the transactional
    // handler rolls back and Wolverine retries/dead-letters visibly, and success
    // events are published only after the advance actually applied.
    private static bool AdvanceOrderToPaid(
        Order order,
        string transactionId,
        ILogger logger)
    {
        var advanced = false;

        if (order.Status == OrderStatus.AwaitingValidation)
        {
            order.ConfirmStock();
            advanced = true;
        }

        if (order.Status == OrderStatus.StockConfirmed)
        {
            order.MarkAsPaid(transactionId);
            advanced = true;
        }

        return advanced;
    }

    private static bool AdvanceOrderToDelivered(
        Order order,
        ILogger logger,
        Guid orderId)
    {
        var advanced = false;

        if (order.Status == OrderStatus.AwaitingValidation)
        {
            order.ConfirmStock();
            advanced = true;
        }
        if (order.Status == OrderStatus.StockConfirmed)
        {
            order.MarkAsPaid("MANUAL_ADMIN_OVERRIDE");
            advanced = true;
        }
        if (order.Status == OrderStatus.Paid)
        {
            order.MarkAsShipped("MANUAL_ADMIN_OVERRIDE");
            advanced = true;
        }
        if (order.Status == OrderStatus.Shipped)
        {
            order.MarkAsDelivered();
            advanced = true;
        }

        return advanced;
    }

    private static void TryCancel(Order order, string reason, ILogger logger)
    {
        if (order.Status != OrderStatus.Cancelled)
            order.Cancel(reason);
    }
}
