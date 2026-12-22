#nullable enable
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NetCommerce.Api.Extensions.Hosting;
using NSubstitute;
using Shouldly;

namespace NetCommerce.Integration.Tests.Infrastructure;

/// <summary>
///     A Keycloak outage reaches every pod at once. If it failed readiness, Kubernetes would take
///     all pods out of rotation and close the whole shop. Degraded keeps /health/ready at 200.
///     Pure unit tests, no containers.
/// </summary>
public sealed class ReadinessPolicyTests
{
    [Fact]
    public async Task KeycloakUnreachable_ShouldOnlyDegradeReadiness() =>
        (await CheckKeycloakAsync(() => throw new HttpRequestException("Connection refused")))
            .ShouldBe(HealthStatus.Degraded);

    [Fact]
    public async Task KeycloakAnswersWithAnError_ShouldOnlyDegradeReadiness() =>
        (await CheckKeycloakAsync(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))
            .ShouldBe(HealthStatus.Degraded);

    [Fact]
    public async Task KeycloakAnswers_ShouldBeHealthy() =>
        (await CheckKeycloakAsync(() => new HttpResponseMessage(HttpStatusCode.OK)))
            .ShouldBe(HealthStatus.Healthy);

    private static async Task<HealthStatus> CheckKeycloakAsync(Func<HttpResponseMessage> answer)
    {
        using var handler = new StubHandler(answer);
        using var client = new HttpClient(handler);
        var clients = Substitute.For<IHttpClientFactory>();
        clients.CreateClient(Arg.Any<string>()).Returns(client);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Keycloak:AuthServerUrl"] = "https://keycloak.test",
                ["Keycloak:Realm"] = "netcommerce"
            })
            .Build();

        var result = await new KeycloakDiscoveryHealthCheck(clients, configuration)
            .CheckHealthAsync(new HealthCheckContext());
        return result.Status;
    }

    private sealed class StubHandler(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer());
    }
}
