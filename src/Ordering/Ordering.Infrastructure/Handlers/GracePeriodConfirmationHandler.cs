#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Handles <see cref="ConfirmGracePeriodCommand" /> transactionally: transitions
///     the order Submitted → AwaitingValidation and cascades
///     <see cref="OrderGracePeriodConfirmedIntegrationEvent" /> in the SAME Wolverine
///     outbox transaction (Lightweight mode + AutoApplyTransactions), which is what
///     starts the fulfilment saga via GracePeriodConfirmedSagaInitiator.
///     <para>
///     This replaces the previous background-service pattern (bare SaveChanges with a
///     comment claiming outbox dispatch): the domain event raised by the transition
///     was never published (the domain-event dispatch interceptor is not registered,
///     and no scraper runs on a background SaveChanges), and the integration event
///     was constructed nowhere — so no order ever started fulfilment.
///     </para>
///     <para>
///     Idempotent by construction: <c>TryConfirmGracePeriod</c> returns false for
///     already-processed/cancelled/shadow orders, and redelivery is a no-op.
///     Domain events raised by the aggregate are cleared before returning — the
///     integration event below is the outbound contract, and no handler exists for
///     the domain-event type (publishing it would dead-letter on every delivery).
///     </para>
/// </summary>
[WolverineHandler]
public static class GracePeriodConfirmationHandler
{
    public static async Task<OrderGracePeriodConfirmedIntegrationEvent?> Handle(
        ConfirmGracePeriodCommand command,
        OrderingDbContext db,
        ILogger<ConfirmGracePeriodCommand> logger,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders
            .FirstOrDefaultAsync(o => o.Id == command.OrderId, cancellationToken);

        if (order is null)
        {
            logger.LogWarning(
                "Grace period confirmation requested for unknown order {OrderId}; ignoring.",
                command.OrderId);
            return null;
        }

        if (!order.TryConfirmGracePeriod())
        {
            logger.LogDebug(
                "Grace period already processed (or not applicable) for order {OrderId} in status {Status}; no-op.",
                order.Id,
                order.Status);
            return null;
        }

        order.ClearDomainEvents();

        logger.LogInformation(
            "Grace period confirmed for order {OrderId} ({OrderNumber}); cascade will start fulfilment saga.",
            order.Id,
            order.OrderNumber);

        return new OrderGracePeriodConfirmedIntegrationEvent(
            order.Id,
            order.OrderNumber,
            order.CustomerId,
            order.TotalAmount);
    }
}
