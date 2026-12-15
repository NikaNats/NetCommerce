using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Domain.Transactions;
using NetCommerce.Domain.Shared.Events;
using Wolverine.Attributes;
using Wolverine;

namespace NetCommerce.Payments.Application.EventHandlers;

/// <summary>
///     Handlers for Saga commands in the Payments module.
///     These handlers process payment requests from the OrderFulfillmentSaga.
/// </summary>
[WolverineHandler]
public static class SagaPaymentHandlers
{
    /// <summary>
    ///     Handles payment request from the OrderFulfillmentSaga.
    ///
    ///     WEBHOOK-FIRST PATTERN (2025 Gold Standard):
    ///     1. Create PaymentTransaction with Status=Pending
    ///     2. Call gateway.ProcessPaymentAsync (returns Pending with ExternalTransactionId)
    ///     3. Store ExternalTransactionId
    ///     4. Return PaymentInitiated event (NOT PaymentSucceeded)
    ///     5. Webhook will later trigger PaymentCompletedDomainEvent → saga continues
    ///
    ///     Prevents "Ghost Charge" vulnerability where customer is charged but order is lost.
    /// </summary>
    [Transactional]
    public static async Task<object> Handle(
        RequestPaymentCommand command,
        IPaymentGateway paymentGateway,
        IPaymentTransactionRepository repository,
        Envelope envelope,
        ILogger<RequestPaymentCommand> logger)
    {
        logger.LogInformation(
            "Processing payment request for Order {OrderId} ({OrderNumber}). Amount: {Amount}. MessageId: {MessageId}",
            command.OrderId,
            command.OrderNumber,
            command.Amount,
            envelope.Id);

        try
        {
            // Dedup by order: a redelivered/duplicated RequestPaymentCommand
            // (per-envelope PSP key cannot dedup these) must not create a
            // second charge for the same order. Reuse the in-flight/settled
            // transaction and let the saga converge on its existing PaymentIntent.
            var existingTransaction = await repository.GetByOrderIdAsync(command.OrderId);

            if (existingTransaction is not null
                && existingTransaction.Status is PaymentStatus.Pending or PaymentStatus.Processing or PaymentStatus.Completed
                && !string.IsNullOrWhiteSpace(existingTransaction.ExternalTransactionId))
            {
                logger.LogWarning(
                    "Duplicate payment request for Order {OrderId}: reusing existing transaction {TransactionId} ({Status} {Amount}).",
                    command.OrderId, existingTransaction.Id, existingTransaction.Status, existingTransaction.Amount);

                return new PaymentInitiated(
                    command.OrderId,
                    existingTransaction.Id,
                    existingTransaction.ExternalTransactionId,
                    existingTransaction.Amount);
            }

            // 1. Create PaymentTransaction (internal ledger)
            var paymentTransaction = PaymentTransaction.Create(
                orderId: command.OrderId,
                amount: command.Amount,
                provider: (Domain.Transactions.PaymentProvider)paymentGateway.Provider,
                idempotencyKey: IdempotencyKeys.ForPayment(envelope.Id));

            await repository.AddAsync(paymentTransaction);

            // Fail closed in Production-like environments: the saga initiator
            // currently starts orders without a payment-method token, and
            // silently charging Stripe's shared test card would fake success
            // in test mode / fail every live payment. Refuse with a saga
            // PaymentFailed so compensation runs visibly instead.
            // (Environment is read directly to avoid changing this handler's
            // generated-wrapper signature; unset defaults to Production,
            // matching ASP.NET Core's own default.)
            if (string.IsNullOrWhiteSpace(command.PaymentMethodId) && IsProductionLikeEnvironment())
            {
                const string noMethodReason = "No payment method supplied for order payment.";

                logger.LogCritical(
                    "Refusing payment for Order {OrderId} in a Production-like environment: no PaymentMethodId supplied. " +
                    "Supply a real payment method token (client-side Stripe tokenization) instead of the test-token fallback.",
                    command.OrderId);

                paymentTransaction.MarkAsFailed(noMethodReason);
                ((IHasDomainEvents)paymentTransaction).ClearDomainEvents();

                return new PaymentFailed(command.OrderId, noMethodReason, "NO_PAYMENT_METHOD");
            }

            // Use the real client-supplied payment method token when available.
            // Fall back to the Stripe test token only for legacy/dev flows where
            // the saga was started without one (e.g. grace-period initiator).
            var paymentMethodToken = string.IsNullOrWhiteSpace(command.PaymentMethodId)
                ? "tok_visa"
                : command.PaymentMethodId;

            if (string.IsNullOrWhiteSpace(command.PaymentMethodId))
            {
                logger.LogWarning(
                    "RequestPaymentCommand for Order {OrderId} carries no PaymentMethodId. " +
                    "Falling back to Stripe test token. Supply a real payment method id in production.",
                    command.OrderId);
            }

            // 2. Initiate payment with provider (returns Pending)
            var paymentRequest = new PaymentRequest(
                OrderId: command.OrderId,
                Amount: command.Amount,
                PaymentMethodToken: paymentMethodToken,
                IdempotencyKey: paymentTransaction.IdempotencyKey!,
                Description: $"Payment for order {command.OrderNumber}");

            var result = await paymentGateway.ProcessPaymentAsync(paymentRequest);

            if (result.IsFailure)
            {
                // Gateway error (network, configuration, etc)
                var errorMessage = result.Error?.Description ?? "Payment gateway error";

                paymentTransaction.MarkAsFailed(errorMessage);
                // The domain event raised above is intentionally discarded: saga
                // continuation uses the returned PaymentFailed integration event.
                ((IHasDomainEvents)paymentTransaction).ClearDomainEvents();
                // Note: No repository.Update() needed — entity is already tracked via AddAsync().
                // Calling Update() would override state from Added to Modified, causing
                // DbUpdateConcurrencyException with xmin concurrency tokens.

                logger.LogError(
                    "Payment gateway error for Order {OrderId}. Error: {Error}",
                    command.OrderId,
                    errorMessage);

                return new PaymentFailed(
                    command.OrderId,
                    errorMessage,
                    result.Error?.Code ?? "GATEWAY_ERROR");
            }

            var paymentResult = result.Value;

            // 3. Handle immediate failures (card declined, etc)
            if (paymentResult.Status == PaymentResultStatus.Failed)
            {
                paymentTransaction.MarkAsFailed(paymentResult.ErrorMessage ?? "Payment declined");
                // Discard the domain event; the returned PaymentFailed drives the saga.
                ((IHasDomainEvents)paymentTransaction).ClearDomainEvents();
                // Note: No repository.Update() needed — entity is already tracked via AddAsync().

                logger.LogWarning(
                    "Payment declined for Order {OrderId}. Reason: {Reason}",
                    command.OrderId,
                    paymentResult.ErrorMessage);

                return new PaymentFailed(
                    command.OrderId,
                    paymentResult.ErrorMessage ?? "Payment declined",
                    "CARD_DECLINED");
            }

            // 4. Store ExternalTransactionId
            paymentTransaction.SetExternalTransactionId(paymentResult.TransactionId);
            // Note: No repository.Update() needed — entity is already tracked via AddAsync().

            logger.LogInformation(
                "Payment initiated for Order {OrderId}. " +
                "PaymentId: {PaymentId}, ExternalTransactionId: {ExternalId}, Status: {Status}. " +
                "Awaiting webhook confirmation.",
                command.OrderId,
                paymentTransaction.Id,
                paymentResult.TransactionId,
                paymentResult.Status);

            // 5. Return PaymentInitiated event (saga waits for webhook)
            // NOTE: Saga will receive PaymentCompletedDomainEvent from webhook later
            return new PaymentInitiated(
                command.OrderId,
                paymentTransaction.Id,
                paymentResult.TransactionId,
                command.Amount);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Payment failed for Order {OrderId}. Error: {Error}",
                command.OrderId,
                ex.Message);
            throw;
        }
    }

    /// <summary>
    ///     Handles refund request from the OrderFulfillmentSaga.
    ///     This is a compensating action when inventory confirmation fails.
    /// </summary>
    public static async Task<object> Handle(
        RefundPaymentCommand command,
        IPaymentGateway paymentGateway,
        ILogger<RefundPaymentCommand> logger)
    {
        logger.LogWarning(
            "Processing refund for Order {OrderId}. TransactionId: {TransactionId}, " +
            "Amount: {Amount}. Reason: {Reason}",
            command.OrderId,
            command.PaymentTransactionId,
            command.Amount,
            command.Reason);

        try
        {
            if (command.Amount is null || command.Amount.Amount <= 0
                || string.IsNullOrWhiteSpace(command.Amount.Currency)
                || string.IsNullOrWhiteSpace(command.PaymentTransactionId))
            {
                logger.LogCritical(
                    "CRITICAL: Refund for Order {OrderId} carries an invalid amount/transaction. Refusing to call the PSP.",
                    command.OrderId);

                return new RefundFailed(command.OrderId, "Invalid refund amount or transaction id.");
            }

            // DDIA duplicate suppression: the saga can emit RefundPaymentCommand
            // for one order more than once across compensation paths, and
            // Wolverine redelivers after unknown success (crash between PSP
            // refund and RefundCompleted). The key is derived from the stable
            // business intent (OrderId), NOT per attempt, so every redelivery
            // of the same intent carries the same key and the PSP dedups it.
            // Format owned by IdempotencyKeys.
            var refundRequest = new RefundRequest(
                OriginalTransactionId: command.PaymentTransactionId,
                Amount: command.Amount,
                Reason: command.Reason ?? "Order compensation",
                IdempotencyKey: IdempotencyKeys.ForOrderRefund(command.OrderId));

            // Process refund through the gateway
            var result = await paymentGateway.ProcessRefundAsync(refundRequest);

            if (result.IsSuccess && result.Value.Success)
            {
                var refundTransactionId = Guid.NewGuid();

                logger.LogInformation(
                    "Refund successful for Order {OrderId}. RefundTransactionId: {RefundTransactionId}",
                    command.OrderId,
                    refundTransactionId);

                return new RefundCompleted(
                    command.OrderId,
                    refundTransactionId,
                    command.Amount);
            }
            else
            {
                // Prefer the gateway's own reason (transport succeeded, refund declined);
                // result.Error is empty in that case and would swallow the "why".
                var errorMessage = result.Value?.ErrorMessage
                    ?? result.Error?.Description
                    ?? "Refund processing failed";
                logger.LogCritical(
                    "CRITICAL: Refund failed for Order {OrderId}. " +
                    "Customer may have been charged without service. Manual intervention required! Reason: {Reason}",
                    command.OrderId,
                    errorMessage);

                return new RefundFailed(command.OrderId, errorMessage);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown/cancellation is NOT a refund outcome: rethrow so Wolverine re-delivers.
            // Converting cancellation into RefundFailed would lie to the saga and trigger
            // wrongful manual-intervention escalation.
            throw;
        }
#pragma warning disable CA1031 // General catch is the saga contract: an unconfirmed refund must surface as RefundFailed so compensation escalates instead of stalling the saga forever
        catch (Exception ex)
        {
            logger.LogCritical(ex,
                "CRITICAL: Refund failed for Order {OrderId}. " +
                "Customer may have been charged without service. Manual intervention required!",
                command.OrderId);

            return new RefundFailed(command.OrderId, ex.Message);
        }
#pragma warning restore CA1031
    }

    private static bool IsProductionLikeEnvironment()
    {
        var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");

        // Unset matches ASP.NET Core's CreateBuilder default (Production).
        return string.IsNullOrWhiteSpace(environment)
            || string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase)
            || string.Equals(environment, "Staging", StringComparison.OrdinalIgnoreCase);
    }
}
