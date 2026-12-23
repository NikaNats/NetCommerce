#nullable enable
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Kernel.EfCore.Persistence;

namespace NetCommerce.Catalog.Infrastructure.Persistence.Repositories;

/// <summary>
///     Reads products from the database, behind <see cref="CachedProductRepository"/>.
/// </summary>
public sealed class ProductRepository(CatalogDbContext context) : BaseRepository<Product, Guid>(context);
