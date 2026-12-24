using System.IO.Compression;
using System.Text.RegularExpressions;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Api;

public class ApiTests
{
    private static (byte[] Pdf, List<TextTrace> Trace) Render(PdfDocument doc)
    {
        var trace = new List<TextTrace>();
        using var ms = new MemoryStream();
        doc.WriteTo(ms, trace);
        return (ms.ToArray(), trace);
    }

    private static PdfDocument Small(Action<Page> compose) =>
        new PdfDocument().AddPage(new PageSize(200, 100), 10, compose);

    [Fact]
    public void Text_style_is_inherited_from_document_page_and_box()
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(9).WithColor("#112233") };
        doc.AddPage(new PageSize(300, 200), 10, page =>
        {
            page.TextStyle = s => s.WithSize(11);
            page.Content.TextStyle(s => s.Bold()).Column(c =>
            {
                c.Item().Text("a");
                c.Item().Text("b", s => s.WithSize(14).Italicized());
                c.Item().TextStyle(s => s.WithFont("Lato").Normal()).Text("c");
            });
        });
        var (_, trace) = Render(doc);

        Assert.Equal(("Lato-Bold", 11.0), (trace[0].FontName, trace[0].FontSize));
        Assert.Equal(("Lato-BoldItalic", 14.0), (trace[1].FontName, trace[1].FontSize));
        Assert.Equal(("Lato-Regular", 11.0), (trace[2].FontName, trace[2].FontSize));
    }

    [Fact]
    public void Box_model_order_is_margin_border_padding_content()
    {
        var (_, trace) = Render(Small(p => p.Content.Margin(5).Border(1).Padding(7).Text("x")));
        // page margin 10 + margin 5 + padding 7 (the border takes no space)
        Assert.Equal(22, trace.Single().X, 6);
    }

    [Fact]
    public void Align_right_also_aligns_wrapped_lines()
    {
        var (_, trace) = Render(Small(p => p.Content.Width(40).AlignRight().Text("aaa bbbbbbb", s => s.WithSize(9))));
        var lines = trace.OrderBy(t => t.Baseline).ToList();
        Assert.Equal(2, lines.Count);
        Assert.True(lines[0].X > lines[1].X, "the shorter first line must be shifted to the right");
    }

    [Fact]
    public void Rich_text_with_page_numbers_across_sections()
    {
        var doc = new PdfDocument();
        for (var section = 1; section <= 2; section++)
        {
            var s = section;
            doc.AddPage(new PageSize(200, 100), 10, page =>
            {
                page.Content.Text(string.Join("\n", Enumerable.Range(1, s * 8).Select(i => $"row {i}")), st => st.WithSize(9));
                page.Footer.AlignRight().Text(t =>
                {
                    t.Style(st => st.WithSize(8));
                    t.Span("p. ");
                    t.PageNumber();
                    t.Span("/");
                    t.TotalPages();
                });
            });
        }
        var (pdf, trace) = Render(doc);

        var pages = PdfRasterizer.PageCount(pdf);
        Assert.True(pages >= 3);
        var footers = trace.Where(t => t.FontSize == 8).GroupBy(t => t.Page).Select(g => string.Concat(g.Select(t => t.Text))).ToList();
        Assert.Equal(Enumerable.Range(1, pages).Select(i => $"p. {i}/{pages}"), footers);
    }

    [Fact]
    public void Component_composes_into_box()
    {
        var (_, trace) = Render(Small(p => p.Content.Component(new Greeting("Hello"))));
        Assert.Equal("Hello, world!", trace.Single().Text);
    }

    private sealed class Greeting(string word) : IComponent
    {
        public void Compose(Box box) => box.Padding(2).Text($"{word}, world!");
    }

    [Fact]
    public void Box_accepts_only_one_content()
    {
        var box = new Box();
        box.Text("a");
        Assert.Throws<InvalidOperationException>(() => box.Text("b"));
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().ToArray());
    }

    [Theory]
    [InlineData("120", false, 120)]
    [InlineData("*", true, 1)]
    [InlineData("2.5*", true, 2.5)]
    [InlineData(" 3* ", true, 3)]
    public void Size_specs_are_parsed(string spec, bool relative, double size)
    {
        Assert.Equal((relative, size, false), SizeSpec.Parse(spec));
        Assert.True(SizeSpec.Parse("auto").Auto);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("x*")]
    public void Invalid_size_specs_are_rejected(string spec) =>
        Assert.Throws<FormatException>(() => SizeSpec.Parse(spec));

    [Fact]
    public void Table_convenience_rows_use_cell_styles()
    {
        var (_, trace) = Render(Small(p => p.Content.Table(t =>
        {
            t.Columns("50", "*");
            t.HeaderCellStyle = c => c.TextStyle(s => s.Bold());
            t.CellStyle = c => c.PaddingLeft(5);
            t.Header("A", "B");
            t.Row("1", "2");
        })));
        Assert.Equal("Lato-Bold", trace.Single(t => t.Text == "A").FontName);
        Assert.Equal(15, trace.Single(t => t.Text == "1").X, 6);
        Assert.Equal(65, trace.Single(t => t.Text == "2").X, 6);
    }

    [Fact]
    public void Document_can_be_written_repeatedly_with_identical_output()
    {
        var doc = Small(p => p.Content.Text("same"));
        doc.Info.CreationDate = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var first = doc.ToArray();
        Assert.Equal(first, doc.ToArray());

        var path = Path.Combine(Path.GetTempPath(), $"blitzpdf-{Guid.NewGuid():N}.pdf");
        try
        {
            doc.Save(path);
            Assert.Equal(first, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Metadata_and_compression_options_are_applied()
    {
        var doc = Small(p => p.Content.Text("meta"));
        doc.Info.Title = "Title čćž";
        doc.Info.Author = "Author";
        doc.Compression = CompressionLevel.NoCompression;
        var pdf = doc.ToArray();
        var s = PdfStructure.Parse(pdf);
        var info = s.DictionaryOf(s.InfoObject!.Value);
        Assert.Contains("/Author(Author)", info, StringComparison.Ordinal);
        Assert.Contains("/Title<FEFF", info, StringComparison.Ordinal);
        Assert.Empty(s.FindObjects("/FlateDecode"));
    }

    [Fact]
    public void Page_background_fills_whole_page()
    {
        var pdf = Small(p =>
        {
            p.Background = Color.FromHex("#00FF00");
            p.Content.Text("x");
        }).ToArray();
        var page = PdfRasterizer.Render(pdf, 0);
        Assert.Equal((0, 255, 0), page.Pixel(1, 1));
        Assert.Equal((0, 255, 0), page.Pixel(page.Width - 2, page.Height - 2));
    }

    [Fact]
    public void Bookmarks_form_a_nested_outline()
    {
        var doc = new PdfDocument().AddPage(new PageSize(200, 200), 10, page => page.Content.Column(c =>
        {
            c.Item().Bookmark("Chapter 1").Text("P1");
            c.Item().Bookmark("1.1", 1).Text("a");
            c.Item().Bookmark("1.2", 1).Text("b");
            c.Item().Bookmark("Chapter 2").Text("P2");
            c.Item().Bookmark("2.1", 1).Text("c");
        }));
        var s = PdfStructure.Parse(doc.ToArray());

        var root = s.DictionaryOf(Assert.Single(s.FindObjects("/Type/Outlines")));
        Assert.Contains("/Count 5", root, StringComparison.Ordinal);
        var items = s.FindObjects("/Dest[").Select(n => (n, d: s.DictionaryOf(n))).ToDictionary(x => Regex.Match(x.d, @"/Title\((.*?)\)").Groups[1].Value, x => (x.n, x.d));
        Assert.Equal(5, items.Count);
        Assert.Contains($"/First {items["1.1"].n} 0 R", items["Chapter 1"].d, StringComparison.Ordinal);
        Assert.Contains($"/Last {items["1.2"].n} 0 R", items["Chapter 1"].d, StringComparison.Ordinal);
        Assert.Contains($"/Next {items["Chapter 2"].n} 0 R", items["Chapter 1"].d, StringComparison.Ordinal);
        Assert.Contains($"/Parent {items["Chapter 1"].n} 0 R", items["1.2"].d, StringComparison.Ordinal);
        Assert.DoesNotContain("/Next", items["1.2"].d, StringComparison.Ordinal);
        // Destination: top of the element in PDF coordinates (200 − margin 10).
        Assert.Contains("/XYZ 0 190 null", items["Chapter 1"].d, StringComparison.Ordinal);
    }

    [Fact]
    public void Image_and_link_in_api()
    {
        var png = Samples.TestPng.Encode(new Samples.TestPng.Spec(2, 8) { Pixel = _ => [255, 0, 0] });
        var image = BlitzPdf.Images.Image.FromBytes(png);
        var pdf = Small(p => p.Content.Row(r =>
        {
            r.Constant(50).Link("https://example.com").Image(image);
            r.Relative().Image(image, ImageFit.Area);
        })).ToArray();
        var s = PdfStructure.Parse(pdf);
        Assert.Single(s.FindObjects("/Subtype/Image"));
        Assert.Single(s.FindObjects("/Subtype/Link"));
    }
}
