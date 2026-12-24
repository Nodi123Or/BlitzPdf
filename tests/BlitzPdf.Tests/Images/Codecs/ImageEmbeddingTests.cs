using System.Buffers.Binary;
using System.Text.RegularExpressions;
using BlitzPdf.Images;
using BlitzPdf.Images.Codecs;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Images.Codecs;

/// <summary>BMP and WebP in a PDF, the resolution limit, lossy recompression and EXIF orientation: checked through PDFium.</summary>
public class ImageEmbeddingTests
{
    private static readonly (byte R, byte G, byte B)[] Quadrants = [(255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 255)];

    /// <summary>Four quadrants (red, green, blue, white); <paramref name="alpha"/> gives the alpha of each.</summary>
    private static byte[] QuadrantImage(int width, int height, Func<int, byte>? alpha = null)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var q = (x >= width / 2 ? 1 : 0) + (y >= height / 2 ? 2 : 0);
                var i = (y * width + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (Quadrants[q].R, Quadrants[q].G, Quadrants[q].B, alpha?.Invoke(q) ?? 255);
            }
        }
        return rgba;
    }

    private static byte[] Bmp24(byte[] rgba, int width, int height)
    {
        var stride = (width * 3 + 3) / 4 * 4;
        var file = new byte[54 + stride * height];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22), height);
        file[26] = 1;
        file[28] = 24;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var s = (y * width + x) * 4;
                var d = 54 + (height - 1 - y) * stride + x * 3;
                (file[d], file[d + 1], file[d + 2]) = (rgba[s + 2], rgba[s + 1], rgba[s]);
            }
        }
        return file;
    }

    /// <summary>One 100 × 100 pt page per draw; every draw fills <paramref name="sizePt"/> × <paramref name="sizePt"/> from the top-left corner.</summary>
    private static byte[] Render(Action<PdfDocumentWriter>? configure, params (Image Image, double SizePt)[] draws)
    {
        using var ms = new MemoryStream();
        using (var writer = new PdfDocumentWriter(ms))
        {
            configure?.Invoke(writer);
            using var cs = new ContentStream();
            foreach (var (image, size) in draws)
            {
                cs.Clear();
                cs.SaveState();
                cs.Transform(1, 0, 0, -1, 0, 100);
                cs.DrawImage(writer.GetImage(image, size, size), 0, 0, size, size);
                cs.RestoreState();
                writer.AddPage(100, 100, cs);
            }
            writer.Close();
        }
        return ms.ToArray();
    }

    private static byte[] Render(Image image, double sizePt = 100) => Render(null, (image, sizePt));

    private static (int R, int G, int B) Sample(RasterPage page, int quadrant, double sizePt = 100)
    {
        var scale = page.Width / 100.0;
        var x = (quadrant % 2 == 0 ? 0.25 : 0.75) * sizePt * scale;
        var y = (quadrant < 2 ? 0.25 : 0.75) * sizePt * scale;
        return page.Pixel((int)x, (int)y);
    }

    private static void AssertColor((int R, int G, int B) expected, (int R, int G, int B) actual, int tolerance, string what) =>
        Assert.True(Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance,
            $"{what}: expected {expected}, got {actual}");

    private static void AssertQuadrants(byte[] pdf, int tolerance, string what, int page = 0, double sizePt = 100, Func<int, (int, int, int)>? expected = null)
    {
        var raster = PdfRasterizer.Render(pdf, page);
        for (var q = 0; q < 4; q++)
            AssertColor(expected?.Invoke(q) ?? (Quadrants[q].R, Quadrants[q].G, Quadrants[q].B), Sample(raster, q, sizePt), tolerance, $"{what}, quadrant {q}");
    }

    /// <summary>Dictionaries of the image XObjects in the file (soft masks included).</summary>
    private static List<string> ImageDictionaries(byte[] pdf)
    {
        var s = PdfStructure.Parse(pdf);
        return s.FindObjects("/Subtype/Image").Select(s.DictionaryOf).ToList();
    }

    private static (int Width, int Height) SizeOf(string dictionary)
    {
        var w = Regex.Match(dictionary, @"/Width (\d+)");
        var h = Regex.Match(dictionary, @"/Height (\d+)");
        return (int.Parse(w.Groups[1].Value), int.Parse(h.Groups[1].Value));
    }

    private static string Color(List<string> dictionaries) => Assert.Single(dictionaries, d => !d.Contains("/DeviceGray/BitsPerComponent 8/Filter/FlateDecode") || d.Contains("/SMask"));

    // ---- BMP and WebP --------------------------------------------------------------------------

    [Fact]
    public void Bmp_is_embedded_losslessly()
    {
        var image = Image.FromBytes(Bmp24(QuadrantImage(20, 12), 20, 12));
        Assert.Equal((ImageFormat.Bmp, 20, 12), (image.Format, image.Width, image.Height));
        var pdf = Render(image);
        AssertQuadrants(pdf, 3, "BMP");
        var dictionary = Assert.Single(ImageDictionaries(pdf));
        Assert.Contains("/FlateDecode", dictionary);
        Assert.Contains("/Predictor 15", dictionary);
        Assert.Equal((20, 12), SizeOf(dictionary));
    }

    [Fact]
    public void Lossless_webp_is_embedded_with_its_alpha_as_a_soft_mask()
    {
        var opaque = Image.FromBytes(ImageCodecs.EncodeWebp(QuadrantImage(20, 12), 20, 12, 75));
        Assert.Equal((ImageFormat.Webp, 20, 12), (opaque.Format, opaque.Width, opaque.Height));
        var pdf = Render(opaque);
        AssertQuadrants(pdf, 3, "WebP");
        Assert.Single(ImageDictionaries(pdf));
        Assert.Null(opaque.Prepare().Alpha);

        // The blue quadrant is transparent, the green one half transparent: white and light green on the white page.
        var transparent = Image.FromBytes(ImageCodecs.EncodeWebp(QuadrantImage(20, 12, q => q == 2 ? (byte)0 : q == 1 ? (byte)128 : (byte)255), 20, 12, 75));
        pdf = Render(transparent);
        AssertQuadrants(pdf, 4, "WebP with alpha", expected: q => q switch { 1 => (127, 255, 127), 2 => (255, 255, 255), _ => (Quadrants[q].R, Quadrants[q].G, Quadrants[q].B) });
        var dictionaries = ImageDictionaries(pdf);
        Assert.Equal(2, dictionaries.Count);
        Assert.Contains(dictionaries, d => d.Contains("/SMask"));
    }

    [Theory]
    [InlineData("Vp8Quality50", false)]
    [InlineData("Vp8Alpha", true)]
    [InlineData("Vp8LPhoto", false)]
    [InlineData("WebpAnimation", false)]
    public void Real_webp_files_render_like_their_pixels(string name, bool hasAlpha)
    {
        var entry = CodecTestFiles.Get(name);
        var image = Image.FromBytes(entry.Bytes);
        var (rgba, w, h) = ImageCodecs.DecodeToRgba(entry.Bytes);
        var pdf = Render(image);
        PdfStructure.Parse(pdf);
        Assert.Equal(hasAlpha ? 2 : 1, ImageDictionaries(pdf).Count);

        // One raster pixel per image pixel: the page is 100 pt, so render at w / 100 and compare everything (over white).
        using var ms = new MemoryStream();
        using (var writer = new PdfDocumentWriter(ms))
        {
            using var cs = new ContentStream();
            cs.SaveState();
            cs.Transform(1, 0, 0, -1, 0, h);
            cs.DrawImage(writer.GetImage(image), 0, 0, w, h);
            cs.RestoreState();
            writer.AddPage(w, h, cs);
            writer.Close();
        }
        var raster = PdfRasterizer.Render(ms.ToArray(), 0, 1.0);
        Assert.Equal((w, h), (raster.Width, raster.Height));
        var worst = 0;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                int a = rgba[i + 3];
                var (r, g, b) = raster.Pixel(x, y);
                worst = Math.Max(worst, Math.Abs(r - (rgba[i] * a + 255 * (255 - a)) / 255));
                worst = Math.Max(worst, Math.Abs(g - (rgba[i + 1] * a + 255 * (255 - a)) / 255));
                worst = Math.Max(worst, Math.Abs(b - (rgba[i + 2] * a + 255 * (255 - a)) / 255));
            }
        }
        Assert.True(worst <= 3, $"{name}: largest difference {worst}");
    }

    [Fact]
    public void Gray_images_are_embedded_with_one_channel()
    {
        var rgba = new byte[32 * 32 * 4];
        for (var i = 0; i < rgba.Length; i += 4)
            (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = ((byte)(i / 16), (byte)(i / 16), (byte)(i / 16), 255);
        var dictionary = Assert.Single(ImageDictionaries(Render(Image.FromBytes(ImageCodecs.EncodeWebp(rgba, 32, 32, 75)))));
        Assert.Contains("/DeviceGray", dictionary);
        Assert.Contains("/Colors 1", dictionary);
    }

    // ---- Resolution limit ----------------------------------------------------------------------

    [Fact]
    public void Raster_dpi_downscales_to_the_drawn_size()
    {
        var png = ImageCodecs.EncodePng(ImageCodecTests.Photo(400, 400), 400, 400);
        var original = Image.FromBytes(png);

        var plain = Render(original);
        Assert.Equal((400, 400), SizeOf(Assert.Single(ImageDictionaries(plain))));

        // 100 pt at 72 DPI = 100 pixels; at 144 DPI = 200 pixels.
        var limited = Render(original.WithRasterDpi(72));
        Assert.Equal((100, 100), SizeOf(Assert.Single(ImageDictionaries(limited))));
        Assert.Equal((200, 200), SizeOf(Assert.Single(ImageDictionaries(Render(original.WithRasterDpi(144))))));
        Assert.True(limited.Length < plain.Length / 4, $"{limited.Length} vs {plain.Length}");

        // The picture is the same (compare at the page's own resolution).
        var a = PdfRasterizer.Render(plain, 0, 1.0);
        var b = PdfRasterizer.Render(limited, 0, 1.0);
        Assert.True(a.DiffRatio(b, 24) < 0.01, $"differing pixels: {a.DiffRatio(b, 24):P1}");

        // Enough pixels already, or no limit: the original (PNG data passed through).
        Assert.Contains("/Predictor 15", Assert.Single(ImageDictionaries(Render(original.WithRasterDpi(288)))));
        Assert.Equal((400, 400), SizeOf(Assert.Single(ImageDictionaries(Render(original.WithRasterDpi(300))))));
        Assert.Equal((400, 400), SizeOf(Assert.Single(ImageDictionaries(Render(original.WithRasterDpi(0))))));
        // A copy that saves less than a fifth of the pixels is not made: 100 pt at 270 DPI = 375 pixels.
        Assert.Equal((400, 400), SizeOf(Assert.Single(ImageDictionaries(Render(original.WithRasterDpi(270))))));
    }

    [Fact]
    public void Raster_dpi_embeds_one_image_per_pixel_size()
    {
        var image = Image.FromBytes(ImageCodecs.EncodePng(ImageCodecTests.Photo(400, 400), 400, 400)).WithRasterDpi(72);

        // Twice at the same size: one image. At two sizes: two. The second document reuses the prepared data.
        Assert.Single(ImageDictionaries(Render(null, (image, 100), (image, 100), (image, 100))));
        var two = ImageDictionaries(Render(null, (image, 100), (image, 50), (image, 100), (image, 50)));
        Assert.Equal([(50, 50), (100, 100)], two.Select(SizeOf).Order());
        Assert.Equal(Render(null, (image, 100), (image, 50)), Render(null, (image, 100), (image, 50)));

        // The original and its limited copy share the data: drawn large enough they are one image in the file.
        var original = Image.FromBytes(ImageCodecs.EncodePng(QuadrantImage(40, 40), 40, 40));
        Assert.Single(ImageDictionaries(Render(null, (original, 100), (original.WithRasterDpi(288), 100), (original.WithCompressionQuality(ImageCompressionQuality.Best), 100))));
    }

    [Fact]
    public void Raster_dpi_keeps_a_jpeg_a_jpeg()
    {
        var jpeg = ImageCodecs.EncodeJpeg(ImageCodecTests.Photo(600, 450), 600, 450, 90);
        var image = Image.FromBytes(jpeg).WithRasterDpi(72);
        var pdf = Render(image);
        var dictionary = Assert.Single(ImageDictionaries(pdf));
        Assert.Contains("/DCTDecode", dictionary);
        Assert.Equal((100, 100), SizeOf(dictionary));
        Assert.True(pdf.Length < jpeg.Length / 4);
        Assert.True(pdf.AsSpan().IndexOf(jpeg) < 0);

        // Without the limit the file is embedded unchanged.
        Assert.True(Render(Image.FromBytes(jpeg)).AsSpan().IndexOf(jpeg) > 0);
    }

    [Fact]
    public void Raster_dpi_keeps_transparency()
    {
        var rgba = QuadrantImage(300, 300, q => q == 2 ? (byte)0 : (byte)255);
        var image = Image.FromBytes(ImageCodecs.EncodeWebp(rgba, 300, 300, 75)).WithRasterDpi(72);
        var pdf = Render(image);
        var dictionaries = ImageDictionaries(pdf);
        Assert.Equal(2, dictionaries.Count);
        Assert.All(dictionaries, d => Assert.Equal((100, 100), SizeOf(d)));
        AssertQuadrants(pdf, 4, "downscaled with alpha", expected: q => q == 2 ? (255, 255, 255) : (Quadrants[q].R, Quadrants[q].G, Quadrants[q].B));
    }

    [Fact]
    public void Image_element_passes_its_drawn_size()
    {
        var logo = Image.FromBytes(ImageCodecs.EncodePng(ImageCodecTests.Photo(300, 300), 300, 300)).WithRasterDpi(144);
        var header = new ConstrainedElement(new ImageElement(logo)) { MaxWidth = 40 };
        using var ms = new MemoryStream();
        using (var writer = new PdfDocumentWriter(ms))
        {
            DocumentRenderer.Render(writer,
            [
                new PageTemplate { Size = new PageSize(200, 200), Margin = 10, Header = header, Content = new TextElement("text", new TextStyle { FontSize = 9 }) },
            ]);
            writer.Close();
        }
        // 40 pt at 144 DPI = 80 pixels.
        Assert.Equal((80, 80), SizeOf(Assert.Single(ImageDictionaries(ms.ToArray()))));
    }

    // ---- Compression quality -------------------------------------------------------------------

    [Fact]
    public void Compression_quality_stores_photographs_as_jpeg()
    {
        var rgba = ImageCodecTests.Photo(240, 180);
        var png = Image.FromBytes(ImageCodecs.EncodePng(rgba, 240, 180));
        var lossless = Render(png);
        Assert.Contains("/FlateDecode", Assert.Single(ImageDictionaries(lossless)));

        var sizes = new List<int>();
        foreach (var quality in new[] { ImageCompressionQuality.VeryLow, ImageCompressionQuality.Low, ImageCompressionQuality.Medium, ImageCompressionQuality.High, ImageCompressionQuality.VeryHigh })
        {
            var pdf = Render(png.WithCompressionQuality(quality));
            var dictionary = Assert.Single(ImageDictionaries(pdf));
            Assert.Contains("/DCTDecode", dictionary);
            Assert.Equal((240, 180), SizeOf(dictionary));
            sizes.Add(pdf.Length);
        }
        Assert.Equal(sizes.Order(), sizes);
        Assert.True(sizes[^1] < lossless.Length / 2, $"{sizes[^1]} vs {lossless.Length}");

        // Looks the same at high quality.
        var a = PdfRasterizer.Render(lossless, 0);
        var b = PdfRasterizer.Render(Render(png.WithCompressionQuality(ImageCompressionQuality.High)), 0);
        Assert.True(a.DiffRatio(b, 32) < 0.01);

        // Best and an explicit number.
        Assert.Equal(lossless, Render(png.WithCompressionQuality(ImageCompressionQuality.Best)));
        Assert.Equal(Render(png.WithCompressionQuality(ImageCompressionQuality.High)), Render(png.WithCompressionQuality(75)));
        Assert.Throws<ArgumentOutOfRangeException>(() => png.WithCompressionQuality(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => png.WithCompressionQuality(101));
        Assert.Throws<ArgumentOutOfRangeException>(() => png.WithRasterDpi(-1));
    }

    [Fact]
    public void Compression_quality_keeps_alpha_lossless()
    {
        var rgba = ImageCodecTests.Photo(200, 160, alpha: true);
        var image = Image.FromBytes(ImageCodecs.EncodePng(rgba, 200, 160));
        var lossless = Render(image);
        var lossy = Render(image.WithCompressionQuality(ImageCompressionQuality.Medium));
        var dictionaries = ImageDictionaries(lossy);
        Assert.Equal(2, dictionaries.Count);
        Assert.Contains(dictionaries, d => d.Contains("/DCTDecode") && d.Contains("/SMask"));
        Assert.Contains(dictionaries, d => d.Contains("/FlateDecode") && d.Contains("/DeviceGray"));
        Assert.True(lossy.Length < lossless.Length / 2);
        Assert.True(PdfRasterizer.Render(lossless, 0).DiffRatio(PdfRasterizer.Render(lossy, 0), 40) < 0.02);
    }

    [Fact]
    public void Compression_quality_never_makes_the_file_larger()
    {
        // Flat graphics compress better losslessly than as JPEG: the original stays.
        var rgba = ImageCodecTests.Graphic(200, 150, 6);
        var png = Image.FromBytes(ImageCodecs.EncodePng(rgba, 200, 150));
        Assert.Equal(Render(png), Render(png.WithCompressionQuality(ImageCompressionQuality.VeryHigh)));

        // A JPEG file is not encoded again.
        var jpeg = ImageCodecs.EncodeJpeg(ImageCodecTests.Photo(120, 90), 120, 90, 95);
        Assert.True(Render(Image.FromBytes(jpeg).WithCompressionQuality(ImageCompressionQuality.Low)).AsSpan().IndexOf(jpeg) > 0);
    }

    [Fact]
    public void Document_defaults_apply_unless_the_image_says_otherwise()
    {
        var png = Image.FromBytes(ImageCodecs.EncodePng(ImageCodecTests.Photo(400, 400), 400, 400));

        var limited = ImageDictionaries(Render(w => w.ImageRasterDpi = 72, (png, 100)));
        Assert.Equal((100, 100), SizeOf(Assert.Single(limited)));
        Assert.Contains("/FlateDecode", limited[0]);

        var both = ImageDictionaries(Render(w => { w.ImageRasterDpi = 144; w.ImageCompressionQuality = 60; }, (png, 100)));
        Assert.Equal((200, 200), SizeOf(Assert.Single(both)));
        Assert.Contains("/DCTDecode", both[0]);

        // The image's own options win over the defaults.
        var own = ImageDictionaries(Render(w => { w.ImageRasterDpi = 72; w.ImageCompressionQuality = 60; },
            (png.WithRasterDpi(0).WithCompressionQuality(ImageCompressionQuality.Best), 100)));
        Assert.Equal((400, 400), SizeOf(Assert.Single(own)));
        Assert.Contains("/Predictor 15", own[0]);
    }

    [Fact]
    public void Options_do_not_change_the_original_image()
    {
        var png = Image.FromBytes(ImageCodecs.EncodePng(ImageCodecTests.Photo(200, 200), 200, 200));
        var before = Render(png);
        var limited = png.WithRasterDpi(72).WithCompressionQuality(ImageCompressionQuality.Low);
        Assert.Equal((png.Width, png.Height, png.Format), (limited.Width, limited.Height, limited.Format));
        Assert.NotEqual(before, Render(limited));
        Assert.Equal(before, Render(png));
        Assert.Same(png.Prepare(), limited.Prepare());
    }

    // ---- EXIF orientation ----------------------------------------------------------------------

    private static byte[] WithOrientation(byte[] jpeg, int orientation)
    {
        byte[] app1 =
        [
            0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0,
            0, 0, 0, 0,
        ];
        return [.. jpeg.AsSpan(0, 2), .. app1, .. jpeg.AsSpan(2)];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Jpeg_orientation_is_applied_without_recompression(int orientation)
    {
        var source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"));
        var jpeg = WithOrientation(source, orientation);
        var image = Image.FromBytes(jpeg);
        Assert.Equal(orientation >= 5 ? (48, 64) : (64, 48), (image.Width, image.Height));

        // Where each quadrant of the stored picture ends up: the decode path (checked against Pillow elsewhere) is the reference.
        byte[] indices = [0, 0, 0, 255, 1, 1, 1, 255, 2, 2, 2, 255, 3, 3, 3, 255];
        int w = 2, h = 2;
        var turned = ImageOps.ApplyOrientation(indices, ref w, ref h, orientation);
        (int, int, int) Expected(int q) => (Quadrants[turned[q * 4]].R, Quadrants[turned[q * 4]].G, Quadrants[turned[q * 4]].B);

        var pdf = Render(image);
        Assert.True(pdf.AsSpan().IndexOf(jpeg) > 0, "the JPEG bytes must be in the PDF unchanged");
        Assert.Single(ImageDictionaries(pdf));
        AssertQuadrants(pdf, 40, $"orientation {orientation}", expected: Expected);

        // The decoder turns the pixels the same way, and so does a downscaled copy.
        var (rgba, dw, dh) = ImageCodecs.DecodeToRgba(jpeg);
        Assert.Equal((image.Width, image.Height), (dw, dh));

        // A larger, noisy picture (the small one is not worth a copy): 100 pt at 18 DPI = 25 pixels.
        var noisy = QuadrantImage(320, 240);
        var random = new Random(3);
        for (var i = 0; i < noisy.Length; i += 4)
        {
            for (var c = 0; c < 3; c++)
                noisy[i + c] = (byte)Math.Clamp(noisy[i + c] + random.Next(-20, 21), 0, 255);
        }
        var large = WithOrientation(ImageCodecs.EncodeJpeg(noisy, 320, 240, 90), orientation);
        var limited = Render(Image.FromBytes(large).WithRasterDpi(18));
        Assert.True(limited.AsSpan().IndexOf(large) < 0);
        Assert.Contains("/DCTDecode", Assert.Single(ImageDictionaries(limited)));
        AssertQuadrants(limited, 40, $"orientation {orientation}, downscaled", expected: Expected);
    }

    [Theory]
    [InlineData("II")]
    [InlineData("MM")]
    public void Orientation_is_read_from_both_byte_orders(string order)
    {
        var source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"));
        var jpeg = WithOrientation(source, 6);
        if (order == "II")
        {
            // Rewrite the TIFF block little-endian.
            byte[] tiff = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
            tiff.CopyTo(jpeg.AsSpan(12));
        }
        Assert.Equal(6, JpegDecoder.ReadOrientation(jpeg));
        Assert.Equal(1, JpegDecoder.ReadOrientation(source));
        Assert.Equal((48, 64), (Image.FromBytes(jpeg).Width, Image.FromBytes(jpeg).Height));
    }
}
