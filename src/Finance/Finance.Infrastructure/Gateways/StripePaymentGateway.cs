#nullable enable
using Microsoft.Extensions.Logging;
using NetCommerce.Domain.Shared;
using NetCommerce.Finance.Domain.Gateways;
using NetCommerce.Kernel.Stripe;
using Stripe;

namespace NetCommerce.Finance.Infrastructure.Gateways;

/// <summary>
///     Stripe Payment Gateway implementation for reconciliation.
///     Fetches payout data and transaction details from Stripe API.
///     Uses shared StripeClientFactory from NetCommerce.Kernel.Stripe.
/// </summary>
/// <remarks>
///     The external ledger is keyed by <b>PaymentIntent id</b> (<c>pi_…</c>) —
///     the identifier our own Payments ledger stores as ExternalTransactionId.
///     The previous implementation listed BalanceTransactions and used their
///     <c>txn_…</c> ids, which can never match a <c>pi_…</c>, so every real
///     charge reconciled as both MissingExternal and a false ghost charge.
///     Charges are listed (with full pagination) and mapped through
///     <see cref="Charge.PaymentIntentId" /> instead.
/// </remarks>
public class StripeReconciliationGateway : IPaymentGateway
{
    private readonly StripeClientFactory _stripeFactory;
    private readonly ILogger<StripeReconciliationGateway> _logger;

    // Safety bound so a Stripe pagination anomaly cannot loop forever;
    // 10,000 pages x 100 charges/day-equivalent is far beyond any real day.
    private const int MaxLedgerPages = 10_000;

    public StripeReconciliationGateway(StripeClientFactory stripeFactory, ILogger<StripeReconciliationGateway> logger)
    {
        _stripeFactory = stripeFactory;
        _logger = logger;
    }

    public async Task<IReadOnlyList<ExternalTransaction>> GetExternalLedgerAsync(
        DateTime date,
        CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation("Fetching Stripe transactions for {Date}", date.ToShortDateString());

            var startOfDay = new DateTimeOffset(date.Date, TimeSpan.Zero);
            var endOfDay = new DateTimeOffset(date.Date.AddDays(1), TimeSpan.Zero);

            var chargeService = _stripeFactory.CreateChargeService();
            var transactions = new List<ExternalTransaction>();
            string? startingAfter = null;

            // Full pagination: a single Limit=100 page silently truncated
            // busier days, turning every later charge into a false
            // MissingExternal and hiding real ghost charges past page 1.
            for (var page = 0; page < MaxLedgerPages; page++)
            {
                var options = new ChargeListOptions
                {
                    Created = new DateRangeOptions
                    {
                        GreaterThanOrEqual = startOfDay.UtcDateTime,
                        LessThan = endOfDay.UtcDateTime
                    },
                    Limit = 100,
                    StartingAfter = startingAfter,
                    Expand = ["data.balance_transaction"]
                };

                var charges = await chargeService.ListAsync(options, cancellationToken: cancellationToken);

                foreach (var charge in charges)
                {
                    // Only successful charges belong in the settlement ledger
                    // (the previous BalanceTransaction Type="charge" filter
                    // had the same effect).
                    if (!string.Equals(charge.Status, "succeeded", StringComparison.OrdinalIgnoreCase))
                        continue;

                    transactions.Add(ToExternalTransaction(charge));
                }

                if (charges.Data.Count == 0 || !charges.HasMore)
                    break;

                startingAfter = charges.Data[^1].Id;
            }

            _logger.LogInformation("Fetched {Count} transactions from Stripe for {Date}", transactions.Count, date.ToShortDateString());
            return transactions;
        }
        catch (StripeException ex) when (ex.IsTransient())
        {
            _logger.LogWarning(ex, "Transient Stripe error fetching ledger for {Date}, retrying...", date);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch external ledger from Stripe for {Date}", date);
            throw;
        }
    }

    public async Task<ExternalTransaction?> GetTransactionDetailsAsync(
        string externalTransactionId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation("Fetching Stripe transaction details for {TransactionId}", externalTransactionId);

            var chargeService = _stripeFactory.CreateChargeService();
            Charge? charge;

            if (externalTransactionId.StartsWith("pi_", StringComparison.Ordinal))
            {
                var paymentIntentService = _stripeFactory.CreatePaymentIntentService();
                var paymentIntent = await paymentIntentService.GetAsync(externalTransactionId, cancellationToken: cancellationToken);

                if (string.IsNullOrEmpty(paymentIntent.LatestChargeId))
                {
                    _logger.LogWarning("PaymentIntent {Id} has no charge yet", externalTransactionId);
                    return null;
                }

                charge = await chargeService.GetAsync(
                    paymentIntent.LatestChargeId,
                    new ChargeGetOptions { Expand = ["balance_transaction"] },
                    cancellationToken: cancellationToken);
            }
            else
            {
                // ch_… charge ids (and legacy callers) resolve directly.
                charge = await chargeService.GetAsync(
                    externalTransactionId,
                    new ChargeGetOptions { Expand = ["balance_transaction"] },
                    cancellationToken: cancellationToken);
            }

            if (charge == null)
            {
                _logger.LogWarning("Transaction {Id} not found in Stripe", externalTransactionId);
                return null;
            }

            return ToExternalTransaction(charge);
        }
        catch (StripeException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            _logger.LogWarning("Transaction {Id} not found in Stripe", externalTransactionId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch transaction details for {TransactionId}", externalTransactionId);
            throw;
        }
    }

    public async Task<string> RefundTransactionAsync(
            string externalTransactionId,
            decimal amount,
            string reason,
            string? idempotencyKey = null,
            CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogCritical(
                "RECONCILIATION REFUND: Processing refund for ghost charge {TransactionId}, Amount: {Amount}, Reason: {Reason}",
                externalTransactionId, amount, reason);

            // The amount is a decimal without a currency; the charge's own
            // currency decides how many minor units it has (JPY has none).
            var details = await GetTransactionDetailsAsync(externalTransactionId, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"Cannot refund {externalTransactionId}: the transaction was not found at Stripe.");
            var currency = details.Currency;

            var refundService = _stripeFactory.CreateRefundService();
            var options = new RefundCreateOptions
            {
                // Ghost-charge ids are PaymentIntent ids in the reconciled
                // ledger; passing one as Charge= made Stripe reject the
                // refund outright. Route by id shape.
                PaymentIntent = externalTransactionId.StartsWith("pi_", StringComparison.Ordinal)
                    ? externalTransactionId
                    : null,
                Charge = externalTransactionId.StartsWith("pi_", StringComparison.Ordinal)
                    ? null
                    : externalTransactionId,
                Amount = CurrencyMinorUnits.ToMinorUnits(amount, currency),
                Reason = RefundReasons.Duplicate, // Ghost charges are duplicates
                Metadata = new Dictionary<string, string>
                {
                    ["reconciliation_reason"] = reason,
                    ["source"] = "netcommerce_reconciliation"
                }
            };

            // Same key => Stripe returns the original refund. Retries of one
            // resolution (admin double-click, Wolverine redelivery after
            // unknown success) cannot double-refund the ghost charge.
            var requestOptions = new RequestOptions();
            if (!string.IsNullOrEmpty(idempotencyKey))
                requestOptions.IdempotencyKey = idempotencyKey;

            var refund = await refundService.CreateAsync(options, requestOptions, cancellationToken);

            _logger.LogInformation(
                "Refund {RefundId} created for ghost charge {TransactionId}",
                refund.Id, externalTransactionId);

            return refund.Id;
        }
        catch (StripeException ex)
        {
            _logger.LogError(ex,
                "Failed to refund transaction {TransactionId}: {Message}", externalTransactionId, ex.GetUserMessage());
            throw;
        }
    }

    private static ExternalTransaction ToExternalTransaction(Charge charge)
    {
        var currency = charge.Currency.ToUpperInvariant();
        var exponent = MinorUnitExponent(currency);
        var divisor = (decimal)Math.Pow(10, exponent);

        // Fee/net come from the expanded balance transaction when present;
        // the gross Amount (what reconciliation compares) never depends on it.
        var balanceTransaction = charge.BalanceTransaction;
        var fee = balanceTransaction?.Fee / divisor ?? 0m;
        var net = balanceTransaction?.Net / divisor ?? charge.Amount / divisor;

        return new ExternalTransaction(
            // The reconciled identity is the PaymentIntent — the same id our
            // Payments ledger stores. Fall back to the charge id only for
            // charges created outside PaymentIntents.
            string.IsNullOrEmpty(charge.PaymentIntentId) ? charge.Id : charge.PaymentIntentId,
            charge.Amount / divisor,
            net,
            fee,
            currency,
            charge.Created,
            charge.Description);
    }

    /// <summary>
    ///     Minor-unit exponent shared with Payments (see <see cref="CurrencyMinorUnits"/>).
    /// </summary>
    private static int MinorUnitExponent(string currency) => CurrencyMinorUnits.Exponent(currency);
}
