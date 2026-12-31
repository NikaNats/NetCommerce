#nullable enable
using Microsoft.Extensions.Logging;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Payments.Application.Gateways;
using Polly;
using Stripe;

namespace NetCommerce.Payments.Infrastructure.Gateways;

/// <summary>
///     Creates the SetupIntent the checkout page confirms with Stripe.js
///     (<c>confirmCardSetup</c>). Confirming it runs 3-D Secure while the
///     customer is present and attaches the card to a Stripe customer, which
///     is what lets the saga charge it off-session after the grace period.
/// </summary>
public sealed class StripePaymentSetupService : IPaymentSetupService
{
    private const string CustomerMetadataKey = "netcommerce_customer_id";

    private readonly ILogger<StripePaymentSetupService> _logger;
    private readonly ResiliencePipeline _pipeline;
    private readonly CustomerService _customerService;
    private readonly PaymentMethodService _paymentMethodService;
    private readonly SetupIntentService _setupIntentService;

    public StripePaymentSetupService(
        IStripeClient client,
        ILogger<StripePaymentSetupService> logger,
        ResiliencePipeline pipeline)
    {
        _customerService = new CustomerService(client);
        _paymentMethodService = new PaymentMethodService(client);
        _setupIntentService = new SetupIntentService(client);
        _logger = logger;
        _pipeline = pipeline;
    }

    public async Task<Result<PaymentSetupResult>> CreateSetupAsync(
        Guid customerId,
        string? email,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var stripeCustomerId = await GetOrCreateCustomerAsync(customerId, email, cancellationToken);

            var setupIntent = await _pipeline.ExecuteAsync(
                async ct => await _setupIntentService.CreateAsync(new SetupIntentCreateOptions
                {
                    Customer = stripeCustomerId,
                    Usage = "off_session",
                    // Card only in practice (the storefront uses CardElement);
                    // redirects are impossible for the later off-session charge.
                    AutomaticPaymentMethods = new SetupIntentAutomaticPaymentMethodsOptions
                    {
                        Enabled = true,
                        AllowRedirects = "never"
                    },
                    Metadata = new Dictionary<string, string>
                    {
                        [CustomerMetadataKey] = customerId.ToString()
                    }
                }, cancellationToken: ct),
                cancellationToken);

            return Result.Success(new PaymentSetupResult(setupIntent.Id, setupIntent.ClientSecret));
        }
        // An open circuit or a lost connection is not a StripeException.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Could not create a card setup for customer {CustomerId}", customerId);
            return Result.Failure<PaymentSetupResult>(new Error(
                "Payment.SetupFailed",
                "Card payments are temporarily unavailable. Please try again in a moment.",
                StatusCode: 503));
        }
    }

    public async Task<Result> VerifySavedCardAsync(
        Guid customerId,
        string? paymentMethodId,
        CancellationToken cancellationToken = default)
    {
        var id = paymentMethodId?.Trim();
        if (id is null || !id.StartsWith("pm_", StringComparison.Ordinal))
            return CardNotSaved();

        try
        {
            var card = await _pipeline.ExecuteAsync(
                async ct => await _paymentMethodService.GetAsync(
                    id, new PaymentMethodGetOptions { Expand = ["customer"] }, cancellationToken: ct),
                cancellationToken);

            if (card.Customer?.Metadata?.GetValueOrDefault(CustomerMetadataKey) == customerId.ToString())
                return Result.Success();

            _logger.LogWarning(
                "Customer {CustomerId} tried to order with card {PaymentMethodId}, which they did not save",
                customerId, id);
            return CardNotSaved();
        }
        catch (StripeException ex) when (ex.StripeError?.Code == "resource_missing")
        {
            return CardNotSaved();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Could not check the card of customer {CustomerId}", customerId);
            return Result.Failure(new Error(
                "Payment.CardCheckUnavailable",
                "Card payments are temporarily unavailable. Please try again in a moment.",
                StatusCode: 503));
        }
    }

    /// <summary>The same answer for a missing card and a card of someone else.</summary>
    private static Result CardNotSaved() => Result.Failure(new Error(
        "Payment.CardNotSaved",
        "This card cannot be used. Enter the card again.",
        StatusCode: 422));

    /// <summary>
    ///     One Stripe customer per NetCommerce customer, found by metadata so a
    ///     retried checkout does not create duplicates.
    /// </summary>
    private async Task<string> GetOrCreateCustomerAsync(Guid customerId, string? email, CancellationToken cancellationToken)
    {
        var search = await _pipeline.ExecuteAsync(
            async ct => await _customerService.SearchAsync(new CustomerSearchOptions
            {
                Query = $"metadata['{CustomerMetadataKey}']:'{customerId}'",
                Limit = 1
            }, cancellationToken: ct),
            cancellationToken);

        var existing = search.Data.FirstOrDefault();
        if (existing is not null)
            return existing.Id;

        var created = await _pipeline.ExecuteAsync(
            async ct => await _customerService.CreateAsync(new CustomerCreateOptions
            {
                Email = string.IsNullOrWhiteSpace(email) ? null : email,
                Metadata = new Dictionary<string, string> { [CustomerMetadataKey] = customerId.ToString() }
            }, new RequestOptions { IdempotencyKey = $"customer:{customerId}" }, ct),
            cancellationToken);

        return created.Id;
    }
}
