using BlitzPdf.Fonts;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Api;

/// <summary>Page and document features: page sizes that follow content, foreground, merging, units, metadata.</summary>
public class DocumentFeatureTests
{
    private static (byte[] Pdf, List<TextTrace> Trace) Render(PdfDocument doc)
    {
        var trace = new List<TextTrace>();
        using var ms = new MemoryStream();
        doc.WriteTo(ms, trace);
        return (ms.ToArray(), trace);
    }

    private static (double Width, double Height) PageSizeOf(byte[] pdf, int page = 0)
    {
        var raster = PdfRasterizer.Render(pdf, page, 1.0);
        return (raster.Width, raster.Height);
    }

    [Fact]
    public void Continuous_page_is_as_long_as_its_content()
    {
        static byte[] Receipt(int lines)
        {
            var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
            doc.AddPage(page =>
            {
                page.ContinuousSize(150);
                page.Margin = 10;
                page.Content.Text(string.Join("\n", Enumerable.Range(0, lines).Select(i => $"item {i}")));
            });
            return doc.ToArray();
        }
        var small = Receipt(5);
        var large = Receipt(200);
        Assert.Equal(1, PdfRasterizer.PageCount(small));
        Assert.Equal(1, PdfRasterizer.PageCount(large));
        Assert.Equal((150, 80), PageSizeOf(small));       // 5 × 12 pt + margins
        Assert.Equal((150, 2420), PageSizeOf(large));     // 200 × 12 pt + margins
    }

    [Fact]
    public void Page_grows_between_min_and_max_size_and_then_breaks()
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        doc.AddPage(page =>
        {
            page.MinSize = new PageSize(200, 100);
            page.MaxSize = new PageSize(200, 300);
            page.Margin = 10;
            page.Content.Text(string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line {i}")));
        });
        var (pdf, trace) = Render(doc);
        Assert.Equal(2, PdfRasterizer.PageCount(pdf));
        // 23 lines of 12 pt fit under the maximum; the page is as high as they are.
        Assert.Equal(23, trace.Count(t => t.Page == 1));
        Assert.Equal((200, 296), PageSizeOf(pdf, 0));
        var rest = trace.Count(t => t.Page == 2);
        Assert.Equal((200, Math.Max(100, rest * 12 + 20)), PageSizeOf(pdf, 1));
    }

    [Fact]
    public void Continuous_page_keeps_header_and_footer()
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        doc.AddPage(page =>
        {
            page.ContinuousSize(150);
            page.Margin = 10;
            page.Header.Text("HEAD");
            page.Content.Text("a\nb\nc");
            page.Footer.Text("FOOT");
        });
        var (pdf, trace) = Render(doc);
        Assert.Equal((150, 80), PageSizeOf(pdf));
        Assert.True(trace.Single(t => t.Text == "FOOT").Baseline > trace.Single(t => t.Text == "c").Baseline);
        Assert.True(trace.Single(t => t.Text == "FOOT").Baseline < 80);
    }

    [Fact]
    public void Foreground_is_painted_over_the_content()
    {
        var doc = new PdfDocument();
        doc.AddPage(new PageSize(200, 200), 0, page =>
        {
            page.Content.Background(new Color(0, 0, 255));
            page.Foreground = (layers, info) => layers.Layer().Margin(50).Background(new Color(255, 0, 0));
        });
        var raster = PdfRasterizer.Render(doc.ToArray(), 0, 1.0);
        Assert.True(raster.Pixel(100, 100).R > 200 && raster.Pixel(100, 100).B < 60);
        Assert.True(raster.Pixel(20, 20).B > 200 && raster.Pixel(20, 20).R < 60);
    }

    private static PdfDocument Numbered(string name, int lines, double size)
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(size) };
        doc.AddPage(new PageSize(200, 200), 10, page =>
        {
            page.Content.Text(string.Join("\n", Enumerable.Range(0, lines).Select(i => $"{name}{i}")));
            page.Footer.Text(t =>
            {
                t.Span($"{name}:");
                t.PageNumber();
                t.Span("/");
                t.TotalPages();
            });
        });
        return doc;
    }

    [Fact]
    public void Merge_keeps_page_numbers_of_each_document()
    {
        var merged = PdfDocument.Merge(Numbered("a", 20, 10), Numbered("b", 20, 10));
        var pdf = merged.ToArray();
        Assert.Equal(4, PdfRasterizer.PageCount(pdf));
        Assert.Contains("a:1/2", PdfRasterizer.PageText(pdf, 0), StringComparison.Ordinal);
        Assert.Contains("a:2/2", PdfRasterizer.PageText(pdf, 1), StringComparison.Ordinal);
        Assert.Contains("b:1/2", PdfRasterizer.PageText(pdf, 2), StringComparison.Ordinal);
        Assert.Contains("b:2/2", PdfRasterizer.PageText(pdf, 3), StringComparison.Ordinal);
    }

    [Fact]
    public void Merge_with_continuous_page_numbers()
    {
        var merged = PdfDocument.Merge([Numbered("a", 20, 10), Numbered("b", 20, 10)], continuousPageNumbers: true);
        var pdf = merged.ToArray();
        Assert.Contains("a:1/4", PdfRasterizer.PageText(pdf, 0), StringComparison.Ordinal);
        Assert.Contains("b:4/4", PdfRasterizer.PageText(pdf, 3), StringComparison.Ordinal);
    }

    [Fact]
    public void Merged_parts_keep_their_own_text_style()
    {
        var merged = PdfDocument.Merge(Numbered("a", 2, 10), Numbered("b", 2, 16));
        var (_, trace) = Render(merged);
        Assert.Equal(10, trace.First(t => t.Text == "a0").FontSize);
        Assert.Equal(16, trace.First(t => t.Text == "b0").FontSize);
        // The sources are untouched and can still be rendered alone.
        Assert.Equal(1, PdfRasterizer.PageCount(Numbered("a", 2, 10).ToArray()));
    }

    [Fact]
    public void Units_convert_to_points()
    {
        Assert.Equal(72, 1.Inch());
        Assert.Equal(72, 25.4.Mm(), 9);
        Assert.Equal(72, 2.54.Cm(), 9);
        Assert.Equal(864, 1.Feet());
        Assert.Equal(72, 1000.Mil(), 9);
        Assert.Equal(PageSize.A4, PageSize.FromCentimeters(21, 29.7));
        Assert.Equal(new PageSize(612, 792), PageSize.FromInches(8.5, 11));
    }

    [Fact]
    public void Standard_page_sizes()
    {
        Assert.Equal(841.0.Mm(), PageSize.A0.Width, 6);
        Assert.Equal(1189.0.Mm(), PageSize.A0.Height, 6);
        Assert.Equal(26.0.Mm(), PageSize.A10.Width, 6);
        Assert.Equal(176.0.Mm(), PageSize.B5.Width, 6);
        Assert.Equal(229.0.Mm(), PageSize.C5.Height, 6);
        Assert.Equal(324.0.Mm(), PageSize.C4.Height, 6);
        Assert.Equal(new PageSize(792, 1224), PageSize.Tabloid);
        Assert.Equal(PageSize.Tabloid.Landscape(), PageSize.Ledger);
    }

    [Fact]
    public void Language_is_written_to_the_catalog()
    {
        var doc = new PdfDocument { Info = { Language = "bs-BA" } };
        doc.AddPage(page => page.Content.Text("x"));
        var structure = PdfStructure.Parse(doc.ToArray());
        Assert.Contains("/Lang(bs-BA)", structure.DictionaryOf(structure.RootObject), StringComparison.Ordinal);
    }

    [Fact]
    public void Material_palette_and_placeholders()
    {
        Assert.Equal(Color.FromHex("#2196F3"), Colors.Blue.Medium);
        Assert.Equal(Color.FromHex("#FAFAFA"), Colors.Grey.Lighten5);
        Assert.Equal(Color.FromHex("#DD2C00"), Colors.DeepOrange.Accent4);

        Placeholders.Seed(7);
        var first = (Placeholders.Sentence(), Placeholders.Name(), Placeholders.Price(), Placeholders.Color());
        Placeholders.Seed(7);
        var second = (Placeholders.Sentence(), Placeholders.Name(), Placeholders.Price(), Placeholders.Color());
        Assert.Equal(first, second);
        Assert.EndsWith(".", first.Item1, StringComparison.Ordinal);
        Assert.Contains("@", Placeholders.Email(), StringComparison.Ordinal);
        Assert.StartsWith("Lorem ipsum", Placeholders.LoremIpsum(), StringComparison.Ordinal);
    }

    [Fact]
    public void Fonts_are_registered_from_a_directory_and_from_embedded_resources()
    {
        var fonts = new FontLibrary();
        var count = fonts.RegisterDirectory(Path.Combine(AppContext.BaseDirectory, "TestFonts"));
        Assert.True(count >= 3, $"registered {count}");
        Assert.Contains("Noto Sans Armenian", fonts.Families);
        Assert.Throws<DirectoryNotFoundException>(() => fonts.RegisterDirectory(Path.Combine(AppContext.BaseDirectory, "no-such-folder")));

        var embedded = new FontLibrary();
        var face = embedded.RegisterEmbeddedResource(typeof(FontLibrary).Assembly, "Lato-Regular.ttf");
        Assert.Equal("Lato", face.FamilyName);
        Assert.Throws<FileNotFoundException>(() => embedded.RegisterEmbeddedResource(typeof(FontLibrary).Assembly, "Nope.ttf"));
    }

    /// <summary>For example Noto Color Emoji, which is installed on most Linux desktops: pictures instead of outlines.</summary>
    [Fact]
    public void Fonts_that_cannot_be_used_are_skipped_when_a_folder_is_registered()
    {
        var folder = Directory.CreateTempSubdirectory("blitzpdf-fonts-").FullName;
        try
        {
            var font = File.ReadAllBytes(BlitzPdf.Tests.Infrastructure.TestFiles.TestFont("NotoSans-Regular.ttf"));
            File.WriteAllBytes(Path.Combine(folder, "good.ttf"), font);
            var bitmap = (byte[])font.Clone();
            var glyf = bitmap.AsSpan().IndexOf("glyf"u8);
            "CBDT"u8.CopyTo(bitmap.AsSpan(glyf)); // no outlines any more
            Assert.Throws<FontFormatException>(() => FontFace.Load(bitmap));
            File.WriteAllBytes(Path.Combine(folder, "a-bitmap.ttf"), bitmap);
            File.WriteAllBytes(Path.Combine(folder, "b-cut.ttf"), font[..2000]);
            File.WriteAllText(Path.Combine(folder, "c-text.ttf"), "not a font");
            File.WriteAllBytes(Path.Combine(folder, "d-empty.ttf"), []);

            var fonts = new FontLibrary();
            Assert.Equal(1, fonts.RegisterDirectory(folder));
            Assert.Equal("Noto Sans", Assert.Single(fonts.Families));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void System_fonts_can_be_registered()
    {
        var fonts = new FontLibrary();
        var count = fonts.RegisterSystemFonts();
        if (FontLibrary.SystemFontFolders().Count > 0 && OperatingSystem.IsWindows())
            Assert.True(count > 0);
        Assert.Equal(count > 0, fonts.Families.Count > 0);
    }
}
