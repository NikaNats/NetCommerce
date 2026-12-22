using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Domain.Transactions;
using Wolverine;
using Wolverine.Attributes;
using Wolverine.Persistence;

namespace NetCommerce.Payments.Application.EventHandlers;

/// <summary>
///     Charges and refunds payments on behalf of the OrderFulfillmentSaga.
/// </summary>
[WolverineHandler]
public static class SagaPaymentHandlers
{
    private const string StripeTestToken = "tok_visa";

    /// <summary>
    ///     Starts the charge. The provider's answer is never treated as final: the saga gets
    ///     <see cref="PaymentInitiated"/> and continues only when the webhook confirms the money.
    ///     Otherwise a crash right after the charge would leave a customer charged with no order.
    /// </summary>
    // Lightweight: do not hold a database transaction open during the provider call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public static async Task<object> Handle(
        RequestPaymentCommand command,
        IPaymentGateway paymentGateway,
        IPaymentTransactionRepository repository,
        Envelope envelope,
        ILogger<RequestPaymentCommand> logger)
    {
        logger.LogInformation(
            "Processing payment request for Order {OrderId} ({OrderNumber}). Amount: {Amount}. MessageId: {MessageId}",
            command.OrderId, command.OrderNumber, command.Amount, envelope.Id);

        // A repeated command must not charge the order twice.
        var existing = await repository.GetByOrderIdAsync(command.OrderId);
        if (existing is { Status: PaymentStatus.Pending or PaymentStatus.Processing or PaymentStatus.Completed }
            && !string.IsNullOrWhiteSpace(existing.ExternalTransactionId))
        {
            logger.LogWarning(
                "Duplicate payment request for Order {OrderId}: reusing existing transaction {TransactionId} ({Status} {Amount}).",
                command.OrderId, existing.Id, existing.Status, existing.Amount);

            return new PaymentInitiated(
                command.OrderId, existing.Id, existing.ExternalTransactionId, existing.Amount);
        }

        // Tracked from here on: do not call repository.Update(), it would turn the
        // pending insert into an update and fail the concurrency check.
        var payment = PaymentTransaction.Create(
            orderId: command.OrderId,
            amount: command.Amount,
            provider: (Domain.Transactions.PaymentProvider)paymentGateway.Provider,
            idempotencyKey: IdempotencyKeys.ForPayment(envelope.Id));
        await repository.AddAsync(payment);

        var paymentMethod = command.PaymentMethodId;
        if (string.IsNullOrWhiteSpace(paymentMethod))
        {
            if (IsProductionLikeEnvironment())
            {
                logger.LogCritical(
                    "Refusing payment for Order {OrderId} in a Production-like environment: no PaymentMethodId supplied.",
                    command.OrderId);
                return Fail(payment, "No payment method supplied for order payment.", "NO_PAYMENT_METHOD");
            }

            logger.LogWarning(
                "RequestPaymentCommand for Order {OrderId} carries no PaymentMethodId. Falling back to Stripe test token.",
                command.OrderId);
            paymentMethod = StripeTestToken;
        }

        var result = await paymentGateway.ProcessPaymentAsync(new PaymentRequest(
            OrderId: command.OrderId,
            Amount: command.Amount,
            PaymentMethodToken: paymentMethod,
            IdempotencyKey: payment.IdempotencyKey!,
            Description: $"Payment for order {command.OrderNumber}"));

        if (result.IsFailure)
        {
            var error = result.Error?.Description ?? "Payment gateway error";
            logger.LogError("Payment gateway error for Order {OrderId}. Error: {Error}", command.OrderId, error);
            return Fail(payment, error, result.Error?.Code ?? "GATEWAY_ERROR");
        }

        var charge = result.Value;
        if (charge.Status == PaymentResultStatus.Failed)
        {
            logger.LogWarning(
                "Payment declined for Order {OrderId}. Reason: {Reason}", command.OrderId, charge.ErrorMessage);
            return Fail(
                payment, charge.ErrorMessage ?? "Payment declined", charge.ErrorCode ?? PaymentFailureCodes.CardDeclined);
        }

        payment.SetExternalTransactionId(charge.TransactionId);

        logger.LogInformation(
            "Payment initiated for Order {OrderId}. PaymentId: {PaymentId}, ExternalTransactionId: {ExternalId}, " +
            "Status: {Status}. Awaiting webhook confirmation.",
            command.OrderId, payment.Id, charge.TransactionId, charge.Status);

        return new PaymentInitiated(command.OrderId, payment.Id, charge.TransactionId, command.Amount);
    }

    /// <summary>
    ///     Refunds an order and records it in the ledger in the same transaction as the outcome
    ///     event. Every failure except cancellation is reported as <see cref="RefundFailed"/>,
    ///     so the saga escalates to manual intervention instead of waiting forever.
    /// </summary>
    // Lightweight: do not hold a database transaction open during the provider call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public static async Task<object> Handle(
        RefundPaymentCommand command,
        IPaymentGateway paymentGateway,
        IPaymentTransactionRepository repository,
        ILogger<RefundPaymentCommand> logger)
    {
        logger.LogWarning(
            "Processing refund for Order {OrderId}. TransactionId: {TransactionId}, Amount: {Amount}. Reason: {Reason}",
            command.OrderId, command.PaymentTransactionId, command.Amount, command.Reason);

        if (!IsValid(command))
        {
            logger.LogCritical(
                "CRITICAL: Refund for Order {OrderId} carries an invalid amount/transaction. Refusing to call the PSP.",
                command.OrderId);
            return new RefundFailed(command.OrderId, "Invalid refund amount or transaction id.");
        }

        try
        {
            return await RefundAsync(command, paymentGateway, repository, logger);
        }
#pragma warning disable CA1031 // The saga must learn about every unconfirmed refund (see summary)
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogCritical(ex,
                "CRITICAL: Refund failed for Order {OrderId}. " +
                "Customer may have been charged without service. Manual intervention required!",
                command.OrderId);
            return new RefundFailed(command.OrderId, ex.Message);
        }
#pragma warning restore CA1031
    }

    private static async Task<object> RefundAsync(
        RefundPaymentCommand command,
        IPaymentGateway paymentGateway,
        IPaymentTransactionRepository repository,
        ILogger logger)
    {
        var ledger = await repository.GetByExternalIdAsync(command.PaymentTransactionId);

        if (ledger is { Status: PaymentStatus.Refunded })
        {
            logger.LogInformation(
                "Payment {TransactionId} for Order {OrderId} is already refunded; skipping PSP call.",
                command.PaymentTransactionId, command.OrderId);
            return new RefundCompleted(command.OrderId, ledger.Id, command.Amount);
        }

        // The key is derived from the order, not from the attempt, so the
        // provider treats every repeat of this refund as the same one.
        var result = await paymentGateway.ProcessRefundAsync(new RefundRequest(
            OriginalTransactionId: command.PaymentTransactionId,
            Amount: command.Amount,
            Reason: command.Reason ?? "Order compensation",
            IdempotencyKey: IdempotencyKeys.ForOrderRefund(command.OrderId)));

        if (result.IsFailure || !result.Value.Success)
        {
            var error = (result.IsSuccess ? result.Value.ErrorMessage : result.Error?.Description)
                ?? "Refund processing failed";
            logger.LogCritical(
                "CRITICAL: Refund failed for Order {OrderId}. " +
                "Customer may have been charged without service. Manual intervention required! Reason: {Reason}",
                command.OrderId, error);
            return new RefundFailed(command.OrderId, error);
        }

        RecordRefundInLedger(ledger, command, result.Value.RefundId, logger);

        // A pending refund counts as accepted. If the card network rejects it later, the
        // refund.failed webhook raises a critical alert (see ExternalRefundLedgerHandler).
        var refundTransactionId = Guid.NewGuid();
        logger.LogInformation(
            "Refund {RefundId} accepted for Order {OrderId}. RefundTransactionId: {RefundTransactionId}, " +
            "pending settlement: {IsPending}",
            result.Value.RefundId, command.OrderId, refundTransactionId, result.Value.IsPending);

        return new RefundCompleted(command.OrderId, refundTransactionId, command.Amount);
    }

    private static bool IsValid(RefundPaymentCommand command) =>
        command.Amount is { Amount: > 0 }
        && !string.IsNullOrWhiteSpace(command.Amount.Currency)
        && !string.IsNullOrWhiteSpace(command.PaymentTransactionId);

    /// <summary>
    ///     Marks the captured payment Refunded when the refund covers the full captured amount.
    ///     Partial amounts and in-flight payments are only logged.
    /// </summary>
    private static void RecordRefundInLedger(
        PaymentTransaction? ledger,
        RefundPaymentCommand command,
        string? externalRefundId,
        ILogger logger)
    {
        if (ledger is null)
        {
            logger.LogWarning(
                "Refund for Order {OrderId} succeeded but no ledger row matches transaction {TransactionId}.",
                command.OrderId, command.PaymentTransactionId);
            return;
        }

        if (ledger.Status != PaymentStatus.Completed || ledger.Amount != command.Amount)
        {
            logger.LogWarning(
                "Refund of {Refunded} for Order {OrderId} does not match ledger payment {PaymentId} " +
                "({Status}, {Captured}); ledger not changed.",
                command.Amount, command.OrderId, ledger.Id, ledger.Status, ledger.Amount);
            return;
        }

        ledger.MarkAsRefunded(externalRefundId ?? string.Empty);
        DiscardDomainEvents(ledger);
    }

    private static PaymentFailed Fail(PaymentTransaction payment, string reason, string errorCode)
    {
        payment.MarkAsFailed(reason);
        DiscardDomainEvents(payment);
        return new PaymentFailed(payment.OrderId, reason, errorCode);
    }

    /// <summary>The returned integration event drives the saga; the domain event would repeat it.</summary>
    private static void DiscardDomainEvents(PaymentTransaction payment) =>
        ((IHasDomainEvents)payment).ClearDomainEvents();

    /// <summary>
    ///     Reads the variable directly, because injecting IHostEnvironment would change the
    ///     generated handler. Unset means Production, as in ASP.NET Core.
    /// </summary>
    private static bool IsProductionLikeEnvironment()
    {
        var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");

        return string.IsNullOrWhiteSpace(environment)
            || string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase)
            || string.Equals(environment, "Staging", StringComparison.OrdinalIgnoreCase);
    }
}
