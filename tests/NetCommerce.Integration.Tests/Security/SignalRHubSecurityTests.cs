#nullable enable
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using JasperFx;
using JasperFx.CommandLine;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Kernel.Application.Notifications;
using NetCommerce.Kernel.Stripe;
using NetCommerce.Ordering.Domain.Orders;
using NSubstitute;
using Shouldly;
using Wolverine;

namespace NetCommerce.Integration.Tests.Security;

/// <summary>
///     Regression tests for the realtime hub security redesign. The previous
///     mapping used Wolverine's transport hub with NO authorization: anonymous
///     clients could negotiate a connection, receive every order notification
///     (broadcast), and invoke arbitrary Wolverine handlers by sending crafted
///     envelopes (including AdminElevated operations). These tests pin the fix:
///     anonymous negotiate is rejected, hub tokens are required, and delivery is
///     scoped to the ordering customer's group only.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public class SignalRHubSecurityTests : IntegrationTestBase
{
    private const string HubSigningKey = "test-hub-signing-key-0123456789abcdef";

    static SignalRHubSecurityTests()
    {
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Testing");
    }

    public SignalRHubSecurityTests(IntegrationTestFixture fixture) : base(fixture)
    {
        JasperFxEnvironment.AutoStartHost = true;
    }

    private WebApplicationFactory<Program> CreateFactory() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("AutoMigrate", "false");
            builder.UseSetting("RealtimeHub:SigningKey", HubSigningKey);
            builder.UseSetting("ConnectionStrings:CatalogDb", Fixture.PostgresConnectionString);
            builder.UseSetting("ConnectionStrings:InventoryDb", Fixture.PostgresConnectionString);
            builder.UseSetting("ConnectionStrings:OrderingDb", Fixture.PostgresConnectionString);
            builder.UseSetting("ConnectionStrings:PaymentsDb", Fixture.PostgresConnectionString);
            builder.UseSetting("ConnectionStrings:FinanceDb", Fixture.PostgresConnectionString);
            builder.UseSetting("ConnectionStrings:ShippingDb", Fixture.PostgresConnectionString);
            builder.UseSetting("ConnectionStrings:postgres", Fixture.PostgresConnectionString);
            builder.UseSetting("ConnectionStrings:Redis", Fixture.RedisConnectionString);
            builder.ConfigureServices(services =>
            {
                services.Configure<StripeOptions>(options =>
                {
                    options.SecretKey = "sk_test_mock";
                    options.PublishableKey = "pk_test_mock";
                    options.WebhookSecret = "whsec_test_secret";
                });
                services.AddDistributedMemoryCache();
                services.AddScoped<Amazon.S3.IAmazonS3>(_ => Substitute.For<Amazon.S3.IAmazonS3>());
                services.AddScoped<IEmailProvider>(_ => Substitute.For<IEmailProvider>());
                services.AddScoped<ITemplateEngine>(_ => Substitute.For<ITemplateEngine>());
            });
        });

    private static string MintHubToken(Guid subject)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(HubSigningKey));
        var token = new JwtSecurityToken(
            issuer: "netcommerce-bff",
            audience: "netcommerce-realtime",
            claims: [new Claim("sub", subject.ToString("D"))],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    [Fact]
    public async Task AnonymousNegotiate_ShouldBeRejected401()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/messages/negotiate?negotiateVersion=1", new StringContent(string.Empty));

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task OrderStatusChanged_ShouldReachOnlyTheOwningCustomer()
    {
        var customerA = Guid.NewGuid();
        var customerB = Guid.NewGuid();
        var orderId = await SeedOrderForCustomerAsync(customerA);

        await using var factory = CreateFactory();

        var receivedA = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var receivedB = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var connectionA = await ConnectClientAsync(factory, customerA, receivedA);
        await using var connectionB = await ConnectClientAsync(factory, customerB, receivedB);

        var bus = factory.Services.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new OrderStatusChanged(orderId, "Paid", "Payment confirmed (security test)."));

        var payloadA = await receivedA.Task.WaitAsync(TimeSpan.FromSeconds(30));
        payloadA.ShouldContain(orderId.ToString("D"));

        // B must NOT receive A's order notification (per-user group scoping).
        var bCompleted = await Task.WhenAny(receivedB.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        bCompleted.ShouldNotBe(receivedB.Task);
    }

    private async Task<Guid> SeedOrderForCustomerAsync(Guid customerId)
    {
        await using var context = Fixture.CreateOrderingDbContext();
        var shippingAddress = ShippingAddress.Create(
            "Jane Doe", "123 Main St", "New York", "NY", "USA", "10001", "+1-555-1234");
        var order = Order.Create(customerId, shippingAddress, Guid.NewGuid().ToString());
        var priceBreakdown = new PriceBreakdown(
            basePrice: 10m, discountAmount: 0m, taxAmount: 0m, taxRate: 0m,
            taxType: "None", currency: "GEL", quantity: 1);
        order.AddItem(Guid.NewGuid(), "Hub Security Test Product", Money.Create(10m), 1, 1.0m, priceBreakdown);
        context.Orders.Add(order);
        await context.SaveChangesAsync();
        return order.Id;
    }

    private static async Task<HubConnection> ConnectClientAsync(
        WebApplicationFactory<Program> factory,
        Guid subject,
        TaskCompletionSource<string> received)
    {
        var token = MintHubToken(subject);
        // WebApplicationFactory's TestServer is in-memory only (no real socket for
        // WebSockets), so clients use LongPolling over the factory's handler.
        var hubUrl = new Uri(factory.Server.BaseAddress, "api/messages");

        var connection = new HubConnectionBuilder()
            .WithUrl(hubUrl, options =>
            {
                options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        connection.On<string>("ReceiveMessage", json => received.TrySetResult(json));
        await connection.StartAsync();
        return connection;
    }
}
