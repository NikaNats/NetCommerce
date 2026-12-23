using Microsoft.AspNetCore.Mvc;
using NetCommerce.Api.Endpoints.Common;
using System.Diagnostics;
using Asp.Versioning.Builder;
using Microsoft.Extensions.Options;
using NetCommerce.Finance.Domain.Webhooks;
using NetCommerce.Kernel.Stripe;
using Stripe;
using Wolverine;

namespace NetCommerce.Api.Endpoints.Payments;

/// <summary>
///     Receives Stripe's payment, refund and dispute notifications. A payment counts as
///     completed only here, never on the response to our own charge request.
/// </summary>
public class PaymentWebhookEndpoints : IEndpoint
{
    // Anyone can call this address, and the body is read before the signature can be checked.
    private const int MaxBodyBytes = 1024 * 1024;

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
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .RequireRateLimiting("Webhook");
    }

    /// <summary>
    ///     Verifies the signature, claims the event so that it runs once, and dispatches it.
    ///     Any processing error returns 500, because Stripe retries only failed deliveries.
    /// </summary>
    internal static async Task<IResult> HandleStripeWebhook(
        HttpRequest request,
        IMessageBus bus,
        IOptions<StripeOptions> options,
        IWebhookEventStore webhookStore,
        ILogger<PaymentWebhookEndpoints> logger)
    {
        // The signature covers the exact raw body.
        using var reader = new StreamReader(request.Body);
        var json = await reader.ReadToEndAsync();

        var signature = request.Headers["Stripe-Signature"].ToString();
        if (string.IsNullOrEmpty(signature))
        {
            logger.LogWarning("Stripe webhook received without signature header");
            return ApiResults.BadRequest("Missing signature");
        }

        try
        {
            // Throws StripeException when the signature is invalid.
            var stripeEvent = EventUtility.ConstructEvent(
                json, signature, options.Value.WebhookSecret, throwOnApiVersionMismatch: false);

            var status = await ProcessOnceAsync(stripeEvent, json, bus, webhookStore, logger);
            return Results.Ok(new WebhookEventResponse(status, stripeEvent.Id));
        }
        catch (StripeException ex)
        {
            logger.LogError(ex, "Invalid Stripe webhook signature or payload");
            return ApiResults.BadRequest("Invalid signature or payload");
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Error processing Stripe webhook. Returning 500 to trigger Stripe retry. " +
                "Reconciliation job will also catch this. CorrelationId: {CorrelationId}",
                Activity.Current?.Id ?? "N/A");

            return Results.Problem(
                title: "Internal processing error",
                detail: "Webhook will be retried by Stripe",
                statusCode: 500
            );
        }
    }

    /// <returns>"processed", or "duplicate" when another delivery already claimed the event.</returns>
    private static async Task<string> ProcessOnceAsync(
        Event stripeEvent,
        string json,
        IMessageBus bus,
        IWebhookEventStore webhookStore,
        ILogger logger)
    {
        var paymentIntentId = (stripeEvent.Data.Object as PaymentIntent)?.Id;

        logger.LogInformation(
            "Received Stripe webhook: {EventType}, EventId: {EventId}, PaymentIntent: {PaymentIntentId}",
            stripeEvent.Type, stripeEvent.Id, paymentIntentId ?? "N/A");

        if (!await webhookStore.TryClaimEventAsync(stripeEvent.Id, stripeEvent.Type, paymentIntentId))
        {
            logger.LogInformation(
                "Duplicate webhook event {EventId} detected, skipping processing", stripeEvent.Id);
            return "duplicate";
        }

        try
        {
            var command = StripeWebhookCommandMapper.Map(stripeEvent, json, logger);
            if (command is not null)
            {
                await bus.InvokeAsync(command);
                logger.LogInformation("Dispatched command for event type: {Type}", stripeEvent.Type);
            }
        }
        catch (Exception ex)
        {
            // Nothing was committed: release the claim so Stripe's retry can run it.
            await webhookStore.MarkFailedAsync(stripeEvent.Id, ex.Message);
            throw;
        }

        // The work is committed from here on. Failing the request over this bookkeeping
        // would make Stripe retry and apply the command twice.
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

        return "processed";
    }
}

/// <summary>
///     Named response for webhook acknowledgement. Anonymous payloads crash
///     the AOT source-generation serializer (see CreatedResponse).
/// </summary>
public sealed record WebhookEventResponse(string Status, string EventId);
