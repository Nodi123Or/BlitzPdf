using System.Text.Json;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Pdf;

/// <summary>Object streams + xref stream (PDF 1.5): a smaller file, same content as the classic xref table.</summary>
public sealed class ObjectStreamTests
{
    private static List<SampleShop> Shops(int factor) =>
        [.. Enumerable.Repeat(JsonSerializer.Deserialize<List<ShopRow>>(File.ReadAllText(TestFiles.Data("shops.json")))!
            .Select(s => new SampleShop(s.Name, s.Website, s.Category, s.Products, s.Note)), factor).SelectMany(x => x)];

    private static byte[] Shops(int factor, bool objectStreams)
    {
        var document = ShopsDocument.Create(Shops(factor), "x.xlsx", SampleData.FixedDate);
        document.ObjectStreams = objectStreams;
        return document.ToArray();
    }

    [Fact]
    public void Default_output_uses_xref_and_object_streams()
    {
        var pdf = Shops(1, objectStreams: true);
        var s = PdfStructure.Parse(pdf);
        Assert.True(s.HasXrefStream);
        Assert.NotEmpty(s.FindObjects("/Type/ObjStm"));
        Assert.Equal(6, s.Objects.Count(o => System.Text.RegularExpressions.Regex.IsMatch(s.DictionaryOf(o), @"/Type/Page(?![s\w])")));
        Assert.Matches(@"/ID\[<[0-9A-F]{32}><[0-9A-F]{32}>\]", s.Trailer);
        Assert.StartsWith("%PDF-1.7", System.Text.Encoding.Latin1.GetString(pdf, 0, 8));
    }

    [Fact]
    public void Classic_xref_table_is_still_available()
    {
        var s = PdfStructure.Parse(Shops(1, objectStreams: false));
        Assert.False(s.HasXrefStream);
        Assert.Empty(s.FindObjects("/Type/ObjStm"));
    }

    [Fact]
    public void Object_streams_keep_text_and_pages_and_shrink_link_heavy_documents()
    {
        var classic = Shops(10, objectStreams: false);
        var compact = Shops(10, objectStreams: true);
        var pages = PdfRasterizer.PageCount(classic);
        Assert.Equal(pages, PdfRasterizer.PageCount(compact));
        for (var i = 0; i < pages; i++)
            Assert.Equal(PdfRasterizer.PageText(classic, i), PdfRasterizer.PageText(compact, i));
        Assert.True(compact.Length < classic.Length * 0.8, $"{compact.Length} is not at least 20 % smaller than {classic.Length}.");
        Assert.Equal(compact, Shops(10, objectStreams: true)); // deterministic
    }

    [Fact]
    public void Links_in_object_streams_still_work()
    {
        var s = PdfStructure.Parse(Shops(1, objectStreams: true));
        var links = s.FindObjects("/Subtype/Link").ToList();
        Assert.NotEmpty(links);
        Assert.All(links, l => Assert.Contains("/URI(", s.Body(l)));
    }

    [Fact]
    public void Without_compression_object_streams_are_not_used()
    {
        var document = ShopsDocument.Create(Shops(1), "x.xlsx", SampleData.FixedDate);
        document.Compression = System.IO.Compression.CompressionLevel.NoCompression;
        Assert.False(PdfStructure.Parse(document.ToArray()).HasXrefStream);
    }
}
