using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace BlitzPdf.Images;

/// <summary>Format of the source image.</summary>
public enum ImageFormat
{
    /// <summary>JPEG (baseline or progressive); embedded unchanged.</summary>
    Jpeg,

    /// <summary>PNG; embedded without recompression when it has no transparency.</summary>
    Png,

    /// <summary>Windows bitmap; decoded and embedded losslessly.</summary>
    Bmp,

    /// <summary>WebP (lossy or lossless, the first frame of an animation); decoded and embedded losslessly.</summary>
    Webp,
}

/// <summary>How strongly an image is compressed when it is embedded (see <see cref="Image.WithCompressionQuality(ImageCompressionQuality)"/>).</summary>
public enum ImageCompressionQuality
{
    /// <summary>Lossless: the image is embedded as it is (the default).</summary>
    Best,

    /// <summary>JPEG quality 90.</summary>
    VeryHigh,

    /// <summary>JPEG quality 75.</summary>
    High,

    /// <summary>JPEG quality 50.</summary>
    Medium,

    /// <summary>JPEG quality 25.</summary>
    Low,

    /// <summary>JPEG quality 10.</summary>
    VeryLow,
}

/// <summary>
/// An image for PDF (JPEG, PNG, BMP or WebP). The header is read immediately (dimensions), while preparation for PDF
/// (decoding when needed) is done once and shared between all documents and pages:
/// the same instance is embedded only once in a single PDF.
/// </summary>
public sealed class Image
{
    private static int s_nextId;

    /// <summary>JPEG quality used when a JPEG has to be encoded again (downscaled) and no lossy quality was asked for.</summary>
    private const int JpegReencodeQuality = 95;

    /// <summary>Embedded variants (downscaled or recompressed) kept per image.</summary>
    private const int MaxVariants = 4;

    private readonly byte[] _data;
    private PdfImageData? _prepared;
    private readonly Lock _lock = new();

    /// <summary>The image the data belongs to when this one was made by a <c>With…</c> method; all caches live there.</summary>
    private readonly Image? _root;
    private readonly int _rasterDpi = -1;
    private readonly int _quality = -1;
    private double _dpiX, _dpiY;
    private List<(long Key, PdfImageData Data, bool IsOriginal)>? _variants;

    private Image(byte[] data)
    {
        _data = data;
        Id = Interlocked.Increment(ref s_nextId);

        if (JpegReader.IsJpeg(data))
        {
            var prepared = JpegReader.Read(data);
            var orientation = Codecs.JpegDecoder.ReadOrientation(data);
            if (orientation != 1)
            {
                prepared = new PdfImageData
                {
                    Format = prepared.Format, Width = prepared.Width, Height = prepared.Height, DpiX = prepared.DpiX, DpiY = prepared.DpiY,
                    Data = prepared.Data, Entries = prepared.Entries, Orientation = orientation, ColorProfile = prepared.ColorProfile,
                };
            }
            _prepared = prepared;
            // Orientations 5 to 8 turn the image by a quarter: it is displayed with width and height exchanged.
            (Width, Height) = orientation >= 5 ? (prepared.Height, prepared.Width) : (prepared.Width, prepared.Height);
            (_dpiX, _dpiY) = orientation >= 5 ? (prepared.DpiY, prepared.DpiX) : (prepared.DpiX, prepared.DpiY);
            Format = ImageFormat.Jpeg;
        }
        else if (PngDecoder.IsPng(data))
        {
            // Only IHDR for the dimensions; decoding happens only when the image actually goes into a PDF.
            if (data.Length < 33)
                throw new ImageFormatException("PNG: the file is too short.");
            Width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16));
            Height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20));
            Format = ImageFormat.Png;
            if (Width <= 0 || Height <= 0)
                throw new ImageFormatException("PNG: invalid dimensions.");
            // The resolution (pHYs) comes before the pixel data; found here, so that it is known without decoding.
            for (var pos = 8; pos + 12 <= data.Length;)
            {
                var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
                var type = data.AsSpan(pos + 4, 4);
                if (type.SequenceEqual("IDAT"u8) || length > (uint)(data.Length - pos - 12))
                    break;
                if (type.SequenceEqual("pHYs"u8) && length >= 9 && data[pos + 16] == 1)
                {
                    _dpiX = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 8)) * 0.0254;
                    _dpiY = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 12)) * 0.0254;
                    break;
                }
                pos += 12 + (int)length;
            }
        }
        else if (Codecs.WebpDecoder.IsWebp(data))
        {
            (Width, Height) = Codecs.WebpDecoder.ReadSize(data);
            Format = ImageFormat.Webp;
        }
        else if (Codecs.BmpDecoder.IsBmp(data))
        {
            (Width, Height, _dpiX, _dpiY) = Codecs.BmpDecoder.ReadInfo(data);
            Format = ImageFormat.Bmp;
        }
        else
        {
            throw new ImageFormatException(LooksLikeXml(data)
                ? "Unsupported image format (JPEG, PNG, BMP and WebP are supported). For an SVG drawing use SvgImage and Box.Svg (<svg> in templates)."
                : "Unsupported image format (JPEG, PNG, BMP and WebP are supported).");
        }
    }

    /// <summary>The same image with other embedding options; the data and its caches stay with the original.</summary>
    private Image(Image source, int rasterDpi, int quality)
    {
        _root = source._root ?? source;
        _data = source._data;
        Id = source.Id;
        Width = source.Width;
        Height = source.Height;
        Format = source.Format;
        _rasterDpi = rasterDpi;
        _quality = quality;
    }

    /// <summary>Text that starts with '&lt;' after an optional UTF-8 byte order mark and whitespace.</summary>
    private static bool LooksLikeXml(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            data = data[3..];
        data = data.TrimStart(" \t\r\n"u8);
        return !data.IsEmpty && data[0] == (byte)'<';
    }

    /// <summary>
    /// Identity of the image data (for deduplication within a document). Images made by the <c>With…</c> methods
    /// share it with their original: together with the variant key it names one embedded image.
    /// </summary>
    internal int Id { get; }

    /// <summary>The image file as it was loaded (for embedding it elsewhere unchanged, e.g. in SVG).</summary>
    internal byte[] SourceData => _data;

    /// <summary>Width in pixels, as displayed (a JPEG that its EXIF orientation turns by a quarter has width and height exchanged).</summary>
    public int Width { get; }

    /// <summary>Height in pixels, as displayed.</summary>
    public int Height { get; }

    /// <summary>Format of the source file.</summary>
    public ImageFormat Format { get; }

    /// <summary>DPI from the file (JFIF / pHYs / BMP header), 0 if not recorded.</summary>
    public double DpiX => (_root ?? this)._dpiX;

    /// <summary>DPI from the file (JFIF / pHYs / BMP header), 0 if not recorded.</summary>
    public double DpiY => (_root ?? this)._dpiY;

    /// <summary>Ratio of width to height.</summary>
    public double AspectRatio => (double)Width / Height;

    /// <summary>Target resolution set by <see cref="WithRasterDpi"/>: -1 = not set (the document default applies), 0 = never downscale.</summary>
    internal int RasterDpi => _rasterDpi;

    /// <summary>Quality set by <c>WithCompressionQuality</c>: -1 = not set (the document default applies), 0 = lossless, 1–100 = JPEG quality.</summary>
    internal int CompressionQuality => _quality;

    /// <summary>Whether the image carries embedding options of its own (otherwise only document defaults can change how it is embedded).</summary>
    internal bool HasEmbeddingOptions => _rasterDpi > 0 || _quality > 0;

    /// <summary>Creates an image from the bytes of a JPEG, PNG, BMP or WebP file (the array is not copied).</summary>
    /// <exception cref="ImageFormatException">The format is not supported or the header is invalid.</exception>
    public static Image FromBytes(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new Image(data);
    }

    /// <summary>Loads a JPEG, PNG, BMP or WebP file.</summary>
    /// <exception cref="ImageFormatException">The format is not supported or the header is invalid.</exception>
    public static Image FromFile(string path) => new(File.ReadAllBytes(path));

    /// <summary>Reads a JPEG, PNG, BMP or WebP image from the stream (to its end).</summary>
    /// <exception cref="ImageFormatException">The format is not supported or the header is invalid.</exception>
    public static Image FromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return new Image(ms.ToArray());
    }

    /// <summary>
    /// The same image, limited to <paramref name="dpi"/> pixels per inch: where it is drawn smaller than its pixels
    /// allow, a downscaled copy is embedded instead of the original (area-averaged, so it stays sharp). A copy is made
    /// only when it saves at least a fifth of the pixels and only when the result is smaller than the original data.
    /// The size is known when the image is drawn, so an image drawn at several sizes is embedded once per size.
    /// 0 turns the limit off, also against a default of the document.
    /// </summary>
    /// <param name="dpi">Target resolution in pixels per inch (288 is a good value for print), or 0 for no limit.</param>
    public Image WithRasterDpi(int dpi)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dpi);
        return new Image(this, dpi, _quality);
    }

    /// <summary>
    /// The same image, embedded with the given compression: any level except <see cref="ImageCompressionQuality.Best"/>
    /// stores the color as JPEG (photographs in PNG, BMP or WebP become much smaller); transparency is kept losslessly
    /// beside it. A JPEG file is never encoded again just for this, and the original is kept when recompression would not make it smaller.
    /// </summary>
    public Image WithCompressionQuality(ImageCompressionQuality quality) => new(this, _rasterDpi, quality switch
    {
        ImageCompressionQuality.Best => 0,
        ImageCompressionQuality.VeryHigh => 90,
        ImageCompressionQuality.High => 75,
        ImageCompressionQuality.Medium => 50,
        ImageCompressionQuality.Low => 25,
        ImageCompressionQuality.VeryLow => 10,
        _ => throw new ArgumentOutOfRangeException(nameof(quality)),
    });

    /// <summary>
    /// The same image, with its color stored as JPEG of the given quality (1–100, the usual JPEG scale; chroma is
    /// subsampled below 90). See <see cref="WithCompressionQuality(ImageCompressionQuality)"/>.
    /// </summary>
    public Image WithCompressionQuality(int quality)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        return new Image(this, _rasterDpi, quality);
    }

    /// <summary>Data ready for PDF (cached; thread-safe).</summary>
    internal PdfImageData Prepare()
    {
        if (_root is not null)
            return _root.Prepare();
        if (_prepared is { } ready)
            return ready;
        lock (_lock)
        {
            if (_prepared is null)
            {
                var prepared = PreparedPngCache.Get(_data, Format, _dpiX, _dpiY);
                _dpiX = prepared.DpiX;
                _dpiY = prepared.DpiY;
                _prepared = prepared;
            }
            return _prepared;
        }
    }

    /// <summary>
    /// Data ready for PDF for a use at the given size (in points, 1/72 inch). With a resolution limit the image is
    /// downscaled to the pixels that size needs, with a lossy quality it is stored as JPEG; the options of the image
    /// win over the document defaults (<paramref name="documentRasterDpi"/>, <paramref name="documentQuality"/>: 0 = off).
    /// </summary>
    /// <param name="variantKey">
    /// 0 when the result is the original data (<see cref="Prepare()"/>), otherwise a key that is the same for the same
    /// pixel size and quality: the writer embeds one image per (<see cref="Id"/>, key).
    /// </param>
    internal PdfImageData Prepare(double drawWidthPt, double drawHeightPt, int documentRasterDpi, int documentQuality, out long variantKey)
    {
        variantKey = 0;
        var dpi = _rasterDpi >= 0 ? _rasterDpi : Math.Max(0, documentRasterDpi);
        var quality = _quality >= 0 ? _quality : Math.Clamp(documentQuality, 0, 100);

        int targetWidth = Width, targetHeight = Height;
        if (dpi > 0 && drawWidthPt > 0 && drawHeightPt > 0 && double.IsFinite(drawWidthPt) && double.IsFinite(drawHeightPt))
        {
            var w = (int)Math.Min(Width, Math.Max(1, Math.Ceiling(drawWidthPt / 72.0 * dpi - 1e-6)));
            var h = (int)Math.Min(Height, Math.Max(1, Math.Ceiling(drawHeightPt / 72.0 * dpi - 1e-6)));
            // A copy that is only a little smaller loses quality for nothing.
            if ((long)w * h * 5 <= (long)Width * Height * 4)
                (targetWidth, targetHeight) = (w, h);
        }
        var resize = targetWidth != Width || targetHeight != Height;
        if (!resize && (quality == 0 || Format == ImageFormat.Jpeg))
            return Prepare();

        return (_root ?? this).GetVariant(targetWidth, targetHeight, quality, out variantKey);
    }

    private PdfImageData GetVariant(int width, int height, int quality, out long variantKey)
    {
        var key = ((long)width << 36) | ((long)height << 8) | (uint)quality;
        lock (_lock)
        {
            if (_variants is not null)
            {
                foreach (var (k, data, isOriginal) in _variants)
                {
                    if (k == key)
                    {
                        variantKey = isOriginal ? 0 : key;
                        return data;
                    }
                }
            }
        }

        var original = Prepare();
        var (rgba, w, h) = Codecs.ImageCodecs.DecodeToRgba(_data);
        if (w != width || h != height)
            rgba = Codecs.ImageResampler.Resize(rgba, w, h, width, height);
        // A downscaled JPEG stays a JPEG: stored losslessly it would be larger than the original.
        var jpegQuality = quality == 0 && Format == ImageFormat.Jpeg ? JpegReencodeQuality : quality;
        var variant = Codecs.PdfImageEncoder.Encode(rgba, width, height, jpegQuality, Format, DpiX, DpiY, original.ColorProfile);

        var keepOriginal = variant.Data.Length + (variant.Alpha?.Length ?? 0) >= original.Data.Length + (original.Alpha?.Length ?? 0);
        var result = keepOriginal ? original : variant;
        lock (_lock)
        {
            _variants ??= [];
            if (_variants.Count >= MaxVariants)
                _variants.RemoveAt(0);
            _variants.Add((key, result, keepOriginal));
        }
        variantKey = keepOriginal ? 0 : key;
        return result;
    }
}

/// <summary>
/// The last few decoded image files. Decoding a logo costs as much as laying out a small page, and code that loads
/// the image again for every document (<c>Image.FromFile</c> per request) would pay it each time. A file is found by
/// comparing all of its bytes with a private copy, so the answer is the same as decoding it again.
/// </summary>
internal static class PreparedPngCache
{
    private const int Capacity = 8;

    /// <summary>Larger files are decoded every time (the cache stays within a few megabytes).</summary>
    private const int MaxSourceLength = 256 * 1024;

    private sealed record Entry(byte[] Source, PdfImageData Prepared);

    // Entries are immutable and the slots are only ever replaced, so threads can read and write without a lock.
    private static readonly Entry?[] s_entries = new Entry?[Capacity];
    private static int s_next;

    public static PdfImageData Get(byte[] data, ImageFormat format = ImageFormat.Png, double dpiX = 0, double dpiY = 0)
    {
        if (data.Length > MaxSourceLength)
            return Decode(data, format, dpiX, dpiY);

        foreach (var entry in s_entries)
        {
            if (entry is not null && entry.Source.AsSpan().SequenceEqual(data))
                return entry.Prepared;
        }
        var prepared = Decode(data, format, dpiX, dpiY);
        s_entries[(uint)Interlocked.Increment(ref s_next) % Capacity] = new Entry((byte[])data.Clone(), prepared);
        return prepared;
    }

    private static PdfImageData Decode(byte[] data, ImageFormat format, double dpiX, double dpiY) => format == ImageFormat.Png
        ? PngDecoder.Read(data, CompressionLevel.Fastest)
        : Codecs.PdfImageEncoder.EncodeFile(data, format, dpiX, dpiY);
}

/// <summary>Invalid or unsupported image file.</summary>
public sealed class ImageFormatException : Exception
{
    /// <summary>Creates the exception with a message.</summary>
    public ImageFormatException(string message) : base(message) { }

    /// <summary>Creates the exception with a message and the exception that caused it.</summary>
    public ImageFormatException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>An image prepared for PDF: the data (already encoded) and the XObject dictionary entries.</summary>
internal sealed class PdfImageData
{
    public required ImageFormat Format { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public double DpiX { get; init; }
    public double DpiY { get; init; }

    /// <summary>Encoded data (DCT or zlib).</summary>
    public required byte[] Data { get; init; }

    /// <summary>Dictionary entries: /Filter, /ColorSpace, /BitsPerComponent, /DecodeParms, /Decode, /Mask.</summary>
    public required byte[] Entries { get; init; }

    /// <summary>Alpha channel (8 bits, zlib) for /SMask, or null if the image is opaque.</summary>
    public byte[]? Alpha { get; init; }

    /// <summary>Colour profile (ICC) of the image, or null when its colours are the plain ones of the colour space.</summary>
    public byte[]? ColorProfile { get; init; }

    /// <summary>
    /// EXIF orientation (1–8) of a JPEG that is embedded unchanged: the writer turns it when it is drawn.
    /// <see cref="Width"/> and <see cref="Height"/> are those of the stored data.
    /// </summary>
    public int Orientation { get; init; } = 1;
}

/// <summary>A small helper for building ASCII PDF dictionary entries.</summary>
internal sealed class PdfDictionaryBuilder
{
    private readonly StringBuilder _sb = new();

    public PdfDictionaryBuilder Raw(string text)
    {
        _sb.Append(text);
        return this;
    }

    public PdfDictionaryBuilder Int(int value)
    {
        _sb.Append(value.ToString(CultureInfo.InvariantCulture));
        return this;
    }

    public PdfDictionaryBuilder Hex(ReadOnlySpan<byte> data)
    {
        _sb.Append(Convert.ToHexString(data));
        return this;
    }

    public byte[] ToArray() => Encoding.ASCII.GetBytes(_sb.ToString());
}
