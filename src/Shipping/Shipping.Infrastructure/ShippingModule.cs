using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Kernel.Application;
using NetCommerce.Shipping.Application.Adapters;
using NetCommerce.Shipping.Application.Repositories;
using NetCommerce.Shipping.Application.Services;
using NetCommerce.Shipping.Infrastructure.Adapters;
using NetCommerce.Shipping.Infrastructure.Persistence;
using NetCommerce.Shipping.Infrastructure.Persistence.Repositories;
using NetCommerce.Shipping.Infrastructure.Services;
using NetCommerce.Kernel.EfCore;

namespace NetCommerce.Shipping.Infrastructure;

/// <summary>
///     Dependency injection extensions for the Shipping module.
/// </summary>
public static class ShippingModule
{
    /// <summary>
    ///     Registers the Shipping module services.
    /// </summary>
    public static IServiceCollection AddShippingModule(this IServiceCollection services, IConfiguration configuration)
    {
        // Database - pooled strict limits (Shipping low write: 15)
        services.AddPooledKernelDbContext<ShippingDbContext>(configuration, "ShippingDb", maxPoolSize: 15);

        // Repository
        services.AddScoped<IShipmentRepository, ShipmentRepository>();

        // Courier configuration (defaults to MockMode=true for development)
        services.Configure<CourierOptions>(configuration.GetSection(CourierOptions.SectionName));

        // Fail-fast when Production-like environments run mock couriers unacknowledged.
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<CourierOptions>, CourierOptionsValidator>();
        services.AddOptions<CourierOptions>().ValidateOnStart();

        // Courier REST clients (real mode). Resilience (retry, timeout,
        // circuit breaker) comes from the ServiceDefaults HttpClient defaults.
        services.AddHttpClient(DhlApiClient.HttpClientName);
        services.AddHttpClient(FedExApiClient.HttpClientName);
        services.AddSingleton<DhlApiClient>();
        services.AddSingleton<FedExApiClient>();

        // Register courier adapters
        services.AddSingleton<ICourierAdapter, DhlCourierAdapter>();
        services.AddSingleton<ICourierAdapter, FedExCourierAdapter>();

        // Polls couriers so shipments (and orders) reach Delivered.
        services.AddHostedService<NetCommerce.Shipping.Infrastructure.BackgroundJobs.ShipmentTrackingJob>();

        // Register shipping service
        services.AddScoped<IShippingService, ShippingService>();

        // Customer shipping tariff, quoted to Ordering at checkout.
        services.Configure<ShippingRateOptions>(configuration.GetSection(ShippingRateOptions.SectionName));
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<ShippingRateOptions>, ShippingRateOptionsValidator>();
        services.AddOptions<ShippingRateOptions>().ValidateOnStart();
        services.AddScoped<NetCommerce.Domain.Shared.IShippingQuoteService, ShippingQuoteService>();

        return services;
    }
}
