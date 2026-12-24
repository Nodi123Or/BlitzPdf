using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace BlitzPdf.Images;

/// <summary>Format of the source image.</summary>
public enum ImageFormat
{
    Jpeg,
    Png,
}

/// <summary>
/// An image for PDF (JPEG or PNG). The header is read immediately (dimensions), while preparation for PDF
/// (PNG decoding when needed) is done once and shared between all documents and pages:
/// the same instance is embedded only once in a single PDF.
/// </summary>
public sealed class Image
{
    private static int s_nextId;

    private readonly byte[] _data;
    private PdfImageData? _prepared;
    private readonly Lock _lock = new();

    private Image(byte[] data)
    {
        _data = data;
        Id = Interlocked.Increment(ref s_nextId);

        if (JpegReader.IsJpeg(data))
        {
            _prepared = JpegReader.Read(data);
            (Width, Height, Format, DpiX, DpiY) = (_prepared.Width, _prepared.Height, ImageFormat.Jpeg, _prepared.DpiX, _prepared.DpiY);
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
        }
        else
        {
            throw new ImageFormatException(LooksLikeXml(data)
                ? "Unsupported image format (JPEG and PNG are supported). For an SVG drawing use SvgImage and Box.Svg (<svg> in templates)."
                : "Unsupported image format (JPEG and PNG are supported).");
        }
    }

    /// <summary>Text that starts with '&lt;' after an optional UTF-8 byte order mark and whitespace.</summary>
    private static bool LooksLikeXml(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            data = data[3..];
        data = data.TrimStart(" \t\r\n"u8);
        return !data.IsEmpty && data[0] == (byte)'<';
    }

    /// <summary>Unique identity of the image (for deduplication within a document).</summary>
    internal int Id { get; }

    public int Width { get; }

    public int Height { get; }

    public ImageFormat Format { get; }

    /// <summary>DPI from the file (JFIF / pHYs), 0 if not recorded.</summary>
    public double DpiX { get; private set; }

    /// <summary>DPI from the file (JFIF / pHYs), 0 if not recorded.</summary>
    public double DpiY { get; private set; }

    /// <summary>Ratio of width to height.</summary>
    public double AspectRatio => (double)Width / Height;

    public static Image FromBytes(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new Image(data);
    }

    public static Image FromFile(string path) => new(File.ReadAllBytes(path));

    public static Image FromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return new Image(ms.ToArray());
    }

    /// <summary>Data ready for PDF (cached; thread-safe).</summary>
    internal PdfImageData Prepare()
    {
        if (_prepared is { } ready)
            return ready;
        lock (_lock)
        {
            if (_prepared is null)
            {
                var prepared = PreparedPngCache.Get(_data);
                DpiX = prepared.DpiX;
                DpiY = prepared.DpiY;
                _prepared = prepared;
            }
            return _prepared;
        }
    }
}

/// <summary>
/// The last few decoded PNG files. Decoding a logo costs as much as laying out a small page, and code that loads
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

    public static PdfImageData Get(byte[] data)
    {
        if (data.Length > MaxSourceLength)
            return PngDecoder.Read(data, CompressionLevel.Fastest);

        foreach (var entry in s_entries)
        {
            if (entry is not null && entry.Source.AsSpan().SequenceEqual(data))
                return entry.Prepared;
        }
        var prepared = PngDecoder.Read(data, CompressionLevel.Fastest);
        s_entries[(uint)Interlocked.Increment(ref s_next) % Capacity] = new Entry((byte[])data.Clone(), prepared);
        return prepared;
    }
}

/// <summary>Invalid or unsupported image file.</summary>
public sealed class ImageFormatException : Exception
{
    public ImageFormatException(string message) : base(message) { }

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
