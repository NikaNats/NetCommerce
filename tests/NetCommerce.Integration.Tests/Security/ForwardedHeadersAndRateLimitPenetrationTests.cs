#nullable enable

using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Api.Extensions;
using Shouldly;

namespace NetCommerce.Integration.Tests.Security;

[Trait("Category", "SecurityPenetration")]
public sealed class ForwardedHeadersAndRateLimitPenetrationTests
{
    [Fact]
    public void SpoofedForwardedForHeader_FromUntrustedNetwork_MustNotBypassRateLimitPartitioning()
    {
        var services = new ServiceCollection();
        var sp = services.BuildServiceProvider();

        // 1. Simulate an attacker sending multiple requests with randomized X-Forwarded-For headers
        var realAttackerIp = IPAddress.Parse("198.51.100.45"); // Public Internet IP (Untrusted)

        var context1 = new DefaultHttpContext { RequestServices = sp };
        context1.Connection.RemoteIpAddress = realAttackerIp;
        context1.Request.Headers["X-Forwarded-For"] = "203.0.113.199"; // Spoofed IP 1

        var context2 = new DefaultHttpContext { RequestServices = sp };
        context2.Connection.RemoteIpAddress = realAttackerIp;
        context2.Request.Headers["X-Forwarded-For"] = "203.0.113.200"; // Spoofed IP 2

        // 2. Extract partition keys
        var key1 = context1.GetRateLimitPartitionKey();
        var key2 = context2.GetRateLimitPartitionKey();

        // 3. ASSERT: Partition key must bind to the physical RemoteIpAddress, NOT the spoofed header
        key1.ShouldBe($"ip:{realAttackerIp}");
        key2.ShouldBe($"ip:{realAttackerIp}");
        key1.ShouldBe(key2, "Attacker successfully bypassed rate limiting by manipulating X-Forwarded-For!");
    }

    /// <summary>
    ///     The tokens of our Keycloak carry "user_id" and no "sub". Without it every signed-in
    ///     shopper behind one office address shared one limit.
    /// </summary>
    [Theory]
    [InlineData("sub")]
    [InlineData("user_id")]
    public void SignedInUsers_HaveTheirOwnLimit(string claimType)
    {
        KeyOf("first").ShouldNotBe(KeyOf("second"));

        string KeyOf(string user)
        {
            var context = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(claimType, user)], "Bearer"))
            };
            context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.45");
            return context.GetRateLimitPartitionKey();
        }
    }
}
