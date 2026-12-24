using System.Text.Json;

namespace BlitzPdf.Tests.Infrastructure;

/// <summary>The fictional shops of TestData/shops.json (the same rows as TestData/shops.xlsx).</summary>
public sealed record ShopRow(string Name, string Website, string Category, string Products, string Note)
{
    public static IReadOnlyList<ShopRow> Load() =>
        JsonSerializer.Deserialize<List<ShopRow>>(File.ReadAllText(TestFiles.Data("shops.json")))!;

    /// <summary>Order in the document: grouped by category, categories by first appearance.</summary>
    public static IReadOnlyList<ShopRow> InDocumentOrder() =>
        Load().GroupBy(s => s.Category).SelectMany(g => g).ToList();
}
