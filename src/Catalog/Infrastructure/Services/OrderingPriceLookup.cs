#region

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Catalog.Infrastructure.Persistence;
using NetCommerce.Domain.Shared;

#endregion

namespace NetCommerce.Catalog.Infrastructure.Services;

public sealed class OrderingPriceLookup : IPriceLookupService
{
    private readonly IServiceProvider _serviceProvider;

    public OrderingPriceLookup(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public async Task<Dictionary<Guid, PriceSnapshot>> GetPricesAsync(
        IEnumerable<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        Guid[] requestedIds = productIds as Guid[] ?? productIds?.ToArray() ?? Array.Empty<Guid>();

        if (requestedIds.Length == 0)
            return new Dictionary<Guid, PriceSnapshot>();

        CatalogDbContext db = _serviceProvider.GetRequiredService<CatalogDbContext>();

        // The category NAME is part of this contract (Ordering taxes by
        // category via ITaxProvider), so translate it here at the boundary:
        // a null Category silently disables every category tax rule.
        // Left join: a product whose category row is gone still prices.
        //
        // Published-only: this lookup is the sellability gate for checkout.
        // Without the status filter any caller who knew a Draft/Archived
        // product GUID could order it directly, bypassing the storefront
        // (basket CatalogPriceSource and the public catalog queries both
        // enforce Published; checkout must agree). Unpublished products
        // simply do not resolve, surfacing as Product NotFound at order
        // creation exactly as a nonexistent product does.
        return await (from p in db.Products.AsNoTracking()
                      join c in db.Categories.AsNoTracking()
                          on p.CategoryId equals c.Id into categories
                      from c in categories.DefaultIfEmpty()
                      where requestedIds.Contains(p.Id) && p.Status == ProductStatus.Published
                      select new
                      {
                          p.Id,
                          Snapshot = new PriceSnapshot(
                              p.Name,
                              p.Price,
                              p.Sku,
                              p.WeightKg,
                              c != null ? c.Name : null)
                      })
            .ToDictionaryAsync(
                x => x.Id,
                x => x.Snapshot,
                cancellationToken);
    }
}
