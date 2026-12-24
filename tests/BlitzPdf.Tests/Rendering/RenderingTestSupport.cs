using BlitzPdf.Rendering;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Rendering;

/// <summary>How far BlitzPdf's rasterizer is from PDFium for one page.</summary>
public sealed record RasterDifference(int Width, int Height, double MeanAbsolute, double DifferingRatio, double WorstBlock)
{
    public override string ToString() =>
        $"{Width}×{Height}: mean {MeanAbsolute:0.###}, differing {DifferingRatio:P3}, worst block {WorstBlock:0.#}";
}

internal static class RenderingTestSupport
{
    /// <summary>Set BLITZPDF_DUMP to a folder to get both renderings of every compared page as PNG files.</summary>
    private static readonly string? DumpFolder = Environment.GetEnvironmentVariable("BLITZPDF_DUMP");

    /// <summary>A page rendered by BlitzPdf as BGRA over the same size as PDFium uses for <paramref name="scale"/>.</summary>
    public static RasterPage Render(PdfDocument document, int pageIndex, int width, int height)
    {
        var capture = document.Capture();
        using var canvas = PdfDocument.Rasterize(capture, capture.Pages[pageIndex], width, height);
        return ToRasterPage(canvas);
    }

    public static RasterPage ToRasterPage(RasterCanvas canvas)
    {
        var bgra = new byte[canvas.Width * canvas.Height * 4];
        var pixels = canvas.PixelSpan;
        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            bgra[i * 4] = (byte)(p >> 16);
            bgra[i * 4 + 1] = (byte)(p >> 8);
            bgra[i * 4 + 2] = (byte)p;
            bgra[i * 4 + 3] = (byte)(p >> 24);
        }
        return new RasterPage(canvas.Width, canvas.Height, bgra);
    }

    /// <summary>Renders every page with PDFium and with BlitzPdf at the same size and measures the difference.</summary>
    public static List<RasterDifference> Compare(PdfDocument document, double scale, string name)
    {
        var pdf = document.ToArray();
        var capture = document.Capture();
        var count = PdfRasterizer.PageCount(pdf);
        Assert.Equal(count, capture.Pages.Count);
        var result = new List<RasterDifference>();
        for (var i = 0; i < count; i++)
        {
            var expected = PdfRasterizer.Render(pdf, i, scale);
            using var canvas = PdfDocument.Rasterize(capture, capture.Pages[i], expected.Width, expected.Height);
            var actual = ToRasterPage(canvas);
            result.Add(Difference(expected, actual));
            if (DumpFolder is { Length: > 0 })
            {
                Directory.CreateDirectory(DumpFolder);
                expected.SavePng(Path.Combine(DumpFolder, $"{name}-{i + 1}-pdfium.png"));
                actual.SavePng(Path.Combine(DumpFolder, $"{name}-{i + 1}-blitz.png"));
            }
        }
        return result;
    }

    /// <summary>
    /// Mean absolute difference per channel (0–255), the fraction of pixels that differ by more than 64 in a
    /// channel, and the largest difference between the average colors of the two images over any 16 × 16 block.
    /// The block measure ignores how each renderer anti-aliases an edge or places a glyph within a pixel (the
    /// averages stay equal), while a shape that is missing, moved or of another color changes it by its full amount.
    /// </summary>
    public static RasterDifference Difference(RasterPage expected, RasterPage actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        int w = expected.Width, h = expected.Height;
        const int Block = 16;
        var blocksX = (w + Block - 1) / Block;
        var blocks = new long[blocksX * ((h + Block - 1) / Block) * 3];
        long total = 0;
        var differing = 0;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var (r1, g1, b1) = expected.Pixel(x, y);
                var (r2, g2, b2) = actual.Pixel(x, y);
                int dr = r1 - r2, dg = g1 - g2, db = b1 - b2;
                total += Math.Abs(dr) + Math.Abs(dg) + Math.Abs(db);
                var block = (y / Block * blocksX + x / Block) * 3;
                blocks[block] += dr;
                blocks[block + 1] += dg;
                blocks[block + 2] += db;
                if (Math.Abs(dr) > 64 || Math.Abs(dg) > 64 || Math.Abs(db) > 64)
                    differing++;
            }
        }
        var pixels = (double)w * h;
        return new RasterDifference(w, h, total / (pixels * 3), differing / pixels, blocks.Max(Math.Abs) / (double)(Block * Block));
    }
}
