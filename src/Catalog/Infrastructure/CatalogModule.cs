using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Catalog.Application.Categories.Mappers;
using NetCommerce.Catalog.Application.Products.Mappers;
using NetCommerce.Catalog.Application.Products.Queries;
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Catalog.Infrastructure.Caching;
using NetCommerce.Catalog.Infrastructure.Persistence;
using NetCommerce.Catalog.Infrastructure.Persistence.Repositories;
using NetCommerce.Catalog.Infrastructure.Services;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.EfCore;

namespace NetCommerce.Catalog.Infrastructure;

/// <summary>
///     Catalog module registration.
/// </summary>
public static class CatalogModule
{
    public static IServiceCollection AddCatalogModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddPooledKernelDbContext<CatalogDbContext>(configuration, maxPoolSize: 8);

        // Cached product reads for other modules. Read-only on purpose: the basket prices
        // its lines through this, and a basket request must never write to a product.
        services.AddScoped<ProductRepository>();
        services.AddScoped<IReadOnlyRepository<Product, Guid>>(provider =>
            new CachedProductRepository(
                provider.GetRequiredService<ProductRepository>(),
                provider.GetRequiredService<Microsoft.Extensions.Caching.Hybrid.HybridCache>()));

#pragma warning disable EXTEXP0018 // HybridCache serializer API is experimental in this SDK band
        // Product aggregates are not STJ-deserializable by design; serialize via
        // snapshot DTO instead. Without this, every HybridCache read throws
        // NotSupportedException (HybridCache serializes even the L1/stampede path).
        services.AddHybridCache().AddSerializer<Product?>(new ProductCacheSerializer());
#pragma warning restore EXTEXP0018

        // Mappers (DRY/KISS - centralized mapping logic)
        services.AddSingleton<IProductMapper, ProductMapper>();
        services.AddSingleton<ICategoryMapper, CategoryMapper>();

        // Services
        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.SectionName));
        services.AddSingleton<ICdnUrlGenerator, CdnUrlGenerator>();

        services.AddScoped<IPriceLookupService, OrderingPriceLookup>();

        // Note: Wolverine handles transactional outbox automatically via its middleware.
        // No explicit pipeline behaviors needed - transactions are managed by [AutoApplyTransactions] policy.

        return services;
    }
}
