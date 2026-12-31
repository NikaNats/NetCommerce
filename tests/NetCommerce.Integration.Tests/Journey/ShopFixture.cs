#nullable enable
using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using JasperFx.CommandLine;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Api.Extensions;
using NetCommerce.Kernel.Application.Notifications;
using Stripe;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace NetCommerce.Integration.Tests.Journey;

/// <summary>
///     The whole shop as it is deployed on our server: the real <c>Program</c> with every module,
///     PostgreSQL and Redis, parcels shipped by hand. Only three things outside the shop are
///     replaced: Stripe's servers, the mail service and the sign-in service.
/// </summary>
public sealed class ShopFixture : IAsyncLifetime
{
    public const string AlertEmail = "shop@example.com";

    /// <summary>Who hears about money that went wrong outside an order's own steps.</summary>
    public const string FinanceEmail = "finance@example.com";

    /// <summary>The second factor of the recovery endpoints, sent in a header.</summary>
    public const string AdminApiKey = "journey-test-admin-key-0123456789abcdef";

    /// <summary>Ten percent off the goods, on the first order only.</summary>
    public const string WelcomeCoupon = "WELCOME10";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17").Build();
    private readonly RedisContainer _redis = new RedisBuilder("redis:8-alpine").Build();
    private WebApplicationFactory<Program> _factory = null!;

    internal FakeStripe Stripe { get; } = new();
    internal Outbox Mail { get; } = new();
    public IServiceProvider Services => _factory.Services;

    public async ValueTask InitializeAsync()
    {
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Testing");
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Testing");
        JasperFxEnvironment.AutoStartHost = true;

        await Task.WhenAll(_postgres.StartAsync(), _redis.StartAsync());

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:DefaultConnection", _postgres.GetConnectionString());
            builder.UseSetting("ConnectionStrings:Redis", _redis.GetConnectionString());
            builder.UseSetting("Stripe:SecretKey", "sk_test_mock");
            builder.UseSetting("Stripe:PublishableKey", "pk_test_mock");
            builder.UseSetting("Stripe:WebhookSecret", FakeStripe.WebhookSecret);
            builder.UseSetting("Ordering:Alerting:Email", AlertEmail);
            builder.UseSetting("Finance:Alerting:FinanceAlertEmail", FinanceEmail);
            builder.UseSetting($"Ordering:Promotions:Coupons:{WelcomeCoupon}", "0.10");
            builder.UseSetting("Ordering:Promotions:FirstOrderOnlyCoupons:0", WelcomeCoupon);
            builder.UseSetting("Auth:AdminElevated:ApiKey", AdminApiKey);
            builder.UseSetting("Auth:AdminElevated:SecurityMode", "Strict");
            builder.UseSetting("Couriers:ManualShipping", "true");
            builder.UseSetting("Couriers:UseMockMode", "false");
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Error));

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IStripeClient>(new StripeClient(
                    "sk_test_mock",
                    httpClient: new SystemNetHttpClient(
                        new HttpClient(Stripe, disposeHandler: false), maxNetworkRetries: 0)));
                services.AddSingleton<IEmailProvider>(Mail);
                services.AddAuthentication(SignedInAs.Scheme)
                    .AddScheme<AuthenticationSchemeOptions, SignedInAs>(SignedInAs.Scheme, _ => { });
            });
        });

        await _factory.Services.MigrateAllAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
            await _factory.DisposeAsync();
        await _redis.DisposeAsync();
        await _postgres.DisposeAsync();
        Stripe.Dispose();
    }

    /// <summary>A browser of one signed-in person.</summary>
    internal HttpClient SignIn(Guid userId, string role)
    {
        var client = Anonymous();
        client.DefaultRequestHeaders.Add(SignedInAs.UserHeader, userId.ToString());
        client.DefaultRequestHeaders.Add(SignedInAs.RoleHeader, role);
        return client;
    }

    internal HttpClient Anonymous() => _factory.CreateClient();

    /// <summary>Waits for the background steps between two states.</summary>
    internal static async Task<T> EventuallyAsync<T>(
        Func<Task<T>> read, Func<T, bool> isExpected, string expectation, int seconds = 30)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var value = await read();
            if (isExpected(value))
                return value;
            if (DateTime.UtcNow > until)
                throw new TimeoutException($"Expected {expectation}, but after {seconds} s it is: {value}");
            await Task.Delay(100);
        }
    }

    internal sealed class Outbox : IEmailProvider
    {
        private readonly ConcurrentQueue<(string To, string Subject)> _sent = new();

        public IReadOnlyList<string> SubjectsTo(string address) =>
            [.. _sent.Where(m => m.To == address).Select(m => m.Subject)];

        public Task SendEmailAsync(
            string recipient, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            _sent.Enqueue((recipient, subject));
            return Task.CompletedTask;
        }
    }

    private sealed class SignedInAs(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public new const string Scheme = "JourneyTest";
        public const string UserHeader = "X-Test-User";
        public const string RoleHeader = "X-Test-Role";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var user = Request.Headers[UserHeader].ToString();
            if (user.Length == 0)
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
                [
                    // The same shape as the tokens of our Keycloak: no "sub", and its own roles
                    // next to the one of the shop.
                    new Claim("user_id", user),
                    new Claim("email", $"{user}@example.com"),
                    new Claim("name", "Nino Buyer"),
                    new Claim("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()),
                    new Claim(ClaimTypes.Role, "default-roles-netcommerce"),
                    new Claim(ClaimTypes.Role, "offline_access"),
                    new Claim(ClaimTypes.Role, "uma_authorization"),
                    new Claim(ClaimTypes.Role, Request.Headers[RoleHeader].ToString())
                ],
                Scheme);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
        }
    }
}
