using System.Diagnostics;
using System.Text.Json;
using BlitzPdf.Layout;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Robustness;

/// <summary>
/// Edge cases: empty values, a word longer than its column, a row taller than a page,
/// 50× the data, missing glyphs and control characters, nonsensical dimensions. The document is either generated
/// correctly or a clear, documented exception is thrown — it never hangs and never throws an "internal" error.
/// </summary>
public sealed class RobustnessTests
{
    private static byte[] Pdf(Action<Box> content, PageSize? size = null)
    {
        var document = new PdfDocument();
        document.AddPage(p =>
        {
            if (size is { } s)
                p.Size = s;
            content(p.Content);
        });
        return document.ToArray();
    }

    /// <summary>Text of all pages; PDFium returns a hyphen at a possible break as U+FFFE.</summary>
    private static string AllText(byte[] pdf) =>
        string.Concat(Enumerable.Range(0, PdfRasterizer.PageCount(pdf)).Select(i => PdfRasterizer.PageText(pdf, i))).Replace('\uFFFE', '-');

    private static string Compact(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    // ---- Empty values -------------------------------------------------------------------------------

    [Fact]
    public void Empty_and_whitespace_texts_render()
    {
        var pdf = Pdf(box => box.Column(c =>
        {
            c.Item().Text("");
            c.Item().Text("   ");
            c.Item().Text("\n\n\n");
            c.Item().Text("\t");
            c.Item().Text(t => { });
            c.Item().Text("end");
        }));
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));
        Assert.Contains("end", AllText(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_containers_render()
    {
        var pdf = Pdf(box => box.Column(c =>
        {
            c.Item().Column(_ => { });
            c.Item().Row(_ => { });
            c.Item().Table(t => t.RelativeColumn());
            c.Item().Table(t => { t.Columns("*", "*"); t.HeaderCell().Text("Header only"); });
            c.Item();
            c.Item().Background("#EEEEEE").Padding(10);
        }));
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));
    }

    [Fact]
    public void Text_null_is_rejected_by_api() =>
        Assert.Throws<ArgumentNullException>(() => Pdf(box => box.Text(null!)));

    [Fact]
    public void Shops_with_missing_values_render()
    {
        var shops = new List<SampleShop>
        {
            new("Nothing at all", "", "", "", ""),
            new("", "", "", "", ""),
            new("Web only", "example.ba", "", "", ""),
        };
        var pdf = ShopsDocument.Create(shops, "", SampleData.FixedDate).ToArray();
        Assert.Contains("Nothing", AllText(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void Template_with_null_and_missing_values_renders()
    {
        var template = PdfTemplate.Load(Path.Combine(AppContext.BaseDirectory, "samples", "shops", "shops.blitzpdf.xml"));
        using var json = JsonDocument.Parse("""
            { "shops": [
                { "Name": "Null fields", "Website": null, "Category": null, "Products": null, "Note": null },
                { "Name": "Missing fields" },
                { "Name": 42, "Website": true, "Category": 3.5 }
            ] }
            """);
        var pdf = template.CreateDocument(json.RootElement, new Dictionary<string, object?> { ["source"] = null, ["now"] = null }).ToArray();
        var text = AllText(pdf);
        Assert.Contains("Missing", text, StringComparison.Ordinal);
        Assert.Contains("42", text, StringComparison.Ordinal);
    }

    // ---- Word longer than its column, row taller than a page -----------------------------------------

    [Fact]
    public void Word_longer_than_narrow_table_column_is_split_and_kept_whole()
    {
        var url = "https://www.example-online-shop.ba/" + new string('x', 300) + "/end";
        var pdf = Pdf(box => box.Table(t =>
        {
            t.Columns("40", "*");
            t.Cell().Text(url);
            t.Cell().Text("right");
        }));
        // The right cell is level with the first line of the URL, so the reader inserts it into the text flow.
        Assert.Contains(Compact(url), Compact(AllText(pdf)).Replace("right", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Column_narrower_than_one_glyph_still_renders_every_character()
    {
        var pdf = Pdf(box => box.Width(2).Text("abc"));
        Assert.Equal("abc", Compact(AllText(pdf)));
    }

    [Fact]
    public void Table_row_taller_than_page_is_split_across_pages()
    {
        var paragraph = string.Join(" ", Enumerable.Range(1, 1500).Select(i => $"word{i}"));
        var pdf = Pdf(box => box.Table(t =>
        {
            t.Columns("*", "100");
            t.HeaderCell().Text("Description");
            t.HeaderCell().Text("Note");
            t.Cell().Text(paragraph);
            t.Cell().Text("short");
        }));
        Assert.True(PdfRasterizer.PageCount(pdf) > 2);
        var text = AllText(pdf);
        Assert.Contains("word1500", text, StringComparison.Ordinal);
        Assert.Equal(PdfRasterizer.PageCount(pdf), CountOf(text, "Description")); // header on every page
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + 1, StringComparison.Ordinal))
            count++;
        return count;
    }

    [Fact]
    public void Unsplittable_content_taller_than_page_throws_clear_layout_exception()
    {
        var ex = Assert.Throws<LayoutException>(() => Pdf(box => box.Table(t =>
        {
            t.Columns("*");
            t.Cell().Height(2000).Background("#EEEEEE");
        })));
        Assert.Contains("does not fit", ex.Message, StringComparison.Ordinal);

        Assert.Throws<LayoutException>(() => Pdf(box => box.KeepTogether().Text(string.Join("\n", Enumerable.Range(0, 200)))));
    }

    [Fact]
    public void Margins_larger_than_page_throw_instead_of_looping()
    {
        var document = new PdfDocument();
        document.AddPage(p =>
        {
            p.Size = new PageSize(100, 100);
            p.Margin = 60;
            p.Content.Text("text");
        });
        Assert.Throws<LayoutException>(() => document.ToArray());
    }

    // ---- Volume ---------------------------------------------------------------------------------------

    [Fact]
    public void Fifty_times_the_data_renders_every_row()
    {
        var shops = JsonSerializer.Deserialize<List<ShopRow>>(File.ReadAllText(TestFiles.Data("shops.json")))!
            .Select(s => new SampleShop(s.Name, s.Website, s.Category, s.Products, s.Note)).ToList();
        var many = Enumerable.Repeat(shops, 50).SelectMany(x => x).ToList();

        var sw = Stopwatch.StartNew();
        var pdf = ShopsDocument.Create(many, "x.xlsx", SampleData.FixedDate).ToArray();
        sw.Stop();

        var pages = PdfRasterizer.PageCount(pdf);
        Assert.InRange(pages, 300, 400); // ~340 pages
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), $"{sw.Elapsed.TotalSeconds:F1} s");
        Assert.Contains(shops[^1].Name.Split(' ')[0], PdfRasterizer.PageText(pdf, pages - 1), StringComparison.Ordinal);
    }

    [Fact]
    public void Very_long_single_paragraph_flows_over_many_pages()
    {
        var text = string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet, consectetur adipiscing elit. ", 4000));
        var pdf = Pdf(box => box.Text(text, alignment: TextAlignment.Justify));
        Assert.True(PdfRasterizer.PageCount(pdf) > 20);
    }

    [Fact]
    public void Deeply_nested_boxes_render()
    {
        var pdf = Pdf(box =>
        {
            var current = box;
            for (var i = 0; i < 300; i++)
            {
                Box inner = null!;
                current.Column(c => inner = c.Item());
                current = inner;
            }
            current.Text("deep");
        });
        Assert.Contains("deep", AllText(pdf), StringComparison.Ordinal);
    }

    // ---- Characters -----------------------------------------------------------------------------------

    [Fact]
    public void Missing_glyphs_control_characters_and_broken_surrogates_render()
    {
        string[] texts =
        [
            "nul\0char, bell\a, backspace\b, form feed\f, vertical tab\v",
            "lone surrogates: \uD800 and \uDC00, reversed \uDC00\uD800",
            "noncharacters: \uFFFF \uFFFE \uFDD0",
            "emoji 😀🇧🇦👩‍👩‍👧, CJK 漢字, Arabic مرحبا, Hebrew שלום, devanagari नमस्ते",
            "combining marks: e\u0301 a\u0308 \u0301\u0301\u0301",
            "invisible: \u200B\u200C\u200D\u2060\uFEFF\u00AD",
            "spaces: \u00A0\u2002\u2003\u2009\u3000|",
        ];
        var pdf = Pdf(box => box.Column(c =>
        {
            foreach (var text in texts)
                c.Item().Text(text);
        }));
        var extracted = AllText(pdf);
        Assert.Contains("nul", extracted, StringComparison.Ordinal);
        Assert.True(extracted.Contains("spaces", StringComparison.Ordinal), extracted);
    }

    [Fact]
    public void Page_numbers_work_with_thousands_of_pages()
    {
        var document = new PdfDocument();
        document.AddPage(p =>
        {
            p.Size = new PageSize(200, 100);
            p.Margin = 10;
            p.Footer.Text(t => { t.PageNumber(); t.Span(" / "); t.TotalPages(); });
            p.Content.Column(c =>
            {
                for (var i = 0; i < 1200; i++)
                    c.Item().PageBreak();
            });
        });
        var pdf = document.ToArray();
        var pages = PdfRasterizer.PageCount(pdf);
        Assert.True(pages > 1000);
        Assert.Contains($"{pages} / {pages}", PdfRasterizer.PageText(pdf, pages - 1), StringComparison.Ordinal);
    }

    // ---- Nonsensical API values -----------------------------------------------------------------------

    public static TheoryData<string, Action<Box>> InvalidBoxValues => new()
    {
        { "padding NaN", b => b.Padding(double.NaN) },
        { "negative padding", b => b.Padding(-5) },
        { "infinite margin", b => b.Margin(double.PositiveInfinity) },
        { "negative width", b => b.Width(-1) },
        { "height NaN", b => b.Height(double.NaN) },
        { "negative border", b => b.Border(-1) },
        { "font size 0", b => b.Text("x", s => s.WithSize(0)) },
        { "font size NaN", b => b.Text("x", s => s.WithSize(double.NaN)) },
        { "negative line height", b => b.Text("x", s => s.WithLineHeight(-1)) },
    };

    [Theory]
    [MemberData(nameof(InvalidBoxValues))]
    public void Invalid_values_are_rejected_with_argument_exception(string label, Action<Box> configure)
    {
        var ex = Record.Exception(() => Pdf(box => configure(box)));
        Assert.True(ex is ArgumentException, $"{label}: {ex?.GetType().Name ?? "no exception"} {ex?.Message}");
    }

    [Theory]
    [InlineData("padding=\"-3\"")]
    [InlineData("width=\"{w}\"")]
    [InlineData("size=\"0\"")]
    [InlineData("line-height=\"-1\"")]
    public void Invalid_template_values_report_template_location(string attribute)
    {
        var xml = $"""
            <document>
              <page>
                <content>
                  <text {attribute}>x</text>
                </content>
              </page>
            </document>
            """;
        var ex = Assert.Throws<TemplateException>(() => PdfTemplate.Parse(xml, name: "t.blitzpdf.xml").CreateDocument(new { w = -10 }).ToArray());
        Assert.Equal(4, ex.Line);
        Assert.Equal("t.blitzpdf.xml", ex.FileName);
    }

    [Theory]
    [InlineData("0 100")]
    [InlineData("100 -5")]
    [InlineData("A7")]
    public void Invalid_page_size_in_template_is_template_error(string size)
    {
        var xml = $"<document><page size=\"{size}\"><content><text>a</text></content></page></document>";
        Assert.Throws<TemplateException>(() => PdfTemplate.Parse(xml).CreateDocument().ToArray());
    }

    [Theory]
    [InlineData("<column spacing=\"-2\"><text>a</text></column>")]
    [InlineData("<grid columns=\"0\"><text>a</text></grid>")]
    [InlineData("<grid columns=\"2.5\"><text>a</text></grid>")]
    [InlineData("<table columns=\"*\"><tr><td colspan=\"0\">a</td></tr></table>")]
    [InlineData("<table columns=\"*\"><tr><td colspan=\"5\">a</td></tr></table>")]
    [InlineData("<table columns=\"0*\"><tr><td>a</td></tr></table>")]
    [InlineData("<table columns=\"Infinity\"><tr><td>a</td></tr></table>")]
    [InlineData("<line thickness=\"-1\"/>")]
    [InlineData("<image src=\"no-such-image.png\"/>")]
    [InlineData("<image src=\"{empty}\"/>")]
    [InlineData("<image src=\"{bad}\"/>")]
    public void Invalid_structural_template_values_are_template_errors(string element)
    {
        var xml = $"<document><page><content>{element}</content></page></document>";
        var data = new { empty = "", bad = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3 } };
        var ex = Assert.Throws<TemplateException>(() => PdfTemplate.Parse(xml).CreateDocument(data).ToArray());
        Assert.Equal(1, ex.Line);
    }

    [Theory]
    [InlineData("replace('ab', '', 'x')")]
    [InlineData("round(1.5, 1000)")]
    [InlineData("round(1.5, -1)")]
    [InlineData("round('x')")]
    [InlineData("format(1.5, 'N99999')")]
    [InlineData("format(now, '{0')")]
    [InlineData("sum(items, 'missing')")]
    [InlineData("group(items, '')")]
    [InlineData("1 / 0")]
    [InlineData("items[99999999999]")]
    [InlineData("items[-1]")]
    [InlineData("'a' * 3")]
    [InlineData("upper(null)")]
    public void Expression_edge_cases_render_or_report_template_error(string expression)
    {
        var xml = $"<document><page><content><text>{{{System.Security.SecurityElement.Escape(expression)}}}</text></content></page></document>";
        var data = new { items = new[] { 1, 2, 3 }, now = SampleData.FixedDate };
        var ex = Record.Exception(() => PdfTemplate.Parse(xml).CreateDocument(data).ToArray());
        Assert.True(ex is null or TemplateException, $"{expression}: {ex?.GetType().Name} {ex?.Message}");
    }

    [Fact]
    public void Invalid_page_sizes_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PageSize(0, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PageSize(100, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PageSize(-10, 100));
    }

    [Fact]
    public void Document_without_pages_throws_clear_exception()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new PdfDocument().ToArray());
        Assert.Contains("pages", ex.Message, StringComparison.Ordinal);
    }
}
