#nullable enable
using Microsoft.Extensions.Caching.Hybrid;
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Kernel.Application;

namespace NetCommerce.Catalog.Infrastructure.Persistence.Repositories;

/// <summary>
///     Adds HybridCache (L1 + L2, with stampede protection) to product reads by id.
///     <see cref="Handlers.ProductCacheInvalidationHandler"/> evicts a product when it changes.
/// </summary>
public sealed class CachedProductRepository(
    IReadOnlyRepository<Product, Guid> innerRepository,
    HybridCache cache) : IReadOnlyRepository<Product, Guid>
{
    private static readonly HybridCacheEntryOptions EntryOptions = new()
    {
        Expiration = TimeSpan.FromHours(1),
        LocalCacheExpiration = TimeSpan.FromMinutes(5)
    };

    /// <summary>The tag under which every cached copy of a product is evicted.</summary>
    public static string TagOf(Guid productId) => $"product-{productId}";

    public async Task<Product?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        await cache.GetOrCreateAsync(
            $"catalog:product:id:{id}",
            async token => await innerRepository.GetByIdAsync(id, token),
            EntryOptions,
            tags: [TagOf(id)],
            cancellationToken: cancellationToken);
}
