using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Domain.Transactions;
using Wolverine.Attributes;
using Wolverine.Persistence;

namespace NetCommerce.Payments.Application.EventHandlers;

/// <summary>
///     Settles a payment by asking the provider about it. Used when the answer to the charge was
///     lost, when the saga has waited long enough, and for notifications of providers with their
///     own payment page. Safe to repeat: a settled payment only reports its result again.
/// </summary>
[WolverineHandler]
public static class ResolvePaymentOutcomeHandler
{
    /// <summary>
    ///     A payment this young may still be on its way to the provider, so not finding it there
    ///     proves nothing yet.
    /// </summary>
    internal static readonly TimeSpan MinimumAgeForNotFound = TimeSpan.FromMinutes(5);

    // Lightweight: do not hold a database transaction open during the provider call.
    [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]
    public static async Task<object?> Handle(
        ResolvePaymentOutcomeCommand command,
        IPaymentGateways gateways,
        IPaymentTransactionRepository repository,
        ILogger<ResolvePaymentOutcomeCommand> logger,
        CancellationToken cancellationToken)
    {
        var payment = await repository.GetByOrderIdAsync(command.OrderId, cancellationToken);
        if (payment is { Status: PaymentStatus.Completed })
            return new PaymentSucceeded(payment.OrderId, payment.ExternalTransactionId!, payment.Amount);

        if (payment is { IsOpen: false })
            return new PaymentFailed(
                payment.OrderId, payment.FailureReason ?? $"Payment is {payment.Status}.", PaymentFailureCodes.NotTaken);

        var startedAt = payment?.CreatedAt ?? DateTime.UtcNow.AddDays(-1);
        if (payment is null)
        {
            if (!command.GiveUp)
            {
                logger.LogWarning("Order {OrderId} has no payment to settle.", command.OrderId);
                return null;
            }

            // The charge request never finished here, but it may have reached the provider.
            payment = PaymentTransaction.Create(
                command.OrderId,
                command.Amount,
                gateways.Active.Provider,
                IdempotencyKeys.ForRecoveredPayment(command.OrderId));
            await repository.AddAsync(payment, cancellationToken);
        }

        var gateway = gateways.For(payment.Provider);
        var asked = await AskAsync(payment, startedAt, gateway, cancellationToken);
        if (asked.IsFailure)
            return StillUnknown(payment, asked.Error.Description, logger);

        if (asked.Value is not { } answer)
        {
            if (DateTime.UtcNow - startedAt < MinimumAgeForNotFound)
                return StillUnknown(payment, "The provider does not know the payment yet.", logger);

            logger.LogWarning(
                "{Provider} has no payment for Order {OrderId}: the money was not taken.",
                payment.Provider, payment.OrderId);
            return SagaPaymentHandlers.Fail(
                payment, "The payment did not reach the provider.", PaymentFailureCodes.NotTaken);
        }

        if (string.IsNullOrWhiteSpace(payment.ExternalTransactionId))
            payment.SetExternalTransactionId(answer.TransactionId);

        if (answer.Status is PaymentResultStatus.Succeeded or PaymentResultStatus.Authorized
            && answer.Amount is { } taken && taken != payment.Amount)
        {
            logger.LogCritical(
                "CRITICAL: {Provider} reports {Taken} for the payment of Order {OrderId}, expected {Expected}. " +
                "The payment stays open for investigation.",
                payment.Provider, taken, payment.OrderId, payment.Amount);
            return null;
        }

        var final = answer.Status switch
        {
            PaymentResultStatus.Authorized => await gateway.CapturePaymentAsync(
                answer.TransactionId, payment.Amount, IdempotencyKeys.ForCapture(payment.Id), cancellationToken),

            // Closing it at the provider first keeps the buyer from paying for an order we cancel.
            PaymentResultStatus.Pending or PaymentResultStatus.RequiresAction when command.GiveUp =>
                await gateway.VoidPaymentAsync(answer.TransactionId, cancellationToken),

            _ => Result.Success(answer)
        };

        return final.IsFailure
            ? StillUnknown(payment, final.Error.Description, logger)
            : Record(payment, final.Value, logger);
    }

    private static async Task<Result<PaymentResult?>> AskAsync(
        PaymentTransaction payment,
        DateTime startedAt,
        IPaymentGateway gateway,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(payment.ExternalTransactionId))
            return await gateway.FindPaymentAsync(payment.OrderId, startedAt, cancellationToken);

        var status = await gateway.GetPaymentStatusAsync(payment.ExternalTransactionId, cancellationToken);
        return status.IsFailure
            ? Result.Failure<PaymentResult?>(status.Error)
            : Result.Success<PaymentResult?>(status.Value);
    }

    private static object? Record(PaymentTransaction payment, PaymentResult answer, ILogger logger)
    {
        switch (answer.Status)
        {
            case PaymentResultStatus.Succeeded:
                payment.MarkAsCompleted(payment.ExternalTransactionId!);
                SagaPaymentHandlers.DiscardDomainEvents(payment);
                logger.LogInformation(
                    "{Provider} confirmed the payment of Order {OrderId}.", payment.Provider, payment.OrderId);
                return new PaymentSucceeded(payment.OrderId, payment.ExternalTransactionId!, payment.Amount);

            case PaymentResultStatus.Failed:
                return SagaPaymentHandlers.Fail(
                    payment,
                    answer.ErrorMessage ?? "Payment was not completed.",
                    answer.ErrorCode ?? PaymentFailureCodes.NotTaken);

            default:
                logger.LogInformation(
                    "The payment of Order {OrderId} is still open at {Provider} ({Status}).",
                    payment.OrderId, payment.Provider, answer.Status);
                return null;
        }
    }

    private static object? StillUnknown(PaymentTransaction payment, string reason, ILogger logger)
    {
        payment.MarkOutcomeUnknown(reason);

        logger.LogWarning(
            "The outcome of the payment of Order {OrderId} at {Provider} is still unknown: {Reason}",
            payment.OrderId, payment.Provider, reason);
        return null;
    }
}
