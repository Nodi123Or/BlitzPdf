using System.Text.Json;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Performance;

/// <summary>
/// Large documents: lazy parallel building (<see cref="ElementSource"/>) and background compression
/// (<see cref="PdfWriter"/>) must produce a PDF byte-identical to sequential generation.
/// </summary>
[Collection(nameof(SoloTests))]
public sealed class LargeDocumentTests
{
    private const string SourceName = "shops.xlsx";

    private static List<SampleShop> Shops(int rows)
    {
        var shops = JsonSerializer.Deserialize<List<ShopRow>>(File.ReadAllText(TestFiles.Data("shops.json")))!
            .Select(s => new SampleShop(s.Name, s.Website, s.Category, s.Products, s.Note)).ToList();
        return [.. Enumerable.Range(0, rows).Select(i => shops[i % shops.Count])];
    }

    /// <summary>The same document generated the old way (everything on the current thread, built up front).</summary>
    private static byte[] Sequential(Func<PdfDocument> create)
    {
        ElementSource.ForceEager = true;
        PdfWriter.ForceSequential = true;
        try
        {
            return create().ToArray();
        }
        finally
        {
            ElementSource.ForceEager = false;
            PdfWriter.ForceSequential = false;
        }
    }

    private static int Pages(byte[] pdf) => PdfRasterizer.PageCount(pdf);

    [Theory]
    [InlineData(200)]
    [InlineData(3348)] // 199 pages
    public void Shops_lazy_parallel_is_byte_identical_to_sequential(int rows)
    {
        var shops = Shops(rows);
        PdfDocument Create() => ShopsDocument.Create(shops, SourceName, SampleData.FixedDate);
        var expected = Sequential(Create);
        Assert.Equal(expected, Create().ToArray());
        Assert.Equal(expected, Create().ToArray()); // and repeated (no leftover state)
        if (rows == 3348)
            Assert.Equal(199, Pages(expected));
    }

    [Fact]
    public void Same_document_instance_renders_identically_many_times()
    {
        var document = ShopsDocument.Create(Shops(2000), SourceName, SampleData.FixedDate);
        var first = document.ToArray();
        for (var i = 0; i < 3; i++)
            Assert.Equal(first, document.ToArray());
    }

    [Fact]
    public void Shops_template_lazy_parallel_is_byte_identical_to_sequential()
    {
        var shops = Shops(2500);
        var template = PdfTemplate.Load(Templates.TemplateScenarioTests.Sample("shops"));
        var variables = new Dictionary<string, object?> { ["source"] = SourceName, ["now"] = SampleData.FixedDate, ["generator"] = "BlitzPdf" };
        PdfDocument Create() => template.CreateDocument(new { shops }, variables);
        Assert.Equal(Sequential(Create), Create().ToArray());
    }

    [Fact]
    public void Concurrent_large_documents_match_sequential()
    {
        var shops = Shops(1500);
        PdfDocument Create() => ShopsDocument.Create(shops, SourceName, SampleData.FixedDate);
        var expected = Sequential(Create);
        var results = new byte[4][];
        Parallel.For(0, results.Length, i => results[i] = Create().ToArray());
        Assert.All(results, r => Assert.Equal(expected, r));
    }

    [Fact]
    public void Large_column_inside_alignment_gets_inherited_alignment_on_lazy_items()
    {
        PdfDocument Create()
        {
            var document = new PdfDocument();
            document.AddPage(page => page.Content.AlignRight().Column(col =>
            {
                for (var i = 0; i < 600; i++)
                    col.Item().Text($"Row {i}: text that wraps over several lines because the column is narrow and long", s => s.WithSize(9 + i % 3));
            }));
            return document;
        }
        Assert.Equal(Sequential(Create), Create().ToArray());
    }

    [Fact]
    public void Large_table_with_colspan_and_rows_taller_than_page_matches_sequential()
    {
        var paragraph = string.Join(' ', Enumerable.Repeat("word", 900));
        PdfDocument Create()
        {
            var document = new PdfDocument();
            document.AddPage(page => page.Content.Table(t =>
            {
                t.Columns("40", "*", "2*");
                t.Header("#", "Name", "Description");
                for (var i = 0; i < 400; i++)
                {
                    if (i % 50 == 7)
                        t.Cell(columnSpan: 3).Background("#EEEEEE").Text(paragraph); // taller than a page
                    else if (i % 10 == 3)
                        t.Cell(columnSpan: 2).Text($"Merged {i}");
                    else
                        t.Cell().Text($"{i}");
                }
            }));
            return document;
        }
        Assert.Equal(Sequential(Create), Create().ToArray());
    }

    [Fact]
    public void Build_error_deep_in_lazy_table_keeps_its_type()
    {
        var document = new PdfDocument();
        document.AddPage(page => page.Content.Table(t =>
        {
            t.Columns("*", "*");
            for (var i = 0; i < 3000; i++)
            {
                if (i == 2500)
                    t.Cell().Table(_ => { }); // table without columns: the error appears only during build
                else
                    t.Cell().Text($"cell {i}");
            }
        }));
        var e = Assert.Throws<InvalidOperationException>(() => document.ToArray());
        Assert.Contains("columns", e.Message);
        Assert.Throws<InvalidOperationException>(() => document.WriteTo(Stream.Null)); // and again, without hanging
    }

    [Fact]
    public void Layout_error_after_many_pages_does_not_hang_or_leak_pending_work()
    {
        var document = new PdfDocument();
        document.AddPage(page => page.Content.Column(col =>
        {
            for (var i = 0; i < 3000; i++)
                col.Item().Text($"Row {i} with some text so the page has enough content for background compression.");
            col.Item().Height(5000).Background("#FF0000"); // does not fit even on an empty page
        }));
        Assert.Throws<LayoutException>(() => document.ToArray());
        Assert.Throws<LayoutException>(() => document.ToArray());
    }

    [Fact]
    public void Lazy_source_builds_on_demand_releases_passed_chunks_and_rebuilds_if_needed()
    {
        var built = 0;
        var source = new LazyElementSource(1000, i =>
        {
            Interlocked.Increment(ref built);
            return new TextElement($"{i}", BlitzPdf.Text.TextStyle.Default);
        });

        _ = source[0];
        Assert.InRange(Volatile.Read(ref built), LazyElementSource.ChunkSize, LazyElementSource.ChunkSize * 8);

        for (var i = 0; i < source.Count; i++)
        {
            _ = source[i];
            source.ReleaseBefore(i);
        }
        Assert.Equal(1000, Volatile.Read(ref built)); // every element exactly once

        var again = source[0]; // released chunk: rebuilt deterministically
        Assert.IsType<TextElement>(again);
        Assert.True(Volatile.Read(ref built) > 1000);
    }

    [Fact]
    public void Lazy_source_reports_build_error_only_when_the_chunk_is_reached()
    {
        var source = new LazyElementSource(1000, i => i == 900 ? throw new FormatException("cell 900") : new EmptyElement());
        for (var i = 0; i < 896; i++)
            _ = source[i]; // chunks ahead are built in the background, but the error must not leak out earlier
        var e = Assert.Throws<FormatException>(() => source[900]);
        Assert.Equal("cell 900", e.Message);
    }

    [Fact]
    public void Lazy_source_for_each_applies_to_built_and_future_elements()
    {
        var source = new LazyElementSource(500, _ => new EmptyElement());
        var seen = new HashSet<Element>();
        _ = source[0];
        source.ForEach(e => { lock (seen) seen.Add(e); });
        for (var i = 0; i < source.Count; i++)
            Assert.Contains(source[i], seen);
    }
}
