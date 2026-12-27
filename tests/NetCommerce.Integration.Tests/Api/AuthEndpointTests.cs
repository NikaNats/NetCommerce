#nullable enable
using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetCommerce.Api.Endpoints.Auth;
using NetCommerce.Kernel.Security.Authentication;
using Shouldly;

namespace NetCommerce.Integration.Tests.Api;

/// <summary>The sign-in endpoints themselves, with only Keycloak's answers replaced.</summary>
public sealed class AuthEndpointTests : IDisposable
{
    private const string Secret = "test-secret";

    private readonly Keycloak _keycloak = new();

    public void Dispose() => _keycloak.Dispose();

    [Theory]
    [InlineData("password")]
    [InlineData("Password")]
    [InlineData("urn:ietf:custom:unknown")]
    [InlineData("")]
    public async Task UnsupportedGrant_IsRefused_WithoutACallToKeycloak(string grant)
    {
        Error(await ExchangeAsync(new TokenRequest { GrantType = grant })).ShouldBe((400, "unsupported_grant_type"));
        _keycloak.Calls.ShouldBe(0);
    }

    [Theory]
    [InlineData(null, "verifier", "https://shop.example/callback")]
    [InlineData("code", null, "https://shop.example/callback")]
    [InlineData("code", "verifier", null)]
    public async Task CodeExchange_NeedsCodeVerifierAndRedirect(string? code, string? verifier, string? redirect)
    {
        var request = new TokenRequest
        {
            GrantType = "authorization_code", Code = code, CodeVerifier = verifier, RedirectUri = redirect
        };

        Error(await ExchangeAsync(request)).ShouldBe((400, "invalid_request"));
        _keycloak.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task CodeExchange_ReturnsTheTokens()
    {
        _keycloak.Answer = """{"access_token":"at","refresh_token":"rt","expires_in":300,"token_type":"Bearer"}""";

        var result = await ExchangeAsync(new TokenRequest
        {
            GrantType = "authorization_code", Code = "c", CodeVerifier = "v", RedirectUri = "https://shop.example/callback"
        });

        var tokens = result.ShouldBeOfType<Ok<TokenResponse>>().Value!;
        tokens.AccessToken.ShouldBe("at");
        tokens.RefreshToken.ShouldBe("rt");
        tokens.ExpiresIn.ShouldBe(300);
    }

    /// <summary>This grant uses the server's own credentials, so a stranger must not get it.</summary>
    [Theory]
    [InlineData(null, Secret, 401)]
    [InlineData("wrong", Secret, 401)]
    [InlineData("", "", 500)]
    public async Task ServiceToken_NeedsTheServersSecret(string? given, string configured, int status)
    {
        var result = await ExchangeAsync(
            new TokenRequest { GrantType = "client_credentials", ClientSecret = given }, configured);

        Error(result).Status.ShouldBe(status);
        _keycloak.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Refresh_WithAUsedToken_PassesTheRefusalOn()
    {
        _keycloak.Status = HttpStatusCode.BadRequest;
        _keycloak.Answer = """{"error":"invalid_grant","error_description":"Token is not active"}""";

        var result = await TokenHandlers.RefreshToken(
            new RefreshRequest { RefreshToken = "used" }, Proxy(Secret), NullLogger<AuthEndpoints>.Instance);

        Error(result).ShouldBe((400, "invalid_grant"));
    }

    [Fact]
    public async Task Refresh_Revoke_AndLogout_NeedAToken()
    {
        var log = NullLogger<AuthEndpoints>.Instance;

        Error(await TokenHandlers.RefreshToken(new RefreshRequest { RefreshToken = "" }, Proxy(Secret), log)).Status.ShouldBe(400);
        Error(await TokenHandlers.RevokeToken(new RevokeRequest { Token = "" }, Proxy(Secret), log)).Status.ShouldBe(400);
        Error(await TokenHandlers.Logout(new LogoutRequest { RefreshToken = "" }, Proxy(Secret), log)).Status.ShouldBe(400);
        _keycloak.Calls.ShouldBe(0);
    }

    /// <summary>RFC 7009: the caller cannot do anything about a failed revocation.</summary>
    [Fact]
    public async Task Revoke_AnswersOk_EvenWhenKeycloakIsDown()
    {
        _keycloak.Status = HttpStatusCode.ServiceUnavailable;

        var result = await TokenHandlers.RevokeToken(
            new RevokeRequest { Token = "t" }, Proxy(Secret), NullLogger<AuthEndpoints>.Instance);

        result.ShouldBeOfType<Ok>();
        _keycloak.Calls.ShouldBe(1);
    }

    [Fact]
    public void Session_ComesFromTheToken_WithEachRoleOnce()
    {
        var session = Session(
            new Claim("sub", "u-1"), new Claim("preferred_username", "nino"), new Claim("name", "Nino Buyer"), new Claim("email", "nino@example.com"),
            new Claim(ClaimTypes.Role, "admin"), new Claim("roles", "admin"), new Claim("exp", "1800000000"));

        session.UserId.ShouldBe("u-1");
        session.Username.ShouldBe("nino");
        session.Name.ShouldBe("Nino Buyer");
        session.Email.ShouldBe("nino@example.com");
        session.RealmRoles.ShouldBe(["admin"]);
        session.TokenExpiresAt.ShouldBe(DateTimeOffset.FromUnixTimeSeconds(1800000000).UtcDateTime);
    }

    /// <summary>The access tokens of our Keycloak carry "user_id" and no "sub".</summary>
    [Fact]
    public void Session_WithoutSub_UsesTheMappedUserId() => Session(new Claim("user_id", "u-2")).UserId.ShouldBe("u-2");

    private static SessionInfoResponse Session(params Claim[] claims)
    {
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")) };
        return SessionHandlers.GetSessionInfo(context).ShouldBeOfType<Ok<SessionInfoResponse>>().Value!;
    }

    private Task<IResult> ExchangeAsync(TokenRequest request, string configuredSecret = Secret) =>
        TokenHandlers.ExchangeToken(
            request, Proxy(configuredSecret), Settings(configuredSecret), NullLogger<AuthEndpoints>.Instance);

    private KeycloakTokenProxy Proxy(string secret) => new(
        new HttpClient(_keycloak, disposeHandler: false), Settings(secret), NullLogger<KeycloakTokenProxy>.Instance);

    private static IOptions<ZeroTrustAuthOptions> Settings(string secret) => Options.Create(new ZeroTrustAuthOptions
    {
        Authority = "http://keycloak.test", Realm = "netcommerce", ClientSecret = secret
    });

    private static (int Status, string Code) Error(IResult result)
    {
        var json = result.ShouldBeOfType<JsonHttpResult<AuthErrorResponse>>();
        return (json.StatusCode!.Value, json.Value!.Error);
    }

    private sealed class Keycloak : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Answer { get; set; } = "{}";
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent(Answer, Encoding.UTF8, "application/json")
            });
        }
    }
}
