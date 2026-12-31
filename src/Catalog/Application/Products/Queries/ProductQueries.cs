#nullable enable
using NetCommerce.Catalog.Application.Products.DTOs;
using NetCommerce.Kernel.Application;

namespace NetCommerce.Catalog.Application.Products.Queries;

/// <summary>
///     Query to get a product by ID. <c>IncludeUnpublished</c> is for the shop's own staff only.
/// </summary>
public record GetProductByIdQuery(Guid ProductId, bool IncludeUnpublished = false) : IQuery<ProductDto>;

/// <summary>
///     Who owns a product, any status (Draft and Archived included). Used by the
///     write endpoints to stop one vendor from editing another vendor's product.
/// </summary>
public record GetProductOwnerQuery(Guid ProductId) : IQuery<ProductOwner>;

/// <summary>Owner of a product; <c>VendorId</c> null means shop-owned (admin only).</summary>
public sealed record ProductOwner(Guid ProductId, Guid? VendorId);

/// <summary>
///     Query to get a product by slug.
/// </summary>
public record GetProductBySlugQuery(string Slug) : IQuery<ProductDto>;

/// <summary>
///     Query to search products with pagination. <c>IncludeUnpublished</c> is for the
///     shop's own staff only.
/// </summary>
public record SearchProductsQuery(
    string? SearchTerm,
    Guid? CategoryId,
    decimal? MinPrice,
    decimal? MaxPrice,
    int PageNumber = 1,
    int PageSize = 20,
    bool IncludeUnpublished = false,
    ProductSort Sort = ProductSort.Default) : IQuery<PagedResult<ProductListItemDto>>;

/// <summary>Order of a product list. Default: best match for a search, otherwise by name.</summary>
public enum ProductSort
{
    Default,
    Newest,
    PriceAscending,
    PriceDescending
}

