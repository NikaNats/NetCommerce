#nullable enable

using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Catalog.Infrastructure.Caching;
using NetCommerce.Catalog.Infrastructure.Handlers;
using NetCommerce.Catalog.Infrastructure.Persistence.Repositories;
using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Application;
using NSubstitute;
using Shouldly;

namespace NetCommerce.Integration.Tests.Catalog;

/// <summary>
///     Every change a product read can show must evict the copy that
///     <see cref="CachedProductRepository"/> keeps, or the basket shows the old one for an hour.
/// </summary>
public class ProductCacheInvalidationHandlerTests
{
    public static TheoryData<string, Func<Product, HybridCache, ValueTask>> Changes => new()
    {
        {
            "details", (product, cache) => ProductCacheInvalidationHandler.Handle(
                new ProductUpdatedDomainEvent(product.Id, "New name", product.Sku, "NEW-SKU", product.Slug, "new-name"), cache, default)
        },
        {
            "price", (product, cache) => ProductCacheInvalidationHandler.Handle(
                new ProductPriceChangedDomainEvent(product.Id, product.Sku, product.Slug, product.Price, Money.Create(10m)), cache, default)
        },
        {
            "images", (product, cache) => ProductCacheInvalidationHandler.Handle(
                new ProductImagesChangedDomainEvent(product.Id), cache, default)
        },
        {
            "published", (product, cache) => ProductCacheInvalidationHandler.Handle(
                new ProductPublishedDomainEvent(product.Id), cache, default)
        },
        {
            "archived", (product, cache) => ProductCacheInvalidationHandler.Handle(
                new ProductArchivedDomainEvent(product.Id), cache, default)
        }
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task Change_ShouldEvictOnlyThatProduct(string change, Func<Product, HybridCache, ValueTask> handle)
    {
        await using var provider = BuildCache();
        var cache = provider.GetRequiredService<HybridCache>();
        var changed = Product.Create("Lamp", "Desk lamp", "LAMP-1", Money.Create(5m), Guid.NewGuid());
        var other = Product.Create("Chair", "Desk chair", "CHAIR-1", Money.Create(50m), Guid.NewGuid());

        var database = Substitute.For<IReadOnlyRepository<Product, Guid>>();
        database.GetByIdAsync(changed.Id, Arg.Any<CancellationToken>()).Returns(changed);
        database.GetByIdAsync(other.Id, Arg.Any<CancellationToken>()).Returns(other);
        var products = new CachedProductRepository(database, cache);

        await products.GetByIdAsync(changed.Id);
        await products.GetByIdAsync(changed.Id);
        await products.GetByIdAsync(other.Id);
        await database.Received(1).GetByIdAsync(changed.Id, Arg.Any<CancellationToken>());

        await handle(changed, cache);

        await products.GetByIdAsync(changed.Id);
        await products.GetByIdAsync(other.Id);
        database.ReceivedCalls().Count(c => Equals(c.GetArguments()[0], changed.Id)).ShouldBe(2, change);
        database.ReceivedCalls().Count(c => Equals(c.GetArguments()[0], other.Id)).ShouldBe(1, change);
    }

    private static ServiceProvider BuildCache()
    {
        var services = new ServiceCollection();
#pragma warning disable EXTEXP0018
        services.AddHybridCache().AddSerializer<Product?>(new ProductCacheSerializer());
#pragma warning restore EXTEXP0018
        services.AddDistributedMemoryCache();
        services.AddLogging();
        return services.BuildServiceProvider();
    }
}
