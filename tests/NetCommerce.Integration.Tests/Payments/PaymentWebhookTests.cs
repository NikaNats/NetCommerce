#nullable enable
using Amazon.S3;
using JasperFx;
using JasperFx.CommandLine;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetCommerce.Domain.Shared;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Kernel.Application.Notifications;
using NetCommerce.Kernel.Stripe;
using NetCommerce.Payments.Domain.Transactions;
using Npgsql;
using NSubstitute;
using Shouldly;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace NetCommerce.Integration.Tests.Payments;

/// <summary>
///     Integration tests for Stripe webhook endpoint via WebApplicationFactory.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public class PaymentWebhookTests : IntegrationTestBase
{
    private const string WebhookSecret = "whsec_test_secret";
    private readonly HttpClient _client;
    private readonly WebApplicationFactory<Program> _factory;

    static PaymentWebhookTests()
    {
        // Must be set at the process level before WebApplication.CreateBuilder(args) runs
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Testing");
    }

    public PaymentWebhookTests(IntegrationTestFixture fixture) : base(fixture)
    {
        JasperFxEnvironment.AutoStartHost = true;

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("AutoMigrate", "false");

            // Point all connection strings to Testcontainers
            builder.UseSetting("ConnectionStrings:DefaultConnection", fixture.PostgresConnectionString);
            builder.UseSetting("ConnectionStrings:Redis", fixture.RedisConnectionString);

            builder.ConfigureServices(services =>
            {
                // Override Stripe configuration with test values
                services.Configure<StripeOptions>(options =>
                {
                    options.SecretKey = "sk_test_mock";
                    options.PublishableKey = "pk_test_mock";
                    options.WebhookSecret = WebhookSecret;
                });

                services.AddDistributedMemoryCache();

                // Register test doubles for external I/O
                services.AddScoped<IAmazonS3>(_ => Substitute.For<IAmazonS3>());

                services.AddScoped<IEmailProvider>(_ => Substitute.For<IEmailProvider>());
                services.AddScoped<ITemplateEngine>(_ => Substitute.For<ITemplateEngine>());

                var mockTenantContext = Substitute.For<NetCommerce.Kernel.Application.ITenantContext>();
                mockTenantContext.TenantId.Returns("test-tenant");
                mockTenantContext.HasTenant.Returns(true);
                services.AddSingleton(mockTenantContext);

                var mockUserContext = Substitute.For<NetCommerce.Kernel.Application.IUserContext>();
                mockUserContext.UserId.Returns("test-user");
                services.AddSingleton(mockUserContext);
            });
        });

        _client = _factory.CreateClient();
    }

    // CA2213: own what you create — the factory and client are per-test server resources.
    public override async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        await base.DisposeAsync();
    }

    /// <summary>
    ///     Stripe's confirmation must complete the payment and store the message that moves the
    ///     order on, using the real bus on the migrated schema.
    /// </summary>
    [Fact]
    public async Task WebhookEndpoint_ValidSignature_ShouldCompletePaymentAndPublishConfirmation()
    {
        string paymentIntentId = $"pi_{Guid.NewGuid():N}";
        await using (var payments = Fixture.CreatePaymentsDbContext())
        {
            var payment = PaymentTransaction.Create(
                Guid.NewGuid(), Money.Create(100m, "USD"), PaymentProvider.Stripe, $"key-{paymentIntentId}");
            payment.SetExternalTransactionId(paymentIntentId);
            payments.Transactions.Add(payment);
            await payments.SaveChangesAsync();
        }

        string webhookPayload = CreateStripeWebhookPayload("payment_intent.succeeded", paymentIntentId);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/stripe")
        {
            Content = new StringContent(webhookPayload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Stripe-Signature", GenerateStripeSignature(webhookPayload, WebhookSecret));

        HttpResponseMessage response = await _client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        await using var db = Fixture.CreatePaymentsDbContext();
        var completed = await db.Transactions.AsNoTracking().SingleAsync(t => t.ExternalTransactionId == paymentIntentId);
        completed.Status.ShouldBe(PaymentStatus.Completed);

        await using var connection = new NpgsqlConnection(Fixture.PostgresConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM wolverine.wolverine_incoming_envelopes WHERE message_type LIKE '%PaymentSucceeded'";

        // The endpoint answers before the message that follows from the completed payment is stored.
        for (var attempt = 0; attempt < 50 && await command.ExecuteScalarAsync() is 0L; attempt++)
            await Task.Delay(200);

        (await command.ExecuteScalarAsync()).ShouldBe(1L);
    }

    [Fact]
    public async Task WebhookEndpoint_InvalidSignature_ShouldReturn400()
    {
        string paymentIntentId = "pi_test_123456789";
        string webhookPayload = CreateStripeWebhookPayload("payment_intent.succeeded", paymentIntentId);
        string invalidSignature = "t=1234567890,v1=invalid_signature_hash";

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/stripe")
        {
            Content = new StringContent(webhookPayload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Stripe-Signature", invalidSignature);

        HttpResponseMessage response = await _client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task WebhookEndpoint_MissingSignature_ShouldReturn400()
    {
        string paymentIntentId = "pi_test_123456789";
        string webhookPayload = CreateStripeWebhookPayload("payment_intent.succeeded", paymentIntentId);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/stripe")
        {
            Content = new StringContent(webhookPayload, Encoding.UTF8, "application/json")
        };

        HttpResponseMessage response = await _client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    #region Helper Methods

    private string CreateStripeWebhookPayload(string eventType, string paymentIntentId)
    {
        var payload = new
        {
            id = $"evt_{Guid.NewGuid()}",
            @object = "event",
            type = eventType,
            data = new
            {
                @object = new
                {
                    id = paymentIntentId,
                    @object = "payment_intent",
                    amount = 10000,
                    currency = "usd",
                    status = eventType.Contains("succeeded") ? "succeeded" : "failed",
                    last_payment_error = eventType.Contains("failed")
                        ? new { message = "Card declined" }
                        : null
                }
            }
        };

        return JsonSerializer.Serialize(payload);
    }

    private string GenerateStripeSignature(string payload, string secret)
    {
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string signedPayload = $"{timestamp}.{payload}";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(signedPayload));
        string signature = BitConverter.ToString(hash).Replace("-", "").ToLower();

        return $"t={timestamp},v1={signature}";
    }

    #endregion
}
