#nullable enable

using Asp.Versioning;
using Asp.Versioning.Builder; // Required for ApiVersionSet
using Microsoft.AspNetCore.Mvc;
using NetCommerce.Api.Endpoints.Common;
using NetCommerce.Kernel.AspNetCore;
using NetCommerce.Catalog.Application.Products.Commands;
using NetCommerce.Catalog.Application.Products.DTOs;
using NetCommerce.Catalog.Application.Products.Queries;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Api.Extensions;
using Wolverine;

namespace NetCommerce.Api.Endpoints.Catalog;

/// <summary>
///     RESTful endpoints for Product resources.
/// </summary>
public class ProductEndpoints : IEndpointGroup
{
    private const int MaxPageSize = 100;
    private const int DefaultPageSize = 20;

    public void MapEndpoints(IEndpointRouteBuilder app, ApiVersionSet versionSet)
    {
        var group = app.MapGroup("/api/v{version:apiVersion}/products")
            .WithApiVersionSet(versionSet) // <--- THIS IS CRITICAL
            .HasApiVersion(1.0)            // Specify which versions this group supports
            .WithTags("Products")
            .WithDescription("Manage product catalog resources");

        // GET /api/v{version:apiVersion}/products/{id} - Retrieve a single product
        group.MapGet("/{id:guid}", GetById)
            .WithName("GetProductById")
            .WithSummary("Get a product by its ID")
            .WithDescription("Retrieves a single product resource by its unique identifier.")
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .AllowAnonymous();

        // GET /api/v{version:apiVersion}/products/slug/{slug} - Retrieve by slug (alternative identifier)
        group.MapGet("/slug/{slug}", GetBySlug)
            .WithName("GetProductBySlug")
            .WithSummary("Get a product by its URL-friendly slug")
            .WithDescription("Retrieves a single product resource using its SEO-friendly slug identifier.")
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .AllowAnonymous();

        // GET /api/v{version:apiVersion}/products - Search/List products with pagination and filtering
        group.MapGet("/", Search)
            .WithName("ListProducts")
            .WithSummary("Search and list products with pagination")
            .WithDescription(
                "Returns a paginated list of products. Supports filtering by category, price range, and full-text search.")
            .Produces<PaginatedResponse<ProductListItemDto>>()
            .AllowAnonymous();

        // POST /api/v{version:apiVersion}/products - Create a new product
        group.MapPost("/", Create)
            .WithName("CreateProduct")
            .WithSummary("Create a new product")
            .WithDescription("Creates a new product resource. Returns 201 Created with Location header.")
            .Produces(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization("VendorOnly");

        // PUT /api/v{version:apiVersion}/products/{id} - Full update of a product
        group.MapPut("/{id:guid}", Update)
            .WithName("UpdateProduct")
            .WithSummary("Update an existing product")
            .WithDescription("Performs a full update of a product resource. All fields must be provided.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .RequireAuthorization("VendorOnly");

        // PATCH /api/v{version:apiVersion}/products/{id}/price - Partial update (price only)
        group.MapPatch("/{id:guid}/price", UpdatePrice)
            .WithName("UpdateProductPrice")
            .WithSummary("Update product price")
            .WithDescription("Performs a partial update on the product's price. Uses JSON Merge Patch semantics.")
            .Accepts<UpdateProductPriceRequest>("application/merge-patch+json")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .RequireAuthorization("VendorOnly");

        // POST /api/v{version:apiVersion}/products/{id}/publish - Action endpoint (state transition)
        group.MapPost("/{id:guid}/publish", Publish)
            .WithName("PublishProduct")
            .WithSummary("Publish a product")
            .WithDescription("Transitions a product to published state, making it visible to customers.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict)
            .RequireAuthorization("VendorOnly");

        // POST /api/v{version:apiVersion}/products/{id}/images - Add sub-resource
        group.MapPost("/{id:guid}/images", AddImage)
            .WithName("AddProductImage")
            .WithSummary("Add an image to a product")
            .WithDescription("Adds a new image to the product's image collection.")
            .Produces(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .RequireAuthorization("VendorOnly");

        // DELETE /api/v{version:apiVersion}/products/{id} - Remove a product
        group.MapDelete("/{id:guid}", Delete)
            .WithName("DeleteProduct")
            .WithSummary("Delete a product")
            .WithDescription("Removes a product from the catalog. This action cannot be undone.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ProblemDetails>(StatusCodes.Status404NotFound)
            .RequireAuthorization("VendorOnly");
    }

    private static async Task<IResult> GetById(
        Guid id,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var query = new GetProductByIdQuery(id);
        var result = await bus.InvokeAsync<Result<ProductDto>>(query, cancellationToken);

        return result.ToApiResult();
    }

    private static async Task<IResult> GetBySlug(
        string slug,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        var query = new GetProductBySlugQuery(slug);
        var result = await bus.InvokeAsync<Result<ProductDto>>(query, cancellationToken);

        return result.ToApiResult();
    }

    private static async Task<IResult> Search(
        IMessageBus bus,
        [FromQuery] string? searchTerm = null,
        [FromQuery] Guid? categoryId = null,
        [FromQuery] decimal? minPrice = null,
        [FromQuery] decimal? maxPrice = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        // Validate pagination parameters
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = DefaultPageSize;
        if (pageSize > MaxPageSize) pageSize = MaxPageSize;

        var query = new SearchProductsQuery(searchTerm, categoryId, minPrice, maxPrice, page, pageSize);
        var result = await bus.InvokeAsync<Result<PagedResult<ProductListItemDto>>>(query, cancellationToken);

        if (!result.IsSuccess) return result.ToApiResult();

        var paginatedResult = result.Value;
        var response = PaginatedResponse<ProductListItemDto>.Create(
            paginatedResult!.Items.ToList(),
            page,
            pageSize,
            paginatedResult.TotalCount);

        return Results.Ok(response);
    }

    private static async Task<IResult> Create(
        CreateProductCommand command,
        HttpContext httpContext,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        // Ownership comes from the token, never from the body: a vendor's
        // product belongs to that vendor; an admin's product is shop-owned.
        Guid? vendorId = null;
        if (!httpContext.User.IsInRole("admin"))
        {
            if (!httpContext.User.TryGetCustomerId(out var subject))
                return Results.Forbid();
            vendorId = subject;
        }

        command = command with { VendorId = vendorId };

        var result = await bus.InvokeAsync<Result<Guid>>(command, cancellationToken);

        if (!result.IsSuccess) return result.ToApiResult();

        var version = httpContext.Features.Get<Asp.Versioning.IApiVersioningFeature>()?.RequestedApiVersion ?? new ApiVersion(1, 0);
        var location = $"/api/v{version.MajorVersion}/products/{result.Value}";
        httpContext.Response.Headers.Location = location;

        return Results.Created(location, new CreatedResponse(result.Value));
    }

    private static async Task<IResult> Update(
        Guid id,
        UpdateProductCommand command,
        HttpContext httpContext,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        if (id != command.ProductId)
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Bad Request",
                detail: "Product ID in URL does not match the request body.",
                type: "https://tools.ietf.org/html/rfc7231#section-6.5.1");

        if (await EnsureCanManageAsync(id, httpContext, bus, cancellationToken) is { } denied)
            return denied;

        var result = await bus.InvokeAsync<Result>(command, cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> UpdatePrice(
        Guid id,
        UpdateProductPriceRequest request,
        HttpContext httpContext,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        if (await EnsureCanManageAsync(id, httpContext, bus, cancellationToken) is { } denied)
            return denied;

        var command = new UpdateProductPriceCommand(id, request.Amount, request.Currency);
        var result = await bus.InvokeAsync<Result>(command, cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> Publish(
        Guid id,
        HttpContext httpContext,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        if (await EnsureCanManageAsync(id, httpContext, bus, cancellationToken) is { } denied)
            return denied;

        var command = new PublishProductCommand(id);
        var result = await bus.InvokeAsync<Result>(command, cancellationToken);
        return result.ToApiResult();
    }

    private static async Task<IResult> AddImage(
        Guid id,
        AddProductImageRequest request,
        HttpContext httpContext,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        if (await EnsureCanManageAsync(id, httpContext, bus, cancellationToken) is { } denied)
            return denied;

        var command = new AddProductImageCommand(id, request.ImageKey, request.DisplayOrder, request.IsPrimary);
        var result = await bus.InvokeAsync<Result>(command, cancellationToken);

        if (!result.IsSuccess) return result.ToApiResult();

        // Return 201 Created with the product images location
        var version = httpContext.Features.Get<Asp.Versioning.IApiVersioningFeature>()?.RequestedApiVersion ?? new ApiVersion(1, 0);
        var location = $"/api/v{version.MajorVersion}/products/{id}/images";
        return Results.Created(location, new AddProductImageResponse(id, request.ImageKey));
    }

    private static async Task<IResult> Delete(
        Guid id,
        HttpContext httpContext,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        if (await EnsureCanManageAsync(id, httpContext, bus, cancellationToken) is { } denied)
            return denied;

        // Using ArchiveProductCommand for soft delete (RESTful best practice)
        var command = new ArchiveProductCommand(id);
        var result = await bus.InvokeAsync<Result>(command, cancellationToken);
        return result.ToApiResult();
    }

    /// <summary>
    ///     Vendors may change only their own products. Before this check any
    ///     vendor account could re-price, unpublish or archive every product in
    ///     the shop. Admins manage all products; shop-owned products (no vendor)
    ///     are admin-only. Returns null when allowed.
    /// </summary>
    private static async Task<IResult?> EnsureCanManageAsync(
        Guid productId,
        HttpContext httpContext,
        IMessageBus bus,
        CancellationToken cancellationToken)
    {
        if (httpContext.User.IsInRole("admin"))
            return null;

        if (!httpContext.User.TryGetCustomerId(out var vendorId))
            return Results.Forbid();

        var owner = await bus.InvokeAsync<Result<ProductOwner>>(new GetProductOwnerQuery(productId), cancellationToken);
        if (!owner.IsSuccess)
            return owner.ToApiResult();

        // Same answer as "not found" for someone else's product, so a vendor
        // cannot probe which product ids exist.
        return owner.Value!.VendorId == vendorId
            ? null
            : Results.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Not Found",
                detail: $"Product '{productId}' was not found.");
    }
}

/// <summary>
///     Request model for updating product price (JSON Merge Patch).
/// </summary>
/// <param name="Amount">The new price amount.</param>
/// <param name="Currency">The currency code (e.g., "USD", "EUR").</param>
public record UpdateProductPriceRequest(decimal Amount, string Currency);

/// <summary>
///     Request model for adding a product image.
/// </summary>
/// <param name="ImageKey">The storage key for the image.</param>
/// <param name="DisplayOrder">The display order (lower numbers shown first).</param>
/// <param name="IsPrimary">Whether this is the primary product image.</param>
public record AddProductImageRequest(string ImageKey, int DisplayOrder, bool IsPrimary);

public sealed record AddProductImageResponse(Guid ProductId, string ImageKey);
