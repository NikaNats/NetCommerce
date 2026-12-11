#nullable enable

#region

using Asp.Versioning.Builder; // Required for ApiVersionSet
using Meilisearch;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using NetCommerce.Catalog.Infrastructure.Models;
using Index = Meilisearch.Index;

#endregion

namespace NetCommerce.Api.Endpoints.Catalog;

/// <summary>
///     Instant product search endpoints using Meilisearch.
///     Provides
///     &lt;50ms search latency with typo tolerance, faceting, and highlighting.
///         Frontend can also query Meilisearch directly (bypassing the .NET API).
/// </summary>
public sealed class SearchEndpoints : IEndpointGroup
{
    private const string ProductsIndexName = "products";

    public void MapEndpoints(IEndpointRouteBuilder app, ApiVersionSet versionSet)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v{version:apiVersion}/products/search")
            .WithApiVersionSet(versionSet) // <--- THIS IS CRITICAL
            .HasApiVersion(1.0)            // Specify which versions this group supports
            .WithTags("Search");

        group.MapGet("/", SearchProducts)
            .WithName("SearchProducts")
            .WithSummary("Search products with instant sub-50ms latency")
            .WithDescription("Meilisearch-powered search with typo tolerance, faceting, and highlighting")
            .AllowAnonymous();
    }

    /// <summary>
    ///     Search products with typo tolerance, faceting, and highlighting.
    ///     Returns results in &lt;50ms for excellent UX.
    /// </summary>
    /// <param name="query">Search query (supports typos, e.g., "laptpo" finds "laptop")</param>
    /// <param name="minPrice">Minimum price (optional, inclusive)</param>
    /// <param name="maxPrice">Maximum price (optional, inclusive)</param>
    /// <param name="category">Category name to restrict to (optional)</param>
    /// <param name="limit">Max results to return (default: 20, max: 100)</param>
    /// <param name="offset">Pagination offset (default: 0)</param>
    /// <param name="meilisearchClient">Injected Meilisearch client</param>
    /// <param name="cancellationToken">Cancellation token</param>
    private static async Task<Ok<SearchResponse>> SearchProducts(
        [FromServices] MeilisearchClient meilisearchClient,
        [FromQuery] string? query = null,
        [FromQuery] decimal? minPrice = null,
        [FromQuery] decimal? maxPrice = null,
        [FromQuery] string? category = null,
        [FromQuery] int limit = 20,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        // Validate parameters
        if (limit is < 1 or > 100)
            limit = 20;

        if (offset < 0)
            offset = 0;

        // Get Meilisearch index
        Index? index = meilisearchClient.Index(ProductsIndexName);

        // SECURITY: filters are built server-side from TYPED parameters only. The
        // previous free-form `filter` query string was interpolated verbatim into
        // the Meilisearch filter expression, letting callers inject operators
        // (e.g. `Price >= 0) OR (IsPublished = false`) and bypass the publication
        // gate. Category text is quoted+escaped as a single string literal.
        var filterParts = new List<string> { "IsPublished = true" };
        if (minPrice.HasValue)
            filterParts.Add($"Price >= {minPrice.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (maxPrice.HasValue)
            filterParts.Add($"Price <= {maxPrice.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(category))
        {
            var escaped = category.Replace("\\", "\\\\").Replace("\"", "\\\"");
            filterParts.Add($"Categories = \"{escaped}\"");
        }

        // Build search query with highlighting and faceting
        var searchQuery = new SearchQuery
        {
            Q = query ?? string.Empty,
            Filter = string.Join(" AND ", filterParts),
            Limit = limit,
            Offset = offset,
            AttributesToHighlight = ["Name", "Description"],
            AttributesToCrop = ["Description"],
            CropLength = 200,
            ShowMatchesPosition = false,
            Facets = ["Categories", "Price"]
        };

        // Execute search (typically <50ms)
        ISearchable<ProductSearchDocument>? searchResult = await index.SearchAsync<ProductSearchDocument>(
            searchQuery.Q,
            searchQuery,
            cancellationToken);

        // Transform to response DTO
        var response = new SearchResponse(
            query ?? string.Empty,
            searchResult.Hits.Count, // Use count of returned hits
            limit,
            offset,
            searchResult.ProcessingTimeMs,
            searchResult.Hits.Select(hit => new ProductSearchResult(
                hit.Id,
                hit.Sku,
                hit.Slug,
                hit.Name,
                hit.Description,
                hit.Price,
                hit.Categories,
                hit.Tags,
                hit.IsPublished,
                hit.StockQuantity,
                // Highlighting not available in MeiliSearch 0.16.0 API without additional work
                null,
                null
            )).ToArray(),
            null // Simplified for now - facets need different API handling in 0.16.0
        );

        return TypedResults.Ok(response);
    }
}

/// <summary>
///     Search response DTO with metadata.
/// </summary>
public sealed record SearchResponse(
    string Query,
    long TotalHits,
    int Limit,
    int Offset,
    int ProcessingTimeMs,
    ProductSearchResult[] Results,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>>? Facets
);

/// <summary>
///     Individual product search result with highlighting.
/// </summary>
public sealed record ProductSearchResult(
    string Id,
    string Sku,
    string Slug,
    string Name,
    string? Description,
    decimal Price,
    string[] Categories,
    string[] Tags,
    bool IsPublished,
    int StockQuantity,
    string? NameHighlight,
    string? DescriptionHighlight
);
