#nullable enable
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Finance.Application.Services;
using NetCommerce.Finance.Domain.Audit;
using NetCommerce.Finance.Infrastructure.Persistence;
using Wolverine.Attributes;

namespace NetCommerce.Finance.Infrastructure.Handlers;

/// <summary>
///     A refund that failed after Stripe accepted it. The saga already
///     treated the refund as done (pending refunds are accepted), so this is
///     the only signal that a customer did not get their money back: it is
///     audited, paged as a critical financial alert and reported to Payments.
/// </summary>
[Transactional(typeof(FinanceDbContext))]
public static class StripeRefundFailedWebhookHandler
{
    public static async Task<(CriticalFinancialAlert Alert, ExternalRefundSettled Settled)> Handle(
        ProcessStripeRefundFailed command,
        IPaymentTransactionReadService transactionRepo,
        IFinancialAuditRepository auditRepo,
        ILogger logger,
        CancellationToken ct)
    {
        var transaction = string.IsNullOrWhiteSpace(command.PaymentIntentId)
            ? null
            : await transactionRepo.GetByExternalIdAsync(command.PaymentIntentId, ct);

        logger.LogCritical(
            "REFUND FAILED: Refund {RefundId} of {Amount} {Currency} for Order {OrderId} failed at the card network: {Reason}",
            command.RefundId, command.Amount, command.Currency, transaction?.OrderId, command.FailureReason);

        await auditRepo.AppendAsync(FinancialAuditEntry.Create(
            FinancialAuditType.RefundFailed,
            "Refund",
            command.RefundId,
            "StripeWebhook",
            ActorType.Webhook,
            $"Refund failed after acceptance: {command.FailureReason ?? "unknown reason"}",
            externalTransactionId: command.PaymentIntentId,
            amount: command.Amount,
            currency: command.Currency,
            metadata: System.Text.Json.JsonSerializer.Serialize(new
            {
                command.RefundId,
                command.FailureReason,
                command.StripeEventId,
                OrderId = transaction?.OrderId
            }),
            correlationId: Activity.Current?.Id), ct);

        return (new CriticalFinancialAlert(
            command.PaymentIntentId ?? command.RefundId,
            command.Amount,
            $"REFUND FAILED for order {transaction?.OrderId.ToString() ?? "unknown"}: {command.FailureReason ?? "unknown reason"}. " +
            "The customer has not been refunded; issue the refund again or contact the customer."),
            new ExternalRefundSettled(command.RefundId, Succeeded: false, command.FailureReason));
    }
}
