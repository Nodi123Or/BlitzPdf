using System.IO.Compression;
using System.Text;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Rendering;

using Affine = BlitzPdf.Rendering.Affine;

namespace BlitzPdf;

/// <summary>File format of exported page images.</summary>
public enum ImageExportFormat
{
    /// <summary>PNG: lossless, the default.</summary>
    Png,

    /// <summary>JPEG: lossy, no transparency. See <see cref="ImageExportOptions.Quality"/>.</summary>
    Jpeg,

    /// <summary>WebP, always lossless (<see cref="ImageExportOptions.Quality"/> only sets how hard the encoder works).</summary>
    Webp,
}

/// <summary>Settings for <see cref="PdfDocument.ToImages"/> and the other image exports.</summary>
public sealed class ImageExportOptions
{
    private double _dpi = 288;
    private int _quality = 90;

    /// <summary>The image file format; PNG by default.</summary>
    public ImageExportFormat Format { get; set; } = ImageExportFormat.Png;

    /// <summary>
    /// Resolution in pixels per inch; 288 by default (4 pixels per point: an A4 page is 2381 × 3368 pixels).
    /// 72 gives one pixel per point, 144 suits screens.
    /// </summary>
    public double Dpi
    {
        get => _dpi;
        set => _dpi = value is > 0 and <= 4800 ? value : throw new ArgumentOutOfRangeException(nameof(value), "DPI must be between 0 and 4800.");
    }

    /// <summary>Quality of JPEG images, 1 (smallest) to 100 (best); 90 by default. PNG ignores it; WebP is always lossless, and a higher value only gives a slightly smaller file.</summary>
    public int Quality
    {
        get => _quality;
        set => _quality = value is >= 1 and <= 100 ? value : throw new ArgumentOutOfRangeException(nameof(value), "Quality must be between 1 and 100.");
    }

    /// <summary>
    /// Leaves the page transparent where nothing is drawn, instead of white (PNG and WebP; a JPEG is always opaque).
    /// </summary>
    public bool TransparentBackground { get; set; }

    /// <summary>zlib compression level of PNG images; <see cref="CompressionLevel.Fastest"/> by default.</summary>
    public CompressionLevel PngCompression { get; set; } = CompressionLevel.Fastest;
}

public sealed partial class PdfDocument
{
    /// <summary>
    /// Renders every page to an image (PNG by default, at 288 DPI) and returns the encoded files in page order.
    /// The layout pass is the one used for PDF, so the pages are identical to the PDF's. Pages, and the parts of a
    /// large page, are rasterized and encoded on several threads.
    /// </summary>
    /// <exception cref="NotSupportedException">The requested format, or decoding a JPEG image used in the document, is not available.</exception>
    /// <param name="cancellationToken">Stops the work, between two pages, with an <see cref="OperationCanceledException"/>.</param>
    public IReadOnlyList<byte[]> ToImages(ImageExportOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new ImageExportOptions();
        CheckFormat(options);
        var capture = Capture(cancellationToken);
        var pages = capture.Pages;
        var result = new byte[pages.Count][];
        var (atOnce, perPage) = Threads(pages.Count);
        if (atOnce == 1)
        {
            for (var i = 0; i < result.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result[i] = RenderImage(capture, pages[i], options, perPage);
            }
        }
        else
        {
            Parallel.For(0, pages.Count, new ParallelOptions { MaxDegreeOfParallelism = atOnce, CancellationToken = cancellationToken },
                i => result[i] = RenderImage(capture, pages[i], options, perPage));
        }
        return result;
    }

    /// <summary>
    /// Renders the pages to images one at a time, as they are asked for: only one page's pixels are in memory at once
    /// (a page is still rasterized and encoded on several threads).
    /// The document is laid out when the enumeration starts.
    /// </summary>
    /// <exception cref="NotSupportedException">The requested format, or decoding a JPEG image used in the document, is not available.</exception>
    /// <param name="cancellationToken">Stops the work, between two pages, with an <see cref="OperationCanceledException"/>.</param>
    public IEnumerable<byte[]> EnumerateImages(ImageExportOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new ImageExportOptions();
        CheckFormat(options);
        return Enumerate(this, options, cancellationToken);

        static IEnumerable<byte[]> Enumerate(PdfDocument document, ImageExportOptions options, CancellationToken cancellationToken)
        {
            var capture = document.Capture(cancellationToken);
            var threads = Math.Clamp(Environment.ProcessorCount, 1, 64);
            foreach (var page in capture.Pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return RenderImage(capture, page, options, threads);
            }
        }
    }

    /// <summary>
    /// Renders every page to an image file. <paramref name="pathForPageIndex"/> gives the file path for a page index
    /// (0-based); existing files are overwritten.
    /// <code>
    /// doc.SaveImages(i => $"page-{i + 1}.png");
    /// </code>
    /// </summary>
    /// <exception cref="NotSupportedException">The requested format, or decoding a JPEG image used in the document, is not available.</exception>
    /// <param name="cancellationToken">Stops the work, between two pages, with an <see cref="OperationCanceledException"/>.</param>
    public void SaveImages(Func<int, string> pathForPageIndex, ImageExportOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pathForPageIndex);
        options ??= new ImageExportOptions();
        CheckFormat(options);
        var capture = Capture(cancellationToken);
        var pages = capture.Pages;
        var paths = new string[pages.Count];
        for (var i = 0; i < paths.Length; i++)
            paths[i] = pathForPageIndex(i) ?? throw new ArgumentException($"No path for page index {i}.", nameof(pathForPageIndex));
        var (atOnce, perPage) = Threads(pages.Count);
        Parallel.For(0, pages.Count, new ParallelOptions { MaxDegreeOfParallelism = atOnce, CancellationToken = cancellationToken },
            i =>
            {
                var image = RenderImage(capture, pages[i], options, perPage);
                AtomicFile.Write(paths[i], file => file.Write(image));
            });
    }

    /// <summary>
    /// Every page as a standalone SVG document, in page order. Text is written as glyph outlines (no fonts are
    /// needed to show it, and it looks exactly as in the PDF); images are embedded.
    /// </summary>
    /// <param name="cancellationToken">Stops the work, between two pages, with an <see cref="OperationCanceledException"/>.</param>
    public IReadOnlyList<string> ToSvg(CancellationToken cancellationToken = default)
    {
        var capture = Capture(cancellationToken);
        var pages = capture.Pages;
        var result = new string[pages.Count];
        if (pages.Count == 1)
            result[0] = RenderSvg(capture, pages[0]);
        else
            Parallel.For(0, pages.Count, new ParallelOptions { CancellationToken = cancellationToken }, i => result[i] = RenderSvg(capture, pages[i]));
        return result;
    }

    /// <summary>The pages as SVG documents one at a time, as they are asked for. The document is laid out when the enumeration starts.</summary>
    /// <param name="cancellationToken">Stops the work, between two pages, with an <see cref="OperationCanceledException"/>.</param>
    public IEnumerable<string> EnumerateSvg(CancellationToken cancellationToken = default)
    {
        var capture = Capture(cancellationToken);
        foreach (var page in capture.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return RenderSvg(capture, page);
        }
    }

    /// <summary>
    /// Saves every page as an SVG file (UTF-8). <paramref name="pathForPageIndex"/> gives the file path for a page
    /// index (0-based); existing files are overwritten.
    /// </summary>
    /// <param name="cancellationToken">Stops the work, between two pages, with an <see cref="OperationCanceledException"/>.</param>
    public void SaveSvg(Func<int, string> pathForPageIndex, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pathForPageIndex);
        var index = 0;
        foreach (var svg in EnumerateSvg(cancellationToken))
        {
            var path = pathForPageIndex(index) ?? throw new ArgumentException($"No path for page index {index}.", nameof(pathForPageIndex));
            AtomicFile.Write(path, file => file.Write(Encoding.UTF8.GetBytes(svg)));
            index++;
        }
    }

    // ---- Internals ---------------------------------------------------------------------------------

    private static void CheckFormat(ImageExportOptions options)
    {
        // Fail before the document is laid out, not after.
        if (options.Format == ImageExportFormat.Jpeg && ImageCodecs.JpegEncoder is null)
            throw new NotSupportedException("JPEG export is not available in this build (ImageCodecs.JpegEncoder is not connected).");
        if (options.Format == ImageExportFormat.Webp && ImageCodecs.WebpEncoder is null)
            throw new NotSupportedException("WebP export is not available in this build (ImageCodecs.WebpEncoder is not connected).");
    }

    /// <summary>
    /// Lays the document out exactly as for PDF and records the pages instead of keeping the file: the PDF bytes go
    /// nowhere and are not compressed.
    /// </summary>
    internal PageCapture Capture(CancellationToken cancellationToken = default)
    {
        if (_pages.Count == 0)
            throw new InvalidOperationException("The document has no pages (call AddPage).");

        var capture = new PageCapture();
        using var writer = new PdfDocumentWriter(Stream.Null,
            new PdfWriterOptions { Compression = CompressionLevel.NoCompression, ObjectStreams = false, Capture = capture });
        var state = new DocumentState();
        if (_usesSectionPages)
        {
            var first = new DocumentState();
            using var dry = new PdfDocumentWriter(Stream.Null, new PdfWriterOptions { Compression = CompressionLevel.NoCompression, ObjectStreams = false });
            DocumentRenderer.Render(dry, BuildSections(inspect: false), null, first, cancellationToken);
            state.KnownSections = first.Sections;
        }
        DocumentRenderer.Render(writer, BuildSections(), null, state, cancellationToken);
        MissingCharacters = writer.MissingCharacters();
        return capture; // the writer is not closed: fonts, the page tree and the trailer are never needed
    }

    /// <summary>
    /// Rasterizes one captured page to a canvas of the given size in pixels (the caller disposes it). With more than
    /// one thread the page is drawn in horizontal bands at once.
    /// </summary>
    internal static RasterCanvas Rasterize(PageCapture capture, CapturedPage page, int pixelWidth, int pixelHeight, bool transparent = false, int threads = 1)
    {
        // A band should be worth its own pass over the content: at least 128 rows and a quarter of a megapixel.
        var bands = Math.Clamp(Math.Min(threads, Math.Min(pixelHeight / 128, (int)((long)pixelWidth * pixelHeight / (256 * 1024)))), 1, 64);
        var canvas = new RasterCanvas(pixelWidth, pixelHeight, transparent, clear: bands == 1, capture.GlyphMasks);
        try
        {
            if (bands == 1)
            {
                Draw(capture, page, canvas, pixelWidth, pixelHeight);
            }
            else
            {
                Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = threads }, i =>
                {
                    var top = (int)((long)pixelHeight * i / bands);
                    var bottom = (int)((long)pixelHeight * (i + 1) / bands);
                    using var band = canvas.Band(top, bottom, transparent);
                    Draw(capture, page, band, pixelWidth, pixelHeight);
                });
            }
            return canvas;
        }
        catch
        {
            canvas.Dispose();
            throw;
        }
    }

    private static void Draw(PageCapture capture, CapturedPage page, RasterCanvas canvas, int pixelWidth, int pixelHeight)
    {
        double sx = pixelWidth / page.Width, sy = pixelHeight / page.Height;
        var interpreter = new ContentInterpreter(capture, canvas);
        interpreter.Begin(new Affine(sx, 0, 0, -sy, 0, pixelHeight)); // PDF space has its origin at the bottom left
        foreach (var content in page.Contents)
            interpreter.Run(content);
    }

    private static byte[] RenderImage(PageCapture capture, CapturedPage page, ImageExportOptions options, int threads)
    {
        var scale = options.Dpi / 72.0;
        var width = Math.Max(1, (int)Math.Round(page.Width * scale));
        var height = Math.Max(1, (int)Math.Round(page.Height * scale));
        var transparent = options.TransparentBackground && options.Format != ImageExportFormat.Jpeg;
        using var canvas = Rasterize(capture, page, width, height, transparent, threads);
        if (options.Format == ImageExportFormat.Png)
            return PngEncoder.Encode(canvas.PixelSpan, width, height, transparent, options.Dpi, options.PngCompression, threads);

        var rgba = System.Buffers.ArrayPool<byte>.Shared.Rent(width * height * 4);
        try
        {
            var span = rgba.AsSpan(0, width * height * 4);
            canvas.CopyRgba(span);
            return options.Format == ImageExportFormat.Jpeg
                ? ImageCodecs.EncodeJpeg(span, width, height, options.Quality)
                : ImageCodecs.EncodeWebp(span, width, height, options.Quality);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rgba);
        }
    }

    /// <summary>Threads for the pages at once, and for the bands and stripes within each page.</summary>
    private static (int Pages, int PerPage) Threads(int pageCount)
    {
        var cores = Math.Clamp(Environment.ProcessorCount, 1, 64);
        var pages = Math.Min(pageCount, Math.Min(cores, 16)); // each page in progress holds its pixels (32 MB for A4 at 288 DPI)
        return (pages, Math.Max(1, cores / pages));
    }

    private static string RenderSvg(PageCapture capture, CapturedPage page)
    {
        var backend = new SvgBackend(page.Width, page.Height);
        var interpreter = new ContentInterpreter(capture, backend);
        interpreter.Begin(backend.BaseTransform);
        foreach (var content in page.Contents)
            interpreter.Run(content);
        return backend.Finish();
    }
}
