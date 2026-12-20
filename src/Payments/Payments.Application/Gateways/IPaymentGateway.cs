#nullable enable
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Kernel.Core.Results;

namespace NetCommerce.Payments.Application.Gateways;

/// <summary>
///     Payment gateway abstraction for multiple providers.
/// </summary>
public interface IPaymentGateway
{
    PaymentProvider Provider { get; }

    /// <summary>
    /// Initiates payment and returns Pending status.
    /// Actual payment confirmation comes via webhook.
    /// </summary>
    Task<Result<PaymentResult>> ProcessPaymentAsync(
        PaymentRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Query current payment status from provider API.
    /// Used by reconciliation job to catch missed/delayed webhooks.
    /// </summary>
    Task<Result<PaymentResult>> GetPaymentStatusAsync(
        string externalTransactionId,
        CancellationToken cancellationToken = default);

    Task<Result<RefundResult>> ProcessRefundAsync(
        RefundRequest request,
        CancellationToken cancellationToken = default);
}

public record PaymentRequest(
    Guid OrderId,
    Money Amount,
    string PaymentMethodToken,
    string IdempotencyKey,
    string? Description = null,
    Dictionary<string, string>? Metadata = null);

public record PaymentResult(
    string TransactionId,
    PaymentResultStatus Status,
    string? ErrorMessage = null,
    string? ErrorCode = null);

/// <param name="IdempotencyKey">
///     Stable business key for this refund intent, derived from
///     <see cref="IdempotencyKeys"/> (e.g. saga refunds use
///     <c>IdempotencyKeys.ForOrderRefund</c>).
///     The PSP deduplicates retries/redeliveries carrying the same key instead of
///     issuing a second refund. Optional for backward compatibility — callers that
///     omit it accept at-most-once-per-attempt semantics and MUST self-dedup.
/// </param>
/// <param name="OriginalTransactionId">
///     The PSP's identifier for the charge being refunded.
/// </param>
/// <param name="Amount">
///     Amount to refund, in the original transaction's currency. Less than the full
///     charge for a partial refund.
/// </param>
/// <param name="Reason">
///     Human-readable justification, retained on the financial record for audit.
/// </param>
public record RefundRequest(
    string OriginalTransactionId,
    Money Amount,
    string Reason,
    string? IdempotencyKey = null);

/// <summary>Outcome of a refund request at the PSP.</summary>
/// <param name="RefundId">The PSP's refund id (Stripe <c>re_…</c>).</param>
/// <param name="Success">True when the PSP accepted the refund (settled or pending).</param>
/// <param name="ErrorMessage">Why the refund was refused, when it was.</param>
/// <param name="IsPending">
///     The PSP accepted the refund but has not settled it yet (Stripe
///     <c>pending</c>, common for some card networks and bank debits). It is
///     not a failure: the money is on its way back and a later
///     <c>refund.failed</c> webhook reports the rare reversal.
/// </param>
public record RefundResult(
    string RefundId,
    bool Success,
    string? ErrorMessage = null,
    bool IsPending = false);

/// <summary>
///     Reason codes the payment flow reports back to the saga.
/// </summary>
public static class PaymentFailureCodes
{
    /// <summary>The issuer requires 3-D Secure and the customer is not present.</summary>
    public const string AuthenticationRequired = "AUTHENTICATION_REQUIRED";

    public const string CardDeclined = "CARD_DECLINED";
}

/// <summary>
///     Prepares a card for the delayed charge the fulfilment saga makes after
///     the grace period. The customer confirms a SetupIntent while still on
///     the checkout page, so 3-D Secure runs then; the later charge is an
///     off-session payment against the saved card.
/// </summary>
public interface IPaymentSetupService
{
    Task<Result<PaymentSetupResult>> CreateSetupAsync(
        Guid customerId,
        string? email,
        CancellationToken cancellationToken = default);
}

/// <summary>A SetupIntent the browser confirms to save the card with 3-D Secure.</summary>
/// <param name="SetupIntentId">Stripe SetupIntent id (<c>seti_…</c>).</param>
/// <param name="ClientSecret">Passed to Stripe.js <c>confirmCardSetup</c>; never logged.</param>
public record PaymentSetupResult(string SetupIntentId, string ClientSecret);

public enum PaymentResultStatus
{
    Succeeded,
    Pending,
    Failed,
    RequiresAction
}

public enum PaymentProvider
{
    Stripe,
    BankOfGeorgia,
    TBC
}
