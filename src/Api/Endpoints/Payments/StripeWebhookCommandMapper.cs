using System.Text.Json;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using Stripe;

namespace NetCommerce.Api.Endpoints.Payments;

/// <summary>
///     Translates verified Stripe events into the commands our modules handle.
/// </summary>
internal static class StripeWebhookCommandMapper
{
    /// <returns>The command to dispatch, or null when the event needs no action.</returns>
    public static object? Map(Event stripeEvent, string rawJson, ILogger logger) => stripeEvent.Type switch
    {
        "payment_intent.succeeded" => CreateSuccessCommand(stripeEvent, logger),
        "payment_intent.payment_failed" => CreateFailureCommand(stripeEvent, logger),
        "payment_intent.canceled" => CreateCancellationCommand(stripeEvent, logger),

        "charge.refunded" => CreateRefundCommand(stripeEvent, rawJson, logger),
        "charge.refund.updated" or "refund.updated" or "refund.failed" =>
            CreateRefundSettledCommand(stripeEvent, logger),

        "charge.dispute.created" => CreateDisputeCreatedCommand(stripeEvent, logger),
        "charge.dispute.updated" or "charge.dispute.closed" => CreateDisputeUpdatedCommand(stripeEvent, logger),

        _ => LogUnhandledEvent(stripeEvent.Type, logger)
    };

    private static ProcessExternalPaymentConfirmation CreateSuccessCommand(Event stripeEvent, ILogger logger)
    {
        var intent = (PaymentIntent)stripeEvent.Data.Object;

        logger.LogInformation(
            "Payment succeeded for PaymentIntent {PaymentIntentId}, Amount: {Amount} {Currency}",
            intent.Id,
            CurrencyMinorUnits.FromMinorUnits(intent.Amount, intent.Currency),
            intent.Currency.ToUpperInvariant());

        return new ProcessExternalPaymentConfirmation(
            intent.Id,
            "Succeeded",
            stripeEvent.Id,
            OrderId: OrderIdOf(intent),
            // Amount actually received (falls back to the authorized amount):
            // the handler refuses to complete the ledger payment when the
            // captured amount/currency disagrees with what we charged for.
            AmountSubunits: intent.AmountReceived > 0 ? intent.AmountReceived : intent.Amount,
            Currency: intent.Currency.ToUpperInvariant()
        );
    }

    private static ProcessExternalPaymentConfirmation CreateFailureCommand(Event stripeEvent, ILogger logger)
    {
        var intent = (PaymentIntent)stripeEvent.Data.Object;
        string errorMessage = intent.LastPaymentError?.Message ?? "Unknown error";

        logger.LogWarning(
            "Payment failed for PaymentIntent {PaymentIntentId}: {ErrorMessage}",
            intent.Id,
            errorMessage);

        return new ProcessExternalPaymentConfirmation(
            intent.Id,
            "Failed",
            stripeEvent.Id,
            OrderId: OrderIdOf(intent)
        );
    }

    private static ProcessExternalPaymentConfirmation CreateCancellationCommand(Event stripeEvent, ILogger logger)
    {
        var intent = (PaymentIntent)stripeEvent.Data.Object;

        logger.LogInformation(
            "Payment canceled for PaymentIntent {PaymentIntentId}",
            intent.Id);

        return new ProcessExternalPaymentConfirmation(
            intent.Id,
            "Canceled",
            stripeEvent.Id,
            OrderId: OrderIdOf(intent)
        );
    }

    /// <summary>The order our gateway wrote on the payment; null for payments made elsewhere.</summary>
    private static Guid? OrderIdOf(PaymentIntent intent) =>
        intent.Metadata is { } metadata
        && metadata.TryGetValue("order_id", out var value)
        && Guid.TryParse(value, out var orderId)
            ? orderId
            : null;

    private static object? LogUnhandledEvent(string eventType, ILogger logger)
    {
        // Log but ignore other event types (no command to dispatch)
        logger.LogDebug("Ignoring Stripe webhook event type: {EventType}", eventType);
        return null;
    }

    private static ProcessStripeRefundWebhook CreateRefundCommand(Event stripeEvent, string rawJson, ILogger logger)
    {
        var charge = (Charge)stripeEvent.Data.Object;

        // Since Stripe API 2022-11-15 the Charge.refunds list is NOT included in
        // webhook payloads, so charge.Refunds is null here. The old fallback then
        // reported the CUMULATIVE charge.amount_refunded as this event's refund
        // amount (double-counting every partial refund after the first) under the
        // shared RefundId "unknown". The increment is derived from the event's
        // data.previous_attributes.amount_refunded instead.
        var refund = charge.Refunds?.Data?.FirstOrDefault();
        long refundedSubunits = refund?.Amount
                                ?? (TryGetPreviousAmountRefunded(rawJson, out var previous)
                                    ? charge.AmountRefunded - previous
                                    : charge.AmountRefunded);
        if (refundedSubunits < 0) refundedSubunits = 0;

        logger.LogInformation(
            "Refund webhook received: ChargeId={ChargeId}, AmountRefunded={Amount}, TotalRefundedSoFar={Total}",
            charge.Id,
            CurrencyMinorUnits.FromMinorUnits(refundedSubunits, charge.Currency),
            CurrencyMinorUnits.FromMinorUnits(charge.AmountRefunded, charge.Currency));

        return new ProcessStripeRefundWebhook(
            ChargeId: charge.Id,
            // Event id is unique per refund notification; never collapse distinct
            // refunds onto one shared placeholder id.
            RefundId: refund?.Id ?? $"evt:{stripeEvent.Id}",
            AmountRefunded: CurrencyMinorUnits.FromMinorUnits(refundedSubunits, charge.Currency),
            TotalRefundedSoFar: CurrencyMinorUnits.FromMinorUnits(charge.AmountRefunded, charge.Currency),
            Currency: charge.Currency.ToUpperInvariant(),
            StripeEventId: stripeEvent.Id,
            PaymentIntentId: charge.PaymentIntentId,
            Reason: refund?.Reason);
    }

    /// <summary>
    ///     A refund that Stripe accepted (often as "pending") can still fail
    ///     at the card network. Only the two final results need action.
    /// </summary>
    private static object? CreateRefundSettledCommand(Event stripeEvent, ILogger logger)
    {
        if (stripeEvent.Data.Object is not Refund refund)
            return null;

        if (string.Equals(refund.Status, "succeeded", StringComparison.OrdinalIgnoreCase))
            return new ExternalRefundSettled(refund.Id, Succeeded: true, FailureReason: null);

        if (!string.Equals(refund.Status, "failed", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        logger.LogCritical(
            "Refund {RefundId} FAILED at Stripe for PaymentIntent {PaymentIntentId}: {Reason}",
            refund.Id,
            refund.PaymentIntentId,
            refund.FailureReason);

        return new ProcessStripeRefundFailed(
            refund.Id,
            refund.PaymentIntentId,
            CurrencyMinorUnits.FromMinorUnits(refund.Amount, refund.Currency),
            refund.Currency.ToUpperInvariant(),
            refund.FailureReason,
            stripeEvent.Id);
    }

    /// <summary>
    ///     Reads data.previous_attributes.amount_refunded from the raw (already
    ///     signature-verified) event JSON. AOT-safe: JsonDocument, no reflection.
    /// </summary>
    internal static bool TryGetPreviousAmountRefunded(string rawJson, out long previousAmountRefunded)
    {
        previousAmountRefunded = 0;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.TryGetProperty("data", out var data)
                && data.TryGetProperty("previous_attributes", out var prev)
                && prev.ValueKind == JsonValueKind.Object
                && prev.TryGetProperty("amount_refunded", out var amount)
                && amount.TryGetInt64(out previousAmountRefunded))
            {
                return true;
            }
        }
        catch (JsonException)
        {
            // Fall through: caller uses the cumulative amount.
        }

        previousAmountRefunded = 0;
        return false;
    }

    private static ProcessStripeDisputeCreated CreateDisputeCreatedCommand(Event stripeEvent, ILogger logger)
    {
        var dispute = (Dispute)stripeEvent.Data.Object;

        logger.LogCritical(
            "🚨 DISPUTE CREATED: DisputeId={DisputeId}, ChargeId={ChargeId}, Amount={Amount}, Reason={Reason}",
            dispute.Id,
            dispute.ChargeId,
            CurrencyMinorUnits.FromMinorUnits(dispute.Amount, dispute.Currency),
            dispute.Reason);

        return new ProcessStripeDisputeCreated(
            DisputeId: dispute.Id,
            ChargeId: dispute.ChargeId,
            Amount: CurrencyMinorUnits.FromMinorUnits(dispute.Amount, dispute.Currency),
            Currency: dispute.Currency.ToUpperInvariant(),
            Reason: dispute.Reason,
            Status: dispute.Status,
            StripeEventId: stripeEvent.Id,
            EvidenceDueBy: dispute.EvidenceDetails?.DueBy,
            PaymentIntentId: dispute.PaymentIntentId);
    }

    private static ProcessStripeDisputeUpdated CreateDisputeUpdatedCommand(Event stripeEvent, ILogger logger)
    {
        var dispute = (Dispute)stripeEvent.Data.Object;

        logger.LogInformation(
            "Dispute updated: DisputeId={DisputeId}, ChargeId={ChargeId}, Status={Status}",
            dispute.Id,
            dispute.ChargeId,
            dispute.Status);

        return new ProcessStripeDisputeUpdated(
            DisputeId: dispute.Id,
            ChargeId: dispute.ChargeId,
            Status: dispute.Status,
            StripeEventId: stripeEvent.Id,
            PaymentIntentId: dispute.PaymentIntentId);
    }
}
