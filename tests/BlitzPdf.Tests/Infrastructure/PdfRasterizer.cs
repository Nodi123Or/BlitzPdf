using System.Runtime.InteropServices;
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

    public static RasterPage Render(byte[] pdf, int pageIndex, double scale = Dpi100, bool annotations = false)
    {
        lock (Sync)
        {
            using var doc = DocLib.Instance.GetDocReader(pdf, new PageDimensions(scale));
            using var page = doc.GetPageReader(pageIndex);
            return new RasterPage(page.GetPageWidth(), page.GetPageHeight(), annotations ? WithAnnotations(pdf, pageIndex, scale) : page.GetImage());
        }
    }

    /// <summary>
    /// Like Docnet's drawing with annotations and form fields. PDFium needs a structure for them, and Docnet leaves a part
    /// of it unset: closing a document with a form then ends the process at random. Here it is cleared, and large enough.
    /// </summary>
    private static byte[] WithAnnotations(byte[] pdf, int pageIndex, double scale)
    {
        var data = GCHandle.Alloc(pdf, GCHandleType.Pinned);
        var document = Pdfium.FPDF_LoadMemDocument(data.AddrOfPinnedObject(), pdf.Length, null);
        var page = document == 0 ? 0 : Pdfium.FPDF_LoadPage(document, pageIndex);
        nint bitmap = 0, form = 0;
        var callbacks = Marshal.AllocHGlobal(4096);
        try
        {
            Assert.True(page != 0, "PDFium cannot open the page.");
            var (width, height) = ((int)(Pdfium.FPDF_GetPageWidth(page) * scale), (int)(Pdfium.FPDF_GetPageHeight(page) * scale));
            bitmap = Pdfium.FPDFBitmap_Create(width, height, 1);
            var pixels = new byte[Pdfium.FPDFBitmap_GetStride(bitmap) * height];
            Marshal.Copy(pixels, 0, Pdfium.FPDFBitmap_GetBuffer(bitmap), pixels.Length);
            Pdfium.FPDF_RenderPageBitmapWithMatrix(bitmap, page, [(float)scale, 0, 0, (float)scale, 0, 0], [0, 0, width, height], 1);
            Marshal.Copy(new byte[4096], 0, callbacks, 4096);
            for (var version = 1; version <= 2 && form == 0; version++)
            {
                Marshal.WriteInt32(callbacks, version);
                form = Pdfium.FPDFDOC_InitFormFillEnvironment(document, callbacks);
            }
            Assert.True(form != 0, "PDFium cannot draw form fields.");
            Pdfium.FPDF_FFLDraw(form, bitmap, page, 0, 0, width, height, 0, 1);
            Marshal.Copy(Pdfium.FPDFBitmap_GetBuffer(bitmap), pixels, 0, pixels.Length);
            return pixels;
        }
        finally
        {
            if (bitmap != 0)
                Pdfium.FPDFBitmap_Destroy(bitmap);
            if (page != 0)
                Pdfium.FPDF_ClosePage(page);
            if (form != 0)
                Pdfium.FPDFDOC_ExitFormFillEnvironment(form);
            if (document != 0)
                Pdfium.FPDF_CloseDocument(document);
            Marshal.FreeHGlobal(callbacks);
            data.Free();
        }
    }

    private static class Pdfium
    {
        private const string Library = "pdfium";

        [DllImport(Library)] public static extern nint FPDF_LoadMemDocument(nint data, int size, [MarshalAs(UnmanagedType.LPStr)] string? password);
        [DllImport(Library)] public static extern void FPDF_CloseDocument(nint document);
        [DllImport(Library)] public static extern nint FPDF_LoadPage(nint document, int index);
        [DllImport(Library)] public static extern void FPDF_ClosePage(nint page);
        [DllImport(Library)] public static extern double FPDF_GetPageWidth(nint page);
        [DllImport(Library)] public static extern double FPDF_GetPageHeight(nint page);
        [DllImport(Library)] public static extern nint FPDFBitmap_Create(int width, int height, int alpha);
        [DllImport(Library)] public static extern void FPDFBitmap_Destroy(nint bitmap);
        [DllImport(Library)] public static extern nint FPDFBitmap_GetBuffer(nint bitmap);
        [DllImport(Library)] public static extern int FPDFBitmap_GetStride(nint bitmap);
        [DllImport(Library)] public static extern nint FPDFDOC_InitFormFillEnvironment(nint document, nint callbacks);
        [DllImport(Library)] public static extern void FPDFDOC_ExitFormFillEnvironment(nint form);
        [DllImport(Library)] public static extern void FPDF_FFLDraw(nint form, nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
        [DllImport(Library)] public static extern void FPDF_RenderPageBitmapWithMatrix(nint bitmap, nint page, float[] matrix, float[] clipping, int flags);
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
