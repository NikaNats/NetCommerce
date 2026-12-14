using NetCommerce.Kernel.Application;

namespace NetCommerce.Catalog.Domain.Products;

/// <summary>
///     Repository interface for Product aggregate.
/// </summary>
public interface IProductRepository : IRepository<Product, Guid>
{
    Task<Product?> GetBySkuAsync(string sku, CancellationToken cancellationToken = default);
    Task<Product?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Product>> GetByCategoryAsync(Guid categoryId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Product>> SearchAsync(string searchTerm, CancellationToken cancellationToken = default);
    Task<bool> ExistsAsync(string sku, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Resolves a category's display name for read-model projections
    ///     (search documents filter by category name), or null when the
    ///     category row is gone.
    /// </summary>
    Task<string?> GetCategoryNameAsync(Guid categoryId, CancellationToken cancellationToken = default);
}
