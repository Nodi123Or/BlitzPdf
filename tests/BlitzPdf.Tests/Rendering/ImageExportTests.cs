using System.Buffers.Binary;
using System.IO.Compression;
using BlitzPdf.Images;
using BlitzPdf.Rendering;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Rendering;

/// <summary>The public image export: sizes, formats, PNG validity, streaming, files and the codec hooks.</summary>
public sealed class ImageExportTests
{
    private static PdfDocument Invoice() => InvoiceDocument.Create(SampleData.Invoice(), Image.FromBytes(SampleImages.Logo()));

    private static PdfDocument Small(Action<Box>? content = null) => new PdfDocument().AddPage(page =>
    {
        page.Size = new PageSize(200, 100);
        page.Margin = 10;
        if (content is not null)
            content(page.Content);
        else
            page.Content.Background(Color.FromHex("#3366CC")).Padding(8).Text("Export", s => s.WithColor(Color.White).WithSize(20));
    });

    private static (int Width, int Height, int ColorType) Header(byte[] png)
    {
        Assert.True(png.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]));
        return (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)), png[25]);
    }

    /// <summary>Walks the chunks (checking every CRC) and inflates IDAT to the end, which checks the Adler-32 too.</summary>
    private static byte[] Inflate(byte[] png)
    {
        using var idat = new MemoryStream();
        var pos = 8;
        var sawEnd = false;
        while (pos < png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos));
            var type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
            Assert.Equal(Crc32.Compute(png.AsSpan(pos + 4, 4 + length)), BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos + 8 + length)));
            if (type == "IDAT")
                idat.Write(png, pos + 8, length);
            sawEnd |= type == "IEND";
            pos += 12 + length;
        }
        Assert.True(sawEnd);
        Assert.Equal(png.Length, pos);
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        return raw.ToArray();
    }

    [Fact]
    public void Default_export_is_png_at_288_dpi_one_image_per_page()
    {
        var document = Invoice();
        var pdfPages = PdfRasterizer.PageCount(document.ToArray());
        var images = document.ToImages();
        Assert.Equal(pdfPages, images.Count);
        Assert.True(images.Count >= 2);
        foreach (var png in images)
        {
            var (width, height, colorType) = Header(png);
            Assert.Equal((2380, 3368, 2), (width, height, colorType)); // 595 × 842 pt at 4 px/pt, RGB
            Assert.Equal((long)height * (width * 3 + 1), Inflate(png).Length);
        }
    }

    [Theory]
    [InlineData(72, 200, 100)]
    [InlineData(144, 400, 200)]
    [InlineData(300, 833, 417)]
    public void Dpi_sets_the_pixel_size(double dpi, int width, int height)
    {
        var png = Small().ToImages(new ImageExportOptions { Dpi = dpi })[0];
        Assert.Equal((width, height, 2), Header(png));
        // pHYs carries the resolution.
        var phys = png.AsSpan().IndexOf("pHYs"u8);
        Assert.True(phys > 0);
        Assert.Equal((uint)Math.Round(dpi / 0.0254), BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(phys + 4)));
    }

    [Fact]
    public void Png_decodes_with_the_library_decoder_to_the_rendered_pixels()
    {
        var document = Invoice();
        var capture = document.Capture();
        var options = new ImageExportOptions { Dpi = 110 };
        var images = document.ToImages(options);
        for (var i = 0; i < images.Count; i++)
        {
            var image = Image.FromBytes(images[i]);
            Assert.Equal(ImageFormat.Png, image.Format);
            var decoded = new CapturedImage(image).Decode();
            using var canvas = PdfDocument.Rasterize(capture, capture.Pages[i], image.Width, image.Height);
            Assert.True(decoded.IsOpaque);
            Assert.True(canvas.PixelSpan.SequenceEqual(decoded.Pixels));
            Assert.InRange(image.DpiX, 109.9, 110.1);
        }
    }

    [Fact]
    public void Png_is_the_same_image_however_many_threads_encode_it()
    {
        var document = Invoice();
        var capture = document.Capture();
        using var canvas = PdfDocument.Rasterize(capture, capture.Pages[0], 1190, 1684);
        var one = PngEncoder.Encode(canvas.PixelSpan, 1190, 1684, alpha: false, threads: 1);
        var many = PngEncoder.Encode(canvas.PixelSpan, 1190, 1684, alpha: false, threads: 7);
        Assert.Equal(Inflate(one), Inflate(many)); // the same filtered rows, in a valid zlib stream either way
        var optimal = PngEncoder.Encode(canvas.PixelSpan, 1190, 1684, alpha: false, compression: CompressionLevel.SmallestSize, threads: 3);
        Assert.Equal(Inflate(one), Inflate(optimal));
        Assert.True(optimal.Length < one.Length);
        Assert.True(new CapturedImage(Image.FromBytes(many)).Decode().Pixels.AsSpan().SequenceEqual(canvas.PixelSpan));
    }

    [Fact]
    public void Bands_draw_the_same_pixels_as_one_pass()
    {
        foreach (var document in new[] { Invoice(), RasterComparisonTests.SvgDocument(), RasterComparisonTests.ChartsDocument() })
        {
            var capture = document.Capture();
            var page = capture.Pages[0];
            int width = (int)(page.Width * 3), height = (int)(page.Height * 3);
            using var whole = PdfDocument.Rasterize(capture, page, width, height, threads: 1);
            using var banded = PdfDocument.Rasterize(capture, page, width, height, threads: 5);
            var a = whole.PixelSpan;
            var b = banded.PixelSpan;
            var worst = 0;
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i] == b[i])
                    continue;
                for (var shift = 0; shift < 32; shift += 8)
                    worst = Math.Max(worst, Math.Abs((int)(a[i] >> shift & 0xFF) - (int)(b[i] >> shift & 0xFF)));
            }
            Assert.True(worst <= 2, $"A banded page differs from the page drawn in one pass by {worst}.");
        }
    }

    [Fact]
    public void Transparent_background_writes_rgba_and_keeps_empty_areas_clear()
    {
        var png = Small().ToImages(new ImageExportOptions { Dpi = 72, TransparentBackground = true })[0];
        Assert.Equal((200, 100, 6), Header(png));
        var decoded = new CapturedImage(Image.FromBytes(png)).Decode();
        Assert.False(decoded.IsOpaque);
        Assert.Equal(0u, decoded.Pixels[2 * 200 + 2]);                       // the margin: nothing drawn
        Assert.Equal(0xFFCC6633u, decoded.Pixels[40 * 200 + 150]);          // the blue box (#3366CC), opaque

        var opaque = new CapturedImage(Image.FromBytes(Small().ToImages(new ImageExportOptions { Dpi = 72 })[0])).Decode();
        Assert.Equal(0xFFFFFFFFu, opaque.Pixels[2 * 200 + 2]);              // white by default
    }

    [Fact]
    public void Streaming_yields_the_same_images_page_by_page()
    {
        var document = Invoice();
        var options = new ImageExportOptions { Dpi = 96 };
        var all = document.ToImages(options);
        var index = 0;
        foreach (var png in document.EnumerateImages(options))
            Assert.Equal(Inflate(all[index++]), Inflate(png));
        Assert.Equal(all.Count, index);
    }

    [Fact]
    public void Save_images_and_svg_write_one_file_per_page()
    {
        var folder = Path.Combine(Path.GetTempPath(), "blitzpdf-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var document = Invoice();
            var options = new ImageExportOptions { Dpi = 72 };
            document.SaveImages(i => Path.Combine(folder, $"page-{i + 1}.png"), options);
            document.SaveSvg(i => Path.Combine(folder, $"page-{i + 1}.svg"));
            var images = document.ToImages(options);
            var svg = document.ToSvg();
            for (var i = 0; i < images.Count; i++)
            {
                Assert.Equal(images[i], File.ReadAllBytes(Path.Combine(folder, $"page-{i + 1}.png")));
                Assert.Equal(svg[i], File.ReadAllText(Path.Combine(folder, $"page-{i + 1}.svg")));
            }
            Assert.Equal(images.Count * 2, Directory.GetFiles(folder).Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Export_leaves_the_pdf_unchanged_and_can_be_repeated()
    {
        var document = Invoice();
        var before = document.ToArray();
        var first = document.ToImages(new ImageExportOptions { Dpi = 72 });
        var svg = document.ToSvg();
        Assert.Equal(before, document.ToArray());
        Assert.Equal(first, document.ToImages(new ImageExportOptions { Dpi = 72 }));
        Assert.Equal(svg, document.ToSvg());
    }

    [Fact]
    public void Options_reject_values_out_of_range_and_an_empty_document_fails_clearly()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageExportOptions { Dpi = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageExportOptions { Quality = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImageExportOptions { Quality = 101 });
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().ToImages());
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().ToSvg());
        Assert.Throws<ArgumentNullException>(() => Small().SaveImages(null!));
    }

    /// <summary>
    /// JPEG and WebP go through <see cref="ImageCodecs"/>: without a codec the export says so before doing any
    /// work, and a connected codec receives the page as RGBA with the requested quality.
    /// </summary>
    [Fact]
    public void Jpeg_and_webp_use_the_codec_hooks()
    {
        var (jpeg, webp, decoder) = (ImageCodecs.JpegEncoder, ImageCodecs.WebpEncoder, ImageCodecs.JpegDecoder);
        try
        {
            if (jpeg is null)
                Assert.Throws<NotSupportedException>(() => Small().ToImages(new ImageExportOptions { Format = ImageExportFormat.Jpeg }));
            if (webp is null)
                Assert.Throws<NotSupportedException>(() => Small().ToImages(new ImageExportOptions { Format = ImageExportFormat.Webp }));

            (int Width, int Height, int Quality, uint Margin, uint Box) seen = default;
            RgbaImageEncoder fake = (rgba, width, height, quality) =>
            {
                seen = (width, height, quality,
                    BinaryPrimitives.ReadUInt32LittleEndian(rgba[((2 * width + 2) * 4)..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(rgba[((40 * width + 150) * 4)..]));
                return [1, 2, 3];
            };
            ImageCodecs.JpegEncoder = fake;
            ImageCodecs.WebpEncoder = fake;

            // A JPEG has no transparency: the page is white even when a transparent background is asked for.
            var result = Small().ToImages(new ImageExportOptions { Format = ImageExportFormat.Jpeg, Dpi = 72, Quality = 77, TransparentBackground = true });
            Assert.Equal([1, 2, 3], Assert.Single(result));
            Assert.Equal((200, 100, 77, 0xFFFFFFFFu, 0xFFCC6633u), seen);

            Small().ToImages(new ImageExportOptions { Format = ImageExportFormat.Webp, Dpi = 144, Quality = 60, TransparentBackground = true });
            Assert.Equal((400, 200, 60), (seen.Width, seen.Height, seen.Quality));

            // A JPEG image inside the document needs the decoder to be rasterized; SVG embeds the file as it is.
            var photo = Image.FromFile(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"));
            var withPhoto = Small(c => c.Width(60).Image(photo));
            if (decoder is null)
                Assert.Throws<NotSupportedException>(() => withPhoto.ToImages(new ImageExportOptions { Dpi = 72 }));
            Assert.Contains("data:image/jpeg;base64,/9j/", withPhoto.ToSvg()[0]);

            ImageCodecs.JpegDecoder = (ReadOnlySpan<byte> file, out int width, out int height) =>
            {
                (width, height) = (2, 1);
                return [255, 0, 0, 255, 0, 0, 255, 255];
            };
            // A fresh Image instance: decoded pixels are cached per instance.
            var again = Small(c => c.Width(60).Image(Image.FromFile(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"))));
            var png = again.ToImages(new ImageExportOptions { Dpi = 72 })[0];
            var pixels = new CapturedImage(Image.FromBytes(png)).Decode();
            var probe = pixels.Pixels[30 * pixels.Width + 20];
            Assert.True((probe & 0xFF) > 200 && (probe >> 16 & 0xFF) < 60, "The left of the decoded image is red.");
        }
        finally
        {
            (ImageCodecs.JpegEncoder, ImageCodecs.WebpEncoder, ImageCodecs.JpegDecoder) = (jpeg, webp, decoder);
        }
    }
}
