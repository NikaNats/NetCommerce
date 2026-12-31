#nullable enable
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Payments.Domain.Transactions;

namespace NetCommerce.Payments.Application.Gateways;

/// <summary>
///     The rules every payment provider follows, whether it charges a saved card (Stripe) or sends
///     the buyer to its own page (the Georgian banks).
/// </summary>
/// <remarks>
///     <b>Success and failure.</b> A successful <see cref="Result"/> means that the provider answered,
///     and <see cref="PaymentResult.Status"/> says what it answered, a decline included. A failed
///     <see cref="Result"/> means that there was no usable answer (timeout, dropped connection,
///     server error): the money may or may not have moved. A caller must never treat that as a
///     decline; it has to ask again with <see cref="GetPaymentStatusAsync"/> or
///     <see cref="FindPaymentAsync"/>.
///     <para>
///     <b>Repeats.</b> Two calls with the same idempotency key move money at most once.
///     </para>
/// </remarks>
public interface IPaymentGateway
{
    PaymentProvider Provider { get; }

    /// <summary>
    ///     Starts the payment. The answer is never the final word on success: a provider reports
    ///     <see cref="PaymentResultStatus.Pending"/>, or
    ///     <see cref="PaymentResultStatus.RequiresAction"/> with a <see cref="PaymentResult.RedirectUrl"/>
    ///     when the buyer has to continue on its page. The notification or a status check confirms.
    /// </summary>
    Task<Result<PaymentResult>> ProcessPaymentAsync(
        PaymentRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Takes money that was only blocked on the card (<see cref="PaymentResultStatus.Authorized"/>).</summary>
    Task<Result<PaymentResult>> CapturePaymentAsync(
        string externalTransactionId,
        Money amount,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Closes a payment that is not taken yet and frees the blocked money. When the money was
    ///     taken in the meantime, the answer says so instead: <see cref="PaymentResultStatus.Succeeded"/>.
    /// </summary>
    Task<Result<PaymentResult>> VoidPaymentAsync(
        string externalTransactionId,
        CancellationToken cancellationToken = default);

    /// <summary>What the provider knows about a payment now.</summary>
    Task<Result<PaymentResult>> GetPaymentStatusAsync(
        string externalTransactionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Looks for the payment of an order whose id we never received, because the answer to
    ///     <see cref="ProcessPaymentAsync"/> was lost. A successful result holding null is final:
    ///     the provider has no payment for this order that could still take money.
    /// </summary>
    /// <param name="orderId">The order the payment was started for.</param>
    /// <param name="startedAt">When we first tried to start it (UTC).</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<Result<PaymentResult?>> FindPaymentAsync(
        Guid orderId,
        DateTime startedAt,
        CancellationToken cancellationToken = default);

    Task<Result<RefundResult>> ProcessRefundAsync(
        RefundRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Looks for a refund by the key it was requested with. A successful result holding null
    ///     means that the provider never made it.
    /// </summary>
    Task<Result<RefundResult?>> FindRefundAsync(
        string externalTransactionId,
        string idempotencyKey,
        CancellationToken cancellationToken = default);
}

/// <param name="OrderId">The order being paid.</param>
/// <param name="Amount">Amount to take.</param>
/// <param name="PaymentMethodToken">Saved card to charge. Ignored by providers with their own page.</param>
/// <param name="IdempotencyKey">Same key, same payment, however often the request is repeated.</param>
/// <param name="Description">Shown to the shop in the provider's dashboard.</param>
/// <param name="AuthorizeOnly">Block the money now; <see cref="IPaymentGateway.CapturePaymentAsync"/> takes it later.</param>
/// <param name="ReturnUrl">Where a provider with its own page sends the buyer back to.</param>
public record PaymentRequest(
    Guid OrderId,
    Money Amount,
    string PaymentMethodToken,
    string IdempotencyKey,
    string? Description = null,
    bool AuthorizeOnly = false,
    string? ReturnUrl = null);

/// <param name="TransactionId">The provider's id of the payment.</param>
/// <param name="Status">What the provider answered.</param>
/// <param name="ErrorMessage">Why it was declined, when it was.</param>
/// <param name="ErrorCode">One of <see cref="PaymentFailureCodes"/>, when it was declined.</param>
/// <param name="Amount">Money taken or blocked, when the provider reports it.</param>
/// <param name="RedirectUrl">The provider's page the buyer has to visit to go on.</param>
public record PaymentResult(
    string TransactionId,
    PaymentResultStatus Status,
    string? ErrorMessage = null,
    string? ErrorCode = null,
    Money? Amount = null,
    string? RedirectUrl = null);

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

    /// <summary>The provider confirmed that it has no payment for the order.</summary>
    public const string NotTaken = "PAYMENT_NOT_TAKEN";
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

    /// <summary>
    ///     Succeeds only when this customer saved the card at checkout. An order is charged
    ///     minutes later, so a card that does not exist, or is someone else's, must be found
    ///     before the order holds any stock.
    /// </summary>
    Task<Result> VerifySavedCardAsync(
        Guid customerId,
        string? paymentMethodId,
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
    RequiresAction,

    /// <summary>The money is blocked on the card but not taken.</summary>
    Authorized
}
