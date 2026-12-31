using Microsoft.EntityFrameworkCore;
using NetCommerce.Catalog.Application.Products.DTOs;
using NetCommerce.Catalog.Application.Products.Mappers;
using NetCommerce.Catalog.Application.Products.Queries;
using NetCommerce.Catalog.Application.Products.Search;
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Catalog.Infrastructure.Persistence;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Results;
using Wolverine.Attributes;

namespace NetCommerce.Catalog.Infrastructure.Handlers;

/// <summary>
///     Wolverine handler for GetProductByIdQuery.
/// </summary>
[WolverineHandler]
[NonTransactional]
public static class GetProductByIdHandler
{
    public static async Task<Result<ProductDto>> HandleAsync(
        GetProductByIdQuery query,
        CatalogDbContext db,
        IProductMapper mapper,
        CancellationToken cancellationToken)
    {
        // Public catalog: unpublished (Draft/Archived) products are indistinguishable
        // from nonexistent (same contract BasketEndpoints applies).
        var product = await db.Products
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == query.ProductId
                && (query.IncludeUnpublished || p.Status == ProductStatus.Published), cancellationToken);

        if (product is null)
            return Result.Failure<ProductDto>(
                Error.NotFound(nameof(Product), query.ProductId));

        return await ProductDetails.ToDtoAsync(product, db, mapper, cancellationToken);
    }
}

/// <summary>
///     Wolverine handler for GetProductBySlugQuery.
/// </summary>
[WolverineHandler]
[NonTransactional]
public static class GetProductBySlugHandler
{
    public static async Task<Result<ProductDto>> HandleAsync(
        GetProductBySlugQuery query,
        CatalogDbContext db,
        IProductMapper mapper,
        CancellationToken cancellationToken)
    {
        var product = await db.Products
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Slug == query.Slug && p.Status == ProductStatus.Published, cancellationToken);

        if (product is null)
            return Result.Failure<ProductDto>(
                Error.NotFound(nameof(Product), query.Slug));

        return await ProductDetails.ToDtoAsync(product, db, mapper, cancellationToken);
    }
}

internal static class ProductDetails
{
    /// <summary>
    ///     The product with its category's name, which is not stored on the product row and which
    ///     the mapper therefore leaves empty.
    /// </summary>
    public static async Task<ProductDto> ToDtoAsync(
        Product product, CatalogDbContext db, IProductMapper mapper, CancellationToken cancellationToken)
    {
        var categoryName = await db.Categories
            .Where(c => c.Id == product.CategoryId)
            .Select(c => c.Name)
            .FirstOrDefaultAsync(cancellationToken);

        return mapper.MapToDto(product) with { CategoryName = categoryName ?? string.Empty };
    }
}

/// <summary>
///     Wolverine handler for SearchProductsQuery.
///     Serves the public catalog listing with optional text/category/price
///     filters and server-side pagination.
/// </summary>
[WolverineHandler]
[NonTransactional]
public static class SearchProductsHandler
{
    public static async Task<Result<PagedResult<ProductListItemDto>>> HandleAsync(
        SearchProductsQuery query,
        CatalogDbContext db,
        IProductMapper mapper,
        CancellationToken cancellationToken)
    {
        var pageNumber = query.PageNumber < 1 ? 1 : query.PageNumber;
        var pageSize = query.PageSize is < 1 or > 100 ? 20 : query.PageSize;

        // Public listing: Published only (see GetProductByIdHandler rationale above).
        var filtered = db.Products.AsNoTracking()
            .Where(p => query.IncludeUnpublished || p.Status == ProductStatus.Published);

        if (query.CategoryId.HasValue)
        {
            var categoryIdsInTree = await WithSubcategoriesAsync(query.CategoryId.Value, db, cancellationToken);
            filtered = filtered.Where(p => categoryIdsInTree.Contains(p.CategoryId));
        }

        if (query.MinPrice.HasValue)
            filtered = filtered.Where(p => p.Price.Amount >= query.MinPrice.Value);

        if (query.MaxPrice.HasValue)
            filtered = filtered.Where(p => p.Price.Amount <= query.MaxPrice.Value);

        var words = SearchWords.Expand(query.SearchTerm);
        var matches = filtered.WhereEveryWordAppears(words);
        var totalCount = await matches.CountAsync(cancellationToken);
        if (totalCount == 0 && words.Count > 0)
        {
            // Nothing contains the words, so the shopper may have mistyped one.
            matches = filtered.WhereEveryWordIsSimilar(words);
            totalCount = await matches.CountAsync(cancellationToken);
        }

        // Guard the skip arithmetic: (page-1)*pageSize overflows int for
        // large page values (page ≈ int.MaxValue via ?page=), producing a
        // negative OFFSET error instead of an empty page.
        var skip = (long)(pageNumber - 1) * pageSize;
        if (skip > int.MaxValue)
        {
            return Result.Success(PagedResult<ProductListItemDto>.Create(
                [], totalCount, pageNumber, pageSize));
        }

        var products = await matches
            .InOrder(query.Sort, query.SearchTerm, words)
            .Skip((int)skip)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var categoryIds = products.Select(p => p.CategoryId).Distinct().ToList();
        var categoryNames = await db.Categories
            .Where(c => categoryIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var items = mapper.MapToListItemDto(products)
            .Select(item => item with { CategoryName = categoryNames.GetValueOrDefault(item.CategoryId, string.Empty) })
            .ToList();

        return Result.Success(PagedResult<ProductListItemDto>.Create(
            items,
            totalCount,
            pageNumber,
            pageSize));
    }

    /// <summary>A category page also lists what is filed under the categories below it.</summary>
    private static async Task<List<Guid>> WithSubcategoriesAsync(
        Guid categoryId, CatalogDbContext db, CancellationToken cancellationToken)
    {
        var parents = await db.Categories
            .Where(c => c.ParentCategoryId != null)
            .Select(c => new { c.Id, c.ParentCategoryId })
            .ToListAsync(cancellationToken);
        var childrenOf = parents.ToLookup(c => c.ParentCategoryId, c => c.Id);

        List<Guid> found = [categoryId];
        for (var at = 0; at < found.Count; at++)
            found.AddRange(childrenOf[found[at]].Except(found).ToList());

        return found;
    }
}

/// <summary>
///     Wolverine handler for <see cref="GetProductOwnerQuery" />.
/// </summary>
[WolverineHandler]
[NonTransactional]
public static class GetProductOwnerHandler
{
    public static async Task<Result<ProductOwner>> HandleAsync(
        GetProductOwnerQuery query,
        CatalogDbContext db,
        CancellationToken cancellationToken)
    {
        var owner = await db.Products
            .AsNoTracking()
            .Where(p => p.Id == query.ProductId)
            .Select(p => new ProductOwner(p.Id, p.VendorId))
            .FirstOrDefaultAsync(cancellationToken);

        return owner is null
            ? Result.Failure<ProductOwner>(Error.NotFound("Product", query.ProductId))
            : owner;
    }
}
