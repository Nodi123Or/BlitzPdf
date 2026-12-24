using BlitzPdf.Fonts;
using BlitzPdf.Images;
using BlitzPdf.Layout;
using BlitzPdf.Operations;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Layout;

/// <summary>Errors found while the documentation was written: messages, flip, auto widths, fonts, metadata.</summary>
public class ReportedBugTests
{
    private static (byte[] Pdf, List<TextTrace> Trace) Render(PdfDocument doc)
    {
        var trace = new List<TextTrace>();
        using var ms = new MemoryStream();
        doc.WriteTo(ms, trace);
        return (ms.ToArray(), trace);
    }

    private static PdfDocument Small(Action<Box> compose)
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        doc.AddPage(new PageSize(200, 200), 20, page => compose(page.Content));
        return doc;
    }

    private static readonly Color Red = new(255, 0, 0);

    private static bool IsRed((int R, int G, int B) p) => p.R > 200 && p.G < 60 && p.B < 60;

    private static string Lines(int count) => string.Join("\n", Enumerable.Range(0, count));

    [Fact]
    public void Fixed_height_error_names_the_box()
    {
        var ex = Assert.Throws<LayoutException>(() => Render(Small(b => b.Column(c =>
            c.Item().DebugPointer("totals").Height(30).Text(Lines(10))))));
        Assert.Contains("fixed height of 30 pt", ex.Message, StringComparison.Ordinal);
        Assert.Contains("\"totals\"", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_innermost_name_is_added()
    {
        var ex = Assert.Throws<LayoutException>(() => Render(Small(b => b.DebugPointer("outer").Column(c =>
            c.Item().DebugPointer("inner").Height(30).Text(Lines(10))))));
        Assert.Contains("\"inner\"", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\"outer\"", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Content_that_does_not_fit_reports_the_page_it_is_on_and_the_name()
    {
        var ex = Assert.Throws<LayoutException>(() => Render(Small(b => b.Column(c =>
            c.Item().DebugPointer("totals").ShowEntire().Text(Lines(40))))));
        Assert.Contains("page 1.", ex.Message, StringComparison.Ordinal);
        Assert.Contains("\"totals\" > ShowEntire", ex.Message, StringComparison.Ordinal);

        ex = Assert.Throws<LayoutException>(() => Render(Small(b => b.Column(c =>
            c.Item().DebugPointer("logo box").Width(300).Height(20).Background(Red)))));
        Assert.Contains("page 1.", ex.Message, StringComparison.Ordinal);
        Assert.Contains("\"logo box\"", ex.Message, StringComparison.Ordinal);

        ex = Assert.Throws<LayoutException>(() => Render(Small(b => b.Column(c =>
            c.Item().DebugPointer("big").MinHeight(400).Background(Red)))));
        Assert.Contains("\"big\"", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Content_that_does_not_fit_after_other_pages_reports_the_right_page()
    {
        var ex = Assert.Throws<LayoutException>(() => Render(Small(b => b.Column(c =>
        {
            c.Item().Text(Lines(20)); // one page and a part of the second
            c.Item().DebugPointer("totals").ShowEntire().Text(Lines(40));
        }))));
        Assert.True(ex.Message.Contains("page 3.", StringComparison.Ordinal), ex.Message);
    }

    [Fact]
    public void Table_cell_error_says_which_column_and_how_wide()
    {
        var ex = Assert.Throws<LayoutException>(() => Render(Small(b => b.DebugPointer("prices").Table(t =>
        {
            t.Columns("80", "80");
            t.Cell().Text("a");
            t.Cell().Width(300).Height(20).Background(Red);
        }))));
        Assert.Contains("column 2", ex.Message, StringComparison.Ordinal);
        Assert.Contains("80 pt wide", ex.Message, StringComparison.Ordinal);
        Assert.Contains("\"prices\"", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Flip_mirrors_in_the_space_the_box_is_given()
    {
        // A column item is as wide as the column: the background fills it, and the text moves to the other side.
        var (pdf, _) = Render(Small(b => b.Column(c =>
            c.Item().FlipHorizontal().Row(r =>
            {
                r.Constant(20).Height(20).Background(Red);
                r.Relative();
            }))));
        var image = PdfRasterizer.Render(pdf, 0, 1.0);
        Assert.True(IsRed(image.Pixel(170, 30)));   // the right end of the 160 pt wide content area
        Assert.False(IsRed(image.Pixel(30, 30)));

        (pdf, _) = Render(Small(b => b.Column(c => c.Item().FlipHorizontal().Background(Red).Text("Flip"))));
        image = PdfRasterizer.Render(pdf, 0, 1.0);
        Assert.True(IsRed(image.Pixel(175, 30)));   // the background is as wide as without the flip
    }

    [Fact]
    public void Auto_item_that_is_hidden_on_the_first_page_gets_its_width_on_later_pages()
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        doc.AddPage(new PageSize(200, 200), 20, page =>
        {
            page.Header.Row(r =>
            {
                r.Relative().Text("report");
                r.Auto().ShowIf(p => p.PageNumber % 2 == 0).Text("even page");
            });
            page.Content.Text(Lines(30));
        });
        var (_, trace) = Render(doc);
        Assert.Contains(trace, t => t.Page == 2 && t.Text == "even page");
        Assert.DoesNotContain(trace, t => t.Page == 1 && t.Text.Contains("even", StringComparison.Ordinal));

        var (_, decorated) = Render(Small(b => b.Decoration(d =>
        {
            d.Before.Row(r =>
            {
                r.Relative().Text("list");
                r.Auto().SkipOnce().Text("continued");
            });
            d.Content.Text(Lines(30));
        })));
        Assert.Contains(decorated, t => t.Page == 2 && t.Text == "continued");
        Assert.DoesNotContain(decorated, t => t.Page == 1 && t.Text == "continued");
    }

    [Fact]
    public void Narrow_face_does_not_replace_the_normal_face_of_its_family()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var narrow = Path.Combine(folder, "ARIALN.TTF");
        if (!OperatingSystem.IsWindows() || !File.Exists(narrow))
            return;
        Assert.Equal("Arial Narrow", FontFace.Load(File.ReadAllBytes(narrow)).FamilyName);
        Assert.Equal("Arial", FontFace.Load(File.ReadAllBytes(Path.Combine(folder, "arial.ttf"))).FamilyName);
    }

    [Fact]
    public void Fallback_family_that_is_not_registered_is_an_error_when_it_is_needed()
    {
        var fonts = FontLibrary.Default.Clone();
        fonts.SetFallbackFamilies("Nope");
        var doc = new PdfDocument { Fonts = fonts };
        doc.AddPage(PageSize.A4, 20, page => page.Content.Text("\u05D0"));
        var ex = Assert.Throws<KeyNotFoundException>(() => doc.ToArray());
        Assert.Contains("'Nope'", ex.Message, StringComparison.Ordinal);

        doc = new PdfDocument { TextStyle = TextStyle.Default.WithFont("Lato", "Nope") };
        doc.AddPage(PageSize.A4, 20, page => page.Content.Text("\u05D0"));
        Assert.Throws<KeyNotFoundException>(() => doc.ToArray());

        // Text that needs no fallback is not affected.
        doc = new PdfDocument { TextStyle = TextStyle.Default.WithFont("Lato", "Nope") };
        doc.AddPage(PageSize.A4, 20, page => page.Content.Text("plain"));
        Assert.NotEmpty(doc.ToArray());
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("<rdf:Description rdf:about=\"\">")]
    [InlineData("<x xmlns=\"urn:x\"/>")]
    public void Metadata_fragment_that_is_not_rdf_is_refused(string fragment)
    {
        Assert.Throws<ArgumentException>(() => new PdfDocument().ExtendMetadata(fragment));
        var pdf = Small(b => b.Text("x")).ToArray();
        Assert.Throws<ArgumentException>(() => PdfOperation.Load(pdf).ExtendMetadata(fragment));
    }

    [Fact]
    public void Metadata_fragment_with_a_description_is_accepted()
    {
        const string fragment = "<rdf:Description rdf:about=\"\" xmlns:my=\"urn:my\"><my:Id>7</my:Id></rdf:Description>";
        var pdf = Small(b => b.Text("x")).ExtendMetadata(fragment).ToArray();
        Assert.NotEmpty(PdfOperation.Load(pdf).ExtendMetadata(fragment).ToArray());
    }

    [Fact]
    public void Exported_png_has_its_resolution()
    {
        var png = Small(b => b.Text("x")).ToImages(new ImageExportOptions { Dpi = 150 })[0];
        var image = Image.FromBytes(png);
        Assert.Equal(150, image.DpiX, 0.5);
        Assert.Equal(150, image.DpiY, 0.5);
    }
}
