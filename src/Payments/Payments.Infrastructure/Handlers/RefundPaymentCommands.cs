using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Application.Transactions.Commands;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Payments.Infrastructure.Persistence;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Kernel.Core.Results;
using Wolverine.Attributes;
using Wolverine.Persistence;

namespace NetCommerce.Payments.Infrastructure.Handlers;

/// <summary>
///     Wolverine handler for RefundPaymentTransactionCommand.
/// </summary>
[WolverineHandler]
public static class RefundPaymentTransactionHandler
{
    // Lightweight: do not hold a database transaction open during the provider call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public static async Task<Result> HandleAsync(
        RefundPaymentTransactionCommand command,
        PaymentsDbContext db,
        IPaymentGateways gateways,
        ILogger<RefundPaymentTransactionCommand> logger,
        CancellationToken cancellationToken)
    {
        var transaction = await db.Transactions
            .Include(t => t.Refunds)
            .FirstOrDefaultAsync(t => t.ExternalTransactionId == command.PaymentTransactionId, cancellationToken);

        if (transaction is null)
            return Result.Failure(Error.NotFound("PaymentTransaction", command.PaymentTransactionId));

        // Idempotency: if already refunded, treat as success.
        if (transaction.Status == PaymentStatus.Refunded)
        {
            logger.LogInformation(
                "PaymentTransaction {TransactionId} already refunded; skipping",
                transaction.Id);

            return Result.Success();
        }

        if (transaction.Status != PaymentStatus.Completed)
            return Result.Failure(Error.Conflict(
                $"Cannot refund payment in status {transaction.Status}"));

        if (string.IsNullOrWhiteSpace(transaction.ExternalTransactionId))
            return Result.Failure(Error.Failure(
                "Payment.RefundMissingExternalId",
                "Payment transaction is missing external transaction id"));

        // The refund command is an internal message, but its amount is still
        // untrusted input to the ledger: refunding more than was captured, or
        // in a different currency, must fail here — not rely on the PSP to
        // reject it (and not mark the transaction Refunded for a partial or
        // mismatched amount).
        if (command.Amount is null
            || !string.Equals(command.Amount.Currency, transaction.Amount.Currency, StringComparison.OrdinalIgnoreCase))
            return Result.Failure(Error.Conflict(
                "Refund currency does not match the captured payment currency."));

        if (command.Amount.Amount <= 0 || command.Amount.Amount > transaction.Amount.Amount)
            return Result.Failure(Error.Conflict(
                $"Refund amount {command.Amount.Amount} exceeds captured amount {transaction.Amount.Amount}."));

        // Parts of the money may have gone back already: this returns the rest.
        var amount = command.Amount.Amount > transaction.RefundableAmount.Amount
            ? transaction.RefundableAmount
            : command.Amount;
        if (amount.Amount == 0)
            return transaction.RefundedAmount == transaction.Amount.Amount
                ? Result.Success()
                : Result.Failure(Error.Conflict("Another refund of this payment is still being processed."));

        var refundRequest = new RefundRequest(
            transaction.ExternalTransactionId,
            amount,
            command.Reason,
            // Same business-intent key the saga refund path uses, so a
            // redelivery (or the saga path issuing the same refund) dedups
            // at the PSP instead of refunding twice. Previously this path
            // sent no key, relying on crash timing alone.
            NetCommerce.Domain.Shared.IdempotencyKeys.ForOrderRefund(transaction.OrderId));

        var refundResult = await gateways.For(transaction.Provider).ProcessRefundAsync(refundRequest, cancellationToken);

        if (!refundResult.IsSuccess)
            return Result.Failure(refundResult.Error!);

        if (!refundResult.Value.Success)
            return Result.Failure(Error.Failure(
                "Payment.RefundFailed",
                refundResult.Value.ErrorMessage ?? "Refund failed"));

        if (amount == transaction.RefundableAmount)
            transaction.MarkAsRefunded(refundResult.Value.RefundId);
        else
            transaction.RecordRefundedTotal(transaction.RefundedAmount + amount.Amount);

        logger.LogInformation(
            "PaymentTransaction {TransactionId} refunded. RefundId: {RefundId}",
            transaction.Id, refundResult.Value.RefundId);

        return Result.Success();
    }
}
