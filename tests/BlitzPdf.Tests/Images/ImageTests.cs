using System.Buffers.Binary;
using System.IO.Compression;
using BlitzPdf.Images;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Images;

public class ImageTests
{
    private static readonly Color[] Quadrants = [Color.FromHex("#FF0000"), Color.FromHex("#00FF00"), Color.FromHex("#0000FF"), Color.White];

    private static byte[] RenderImage(Image image, int pages = 1)
    {
        using var ms = new MemoryStream();
        using (var writer = new PdfDocumentWriter(ms))
        {
            using var cs = new ContentStream();
            for (var p = 0; p < pages; p++)
            {
                cs.Clear();
                cs.SaveState();
                cs.Transform(1, 0, 0, -1, 0, 100);
                cs.DrawImage(writer.GetImage(image), 0, 0, 100, 100);
                cs.RestoreState();
                writer.AddPage(100, 100, cs);
            }
            writer.Close();
        }
        return ms.ToArray();
    }

    /// <summary>Color at the center of a quadrant (0 top-left … 3 bottom-right) on a 100 × 100 pt render.</summary>
    private static (int R, int G, int B) Sample(RasterPage page, int quadrant)
    {
        var x = (quadrant % 2 == 0 ? 0.25 : 0.75) * page.Width;
        var y = (quadrant < 2 ? 0.25 : 0.75) * page.Height;
        return page.Pixel((int)x, (int)y);
    }

    private static void AssertColor((int R, int G, int B) expected, (int R, int G, int B) actual, int tolerance, string what)
    {
        Assert.True(Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance,
            $"{what}: expected {expected}, got {actual}");
    }

    private static (int, int, int) Rgb(Color c) => (c.R, c.G, c.B);

    private static readonly (int, int, int) WhiteRgb = (255, 255, 255);

    public static TheoryData<string> PngCases => new(PngSpecs.Keys);

    /// <summary>All color types/bit depths, with and without interlacing, plus transparency (expected: white background).</summary>
    private static readonly Dictionary<string, (TestPng.Spec Spec, (int, int, int)[] Expected)> PngSpecs = BuildSpecs();

    private static Dictionary<string, (TestPng.Spec, (int, int, int)[])> BuildSpecs()
    {
        var d = new Dictionary<string, (TestPng.Spec, (int, int, int)[])>();
        var rgbExpected = Quadrants.Select(Rgb).ToArray();

        foreach (var interlace in new[] { false, true })
        {
            var suffix = interlace ? "-adam7" : "";
            foreach (var depth in new[] { 8, 16 })
            {
                var max = (1 << depth) - 1;
                d[$"rgb{depth}{suffix}"] = (new TestPng.Spec(2, depth, interlace)
                {
                    Pixel = q => [Quadrants[q].R * max / 255, Quadrants[q].G * max / 255, Quadrants[q].B * max / 255],
                }, rgbExpected);
                d[$"rgba{depth}{suffix}"] = (new TestPng.Spec(6, depth, interlace)
                {
                    // Blue quadrant fully transparent → white page background.
                    Pixel = q => [Quadrants[q].R * max / 255, Quadrants[q].G * max / 255, Quadrants[q].B * max / 255, q == 2 ? 0 : max],
                }, [rgbExpected[0], rgbExpected[1], WhiteRgb, rgbExpected[3]]);
                d[$"graya{depth}{suffix}"] = (new TestPng.Spec(4, depth, interlace)
                {
                    Pixel = q => [q * max / 3, q == 1 ? 0 : max],
                }, [(0, 0, 0), WhiteRgb, (170, 170, 170), WhiteRgb]);
            }
            foreach (var depth in new[] { 1, 2, 4, 8, 16 })
            {
                var max = (1 << depth) - 1;
                d[$"gray{depth}{suffix}"] = (new TestPng.Spec(0, depth, interlace)
                {
                    Pixel = q => [depth == 1 ? q % 2 : q * max / 3],
                }, Enumerable.Range(0, 4).Select(q =>
                {
                    var v = depth == 1 ? q % 2 * 255 : q * max / 3 * 255 / max;
                    return (v, v, v);
                }).ToArray());
            }
            byte[] palette = [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255];
            foreach (var depth in new[] { 2, 4, 8 })
            {
                d[$"palette{depth}{suffix}"] = (new TestPng.Spec(3, depth, interlace) { Palette = palette, Pixel = q => [q] }, rgbExpected);
            }
            d[$"palette-trns{suffix}"] = (new TestPng.Spec(3, 8, interlace)
            {
                Palette = palette,
                Transparency = [255, 255, 0], // blue is transparent
                Pixel = q => [q],
            }, [rgbExpected[0], rgbExpected[1], WhiteRgb, rgbExpected[3]]);
            d[$"rgb-colorkey{suffix}"] = (new TestPng.Spec(2, 8, interlace)
            {
                Transparency = [0, 0, 0, 0, 0, 255], // blue is the "transparent color"
                Pixel = q => [Quadrants[q].R, Quadrants[q].G, Quadrants[q].B],
            }, [rgbExpected[0], rgbExpected[1], WhiteRgb, rgbExpected[3]]);
        }
        return d;
    }

    [Theory]
    [MemberData(nameof(PngCases))]
    public void Png_renders_with_correct_colors(string name)
    {
        var (spec, expected) = PngSpecs[name];
        var image = Image.FromBytes(TestPng.Encode(spec));
        Assert.Equal(ImageFormat.Png, image.Format);
        Assert.Equal((16, 16), (image.Width, image.Height));

        var pdf = RenderImage(image);
        PdfStructure.Parse(pdf);
        var page = PdfRasterizer.Render(pdf, 0);
        for (var q = 0; q < 4; q++)
            AssertColor(expected[q], Sample(page, q), 3, $"{name}, quadrant {q}");
    }

    [Theory]
    [InlineData("rgb8", true)]
    [InlineData("gray4", true)]
    [InlineData("palette8", true)]
    [InlineData("rgb-colorkey", true)]
    [InlineData("rgba8", false)]
    [InlineData("rgb8-adam7", false)]
    [InlineData("palette-trns", false)]
    public void Png_without_alpha_is_embedded_without_decoding(string name, bool passthrough)
    {
        var png = TestPng.Encode(PngSpecs[name].Spec);
        var data = Image.FromBytes(png).Prepare();
        Assert.Equal(passthrough, data.Entries.AsSpan().IndexOf("/Predictor 15"u8) >= 0);
        if (passthrough)
            Assert.True(png.AsSpan().IndexOf(data.Data.AsSpan(0, 16)) > 0, "IDAT data must be passed through unchanged");
    }

    [Fact]
    public void Opaque_rgba_has_no_soft_mask()
    {
        var spec = new TestPng.Spec(6, 8) { Pixel = q => [Quadrants[q].R, Quadrants[q].G, Quadrants[q].B, 255] };
        Assert.Null(Image.FromBytes(TestPng.Encode(spec)).Prepare().Alpha);
    }

    [Fact]
    public void Jpeg_is_embedded_unchanged()
    {
        var jpeg = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"));
        var image = Image.FromBytes(jpeg);
        Assert.Equal(ImageFormat.Jpeg, image.Format);
        Assert.Equal((64, 48), (image.Width, image.Height));

        var pdf = RenderImage(image);
        Assert.True(pdf.AsSpan().IndexOf(jpeg) > 0, "JPEG bytes must be in the PDF unchanged");
        var s = PdfStructure.Parse(pdf);
        Assert.Contains("/DCTDecode", s.DictionaryOf(Assert.Single(s.FindObjects("/Subtype/Image"))), StringComparison.Ordinal);

        var page = PdfRasterizer.Render(pdf, 0);
        for (var q = 0; q < 4; q++)
            AssertColor(Rgb(Quadrants[q]), Sample(page, q), 40, $"JPEG quadrant {q}");
    }

    [Fact]
    public void Same_image_on_every_page_is_embedded_once()
    {
        var image = Image.FromBytes(TestPng.Encode(PngSpecs["rgba8"].Spec));
        var pdf = RenderImage(image, pages: 5);
        var s = PdfStructure.Parse(pdf);
        // Image + its SMask: exactly two image objects regardless of the page count.
        Assert.Equal(2, s.FindObjects("/Subtype/Image").Count());
        Assert.Equal(5, PdfRasterizer.PageCount(pdf));
    }

    [Fact]
    public void Logo_in_header_is_embedded_once_and_scaled_to_width()
    {
        var logo = Image.FromBytes(TestPng.Encode(PngSpecs["rgb8"].Spec));
        var header = new ConstrainedElement(new ImageElement(logo)) { MaxWidth = 40 };
        var text = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"row {i}"));
        using var ms = new MemoryStream();
        using (var writer = new PdfDocumentWriter(ms))
        {
            DocumentRenderer.Render(writer,
            [
                new PageTemplate { Size = new PageSize(200, 200), Margin = 10, Header = header, Content = new TextElement(text, new TextStyle { FontSize = 9 }) },
            ]);
            writer.Close();
        }
        var pdf = ms.ToArray();
        var s = PdfStructure.Parse(pdf);
        Assert.True(PdfRasterizer.PageCount(pdf) > 1);
        Assert.Single(s.FindObjects("/Subtype/Image"));

        // Header: 40 × 40 pt in the top-left corner (10, 10); the center of logo quadrant 0 is red.
        var page = PdfRasterizer.Render(pdf, 1);
        var scale = page.Width / 200.0;
        AssertColor((255, 0, 0), page.Pixel((int)(20 * scale), (int)(20 * scale)), 3, "logo on page 2");
    }

    [Fact]
    public void Image_element_scaling_modes()
    {
        var wide = Image.FromBytes(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg")));
        var page = new PageContext { PageNumber = 1 };
        Assert.Equal(SpacePlan.Full(100, 75), new ImageElement(wide).Measure(page, 100, 200));
        Assert.Equal(SpacePlan.Full(80, 60), new ImageElement(wide, ImageScaling.FitArea).Measure(page, 100, 60));
        Assert.Equal(SpacePlan.Full(40, 30), new ImageElement(wide, ImageScaling.FitHeight).Measure(page, 100, 30));
        Assert.Equal(SpacePlan.Full(100, 10), new ImageElement(wide, ImageScaling.Resize).Measure(page, 100, 10));
        Assert.True(new ImageElement(wide).Measure(page, 100, 50).IsWrap); // 75 pt does not fit → next page
        Assert.Equal(SpacePlan.Full(100, 75), new ImageElement(wide, ImageScaling.FitArea).Measure(page, 100, double.PositiveInfinity));
    }

    [Fact]
    public void Prepared_data_is_shared_between_documents()
    {
        var image = Image.FromBytes(TestPng.Encode(PngSpecs["rgba8"].Spec));
        Assert.Same(image.Prepare(), image.Prepare());
        Assert.Equal(RenderImage(image), RenderImage(image));
    }

    [Fact]
    public void Dpi_is_read_from_png_and_jpeg()
    {
        var png = Image.FromBytes(TestPng.Encode(new TestPng.Spec(0, 8) { Dpi = (300, 150), Pixel = _ => [0] }));
        png.Prepare();
        Assert.Equal(300, png.DpiX, 0);
        Assert.Equal(150, png.DpiY, 0);

        var jpeg = Image.FromBytes(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg")));
        Assert.Equal(0, jpeg.DpiX); // JFIF without a unit (pixel aspect ratio only)
    }

    [Fact]
    public void Invalid_images_are_rejected()
    {
        Assert.Throws<ImageFormatException>(() => Image.FromBytes([1, 2, 3, 4, 5]));
        Assert.Throws<ImageFormatException>(() => Image.FromBytes([0xFF, 0xD8, 0xFF, 0xD9]));

        var png = TestPng.Encode(PngSpecs["rgba8"].Spec);
        var badCrc = (byte[])png.Clone();
        badCrc[30] ^= 0xFF; // in the IHDR chunk
        Assert.Throws<ImageFormatException>(() => Image.FromBytes(badCrc).Prepare());

        var truncated = png.AsSpan(0, png.Length / 2).ToArray();
        Assert.Throws<ImageFormatException>(() => Image.FromBytes(truncated).Prepare());
    }
}
