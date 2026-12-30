using Microsoft.EntityFrameworkCore;
using NetCommerce.Catalog.Application.Products.Queries;
using NetCommerce.Catalog.Domain.Products;

namespace NetCommerce.Catalog.Infrastructure.Persistence;

/// <summary>Matching and ordering of the product list, translated to PostgreSQL.</summary>
internal static class ProductSearchExtensions
{
    /// <summary>Shadow column filled by the database when a product is added.</summary>
    internal const string CreatedAt = "CreatedAt";

    /// <summary>How alike a typed word and a word of the product name must be, from 0 to 1.</summary>
    private const double SimilarEnough = 0.45;

    public static IQueryable<Product> WhereEveryWordAppears(
        this IQueryable<Product> products, IReadOnlyList<IReadOnlyList<string>> words)
    {
        foreach (var patterns in words.Select(ContainsPatterns))
        {
            products = products.Where(p =>
                patterns.Any(pattern => EF.Functions.ILike(p.Name, pattern)) ||
                patterns.Any(pattern => EF.Functions.ILike(p.Sku, pattern)) ||
                patterns.Any(pattern => EF.Functions.ILike(p.Description, pattern)));
        }

        return products;
    }

    public static IQueryable<Product> WhereEveryWordIsSimilar(
        this IQueryable<Product> products, IReadOnlyList<IReadOnlyList<string>> words)
    {
        foreach (var spellings in words.Select(word => word.ToArray()))
        {
            products = products.Where(p => spellings.Any(spelling =>
                EF.Functions.TrigramsWordSimilarity(spelling, p.Name) >= SimilarEnough));
        }

        return products;
    }

    public static IOrderedQueryable<Product> InOrder(
        this IQueryable<Product> products,
        ProductSort sort,
        string? searchTerm,
        IReadOnlyList<IReadOnlyList<string>> words)
    {
        var ordered = sort switch
        {
            ProductSort.Newest => products.OrderByDescending(p => EF.Property<DateTime>(p, CreatedAt)),
            ProductSort.PriceAscending => products.OrderBy(p => p.Price.Amount),
            ProductSort.PriceDescending => products.OrderByDescending(p => p.Price.Amount),
            _ when words.Count > 0 => products.OrderByBestMatch(searchTerm!, words),
            _ => products.OrderBy(p => p.Name)
        };

        return ordered.ThenBy(p => p.Name).ThenBy(p => p.Id);
    }

    /// <summary>The exact SKU first, then products named after the words, then the rest.</summary>
    private static IOrderedQueryable<Product> OrderByBestMatch(
        this IQueryable<Product> products, string searchTerm, IReadOnlyList<IReadOnlyList<string>> words)
    {
        var sku = EscapeLike(searchTerm.Trim());
        var ordered = products.OrderByDescending(p => EF.Functions.ILike(p.Sku, sku));
        foreach (var patterns in words.Select(ContainsPatterns))
            ordered = ordered.ThenByDescending(p => patterns.Any(pattern => EF.Functions.ILike(p.Name, pattern)));
        return ordered;
    }

    private static string[] ContainsPatterns(IReadOnlyList<string> spellings) =>
        spellings.Select(spelling => $"%{EscapeLike(spelling)}%").ToArray();

    private static string EscapeLike(string text) =>
        text.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
}
