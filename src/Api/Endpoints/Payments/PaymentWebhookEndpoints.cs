#region

using System.Diagnostics;
using Asp.Versioning.Builder;
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Finance.Domain.Webhooks;
using NetCommerce.Kernel.Stripe;
using Stripe;
using Wolverine;

#endregion

namespace NetCommerce.Api.Endpoints.Payments;

/// <summary>
///     Stripe webhook endpoint for asynchronous payment confirmation.
///     WEBHOOK-FIRST PATTERN (2025 Gold Standard)
///     - ProcessPaymentAsync returns "Pending" (not "Succeeded")
///     - THIS endpoint receives actual payment confirmation from Stripe
///     - Webhook signature verification prevents tampering
///     - Idempotent handling prevents duplicate processing
///     Prevents "Ghost Charge" vulnerability where customer is charged but order is lost.
///     NATIVE AOT MIGRATION (Phase 2):
///     - Converted from MVC Controller to Minimal API
///     - Static handler method avoids closure allocations
///     - Direct dependency injection via parameters (AOT-friendly)
///     - Eliminates Microsoft.AspNetCore.Mvc dependency chain
/// </summary>
public class PaymentWebhookEndpoints : IEndpoint
{
    /// <summary>
    ///     Map webhook endpoint. Does NOT use versioning since Stripe calls a fixed URL.
    /// </summary>
    public static void Map(IEndpointRouteBuilder app, ApiVersionSet versionSet)
    {
        // Webhooks are authenticated via signature, not JWT tokens
        // Antiforgery is disabled because this is machine-to-machine communication
        app.MapPost("/api/webhooks/stripe", HandleStripeWebhook)
            .WithName("StripeWebhook")
            .WithDisplayName("Stripe Payment Webhook")
            .WithDescription("Receives asynchronous payment confirmation from Stripe")
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("Webhook");
            // WithOpenApi() removed — deprecated in .NET 10 (ASPDEPR002).
            // OpenAPI metadata is now generated at startup via AddOpenApi().
    }

    /// <summary>
    ///     Handle Stripe webhook events for payment confirmation.
    ///     Security:
    ///     - Signature verification (prevents tampering)
    ///     - IP whitelisting (TODO: optional hardening)
    ///     - Rate limiting (TODO: prevent DoS)
    ///     Events handled:
    ///     - payment_intent.succeeded → Payment completed successfully
    ///     - payment_intent.payment_failed → Payment declined by bank
    ///     - payment_intent.canceled → Payment canceled by user or system
    ///     Flow:
    ///     1. Verify webhook signature (anti-tamper)
    ///     2. Parse event payload
    ///     3. Dispatch ProcessExternalPaymentConfirmation command
    ///     4. Return 200 OK immediately (Stripe retries on 4xx/5xx)
    ///     Static handler is AOT-friendly:
    ///     - No closure allocations
    ///     - Dependencies injected by Minimal API binder at compile-time
    ///     - Trim-safe (no reflection in user code)
    /// </summary>
    internal static async Task<IResult> HandleStripeWebhook(
        HttpRequest request,
        IMessageBus bus,
        IOptions<StripeOptions> options,
        IWebhookEventStore webhookStore,
        ILogger<PaymentWebhookEndpoints> logger)
    {
        StripeOptions stripeOptions = options.Value;

        // 1. Read the raw body stream for signature verification
        // CRITICAL: Stripe requires the exact raw JSON for signature validation
        string json;
        using (var reader = new StreamReader(request.Body))
        {
            json = await reader.ReadToEndAsync();
        }

        // 2. Get the signature header
        string signatureHeader = request.Headers["Stripe-Signature"].ToString();

        if (string.IsNullOrEmpty(signatureHeader))
        {
            logger.LogWarning("Stripe webhook received without signature header");
            return Results.BadRequest("Missing signature");
        }

        try
        {
            // 3. Verify signature (Anti-Tamper)
            // CRITICAL: Verify signature to prevent tampering
            // If signature invalid, StripeException is thrown
            // Note: Stripe.NET uses some reflection internally (EventUtility.ConstructEvent)
            // We tolerate this library usage because:
            // - It's isolated to webhook verification
            // - The reflection is within the library's control
            // - Alternative would require reimplementing Stripe's security logic
            Event? stripeEvent = EventUtility.ConstructEvent(
                json,
                signatureHeader,
                stripeOptions.WebhookSecret,
                throwOnApiVersionMismatch: false // Allow version tolerance
            );

            logger.LogInformation(
                "Received Stripe webhook: {EventType}, EventId: {EventId}, PaymentIntent: {PaymentIntentId}",
                stripeEvent.Type,
                stripeEvent.Id,
                (stripeEvent.Data.Object as PaymentIntent)?.Id ?? "N/A");

            // ═══════════════════════════════════════════════════════════════════════════
            // 4. IDEMPOTENCY CHECK — Prevent duplicate processing
            // ═══════════════════════════════════════════════════════════════════════════
            // Uses PostgreSQL INSERT ... ON CONFLICT DO NOTHING for atomic claim-or-skip
            var paymentIntentId = (stripeEvent.Data.Object as PaymentIntent)?.Id;
            var claimed = await webhookStore.TryClaimEventAsync(
                stripeEvent.Id,
                stripeEvent.Type,
                paymentIntentId);

            if (!claimed)
            {
                // Event already processed or being processed — return 200 immediately
                logger.LogInformation(
                    "Duplicate webhook event {EventId} detected, skipping processing",
                    stripeEvent.Id);
                return Results.Ok(new WebhookEventResponse("duplicate", stripeEvent.Id));
            }

            try
            {
                // ═══════════════════════════════════════════════════════════════════════════
                // 5. Map Event to Wolverine Command using pattern matching
                // ═══════════════════════════════════════════════════════════════════════════
                object? commandToDispatch = stripeEvent.Type switch
                {
                    // Payment Intent events
                    "payment_intent.succeeded" => CreateSuccessCommand(stripeEvent, logger),
                    "payment_intent.payment_failed" => CreateFailureCommand(stripeEvent, logger),
                    "payment_intent.canceled" => CreateCancellationCommand(stripeEvent, logger),

                    // Refund events (partial or full refunds from Stripe dashboard/API)
                    "charge.refunded" => CreateRefundCommand(stripeEvent, json, logger),
                    "charge.refund.updated" or "refund.updated" or "refund.failed" =>
                        CreateRefundFailedCommand(stripeEvent, logger),

                    // Dispute events (chargebacks — CRITICAL)
                    "charge.dispute.created" => CreateDisputeCreatedCommand(stripeEvent, logger),
                    "charge.dispute.updated" or "charge.dispute.closed" =>
                        CreateDisputeUpdatedCommand(stripeEvent, logger),

                    _ => LogUnhandledEvent(stripeEvent.Type, logger)
                };

                // 6. Dispatch if matched
                if (commandToDispatch != null)
                {
                    // Wolverine Transactional Outbox ensures exactly-once delivery
                    await bus.InvokeAsync(commandToDispatch);
                    logger.LogInformation("Dispatched command for event type: {Type}", stripeEvent.Type);
                }
            }
            catch (Exception ex)
            {
                // Dispatch failed: nothing was committed by the handler, so mark
                // the claim Failed (re-claimable) and let Stripe retry via 500.
                await webhookStore.MarkFailedAsync(stripeEvent.Id, ex.Message);
                throw; // Re-throw to trigger 500 response
            }

            // The handler's transaction has COMMITTED at this point. A failure to
            // record the bookkeeping status must NOT flip the claim to Failed and
            // return 500: that made Stripe retry, the Failed row was re-claimed,
            // and the (already applied) command ran a second time — duplicating
            // non-idempotent side effects such as refund/dispute audit entries.
            // Leaving the row in Processing is safe: the work is durable and a
            // retry inside the stale-claim window is acked as a duplicate.
            try
            {
                await webhookStore.MarkProcessedAsync(stripeEvent.Id);
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Webhook event {EventId} was dispatched and committed, but marking it Processed failed. " +
                    "Acknowledging to Stripe to avoid a duplicate re-dispatch.",
                    stripeEvent.Id);
            }

            return Results.Ok(new WebhookEventResponse("processed", stripeEvent.Id));
        }
        catch (StripeException ex)
        {
            // Signature verification failed or invalid payload
            logger.LogError(ex, "Invalid Stripe webhook signature or payload");
            return Results.BadRequest("Invalid signature or payload");
        }
        catch (Exception ex)
        {
            // CRITICAL: Return 500 to signal Stripe to retry
            // Stripe has exponential backoff (up to 72 hours of retries)
            // Returning 200 on error causes permanent data loss!
            logger.LogError(ex,
                "Error processing Stripe webhook. Returning 500 to trigger Stripe retry. " +
                "Reconciliation job will also catch this. CorrelationId: {CorrelationId}",
                Activity.Current?.Id ?? "N/A");

            // Return 500 to trigger Stripe's retry mechanism
            return Results.Problem(
                title: "Internal processing error",
                detail: "Webhook will be retried by Stripe",
                statusCode: 500,
                type: "https://netcommerce.example.com/errors/webhook-processing"
            );
        }
    }

    // ============================================================================
    // Command Factory Methods (Extract for maintainability)
    // ============================================================================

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
            stripeEvent.Id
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
            stripeEvent.Id
        );
    }

    private static object? LogUnhandledEvent(string eventType, ILogger logger)
    {
        // Log but ignore other event types (no command to dispatch)
        logger.LogDebug("Ignoring Stripe webhook event type: {EventType}", eventType);
        return null;
    }

    // ============================================================================
    // Refund & Dispute Command Factory Methods
    // ============================================================================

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
    ///     Reads data.previous_attributes.amount_refunded from the raw (already
    ///     signature-verified) event JSON. AOT-safe: JsonDocument, no reflection.
    /// </summary>
    /// <summary>
    ///     A refund that Stripe accepted (often as "pending") can still fail
    ///     at the card network. Only the failed transition needs action.
    /// </summary>
    private static ProcessStripeRefundFailed? CreateRefundFailedCommand(Event stripeEvent, ILogger logger)
    {
        if (stripeEvent.Data.Object is not Refund refund
            || !string.Equals(refund.Status, "failed", StringComparison.OrdinalIgnoreCase))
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

    internal static bool TryGetPreviousAmountRefunded(string rawJson, out long previousAmountRefunded)
    {
        previousAmountRefunded = 0;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(rawJson);
            if (doc.RootElement.TryGetProperty("data", out var data)
                && data.TryGetProperty("previous_attributes", out var prev)
                && prev.ValueKind == System.Text.Json.JsonValueKind.Object
                && prev.TryGetProperty("amount_refunded", out var amount)
                && amount.TryGetInt64(out previousAmountRefunded))
            {
                return true;
            }
        }
        catch (System.Text.Json.JsonException)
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

/// <summary>
///     Named response for webhook acknowledgement. Anonymous payloads crash
///     the AOT source-generation serializer (see CreatedResponse).
/// </summary>
public sealed record WebhookEventResponse(string Status, string EventId);
