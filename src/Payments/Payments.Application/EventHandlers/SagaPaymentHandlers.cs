using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Kernel.Core.Results;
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
    ///     How often a refund without an answer is tried: the first attempt and every retry of
    ///     MessageRetryPolicy, about three minutes in all.
    /// </summary>
    public const int RefundAttempts = 4;

    /// <summary>
    ///     Starts the charge. A positive answer of the provider is never treated as final: the saga
    ///     gets <see cref="PaymentInitiated"/> and continues only when the webhook confirms the money.
    ///     Otherwise a crash right after the charge would leave a customer charged with no order.
    ///     <para>
    ///     When the provider gives no usable answer, nothing is reported at all. The saga keeps
    ///     waiting, and the webhook, the reconciliation job or the saga's own timer finds out later
    ///     what happened (<see cref="ResolvePaymentOutcomeHandler"/>).
    ///     </para>
    /// </summary>
    // Lightweight: do not hold a database transaction open during the provider call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public static async Task<object?> Handle(
        RequestPaymentCommand command,
        IPaymentGateways gateways,
        IPaymentTransactionRepository repository,
        Envelope envelope,
        ILogger<RequestPaymentCommand> logger)
    {
        logger.LogInformation(
            "Processing payment request for Order {OrderId} ({OrderNumber}). Amount: {Amount}. MessageId: {MessageId}",
            command.OrderId, command.OrderNumber, command.Amount, envelope.Id);

        // A repeated command must not charge the order twice.
        var existing = await repository.GetByOrderIdAsync(command.OrderId);
        if (existing is { IsOpen: true } or { Status: PaymentStatus.Completed }
            && !string.IsNullOrWhiteSpace(existing.ExternalTransactionId))
        {
            logger.LogWarning(
                "Duplicate payment request for Order {OrderId}: reusing existing transaction {TransactionId} ({Status} {Amount}).",
                command.OrderId, existing.Id, existing.Status, existing.Amount);

            return new PaymentInitiated(
                command.OrderId, existing.Id, existing.ExternalTransactionId, existing.Amount);
        }

        PaymentTransaction payment;
        if (existing is { IsOpen: true })
        {
            // An earlier attempt got no answer. Only when the provider has no such payment may
            // the request be sent again, under the key of that attempt.
            payment = existing;
            var found = await gateways.For(payment.Provider).FindPaymentAsync(payment.OrderId, payment.CreatedAt);
            if (found.IsFailure)
                return OutcomeUnknown(payment, found.Error, logger);
            if (found.Value is not null)
                return Record(payment, found.Value, logger);
        }
        else
        {
            // Tracked from here on: do not call repository.Update(), it would turn the
            // pending insert into an update and fail the concurrency check.
            payment = PaymentTransaction.Create(
                orderId: command.OrderId,
                amount: command.Amount,
                provider: gateways.Active.Provider,
                idempotencyKey: IdempotencyKeys.ForPayment(envelope.Id));
            await repository.AddAsync(payment);
        }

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

        var result = await gateways.For(payment.Provider).ProcessPaymentAsync(new PaymentRequest(
            OrderId: command.OrderId,
            Amount: command.Amount,
            PaymentMethodToken: paymentMethod,
            IdempotencyKey: payment.IdempotencyKey!,
            Description: $"Payment for order {command.OrderNumber}"));

        return result.IsFailure
            ? OutcomeUnknown(payment, result.Error, logger)
            : Record(payment, result.Value, logger);
    }

    private static object Record(PaymentTransaction payment, PaymentResult answer, ILogger logger)
    {
        if (!string.IsNullOrWhiteSpace(answer.TransactionId))
            payment.SetExternalTransactionId(answer.TransactionId);

        if (answer.Status == PaymentResultStatus.Failed)
        {
            logger.LogWarning(
                "Payment declined for Order {OrderId}. Reason: {Reason}", payment.OrderId, answer.ErrorMessage);
            return Fail(
                payment, answer.ErrorMessage ?? "Payment declined", answer.ErrorCode ?? PaymentFailureCodes.CardDeclined);
        }

        if (answer.RedirectUrl is { } page)
            payment.AwaitBuyerAt(page);

        logger.LogInformation(
            "Payment initiated for Order {OrderId}. PaymentId: {PaymentId}, ExternalTransactionId: {ExternalId}, " +
            "Status: {Status}. Awaiting confirmation.",
            payment.OrderId, payment.Id, answer.TransactionId, answer.Status);

        return new PaymentInitiated(payment.OrderId, payment.Id, answer.TransactionId, payment.Amount);
    }

    private static object? OutcomeUnknown(PaymentTransaction payment, Error error, ILogger logger)
    {
        logger.LogError(
            "No usable answer from {Provider} for the payment of Order {OrderId}: {Error}. " +
            "The order waits until the provider says whether it took the money.",
            payment.Provider, payment.OrderId, error.Description);

        payment.MarkOutcomeUnknown(error.Description);
        return null;
    }

    /// <summary>
    ///     Refunds an order and records it in the ledger in the same transaction as the outcome
    ///     event. A refusal of the provider is reported as <see cref="RefundFailed"/> at once, so
    ///     the saga escalates to manual intervention. A missing answer (outage, timeout) is tried
    ///     again first: the refund key makes the repeats safe.
    /// </summary>
    // Lightweight: do not hold a database transaction open during the provider call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public static async Task<object> Handle(
        RefundPaymentCommand command,
        IPaymentGateways gateways,
        IPaymentTransactionRepository repository,
        Envelope envelope,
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
            return await RefundAsync(command, gateways, repository, logger);
        }
#pragma warning disable CA1031 // The saga must learn about every unconfirmed refund (see summary)
        catch (Exception ex) when (ex is not OperationCanceledException && envelope.Attempts >= RefundAttempts)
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
        IPaymentGateways gateways,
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

        // Part of the money may have gone back already; the rest is all there is to return.
        var amount = ledger is { Status: PaymentStatus.Completed }
                     && ledger.RefundableAmount.Amount < command.Amount.Amount
            ? ledger.RefundableAmount
            : command.Amount;
        if (amount.Amount == 0)
        {
            logger.LogInformation(
                "All of payment {TransactionId} for Order {OrderId} was already returned in parts.",
                command.PaymentTransactionId, command.OrderId);
            return new RefundCompleted(command.OrderId, ledger!.Id, command.Amount);
        }

        // Without a ledger row the money can only have been taken by the current provider.
        var gateway = ledger is null ? gateways.Active : gateways.For(ledger.Provider);

        // The key is derived from the order, not from the attempt, so the
        // provider treats every repeat of this refund as the same one.
        var result = await gateway.ProcessRefundAsync(new RefundRequest(
            OriginalTransactionId: command.PaymentTransactionId,
            Amount: amount,
            Reason: command.Reason ?? "Order compensation",
            IdempotencyKey: IdempotencyKeys.ForOrderRefund(command.OrderId)));

        if (result.IsFailure)
            throw new RefundUnansweredException(result.Error.Description);

        if (!result.Value.Success)
        {
            var error = result.Value.ErrorMessage ?? "Refund processing failed";
            logger.LogCritical(
                "CRITICAL: Refund failed for Order {OrderId}. " +
                "Customer may have been charged without service. Manual intervention required! Reason: {Reason}",
                command.OrderId, error);
            return new RefundFailed(command.OrderId, error);
        }

        RecordRefundInLedger(ledger, command, amount, result.Value.RefundId, logger);

        // A pending refund counts as accepted. If the card network rejects it later, the
        // refund.failed webhook raises a critical alert (see ExternalRefundLedgerHandler).
        var refundTransactionId = Guid.NewGuid();
        logger.LogInformation(
            "Refund {RefundId} accepted for Order {OrderId}. RefundTransactionId: {RefundTransactionId}, " +
            "pending settlement: {IsPending}",
            result.Value.RefundId, command.OrderId, refundTransactionId, result.Value.IsPending);

        return new RefundCompleted(command.OrderId, refundTransactionId, amount);
    }

    private static bool IsValid(RefundPaymentCommand command) =>
        command.Amount is { Amount: > 0 }
        && !string.IsNullOrWhiteSpace(command.Amount.Currency)
        && !string.IsNullOrWhiteSpace(command.PaymentTransactionId);

    /// <summary>
    ///     Marks the captured payment Refunded when the refund covers all that was left on it.
    ///     Smaller amounts and in-flight payments are only logged.
    /// </summary>
    private static void RecordRefundInLedger(
        PaymentTransaction? ledger,
        RefundPaymentCommand command,
        Money refunded,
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

        if (ledger.Status != PaymentStatus.Completed || ledger.RefundableAmount != refunded)
        {
            logger.LogWarning(
                "Refund of {Refunded} for Order {OrderId} does not match ledger payment {PaymentId} " +
                "({Status}, {Captured}); ledger not changed.",
                refunded, command.OrderId, ledger.Id, ledger.Status, ledger.Amount);
            return;
        }

        ledger.MarkAsRefunded(externalRefundId ?? string.Empty);
        DiscardDomainEvents(ledger);
    }

    internal static PaymentFailed Fail(PaymentTransaction payment, string reason, string errorCode)
    {
        payment.MarkAsFailed(reason);
        DiscardDomainEvents(payment);
        return new PaymentFailed(payment.OrderId, reason, errorCode);
    }

    /// <summary>The returned integration event drives the saga; the domain event would repeat it.</summary>
    internal static void DiscardDomainEvents(PaymentTransaction payment) =>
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

/// <summary>The provider did not say whether it returned the money.</summary>
public sealed class RefundUnansweredException(string message) : Exception(message);
