#nullable enable
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using JasperFx.CommandLine;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Integration.Tests.Fixtures;
using Shouldly;

namespace NetCommerce.Integration.Tests.Security;

/// <summary>
///     Who shares a rate limit with whom, through the real request pipeline. The whole shop once
///     shared one: every call came from the storefront server, and the limiter ran before the
///     user was known.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class RateLimitPartitioningTests : IntegrationTestBase
{
    private const string Page = "/health/live";
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public RateLimitPartitioningTests(IntegrationTestFixture fixture) : base(fixture)
    {
        JasperFxEnvironment.AutoStartHost = true;
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("AutoMigrate", "false");
            builder.UseSetting("ConnectionStrings:DefaultConnection", fixture.PostgresConnectionString);
            builder.UseSetting("ConnectionStrings:Redis", fixture.RedisConnectionString);
            builder.UseSetting("Stripe:SecretKey", "sk_test_mock");
            builder.UseSetting("Stripe:PublishableKey", "pk_test_mock");
            builder.UseSetting("Stripe:WebhookSecret", "whsec_test_secret");
            builder.ConfigureServices(services =>
                services.AddAuthentication(options => options.DefaultAuthenticateScheme = HeaderUserHandler.Name)
                    .AddScheme<AuthenticationSchemeOptions, HeaderUserHandler>(HeaderUserHandler.Name, _ => { }));
        });
        _client = _factory.CreateClient();
    }

    public override async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        await base.DisposeAsync();
    }

    [Fact]
    public async Task SignInCalls_OfDifferentShoppers_DoNotShareALimit()
    {
        for (var shopper = 1; shopper <= 30; shopper++)
        {
            using var response = await SendAsync(HttpMethod.Post, "/api/v1/auth/token", $"198.51.100.{shopper}");
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"shopper {shopper} was blocked by the others");
        }
    }

    [Fact]
    public async Task SignInCalls_FromOneAddress_AreStillLimited()
    {
        (await IsLimitedAsync(HttpMethod.Post, "/api/v1/auth/token", "203.0.113.7", user: null, calls: 40)).ShouldBeTrue();
    }

    [Fact]
    public async Task SignedInUsers_BehindOneAddress_HaveTheirOwnLimits()
    {
        const string sharedAddress = "203.0.113.50";
        (await IsLimitedAsync(HttpMethod.Get, Page, sharedAddress, "heavy-user", calls: 130)).ShouldBeTrue();

        using var response = await SendAsync(HttpMethod.Get, Page, sharedAddress, "other-user");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task StorefrontServer_ReadingThePublicCatalog_IsNotLimitedLikeOneVisitor()
    {
        for (var i = 0; i < 200; i++)
        {
            using var response = await SendAsync(HttpMethod.Get, Page, "10.0.0.9");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"request {i + 1}");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, string address, string? user = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Forwarded-For", address);
        if (user is not null) request.Headers.Add(HeaderUserHandler.Header, user);
        // An unknown grant answers 400 without a call to Keycloak.
        if (method == HttpMethod.Post) request.Content = JsonContent.Create(new { grant_type = "none" });
        return await _client.SendAsync(request, ct);
    }

    /// <summary>Sends the calls at once: those in the limiter's queue would wait for a minute.</summary>
    private async Task<bool> IsLimitedAsync(HttpMethod method, string path, string address, string? user, int calls)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pending = Enumerable.Range(0, calls)
            .Select(_ => SendAsync(method, path, address, user, cts.Token))
            .ToList();
        var limited = false;
        try
        {
            while (pending.Count > 0 && !limited)
            {
                var done = await Task.WhenAny(pending);
                pending.Remove(done);
                using var response = await done;
                limited = response.StatusCode == HttpStatusCode.TooManyRequests;
                if (limited)
                {
                    // The caller must learn from the answer itself how long to wait.
                    response.Headers.RetryAfter!.Delta!.Value.ShouldBeGreaterThan(TimeSpan.Zero);
                    response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Only queued calls were left.
        }

        await cts.CancelAsync();
        await Task.WhenAll(pending.Select(p => p.ContinueWith(_ => { }, TaskScheduler.Default)));
        return limited;
    }

    private sealed class HeaderUserHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "HeaderUser";
        public const string Header = "X-Test-User";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var user = Request.Headers[Header].ToString();
            if (user.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity([new Claim("sub", user)], Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Name)));
        }
    }
}
