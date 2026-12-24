using Docnet.Core;
using Docnet.Core.Models;

namespace BlitzPdf.Tests.Infrastructure;

/// <summary>
/// PDF rasterization and text extraction, for tests ONLY (PDFium via Docnet.Core).
/// Serves as an independent "viewer": it checks that the files open, look right and contain readable text. The BlitzPdf library does not depend on this.
/// </summary>
public static class PdfRasterizer
{
    // PDFium is not thread-safe, and xUnit runs test classes in parallel.
    private static readonly Lock Sync = new();

    /// <summary>A factor of 100/72 ≈ 1.39 gives 100 DPI (PDF unit = 1/72 inch).</summary>
    public const double Dpi100 = 100.0 / 72.0;

    public static int PageCount(byte[] pdf)
    {
        lock (Sync)
        {
            using var doc = DocLib.Instance.GetDocReader(pdf, new PageDimensions(1.0));
            return doc.GetPageCount();
        }
    }

    public static string PageText(byte[] pdf, int pageIndex)
    {
        lock (Sync)
        {
            using var doc = DocLib.Instance.GetDocReader(pdf, new PageDimensions(1.0));
            using var page = doc.GetPageReader(pageIndex);
            return page.GetText();
        }
    }

    public static RasterPage Render(byte[] pdf, int pageIndex, double scale = Dpi100)
    {
        lock (Sync)
        {
            using var doc = DocLib.Instance.GetDocReader(pdf, new PageDimensions(scale));
            using var page = doc.GetPageReader(pageIndex);
            return new RasterPage(page.GetPageWidth(), page.GetPageHeight(), page.GetImage());
        }
    }
}

/// <summary>Rasterized page: BGRA pixels, 4 bytes per pixel.</summary>
public sealed record RasterPage(int Width, int Height, byte[] Bgra)
{
    /// <summary>
    /// Fraction of pixels that differ by more than <paramref name="tolerance"/> (0–255) in any channel.
    /// Different dimensions = 1.0 (completely different).
    /// </summary>
    public double DiffRatio(RasterPage other, int tolerance = 32)
    {
        if (Width != other.Width || Height != other.Height)
            return 1.0;

        var a = Bgra.AsSpan();
        var b = other.Bgra.AsSpan();
        var differing = 0;
        for (var i = 0; i < a.Length; i += 4)
        {
            // PDFium returns a transparent background (alpha 0) for white; compare the effective color over white.
            if (Math.Abs(Composite(a, i, 0) - Composite(b, i, 0)) > tolerance ||
                Math.Abs(Composite(a, i, 1) - Composite(b, i, 1)) > tolerance ||
                Math.Abs(Composite(a, i, 2) - Composite(b, i, 2)) > tolerance)
                differing++;
        }
        return differing / (double)(Width * Height);
    }

    /// <summary>Pixel color over a white background (PDFium returns a transparent background).</summary>
    public (int R, int G, int B) Pixel(int x, int y)
    {
        var i = (y * Width + x) * 4;
        return (Composite(Bgra, i, 2), Composite(Bgra, i, 1), Composite(Bgra, i, 0));
    }

    /// <summary>Fraction of non-white pixels (to check that a page is not blank).</summary>
    public double InkRatio()
    {
        var ink = 0;
        for (var i = 0; i < Bgra.Length; i += 4)
            if (Composite(Bgra, i, 0) < 250 || Composite(Bgra, i, 1) < 250 || Composite(Bgra, i, 2) < 250)
                ink++;
        return ink / (double)(Width * Height);
    }

    /// <summary>Saves the page as PNG (RGB over white) – for manual inspection while debugging.</summary>
    public void SavePng(string path)
    {
        var raw = new byte[Height * (Width * 3 + 1)];
        for (var y = 0; y < Height; y++)
        {
            var row = y * (Width * 3 + 1);
            for (var x = 0; x < Width; x++)
            {
                var (r, g, b) = Pixel(x, y);
                raw[row + 1 + x * 3] = (byte)r;
                raw[row + 2 + x * 3] = (byte)g;
                raw[row + 3 + x * 3] = (byte)b;
            }
        }
        using var file = File.Create(path);
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr, Width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), Height);
        ihdr[8] = 8;
        ihdr[9] = 2;
        Chunk(file, "IHDR", ihdr);
        using (var compressed = new MemoryStream())
        {
            using (var z = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.Fastest, true))
                z.Write(raw);
            Chunk(file, "IDAT", compressed.ToArray());
        }
        Chunk(file, "IEND", []);

        static void Chunk(Stream s, string type, byte[] data)
        {
            Span<byte> header = stackalloc byte[8];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
            System.Text.Encoding.ASCII.GetBytes(type, header[4..]);
            s.Write(header);
            s.Write(data);
            var crc = BlitzPdf.Images.Crc32.Compute([.. header[4..].ToArray(), .. data]);
            Span<byte> tail = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tail, crc);
            s.Write(tail);
        }
    }

    private static int Composite(ReadOnlySpan<byte> px, int i, int channel)
    {
        var alpha = px[i + 3];
        return (px[i + channel] * alpha + 255 * (255 - alpha)) / 255;
    }
}
