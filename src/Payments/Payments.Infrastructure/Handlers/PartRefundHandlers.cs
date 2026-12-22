using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Payments.Infrastructure.Persistence;
using Wolverine.Attributes;
using Wolverine.Persistence;

namespace NetCommerce.Payments.Infrastructure.Handlers;

/// <summary>
///     Returns part of a payment to the buyer. The refund is saved before the provider is asked,
///     so a lost answer leaves a row to look up instead of money that nobody knows about. Only a
///     final result is reported to Ordering.
/// </summary>
[WolverineHandler]
public static class PartRefundHandlers
{
    /// <summary>A refund this young may still be on its way, so not finding it proves nothing yet.</summary>
    private static readonly TimeSpan MinimumAgeForNotFound = TimeSpan.FromMinutes(5);

    // Lightweight: do not hold a database transaction open during the provider call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public static async Task<object?> Handle(
        RefundOrderPartCommand command,
        PaymentsDbContext db,
        IPaymentGateways gateways,
        ILogger<RefundOrderPartCommand> logger,
        CancellationToken cancellationToken)
    {
        var payment = await db.Transactions
            .Include(t => t.Refunds)
            .FirstOrDefaultAsync(
                t => t.OrderId == command.OrderId && t.ExternalTransactionId == command.PaymentTransactionId,
                cancellationToken);
        if (payment is null)
        {
            logger.LogError(
                "Refund {RefundId}: Order {OrderId} has no payment {TransactionId}.",
                command.RefundId, command.OrderId, command.PaymentTransactionId);
            return new OrderPartRefundFailed(command.OrderId, command.RefundId, "The payment was not found.");
        }

        var refund = payment.Refunds.FirstOrDefault(r => r.Id == command.RefundId);
        if (refund is null)
        {
            try
            {
                refund = payment.StartRefund(command.RefundId, command.Amount, command.Reason);
            }
            catch (InvalidOperationException ex)
            {
                logger.LogWarning(
                    "Refund {RefundId} for Order {OrderId} refused: {Reason}",
                    command.RefundId, command.OrderId, ex.Message);
                return new OrderPartRefundFailed(command.OrderId, command.RefundId, ex.Message);
            }

            // Updating the payment row as well makes two refunds started at once collide here,
            // instead of both passing the check of what is left.
            db.Entry(payment).State = EntityState.Modified;
            await db.SaveChangesAsync(cancellationToken);
        }

        if (refund.Status != PaymentRefundStatus.Requested || refund.ExternalRefundId is not null)
            return Outcome(payment, refund);

        var answer = await gateways.For(payment.Provider).ProcessRefundAsync(
            new RefundRequest(
                command.PaymentTransactionId,
                command.Amount,
                command.Reason,
                IdempotencyKeys.ForPartRefund(refund.Id)),
            cancellationToken);
        if (answer.IsFailure)
        {
            logger.LogError(
                "No usable answer from {Provider} for refund {RefundId} of Order {OrderId}: {Error}. " +
                "It stays open until the provider says whether it was made.",
                payment.Provider, refund.Id, command.OrderId, answer.Error.Description);
            return null;
        }

        return Record(payment, refund, answer.Value, logger);
    }

    /// <summary>Asks the provider about a refund whose answer was lost or not final.</summary>
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public static async Task<object?> Handle(
        ResolveRefundOutcomeCommand command,
        PaymentsDbContext db,
        IPaymentGateways gateways,
        ILogger<ResolveRefundOutcomeCommand> logger,
        CancellationToken cancellationToken)
    {
        var payment = await db.Transactions
            .Include(t => t.Refunds)
            .FirstOrDefaultAsync(t => t.Refunds.Any(r => r.Id == command.RefundId), cancellationToken);
        if (payment?.Refunds.FirstOrDefault(r => r.Id == command.RefundId) is not { } refund)
        {
            logger.LogWarning("Refund {RefundId} is not in the ledger.", command.RefundId);
            return null;
        }

        if (refund.Status != PaymentRefundStatus.Requested)
            return Outcome(payment, refund);

        var found = await gateways.For(payment.Provider).FindRefundAsync(
            payment.ExternalTransactionId!, IdempotencyKeys.ForPartRefund(refund.Id), cancellationToken);
        if (found.IsFailure)
        {
            logger.LogWarning(
                "Refund {RefundId} of Order {OrderId} is still open: {Error}",
                refund.Id, payment.OrderId, found.Error.Description);
            return null;
        }

        if (found.Value is not null)
            return Record(payment, refund, found.Value, logger);

        if (DateTime.UtcNow - refund.CreatedAt < MinimumAgeForNotFound)
            return null;

        payment.FailRefund(refund, "The provider never received the refund.");
        return Outcome(payment, refund);
    }

    /// <summary>The provider reported the final result of a refund it had accepted earlier.</summary>
    public static async Task<object?> Handle(
        ExternalRefundSettled @event,
        PaymentsDbContext db,
        ILogger<ExternalRefundSettled> logger,
        CancellationToken cancellationToken)
    {
        var payment = await db.Transactions
            .Include(t => t.Refunds)
            .FirstOrDefaultAsync(
                t => t.Refunds.Any(r => r.ExternalRefundId == @event.ExternalRefundId), cancellationToken);
        if (payment?.Refunds.FirstOrDefault(r => r.ExternalRefundId == @event.ExternalRefundId) is not { } refund)
        {
            // Full refunds and refunds made in the provider's dashboard are not in this table.
            logger.LogDebug("Refund {ExternalRefundId} is not a partial refund of ours.", @event.ExternalRefundId);
            return null;
        }

        if (refund.Status == PaymentRefundStatus.Failed
            || (@event.Succeeded && refund.Status == PaymentRefundStatus.Succeeded))
            return null;

        if (@event.Succeeded)
            payment.CompleteRefund(refund);
        else
            payment.FailRefund(refund, @event.FailureReason ?? "The card network rejected the refund.");

        return Outcome(payment, refund);
    }

    private static object? Record(
        PaymentTransaction payment, PaymentRefund refund, RefundResult answer, ILogger logger)
    {
        if (!string.IsNullOrWhiteSpace(answer.RefundId))
            refund.Accept(answer.RefundId);

        if (!answer.Success)
            payment.FailRefund(refund, answer.ErrorMessage ?? "The provider refused the refund.");
        else if (!answer.IsPending)
            payment.CompleteRefund(refund);

        logger.LogInformation(
            "Refund {RefundId} ({ExternalRefundId}) of {Amount} for Order {OrderId}: {Status}",
            refund.Id, refund.ExternalRefundId, refund.Amount, payment.OrderId, refund.Status);

        return Outcome(payment, refund);
    }

    /// <returns>The final result to report, or null while there is none.</returns>
    private static object? Outcome(PaymentTransaction payment, PaymentRefund refund) => refund.Status switch
    {
        PaymentRefundStatus.Succeeded => new OrderPartRefunded(payment.OrderId, refund.Id),
        PaymentRefundStatus.Failed => new OrderPartRefundFailed(
            payment.OrderId, refund.Id, refund.FailureReason ?? "The refund failed."),
        _ => null
    };
}
