using NetCommerce.Catalog.Application.Products.Search;
using Shouldly;

namespace NetCommerce.Domain.Tests.Catalog;

public class SearchWordsTests
{
    [Theory]
    [InlineData("ყურსასმენი")]
    [InlineData("ყურსასმენები")]
    [InlineData("ყურსასმენების")]
    [InlineData("yursasmeni")]
    [InlineData("Headphones")]
    [InlineData("headset")]
    public void Expand_AnySpellingOfHeadphones_IncludesTheGeorgianStem(string typed)
    {
        var word = SearchWords.Expand(typed).ShouldHaveSingleItem();

        word.ShouldContain("ყურსასმენ");
    }

    [Fact]
    public void Expand_SeveralWords_KeepsThemApart()
    {
        var words = SearchWords.Expand("  მუხის   თარო ");

        words.Count.ShouldBe(2);
        words[0].ShouldContain("მუხ");
        words[1].ShouldContain("shelf");
    }

    [Fact]
    public void Expand_Sku_IsLeftAsTyped()
    {
        SearchWords.Expand("AUD-HDP-05").ShouldHaveSingleItem().ShouldBe(["aud-hdp-05"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Expand_NothingTyped_IsEmpty(string? typed)
    {
        SearchWords.Expand(typed).ShouldBeEmpty();
    }

    [Fact]
    public void Expand_LongInput_StaysSmall()
    {
        // Every "t" has two readings, so an unbounded expansion would be 2^40 spellings.
        var words = SearchWords.Expand(string.Join(' ', Enumerable.Repeat(new string('t', 500), 50)));

        words.Count.ShouldBeLessThanOrEqualTo(6);
        words.ShouldAllBe(word => word.Count <= 40);
    }
}
