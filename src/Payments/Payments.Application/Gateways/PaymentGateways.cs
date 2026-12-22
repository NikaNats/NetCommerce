using Microsoft.Extensions.Options;
using NetCommerce.Payments.Domain.Transactions;

namespace NetCommerce.Payments.Application.Gateways;

/// <summary>Bound from the <c>Payments</c> configuration section.</summary>
public sealed class PaymentOptions
{
    public const string SectionName = "Payments";

    /// <summary>The provider that takes new payments.</summary>
    public PaymentProvider Provider { get; set; } = PaymentProvider.Stripe;
}

/// <summary>
///     Picks the provider for a payment. Configuration decides who takes new payments; a payment
///     that already exists always goes back to the provider that took it, so switching providers
///     does not strand the refunds of older orders.
/// </summary>
public interface IPaymentGateways
{
    /// <summary>The provider for new payments.</summary>
    IPaymentGateway Active { get; }

    /// <exception cref="InvalidOperationException">No such provider is installed.</exception>
    IPaymentGateway For(PaymentProvider provider);
}

/// <inheritdoc />
public sealed class PaymentGateways(IEnumerable<IPaymentGateway> gateways, IOptions<PaymentOptions> options)
    : IPaymentGateways
{
    private readonly IReadOnlyList<IPaymentGateway> _gateways = [.. gateways];

    public IPaymentGateway Active => For(options.Value.Provider);

    public IPaymentGateway For(PaymentProvider provider) =>
        _gateways.FirstOrDefault(gateway => gateway.Provider == provider)
        ?? throw new InvalidOperationException(
            $"Payment provider {provider} is not installed. Set {PaymentOptions.SectionName}:{nameof(PaymentOptions.Provider)} " +
            $"to one of: {string.Join(", ", _gateways.Select(gateway => gateway.Provider))}.");
}
