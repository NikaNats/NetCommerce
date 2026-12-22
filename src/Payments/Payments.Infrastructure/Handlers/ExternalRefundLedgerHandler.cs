using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Payments.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Payments.Infrastructure.Handlers;

/// <summary>
///     Keeps the internal payment ledger in step with refunds made outside the
///     order flow (Stripe dashboard, support tooling). Finance audits every
///     <c>charge.refunded</c> webhook and publishes <see cref="PartialRefundProcessed"/>,
///     but nothing consumed it: a full refund issued from the dashboard left the
///     PaymentTransaction Completed forever, so the ledger, admin views and the
///     reconciliation engine kept treating refunded money as captured.
///     <para>
///     Only a refund covering the full captured amount changes the ledger status;
///     a partial refund raises the refunded total, so later refunds return no
///     more than what is left. Idempotent: an already Refunded payment is a no-op,
///     which also covers the webhook that follows our own saga refunds.
///     </para>
/// </summary>
[WolverineHandler]
public static class ExternalRefundLedgerHandler
{
    public static async Task<OrderRefundedExternally?> Handle(
        PartialRefundProcessed @event,
        PaymentsDbContext db,
        ILogger<PartialRefundProcessed> logger,
        CancellationToken cancellationToken)
    {
        var isFullRefund = @event.OriginalAmount > 0
            && Math.Abs(@event.TotalRefundedSoFar - @event.OriginalAmount) < 0.01m;

        if (!isFullRefund)
        {
            logger.LogInformation(
                "Partial refund {RefundId} for Order {OrderId}: {Total} of {Original} refunded so far.",
                @event.RefundId, @event.OrderId, @event.TotalRefundedSoFar, @event.OriginalAmount);

            var partlyRefunded = await db.Transactions
                .Include(t => t.Refunds)
                .Where(t => t.OrderId == @event.OrderId && t.Status == PaymentStatus.Completed)
                .FirstOrDefaultAsync(cancellationToken);
            partlyRefunded?.RecordRefundedTotal(@event.TotalRefundedSoFar);
            return null;
        }

        var payments = await db.Transactions
            .Include(t => t.Refunds)
            .Where(t => t.OrderId == @event.OrderId)
            .ToListAsync(cancellationToken);

        if (payments.Any(t => t.Status == PaymentStatus.Refunded))
        {
            logger.LogInformation(
                "Order {OrderId} payment already marked refunded; refund {RefundId} needs no ledger change.",
                @event.OrderId, @event.RefundId);
            return null;
        }

        var captured = payments
            .Where(t => t.Status == PaymentStatus.Completed)
            .OrderByDescending(t => t.CompletedAt)
            .FirstOrDefault();

        if (captured is null)
        {
            logger.LogWarning(
                "Full refund {RefundId} for Order {OrderId} has no completed ledger payment to mark refunded.",
                @event.RefundId, @event.OrderId);
            return null;
        }

        // The last of the shop's own partial refunds can reach the full amount too. Its handler
        // reports it, and the order must not be closed as refunded from outside.
        if (captured.Refunds.Where(r => r.Status != PaymentRefundStatus.Failed).Sum(r => r.Amount) >= captured.Amount.Amount)
            return null;

        captured.MarkAsRefunded(@event.RefundId);
        ((IHasDomainEvents)captured).ClearDomainEvents();

        logger.LogWarning(
            "Payment {PaymentId} for Order {OrderId} marked refunded from external full refund {RefundId} ({Amount}).",
            captured.Id, @event.OrderId, @event.RefundId, captured.Amount);

        // The order still showed Paid and went on to ship. Ordering cancels an
        // unshipped order (without refunding again) and returns its stock.
        return new OrderRefundedExternally(@event.OrderId, @event.RefundId, captured.Amount.Amount);
    }
}
