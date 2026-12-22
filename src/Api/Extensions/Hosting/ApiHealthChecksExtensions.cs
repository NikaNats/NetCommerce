using Microsoft.Extensions.Diagnostics.HealthChecks;
using NetCommerce.Kernel.Security.Authentication;
using NetCommerce.Ordering.Infrastructure.Persistence;

namespace NetCommerce.Api.Extensions.Hosting;

/// <summary>
///     Dependency health checks for the readiness probe.
///     The shared AddDefaultHealthChecks registers only "self", so /health/ready
///     reported healthy with Postgres, Redis and Keycloak all down — while the
///     orchestrator gated traffic on it. Each check below names the dependency
///     it guards; /health/live stays dependency-free by design (see
///     ServiceDefaults MapDefaultEndpoints).
/// </summary>
public static class ApiHealthChecksExtensions
{
    public static IServiceCollection AddApiHealthChecks(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var builder = services.AddHealthChecks()
            // All modules share this database, so one check covers them.
            .AddDbContextCheck<OrderingDbContext>("postgres");

        var redisConnectionString = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConnectionString))
        {
            builder.AddRedis(redisConnectionString, name: "redis");
        }

        services.AddTransient<KeycloakDiscoveryHealthCheck>();
        builder.AddCheck<KeycloakDiscoveryHealthCheck>("keycloak");

        return services;
    }
}

/// <summary>
///     Keycloak OIDC discovery probe.
///     An outage is Degraded, which keeps readiness at 200. Every pod depends on the
///     same Keycloak, so failing readiness would take all of them out of rotation and
///     turn "nobody can log in" into "the shop is down". The catalog and already issued
///     tokens keep working, and requests that need Keycloak still fail closed.
/// </summary>
public sealed class KeycloakDiscoveryHealthCheck : IHealthCheck
{
    // Well below the 6 second readiness probe timeout, or a hanging Keycloak would fail the probe
    // after all.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;

    public KeycloakDiscoveryHealthCheck(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        // Same resolution as ZeroTrustAuthenticationExtensions: Keycloak section
        // first (Aspire/prod convention), Auth section as the direct override.
        // Reading only Auth:Authority would report Degraded in prod while auth
        // itself works fine via Keycloak__AuthServerUrl.
        var keycloakSection = _configuration.GetSection("Keycloak");
        var authSection = _configuration.GetSection(ZeroTrustAuthOptions.SectionName);
        var authority = keycloakSection.GetValue<string>("AuthServerUrl")
            ?? authSection.GetValue<string>(nameof(ZeroTrustAuthOptions.Authority));
        var realm = keycloakSection.GetValue<string>("Realm")
            ?? authSection.GetValue<string>(nameof(ZeroTrustAuthOptions.Realm));
        var realmUrl = string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(realm)
            ? string.Empty
            : $"{authority.TrimEnd('/')}/realms/{realm}";

        if (string.IsNullOrEmpty(realmUrl))
        {
            return HealthCheckResult.Degraded("Keycloak authority/realm is not configured.");
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            using var client = _httpClientFactory.CreateClient();
            client.Timeout = Timeout;
            var response = await client.GetAsync(
                $"{realmUrl}/.well-known/openid-configuration",
                timeout.Token);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Degraded($"Discovery answered {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return HealthCheckResult.Degraded("Keycloak authority unreachable.", ex);
        }
    }
}
