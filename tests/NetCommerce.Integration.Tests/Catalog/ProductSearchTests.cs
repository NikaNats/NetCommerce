using NetCommerce.Catalog.Application.Products.Mappers;
using NetCommerce.Catalog.Application.Products.Queries;
using NetCommerce.Catalog.Domain.Categories;
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Catalog.Infrastructure.Handlers;
using NetCommerce.Domain.Shared;
using NetCommerce.Integration.Tests.Fixtures;
using NSubstitute;
using Shouldly;

namespace NetCommerce.Integration.Tests.Catalog;

/// <summary>Search runs as SQL (ILIKE, pg_trgm), so it is tested against PostgreSQL.</summary>
[Trait("Category", "RequiresDocker")]
public class ProductSearchTests : IntegrationTestBase
{
    private const string Headphones = "უსადენო ყურსასმენი";
    private const string Chair = "მუხის სკამი";
    private const string Shelf = "მუხის თარო";

    public ProductSearchTests(IntegrationTestFixture fixture) : base(fixture)
    {
    }

    [Theory]
    [InlineData("ყურსასმენები")]
    [InlineData("yursasmeni")]
    [InlineData("headphones")]
    [InlineData("ყურსასმნი")]
    [InlineData("aud-05")]
    public async Task Search_AnyWayOfTypingIt_FindsTheProduct(string typed)
    {
        await SeedAsync();

        (await SearchAsync(new SearchProductsQuery(typed, null, null, null))).ShouldBe([Headphones]);
    }

    [Theory]
    [InlineData("xyzq")]
    [InlineData("%")]
    [InlineData("_")]
    public async Task Search_NothingAlike_FindsNothing(string typed)
    {
        await SeedAsync();

        (await SearchAsync(new SearchProductsQuery(typed, null, null, null))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Search_SortedByPrice_FollowsThePrice()
    {
        await SeedAsync();

        (await SearchAsync(new SearchProductsQuery(null, null, null, null, Sort: ProductSort.PriceAscending)))
            .ShouldBe([Shelf, Chair, Headphones]);
        (await SearchAsync(new SearchProductsQuery(null, null, null, null, Sort: ProductSort.PriceDescending)))
            .ShouldBe([Headphones, Chair, Shelf]);
    }

    [Fact]
    public async Task Search_Newest_StartsWithTheLastAdded()
    {
        await SeedAsync();

        (await SearchAsync(new SearchProductsQuery(null, null, null, null, Sort: ProductSort.Newest)))
            .ShouldBe([Headphones, Shelf, Chair]);
    }

    [Fact]
    public async Task Search_ParentCategory_IncludesItsSubcategories()
    {
        var home = await SeedAsync();

        (await SearchAsync(new SearchProductsQuery(null, home, null, null, Sort: ProductSort.PriceAscending)))
            .ShouldBe([Shelf, Chair]);
    }

    /// <summary>One save per product, so that each has its own creation time.</summary>
    private async Task<Guid> SeedAsync()
    {
        await using var db = Fixture.CreateCatalogDbContext();
        var home = Category.Create("სახლი", "");
        var furniture = Category.Create("ავეჯი", "", parentCategoryId: home.Id);
        var audio = Category.Create("აუდიო", "");
        db.Categories.AddRange(home, furniture, audio);
        await db.SaveChangesAsync();

        foreach (var (name, sku, price, category) in new[]
                 {
                     (Chair, "CHR-01", 420m, furniture), (Shelf, "SHF-09", 210m, home),
                     (Headphones, "AUD-05", 549m, audio)
                 })
        {
            var product = Product.Create(name, "აღწერა", sku, Money.Create(price), category.Id);
            product.Publish();
            db.Products.Add(product);
            await db.SaveChangesAsync();
        }

        return home.Id;
    }

    private async Task<List<string>> SearchAsync(SearchProductsQuery query)
    {
        await using var db = Fixture.CreateCatalogDbContext();
        var result = await SearchProductsHandler.HandleAsync(
            query, db, new ProductMapper(Substitute.For<ICdnUrlGenerator>()), CancellationToken.None);
        return result.Value!.Items.Select(item => item.Name).ToList();
    }
}
