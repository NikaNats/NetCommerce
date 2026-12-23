#nullable enable
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Kernel.Stripe;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Domain.Transactions;
using Polly;
using Polly.CircuitBreaker;
using Stripe;

namespace NetCommerce.Payments.Infrastructure.Gateways;

/// <summary>Charges the card the buyer saved at checkout through Stripe.</summary>
public class StripePaymentGateway(
    IStripeClient client,
    ILogger<StripePaymentGateway> logger,
    ResiliencePipeline pipeline) : IPaymentGateway
{
    private const string OrderIdKey = "order_id";
    private const string RefundKey = "refund_key";

    private readonly PaymentIntentService _paymentIntentService = new(client);
    private readonly RefundService _refundService = new(client);
    private readonly PaymentMethodService _paymentMethodService = new(client);

    public PaymentProvider Provider => PaymentProvider.Stripe;

    /// <summary>
    ///     Charges the card but always reports Pending, never success. The payment counts as
    ///     completed only when Stripe's payment_intent.succeeded webhook arrives, so a crash
    ///     right after the charge cannot leave a customer charged for a lost order.
    /// </summary>
    public async Task<Result<PaymentResult>> ProcessPaymentAsync(PaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation(
            "Initiating Stripe payment for Order {OrderId}, Amount: {Amount} {Currency}.",
            request.OrderId, request.Amount.Amount, request.Amount.Currency);

        try
        {
            // A card saved through the checkout SetupIntent is attached to a
            // Stripe customer and already passed 3-D Secure while the customer
            // was on the page. Charge it OFF-SESSION: the issuer then applies
            // the merchant-initiated exemption instead of asking for a second
            // authentication nobody is present to give.
            var customerId = await ResolveCustomerAsync(request.PaymentMethodToken, cancellationToken);
            var offSession = !string.IsNullOrEmpty(customerId);

            var createOptions = BuildPaymentIntentOptions(request, customerId, offSession);

            var paymentIntent = await pipeline.ExecuteAsync(
                async ct => await _paymentIntentService.CreateAsync(
                    createOptions, WithIdempotencyKey(request.IdempotencyKey), ct),
                cancellationToken);

            logger.LogInformation(
                "Stripe PaymentIntent {PaymentIntentId} created with status {Status} (off-session: {OffSession}).",
                paymentIntent.Id, paymentIntent.Status, offSession);

            // Nobody is on the page to complete a 3-D Secure challenge, so an
            // intent waiting for one would only time out 30 minutes later with
            // stock held. Cancel it and fail now with a reason the customer
            // can act on (place the order again and pass the card check).
            if (paymentIntent.Status == "requires_action")
            {
                await CancelIntentQuietlyAsync(paymentIntent.Id, cancellationToken);
                return Result.Success(new PaymentResult(
                    paymentIntent.Id,
                    PaymentResultStatus.Failed,
                    "Your bank asked to confirm this payment. Please place the order again and complete the card check.",
                    PaymentFailureCodes.AuthenticationRequired));
            }

            // Pending even when Stripe says "succeeded": only the webhook confirms money.
            return Result.Success(new PaymentResult(
                paymentIntent.Id,
                paymentIntent.Status == "requires_capture"
                    ? PaymentResultStatus.Authorized
                    : PaymentResultStatus.Pending));
        }
        catch (StripeException ex) when (ex.IsFinalAnswer())
        {
            var code = ex.StripeError?.Code == StripeErrorCodes.AuthenticationRequired
                ? PaymentFailureCodes.AuthenticationRequired
                : ex.IsCardDeclined() ? PaymentFailureCodes.CardDeclined : null;

            // A refused card is everyday business; anything else is a fault in our request or setup.
            logger.Log(
                code is null ? LogLevel.Error : LogLevel.Information,
                ex,
                "Stripe refused the payment for Order {OrderId}: {Message}", request.OrderId, ex.Message);

            return Result.Success(new PaymentResult(
                ex.StripeError?.PaymentIntent?.Id ?? string.Empty,
                PaymentResultStatus.Failed,
                code is null ? ex.Message : ex.GetUserMessage(),
                code));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return NoAnswer<PaymentResult>(ex, "Payment", $"payment of order {request.OrderId}");
        }
    }

    public async Task<Result<PaymentResult>> CapturePaymentAsync(
        string externalTransactionId,
        Money amount,
        string idempotencyKey,
        CancellationToken cancellationToken = default) =>
        await ChangeOrReadAsync(
            externalTransactionId,
            ct => _paymentIntentService.CaptureAsync(
                externalTransactionId,
                new PaymentIntentCaptureOptions { AmountToCapture = amount.ToSubunits() },
                WithIdempotencyKey(idempotencyKey),
                ct),
            cancellationToken);

    public async Task<Result<PaymentResult>> VoidPaymentAsync(
        string externalTransactionId,
        CancellationToken cancellationToken = default)
    {
        var result = await ChangeOrReadAsync(
            externalTransactionId,
            ct => _paymentIntentService.CancelAsync(externalTransactionId, cancellationToken: ct),
            cancellationToken);

        // Stripe does not cancel a payment that a bank is processing. It is not closed then.
        return result.IsSuccess && result.Value.Status is not (PaymentResultStatus.Failed or PaymentResultStatus.Succeeded)
            ? Result.Failure<PaymentResult>(Error.Failure(
                "Payment.StillOpen", $"Stripe cannot cancel the payment yet: it is {result.Value.Status}."))
            : result;
    }

    /// <summary>
    /// Query current payment status from Stripe API.
    /// Used by PaymentReconciliationJob to catch missed/delayed webhooks.
    /// </summary>
    public async Task<Result<PaymentResult>> GetPaymentStatusAsync(
        string externalTransactionId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var paymentIntent = await pipeline.ExecuteAsync(
                async ct => await _paymentIntentService.GetAsync(externalTransactionId, cancellationToken: ct),
                cancellationToken);

            logger.LogInformation(
                "Stripe PaymentIntent {PaymentIntentId} has status {Status}",
                paymentIntent.Id, paymentIntent.Status);

            return Result.Success(ToResult(paymentIntent));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return NoAnswer<PaymentResult>(ex, "Payment", $"status of {externalTransactionId}");
        }
    }

    /// <summary>
    ///     Lists the payments made since the first attempt and matches the order written on them. The
    ///     list is used instead of Stripe's search because the search index runs behind.
    /// </summary>
    public async Task<Result<PaymentResult?>> FindPaymentAsync(
        Guid orderId,
        DateTime startedAt,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var found = new List<PaymentResult>();
            var options = new PaymentIntentListOptions
            {
                Limit = 100,
                Created = new DateRangeOptions
                {
                    // Our clock and Stripe's can differ a little.
                    GreaterThanOrEqual = startedAt.AddMinutes(-5)
                }
            };

            StripeList<PaymentIntent> page;
            do
            {
                page = await pipeline.ExecuteAsync(
                    async ct => await _paymentIntentService.ListAsync(options, cancellationToken: ct),
                    cancellationToken);
                found.AddRange(page.Data
                    .Where(intent => intent.Metadata.GetValueOrDefault(OrderIdKey) == orderId.ToString())
                    .Select(ToResult));
                options.StartingAfter = page.Data.LastOrDefault()?.Id;
            } while (page.HasMore && options.StartingAfter is not null);

            // Taken money matters more than an attempt that is still open, and that more than a failed one.
            return Result.Success(
                found.Find(p => p.Status == PaymentResultStatus.Succeeded)
                ?? found.Find(p => p.Status != PaymentResultStatus.Failed)
                ?? found.FirstOrDefault());
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return NoAnswer<PaymentResult?>(ex, "Payment", $"search for the payment of order {orderId}");
        }
    }

    public async Task<Result<RefundResult>> ProcessRefundAsync(RefundRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation(
                "Processing Stripe refund for Transaction {TransactionId}, Amount: {Amount}",
                request.OriginalTransactionId, request.Amount.Amount);

            var refundOptions = new RefundCreateOptions
            {
                PaymentIntent = request.OriginalTransactionId,
                Amount = request.Amount.ToSubunits(),
                Reason = MapRefundReason(request.Reason),
                Metadata = request.IdempotencyKey is null
                    ? null
                    : new Dictionary<string, string> { [RefundKey] = request.IdempotencyKey }
            };

            var refund = await pipeline.ExecuteAsync(
                async ct => await _refundService.CreateAsync(
                    refundOptions, WithIdempotencyKey(request.IdempotencyKey), ct),
                cancellationToken);

            logger.LogInformation(
                "Stripe refund {RefundId} completed with status {Status}",
                refund.Id, refund.Status);

            return Result.Success(ToResult(refund));
        }
        catch (StripeException ex) when (ex.IsFinalAnswer())
        {
            logger.LogError(ex, "Stripe refund failed for Transaction {TransactionId}: {Message}",
                request.OriginalTransactionId, ex.Message);
            return Result.Success(new RefundResult(string.Empty, false, ex.Message));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return NoAnswer<RefundResult>(ex, "Refund", $"refund of {request.OriginalTransactionId}");
        }
    }

    public async Task<Result<RefundResult?>> FindRefundAsync(
        string externalTransactionId,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // One page is enough: it holds more refunds than one payment can sensibly have.
            var refunds = await pipeline.ExecuteAsync(
                async ct => await _refundService.ListAsync(
                    new RefundListOptions { PaymentIntent = externalTransactionId, Limit = 100 },
                    cancellationToken: ct),
                cancellationToken);

            var refund = refunds.Data.Find(r => r.Metadata.GetValueOrDefault(RefundKey) == idempotencyKey);
            return Result.Success(refund is null ? null : ToResult(refund));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return NoAnswer<RefundResult?>(ex, "Refund", $"search for a refund of {externalTransactionId}");
        }
    }

    /// <summary>
    ///     Changes a payment. When Stripe refuses because the payment has already moved on, its real
    ///     status is the answer.
    /// </summary>
    private async Task<Result<PaymentResult>> ChangeOrReadAsync(
        string paymentIntentId,
        Func<CancellationToken, Task<PaymentIntent>> change,
        CancellationToken cancellationToken)
    {
        try
        {
            return Result.Success(ToResult(await pipeline.ExecuteAsync(
                async ct => await change(ct), cancellationToken)));
        }
        catch (StripeException ex) when (ex.IsFinalAnswer())
        {
            logger.LogWarning(
                "Stripe refused to change {PaymentIntentId} ({Message}); reading its status instead.",
                paymentIntentId, ex.Message);
            return await GetPaymentStatusAsync(paymentIntentId, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return NoAnswer<PaymentResult>(ex, "Payment", $"change of {paymentIntentId}");
        }
    }

    /// <summary>
    ///     Timeouts, dropped connections and server errors: Stripe may have done the work anyway,
    ///     so this is reported as a missing answer and never as a refusal.
    /// </summary>
    private Result<T> NoAnswer<T>(Exception exception, string area, string subject)
    {
        if (exception is BrokenCircuitException)
        {
            logger.LogWarning("Stripe circuit breaker is OPEN. Not asking about the {Subject}.", subject);
            return Result.Failure<T>(Error.Failure(
                $"{area}.CircuitOpen", $"{area} service is temporarily unavailable."));
        }

        logger.LogError(exception, "Stripe gave no usable answer for the {Subject}", subject);
        return Result.Failure<T>(Error.Failure($"{area}.NoAnswer", exception.Message));
    }

    private static PaymentResult ToResult(PaymentIntent intent)
    {
        var status = MapStripeStatus(intent.Status);
        long? moved = status switch
        {
            PaymentResultStatus.Succeeded => intent.AmountReceived,
            PaymentResultStatus.Authorized => intent.AmountCapturable,
            _ => null
        };

        return new PaymentResult(
            intent.Id,
            status,
            status == PaymentResultStatus.Failed ? intent.LastPaymentError?.Message : null,
            Amount: moved is { } subunits
                ? Money.Create(CurrencyMinorUnits.FromMinorUnits(subunits, intent.Currency), intent.Currency)
                : null);
    }

    /// <remarks>
    ///     "pending" is an accepted refund that the network settles later. requires_action, failed
    ///     and canceled are real failures.
    /// </remarks>
    private static RefundResult ToResult(Refund refund)
    {
        var pending = refund.Status == "pending";
        var success = refund.Status == "succeeded" || pending;
        return new RefundResult(
            refund.Id,
            success,
            success ? null : (refund.FailureReason ?? $"Refund status: {refund.Status}"),
            IsPending: pending);
    }

    private static PaymentIntentCreateOptions BuildPaymentIntentOptions(
        PaymentRequest request, string? customerId, bool offSession) => new()
    {
        Amount = request.Amount.ToSubunits(), // minor units for the currency (JPY has none)
        Currency = request.Amount.Currency.ToLowerInvariant(),
        PaymentMethod = request.PaymentMethodToken,
        Customer = customerId,
        Confirm = true, // Attempt immediate charge
        CaptureMethod = request.AuthorizeOnly ? "manual" : "automatic",
        OffSession = offSession ? true : null,
        // No redirect is possible here, on or off session. A card that asks for
        // 3-D Secure ends in requires_action, which the caller reports as a failure.
        AutomaticPaymentMethods = new PaymentIntentAutomaticPaymentMethodsOptions
        {
            Enabled = true,
            AllowRedirects = "never"
        },
        Metadata = new Dictionary<string, string>
        {
            [OrderIdKey] = request.OrderId.ToString(),
            ["idempotency_key"] = request.IdempotencyKey ?? ""
        }
    };

    /// <summary>
    ///     With the same key Stripe returns the original charge or refund instead of creating
    ///     a second one, so retries and redeliveries are safe.
    /// </summary>
    private static RequestOptions WithIdempotencyKey(string? idempotencyKey) =>
        string.IsNullOrEmpty(idempotencyKey)
            ? new RequestOptions()
            : new RequestOptions { IdempotencyKey = idempotencyKey };

    /// <summary>
    ///     The Stripe customer a payment method is attached to (set by the
    ///     checkout SetupIntent), or null for an unattached legacy method.
    /// </summary>
    private async Task<string?> ResolveCustomerAsync(string paymentMethodId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(paymentMethodId)
            || !paymentMethodId.StartsWith("pm_", StringComparison.Ordinal))
            return null;

        var paymentMethod = await pipeline.ExecuteAsync(
            async ct => await _paymentMethodService.GetAsync(paymentMethodId, cancellationToken: ct),
            cancellationToken);

        return paymentMethod.CustomerId;
    }

    private async Task CancelIntentQuietlyAsync(string paymentIntentId, CancellationToken cancellationToken)
    {
        try
        {
            await _paymentIntentService.CancelAsync(paymentIntentId, cancellationToken: cancellationToken);
        }
        catch (StripeException ex)
        {
            // The intent expires on its own; a failed cancel only delays that.
            logger.LogWarning(ex, "Could not cancel PaymentIntent {PaymentIntentId} awaiting authentication.", paymentIntentId);
        }
    }

    private static PaymentResultStatus MapStripeStatus(string stripeStatus)
    {
        return stripeStatus switch
        {
            "succeeded" => PaymentResultStatus.Succeeded,
            "processing" => PaymentResultStatus.Pending,
            "requires_action" => PaymentResultStatus.RequiresAction,
            "requires_payment_method" => PaymentResultStatus.Failed,
            "canceled" => PaymentResultStatus.Failed,
            "requires_capture" => PaymentResultStatus.Authorized,
            _ => PaymentResultStatus.Pending
        };
    }

    private static string MapRefundReason(string? reason)
    {
        return reason?.ToLowerInvariant() switch
        {
            "duplicate" => "duplicate",
            "fraudulent" => "fraudulent",
            _ => "requested_by_customer"
        };
    }
}
