using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Kernel.Application.Notifications;
using NetCommerce.Ordering.Application.Sagas;
using NetCommerce.Ordering.Infrastructure.Metrics;
using NetCommerce.Ordering.Infrastructure.Persistence;
using Wolverine.Attributes;
using Wolverine.Persistence;

namespace NetCommerce.Ordering.Infrastructure.Notifications;

/// <summary>
///     Emails the shop that a cancelled order still holds the customer's money. The order's saga is
///     gone, so the sweep of <see cref="StuckSagaAlertService"/> cannot find it.
/// </summary>
[WolverineHandler]
public sealed class RefundNeedsPersonHandler(
    OrderingDbContext db,
    IEmailProvider emails,
    IOptions<StuckSagaAlertOptions> options,
    ILogger<RefundNeedsPersonHandler> logger)
{
    // Lightweight: do not hold a database transaction open during the email provider call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public async Task Handle(RefundNeedsPerson message, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.Email))
        {
            logger.LogError(
                "Ordering:Alerting:Email is not set: nobody was told about the failed refund of Order {OrderId}.",
                message.OrderId);
            return;
        }

        var order = await db.Orders.AsNoTracking()
            .Where(o => o.Id == message.OrderId)
            .Select(o => new { o.OrderNumber, o.TotalAmount, o.PaymentTransactionId })
            .FirstOrDefaultAsync(cancellationToken);
        var number = order?.OrderNumber ?? message.OrderId.ToString();

        await emails.SendEmailAsync(
            options.Value.Email,
            $"თანხა ვერ დაბრუნდა: {number}",
            $"""
             <!DOCTYPE html>
             <html lang="ka">
             <body>
             <p>შეკვეთა გაუქმდა, მაგრამ მყიდველს თანხა ავტომატურად ვერ დაუბრუნდა. დააბრუნეთ ის Stripe-ის პანელიდან.</p>
             <p>შეკვეთა: {WebUtility.HtmlEncode(number)}<br>
             თანხა: {order?.TotalAmount.Amount.ToString("N2", CultureInfo.InvariantCulture)} {WebUtility.HtmlEncode(order?.TotalAmount.Currency)}<br>
             გადახდა Stripe-ში: {WebUtility.HtmlEncode(order?.PaymentTransactionId)}<br>
             მიზეზი: {WebUtility.HtmlEncode(message.Reason)}</p>
             </body>
             </html>
             """,
            cancellationToken);
    }
}
