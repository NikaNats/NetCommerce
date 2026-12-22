using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Application.Notifications;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine.Attributes;
using Wolverine.Persistence;

namespace NetCommerce.Ordering.Infrastructure.Notifications;

/// <summary>
///     Emails the customer the full confirmation of a new order. Wolverine's outbox delivers the
///     event only after the order was saved, and retries when the email provider fails.
/// </summary>
[WolverineHandler]
public sealed class OrderNotificationHandler(
    OrderingDbContext db,
    IEmailProvider emailProvider,
    ITemplateEngine templates,
    IOptions<SellerOptions> seller,
    ILogger<OrderNotificationHandler> logger)
{
    // Lightweight: do not hold a database transaction open during the email provider call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public async Task Handle(OrderPlacedIntegrationEvent @event, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(@event.CustomerEmail))
        {
            logger.LogWarning(
                "Order-received email skipped for Order {OrderId}: no customer email (token had no verified email claim).",
                @event.OrderId);
            return;
        }

        var order = await db.Orders
            .AsNoTracking()
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == @event.OrderId, cancellationToken);
        if (order is null)
        {
            logger.LogWarning("Order-received email skipped: order {OrderId} not found.", @event.OrderId);
            return;
        }

        try
        {
            var html = await templates.RenderAsync(
                OrderConfirmationModel.TemplateName,
                OrderConfirmationModel.For(order, @event.CustomerName, seller.Value),
                cancellationToken);

            await emailProvider.SendEmailAsync(
                @event.CustomerEmail,
                OrderEmailTexts.For(order.Language).ReceivedSubject(order.OrderNumber),
                html,
                cancellationToken);

            logger.LogInformation("Order confirmation email sent successfully for Order {OrderId}", @event.OrderId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Failed to send order confirmation email for Order {OrderId}. Will retry via Wolverine.",
                @event.OrderId);
            throw; // Wolverine retries, then moves the message to the dead letter queue
        }
    }
}
