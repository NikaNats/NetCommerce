using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

/// <summary>
///     Ends an order's free-cancellation window (Submitted → AwaitingValidation). Safe to
///     repeat: an order that already moved on, or was cancelled, is left as it is.
/// </summary>
[WolverineHandler]
public static class GracePeriodConfirmationHandler
{
    public static async Task Handle(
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
            return;
        }

        if (order.TryConfirmGracePeriod())
        {
            logger.LogInformation(
                "Grace period ended for order {OrderId} ({OrderNumber}).", order.Id, order.OrderNumber);
        }
    }
}
