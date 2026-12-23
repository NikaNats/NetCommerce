using NetCommerce.Kernel.Core.Domain;

namespace NetCommerce.Domain.Tests.SharedKernel;

public class SlugGeneratorTests
{
    [Theory]
    [InlineData("My Amazing Product", "my-amazing-product")]
    [InlineData("  Salt & Pepper_Set  ", "salt-and-pepper-set")]
    [InlineData("Café Crème", "cafe-creme")]
    [InlineData("ქურთუკი", "kurtuki")]
    [InlineData("ჭიქა 250 მლ", "chika-250-ml")]
    [InlineData("ᲭᲘᲥᲐ", "chika")]
    [InlineData("茶", "")]
    public void Generate_MakesAReadableAddress(string name, string slug) => SlugGenerator.Generate(name).ShouldBe(slug);

    [Fact]
    public void Generate_FitsTheDatabaseColumn() =>
        SlugGenerator.Generate(new string('ღ', 200)).Length.ShouldBe(SlugGenerator.MaxLength);
}
