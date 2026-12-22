using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Kernel.Application.Notifications;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine.Attributes;
using Wolverine.Persistence;

namespace NetCommerce.Ordering.Infrastructure.Notifications;

/// <summary>
///     Sends the order lifecycle emails (payment confirmed, shipped, delivered,
///     cancelled, refunded). Before this only "order placed" was sent, and it
///     said "confirmed" before any payment had been taken.
/// </summary>
[WolverineHandler]
public sealed class OrderLifecycleEmailHandler(
    OrderingDbContext db,
    IEmailProvider emailProvider,
    ITemplateEngine templates,
    ILogger<OrderLifecycleEmailHandler> logger)
{
    // Lightweight: do not hold a database transaction open during the email provider call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public async Task Handle(OrderEmailRequested request, CancellationToken cancellationToken)
    {
        var order = await db.Orders
            .AsNoTracking()
            .Where(o => o.Id == request.OrderId)
            .Select(o => new
            {
                o.Id,
                o.OrderNumber,
                o.CustomerEmail,
                o.CustomerName,
                o.TotalAmount
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (order is null)
        {
            logger.LogWarning("Order email {Kind} skipped: order {OrderId} not found.", request.Kind, request.OrderId);
            return;
        }

        if (string.IsNullOrWhiteSpace(order.CustomerEmail))
        {
            logger.LogWarning(
                "Order email {Kind} skipped for order {OrderId}: no customer email on the order " +
                "(the identity token at checkout carried no verified email claim).",
                request.Kind, request.OrderId);
            return;
        }

        var model = new OrderEmailModel(
            request.Kind,
            order.Id,
            order.OrderNumber,
            order.CustomerName ?? "Customer",
            order.TotalAmount.Amount,
            order.TotalAmount.Currency,
            request.Detail);

        var html = await templates.RenderAsync(OrderEmailModel.TemplateName, model, cancellationToken);

        await emailProvider.SendEmailAsync(order.CustomerEmail, model.Subject, html, cancellationToken);

        logger.LogInformation("Order email {Kind} sent for order {OrderId}", request.Kind, request.OrderId);
    }
}

/// <summary>Template model for <see cref="OrderLifecycleEmailHandler" />.</summary>
public sealed record OrderEmailModel(
    OrderEmailKind Kind,
    Guid OrderId,
    string OrderNumber,
    string CustomerName,
    decimal TotalAmount,
    string Currency,
    string? Detail)
{
    public const string TemplateName = "OrderLifecycle";

    public string Subject => Kind switch
    {
        OrderEmailKind.PaymentConfirmed => $"Payment received - order {OrderNumber}",
        OrderEmailKind.Shipped => $"Your order {OrderNumber} has shipped",
        OrderEmailKind.Delivered => $"Your order {OrderNumber} was delivered",
        OrderEmailKind.Cancelled => $"Order {OrderNumber} cancelled",
        OrderEmailKind.Refunded => $"Order {OrderNumber} refunded",
        _ => $"Update on order {OrderNumber}"
    };
}
