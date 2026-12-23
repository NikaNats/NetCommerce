using Microsoft.Extensions.Caching.Hybrid;
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Catalog.Infrastructure.Persistence.Repositories;
using Wolverine.Attributes;

namespace NetCommerce.Catalog.Infrastructure.Handlers;

/// <summary>
///     Evicts the cached copy of a product (<see cref="CachedProductRepository"/>) when it changes.
/// </summary>
/// <remarks>
///     The cache is derived data. Every event that changes what a product read returns must evict it
///     here, after the change commits (Wolverine's outbox), so that a stale copy lives as long as
///     the outbox delay and not as long as the cache entry. Creation needs no handler: nothing can
///     have cached the product yet.
/// </remarks>
[WolverineHandler]
public static class ProductCacheInvalidationHandler
{
    public static ValueTask Handle(ProductUpdatedDomainEvent @event, HybridCache cache, CancellationToken cancellationToken) =>
        EvictAsync(@event.ProductId, cache, cancellationToken);

    public static ValueTask Handle(ProductPriceChangedDomainEvent @event, HybridCache cache, CancellationToken cancellationToken) =>
        EvictAsync(@event.ProductId, cache, cancellationToken);

    public static ValueTask Handle(ProductImagesChangedDomainEvent @event, HybridCache cache, CancellationToken cancellationToken) =>
        EvictAsync(@event.ProductId, cache, cancellationToken);

    public static ValueTask Handle(ProductPublishedDomainEvent @event, HybridCache cache, CancellationToken cancellationToken) =>
        EvictAsync(@event.ProductId, cache, cancellationToken);

    public static ValueTask Handle(ProductArchivedDomainEvent @event, HybridCache cache, CancellationToken cancellationToken) =>
        EvictAsync(@event.ProductId, cache, cancellationToken);

    private static ValueTask EvictAsync(Guid productId, HybridCache cache, CancellationToken cancellationToken) =>
        cache.RemoveByTagAsync(CachedProductRepository.TagOf(productId), cancellationToken);
}
