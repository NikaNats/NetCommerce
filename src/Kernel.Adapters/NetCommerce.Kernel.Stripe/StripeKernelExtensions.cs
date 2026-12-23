using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace NetCommerce.Kernel.Stripe;

/// <summary>
///     Extension methods for registering shared Stripe infrastructure.
/// </summary>
public static class StripeKernelExtensions
{
    /// <summary>
    ///     Adds shared Stripe infrastructure to the service collection.
    ///     This configures the StripeClientFactory that can be injected into
    ///     both Payments and Finance modules for consistent Stripe access.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddStripeKernel(this IServiceCollection services, IConfiguration configuration)
    {
        // Bind Stripe options from configuration
        services.Configure<StripeOptions>(configuration.GetSection(StripeOptions.SectionName));

        // Fail-fast on missing/placeholder keys in Production-like environments.
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<StripeOptions>, StripeOptionsValidator>();
        services.AddOptions<StripeOptions>().ValidateOnStart();

        // Register shared StripeClientFactory as singleton (thread-safe, configured once)
        services.AddSingleton<StripeClientFactory>();
        services.AddSingleton(sp => sp.GetRequiredService<StripeClientFactory>().Client);

        return services;
    }
}
