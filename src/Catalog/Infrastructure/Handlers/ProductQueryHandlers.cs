using Microsoft.EntityFrameworkCore;
using NetCommerce.Catalog.Application.Products.DTOs;
using NetCommerce.Catalog.Application.Products.Mappers;
using NetCommerce.Catalog.Application.Products.Queries;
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

        // CategoryName is not stored on the product row: the mapper leaves it
        // empty and the handler enriches it here, where the DbContext (and the
        // categories table) is available. Without this the detail DTO always
        // carries categoryName:"" and the storefront's category label can never
        // render (proven live: GET /api/v1/products/{id} returned "").
        var categoryName = await db.Categories
            .AsNoTracking()
            .Where(c => c.Id == product.CategoryId)
            .Select(c => c.Name)
            .FirstOrDefaultAsync(cancellationToken);

        return mapper.MapToDto(product) with { CategoryName = categoryName ?? string.Empty };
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

        // Same CategoryName enrichment as GetProductByIdHandler above.
        var categoryName = await db.Categories
            .AsNoTracking()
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

        if (!string.IsNullOrWhiteSpace(query.SearchTerm))
        {
            // PostgreSQL compares case-sensitively: "desk" would not find "Walnut Desk".
#pragma warning disable CA1304, CA1311, CA1862 // Translated to SQL lower(); culture does not apply
            var term = query.SearchTerm.Trim().ToLower();
            filtered = filtered.Where(p =>
                p.Name.ToLower().Contains(term) ||
                p.Description.ToLower().Contains(term) ||
                p.Sku.ToLower().Contains(term));
#pragma warning restore CA1304, CA1311, CA1862
        }

        if (query.CategoryId.HasValue)
            filtered = filtered.Where(p => p.CategoryId == query.CategoryId.Value);

        if (query.MinPrice.HasValue)
            filtered = filtered.Where(p => p.Price.Amount >= query.MinPrice.Value);

        if (query.MaxPrice.HasValue)
            filtered = filtered.Where(p => p.Price.Amount <= query.MaxPrice.Value);

        var totalCount = await filtered.CountAsync(cancellationToken);

        // Guard the skip arithmetic: (page-1)*pageSize overflows int for
        // large page values (page ≈ int.MaxValue via ?page=), producing a
        // negative OFFSET error instead of an empty page.
        var skip = (long)(pageNumber - 1) * pageSize;
        if (skip > int.MaxValue)
        {
            return Result.Success(PagedResult<ProductListItemDto>.Create(
                [], totalCount, pageNumber, pageSize));
        }

        var products = await filtered
            .OrderBy(p => p.Name)
            .ThenBy(p => p.Id)
            .Skip((int)skip)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var items = mapper.MapToListItemDto(products);

        return Result.Success(PagedResult<ProductListItemDto>.Create(
            items,
            totalCount,
            pageNumber,
            pageSize));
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
