using BlitzPdf.Tests.Robustness;

namespace BlitzPdf.Tests.Api;

/// <summary>The random values belong to the process, so this test does not run next to others that take some.</summary>
[Collection(nameof(ResourceLimitTests))]
public class PlaceholderTests
{
    [Fact]
    public void The_same_seed_gives_the_same_values()
    {
        Placeholders.Seed(7);
        var first = (Placeholders.Sentence(), Placeholders.Name(), Placeholders.Price(), Placeholders.Color());
        Placeholders.Seed(7);
        var second = (Placeholders.Sentence(), Placeholders.Name(), Placeholders.Price(), Placeholders.Color());
        Assert.Equal(first, second);
        Assert.EndsWith(".", first.Item1, StringComparison.Ordinal);
        Assert.Contains("@", Placeholders.Email(), StringComparison.Ordinal);
        Assert.StartsWith("Lorem ipsum", Placeholders.LoremIpsum(), StringComparison.Ordinal);
    }
}
