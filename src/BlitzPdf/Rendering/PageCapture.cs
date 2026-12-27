using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using BlitzPdf.Fonts;
using BlitzPdf.Images;
using BlitzPdf.Pdf;

namespace BlitzPdf.Rendering;

/// <summary>
/// Records what a <see cref="PdfDocumentWriter"/> is given while a document is laid out, so that the pages can be
/// drawn by something other than a PDF viewer: per page its size and content streams (uncompressed, in paint order),
/// and the resources the streams refer to by name (fonts, images, forms, patterns, shadings, opacity states).
/// </summary>
internal sealed class PageCapture
{
    private readonly Dictionary<PendingPage, CapturedPage> _open = [];
    private readonly Dictionary<int, (GlyphOutlineCache Outlines, EmbeddedFont Codes)> _fonts = [];
    private readonly Dictionary<int, CapturedImage> _images = [];
    private readonly Dictionary<int, CapturedForm> _forms = [];
    private readonly Dictionary<int, CapturedShading> _shadings = [];
    private readonly Dictionary<int, CapturedPattern> _patterns = [];
    private readonly Dictionary<int, (double Fill, double Stroke)> _alphaStates = [];

    public List<CapturedPage> Pages { get; } = [];

    /// <summary>Glyph coverage shared by every page rasterized from this capture.</summary>
    public GlyphMaskCache GlyphMasks { get; } = new();

    // ---- Called by the writer ---------------------------------------------------------------------

    public void BeginPage(PendingPage page)
    {
        var captured = new CapturedPage(page.Width, page.Height);
        _open.Add(page, captured);
        Pages.Add(captured);
    }

    private readonly Dictionary<int, byte[]> _streams = [];

    public void AddContent(PendingPage page, int streamNumber, ReadOnlySpan<byte> content) => _streams[streamNumber] = content.ToArray();

    /// <summary>The page's streams are final: they are taken in paint order.</summary>
    public void CompletePage(PendingPage page)
    {
        var contents = _open[page].Contents;
        foreach (var reference in page.Contents)
            if (_streams.Remove(reference.Number, out var bytes))
                contents.Add(bytes);
        _open.Remove(page);
    }

    public void AddFont(EmbeddedFont font) => _fonts[Number(font.ResourceName)] = (GlyphOutlineCache.For(font.Face), font);

    public void AddImage(ReadOnlySpan<byte> name, Image image) => _images[Number(name)] = new CapturedImage(image);

    public void AddForm(ReadOnlySpan<byte> name, ReadOnlySpan<byte> content, double width, double height) =>
        _forms[Number(name)] = new CapturedForm(content.ToArray(), width, height);

    public void AddPattern(ReadOnlySpan<byte> name, ReadOnlySpan<byte> content, double width, double height, in Layout.Affine matrix) =>
        _patterns[Number(name)] = new CapturedPattern(new CapturedForm(content.ToArray(), width, height),
            new Affine(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F));

    public void AddShading(ReadOnlySpan<byte> name, string dictionary) => _shadings[Number(name)] = CapturedShading.Parse(dictionary);

    public void AddAlphaState(ReadOnlySpan<byte> name, double fill, double stroke) => _alphaStates[Number(name)] = (fill, stroke);

    // ---- Read by the interpreter (names as they appear in a content stream, without the slash) -----

    /// <summary>The outlines of a font, and what its codes in the content stream mean.</summary>
    public (GlyphOutlineCache? Outlines, EmbeddedFont? Codes) Font(ReadOnlySpan<byte> name) => _fonts.GetValueOrDefault(Number(name));

    public CapturedImage? Image(ReadOnlySpan<byte> name) => IsImage(name) ? _images.GetValueOrDefault(Number(name)) : null;

    public CapturedForm? Form(ReadOnlySpan<byte> name) => IsImage(name) ? null : _forms.GetValueOrDefault(Number(name));

    public CapturedPattern? Pattern(ReadOnlySpan<byte> name) => _patterns.GetValueOrDefault(Number(name));

    public CapturedShading? Shading(ReadOnlySpan<byte> name) => _shadings.GetValueOrDefault(Number(name));

    public bool AlphaState(ReadOnlySpan<byte> name, out double fill, out double stroke)
    {
        var found = _alphaStates.TryGetValue(Number(name), out var alpha);
        (fill, stroke) = found ? alpha : (1, 1);
        return found;
    }

    private static bool IsImage(ReadOnlySpan<byte> name) => name.Length > 1 && name[0] == (byte)'I';

    /// <summary>The number at the end of a resource name (<c>F12</c> → 12); resources of one kind differ only by it.</summary>
    private static int Number(ReadOnlySpan<byte> name)
    {
        var value = 0;
        foreach (var b in name)
        {
            if (b is >= (byte)'0' and <= (byte)'9')
                value = value * 10 + (b - '0');
        }
        return value;
    }
}

/// <summary>One page: its size in pt and its content streams in paint order.</summary>
internal sealed class CapturedPage(double width, double height)
{
    public double Width { get; } = width;
    public double Height { get; } = height;
    public List<byte[]> Contents { get; } = [];
}

/// <summary>A form XObject: its content stream and bounding box (0, 0, width, height).</summary>
internal sealed class CapturedForm(byte[] content, double width, double height)
{
    public byte[] Content { get; } = content;
    public double Width { get; } = width;
    public double Height { get; } = height;
}

/// <summary>A tiling pattern: the tile, and where the first one lies in the content stream that uses the pattern.</summary>
internal sealed record CapturedPattern(CapturedForm Tile, Affine Matrix);

/// <summary>An axial or radial shading: geometry in its own space and the color stops along it.</summary>
internal sealed class CapturedShading
{
    private LutEntry? _lut;

    private sealed record LutEntry(double Alpha, uint[] Colors);

    public bool Radial { get; private init; }

    /// <summary>Axial: x0 y0 x1 y1. Radial: fx fy r0 cx cy r1.</summary>
    public double[] Coords { get; private init; } = [];

    public (double Offset, Color Color)[] Stops { get; private init; } = [];

    public bool ExtendStart { get; private init; } = true;

    public bool ExtendEnd { get; private init; } = true;

    public const int LutSize = 1024;

    /// <summary>The colors along the shading as premultiplied pixels with <paramref name="alpha"/> applied.</summary>
    public uint[] Lut(double alpha)
    {
        if (_lut is { } cached && cached.Alpha == alpha)
            return cached.Colors;
        var lut = new uint[LutSize];
        var stops = Stops;
        var s = 0;
        var a = (int)Math.Round(alpha * 255);
        for (var i = 0; i < LutSize; i++)
        {
            var t = i / (double)(LutSize - 1);
            while (s + 2 < stops.Length && t > stops[s + 1].Offset)
                s++;
            var (t0, c0) = stops[s];
            var (t1, c1) = stops[Math.Min(s + 1, stops.Length - 1)];
            var u = t1 > t0 ? Math.Clamp((t - t0) / (t1 - t0), 0, 1) : (t >= t1 ? 1 : 0);
            var r = c0.R + (c1.R - c0.R) * u;
            var g = c0.G + (c1.G - c0.G) * u;
            var b = c0.B + (c1.B - c0.B) * u;
            lut[i] = Pixels.Premultiply((int)(r + 0.5), (int)(g + 0.5), (int)(b + 0.5), a);
        }
        _lut = new LutEntry(alpha, lut); // two threads may both build the same table; either one is right
        return lut;
    }

    /// <summary>Reads a shading dictionary as BlitzPdf writes it (type 2 or 3, exponential functions, optionally stitched).</summary>
    public static CapturedShading Parse(string dictionary)
    {
        var radial = dictionary.Contains("/ShadingType 3", StringComparison.Ordinal);
        var coords = Numbers(dictionary, "/Coords[");
        var bounds = Numbers(dictionary, "/Bounds[");
        var c0 = new List<double[]>();
        var c1 = new List<double[]>();
        for (var at = 0; (at = dictionary.IndexOf("/C0[", at, StringComparison.Ordinal)) >= 0; at += 4)
            c0.Add(Numbers(dictionary, "/C0[", at));
        for (var at = 0; (at = dictionary.IndexOf("/C1[", at, StringComparison.Ordinal)) >= 0; at += 4)
            c1.Add(Numbers(dictionary, "/C1[", at));

        var stops = new List<(double, Color)>();
        var pieces = Math.Min(c0.Count, c1.Count);
        for (var i = 0; i < pieces; i++)
        {
            var from = i == 0 ? 0 : i - 1 < bounds.Length ? bounds[i - 1] : 1;
            var to = i == pieces - 1 ? 1 : i < bounds.Length ? bounds[i] : 1;
            stops.Add((from, ToColor(c0[i])));
            stops.Add((to, ToColor(c1[i])));
        }
        if (stops.Count == 0)
        {
            stops.Add((0, Color.Black));
            stops.Add((1, Color.Black));
        }

        var extendStart = true;
        var extendEnd = true;
        var extend = dictionary.IndexOf("/Extend[", StringComparison.Ordinal);
        if (extend >= 0)
        {
            var close = dictionary.IndexOf(']', extend);
            var parts = dictionary[(extend + 8)..(close < 0 ? dictionary.Length : close)].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            extendStart = parts.Length > 0 && parts[0] == "true";
            extendEnd = parts.Length > 1 && parts[1] == "true";
        }
        else
        {
            extendStart = extendEnd = false;
        }

        return new CapturedShading
        {
            Radial = radial,
            Coords = coords.Length >= (radial ? 6 : 4) ? coords : new double[6],
            Stops = [.. stops],
            ExtendStart = extendStart,
            ExtendEnd = extendEnd,
        };

        static Color ToColor(double[] c) => c.Length >= 3
            ? new Color(Byte(c[0]), Byte(c[1]), Byte(c[2]))
            : c.Length == 1 ? new Color(Byte(c[0]), Byte(c[0]), Byte(c[0])) : Color.Black;

        static byte Byte(double v) => (byte)Math.Clamp((int)Math.Round(v * 255), 0, 255);
    }

    private static double[] Numbers(string text, string key, int from = 0)
    {
        var start = text.IndexOf(key, from, StringComparison.Ordinal);
        if (start < 0)
            return [];
        start += key.Length;
        var end = text.IndexOf(']', start);
        if (end < 0)
            return [];
        var parts = text[start..end].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = new double[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]);
        return result;
    }
}

/// <summary>An image used by the document; the pixels are decoded on first use and shared by all pages and exports.</summary>
internal sealed class CapturedImage(Image image)
{
    private static readonly ConditionalWeakTable<Image, DecodedImage> s_decoded = new();

    public Image Source { get; } = image;

    public DecodedImage Decode() => s_decoded.GetValue(Source, static i => DecodedImage.From(i));
}

/// <summary>Decoded pixels of an image: premultiplied RGBA, one <see cref="uint"/> per pixel (red in the low byte).</summary>
internal sealed class DecodedImage
{
    private DecodedImage? _half;

    private DecodedImage(int width, int height, uint[] pixels, bool opaque)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
        IsOpaque = opaque;
    }

    public int Width { get; }
    public int Height { get; }
    public uint[] Pixels { get; }
    public bool IsOpaque { get; }

    /// <summary>The image at half the size (a 2×2 box filter), for drawing it much smaller than it is.</summary>
    public DecodedImage Half
    {
        get
        {
            if (_half is { } half)
                return half;
            var w = Math.Max(1, Width / 2);
            var h = Math.Max(1, Height / 2);
            var pixels = new uint[w * h];
            for (var y = 0; y < h; y++)
            {
                var y0 = Math.Min(y * 2, Height - 1);
                var y1 = Math.Min(y * 2 + 1, Height - 1);
                for (var x = 0; x < w; x++)
                {
                    var x0 = Math.Min(x * 2, Width - 1);
                    var x1 = Math.Min(x * 2 + 1, Width - 1);
                    uint a = Pixels[y0 * Width + x0], b = Pixels[y0 * Width + x1], c = Pixels[y1 * Width + x0], d = Pixels[y1 * Width + x1];
                    var rb = ((a & 0x00FF00FF) + (b & 0x00FF00FF) + (c & 0x00FF00FF) + (d & 0x00FF00FF) + 0x00020002) >> 2 & 0x00FF00FF;
                    var ag = ((a >> 8 & 0x00FF00FF) + (b >> 8 & 0x00FF00FF) + (c >> 8 & 0x00FF00FF) + (d >> 8 & 0x00FF00FF) + 0x00020002) >> 2 & 0x00FF00FF;
                    pixels[y * w + x] = rb | ag << 8;
                }
            }
            return _half = new DecodedImage(w, h, pixels, IsOpaque);
        }
    }

    public static DecodedImage From(Image image)
    {
        var data = image.Prepare();
        if (image.Format != ImageFormat.Png)
        {
            // JPEG, BMP, WebP: decoded from the file (with the EXIF orientation of a JPEG applied).
            var (rgba, w, h) = Images.Codecs.ImageCodecs.DecodeToRgba(image.SourceData);
            var px = new uint[w * h];
            var opaque = true;
            for (var i = 0; i < px.Length; i++)
            {
                var a = rgba[i * 4 + 3];
                opaque &= a == 255;
                px[i] = Rendering.Pixels.Premultiply(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], a);
            }
            return new DecodedImage(w, h, px, opaque);
        }
        return FromPng(data);
    }

    /// <summary>
    /// Decodes a PNG from the form it has for PDF: either the file's own zlib data with PNG row filters, or already
    /// decoded 8-bit samples, plus an optional separate alpha channel.
    /// </summary>
    private static DecodedImage FromPng(PdfImageData data)
    {
        var entries = Encoding.ASCII.GetString(data.Entries);
        int width = data.Width, height = data.Height;
        var bits = Int(entries, "/BitsPerComponent ", 8);
        var predictor = entries.Contains("/Predictor 15", StringComparison.Ordinal);

        byte[]? palette = null;
        int channels;
        var indexed = entries.IndexOf("[/Indexed", StringComparison.Ordinal);
        if (indexed >= 0)
        {
            var open = entries.IndexOf('<', indexed);
            var close = entries.IndexOf('>', open + 1);
            palette = Convert.FromHexString(entries.AsSpan(open + 1, close - open - 1));
            channels = 1;
        }
        else
        {
            channels = entries.Contains("/ColorSpace/DeviceRGB", StringComparison.Ordinal) ? 3 : 1;
        }

        int[]? key = null;
        var mask = entries.IndexOf("/Mask[", StringComparison.Ordinal);
        if (mask >= 0)
        {
            var close = entries.IndexOf(']', mask);
            var parts = entries[(mask + 6)..close].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            key = new int[parts.Length / 2];
            for (var i = 0; i < key.Length; i++)
                key[i] = int.Parse(parts[i * 2], CultureInfo.InvariantCulture);
            if (key.Length < channels)
                key = null;
        }

        var rowBytes = (width * channels * bits + 7) / 8;
        var stride = predictor ? rowBytes + 1 : rowBytes;
        var raw = Inflate(data.Data, (long)stride * height);
        if (predictor)
        {
            var bpp = Math.Max(1, channels * bits / 8);
            ReadOnlySpan<byte> prior = new byte[rowBytes];
            for (var y = 0; y < height; y++)
            {
                var row = raw.AsSpan(y * stride + 1, rowBytes);
                Unfilter(raw[y * stride], row, prior, bpp);
                prior = row;
            }
        }
        var alpha = data.Alpha is { } compressedAlpha ? Inflate(compressedAlpha, (long)width * height) : null;

        var pixels = new uint[width * height];
        var opaque = true;
        var max = (1 << Math.Min(bits, 8)) - 1;
        Span<int> sample = stackalloc int[3];
        for (var y = 0; y < height; y++)
        {
            var row = raw.AsSpan(y * stride + (predictor ? 1 : 0), rowBytes);
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < channels; c++)
                {
                    var n = x * channels + c;
                    sample[c] = bits switch
                    {
                        8 => row[n],
                        16 => row[n * 2] << 8 | row[n * 2 + 1],
                        _ => row[n * bits >> 3] >> (8 - bits - (n * bits & 7)) & max,
                    };
                }

                var a = alpha is null ? 255 : alpha[y * width + x];
                if (key is not null)
                {
                    var match = true;
                    for (var c = 0; c < channels; c++)
                        match &= sample[c] == key[c];
                    if (match)
                        a = 0;
                }

                int r, g, b;
                if (palette is not null)
                {
                    var p = sample[0] * 3;
                    (r, g, b) = p + 2 < palette.Length ? (palette[p], palette[p + 1], palette[p + 2]) : (0, 0, 0);
                }
                else
                {
                    for (var c = 0; c < channels; c++)
                        sample[c] = bits == 16 ? sample[c] >> 8 : bits == 8 ? sample[c] : sample[c] * 255 / max;
                    (r, g, b) = channels == 3 ? (sample[0], sample[1], sample[2]) : (sample[0], sample[0], sample[0]);
                }
                opaque &= a == 255;
                pixels[y * width + x] = Rendering.Pixels.Premultiply(r, g, b, a);
            }
        }
        return new DecodedImage(width, height, pixels, opaque);
    }

    private static int Int(string text, string key, int fallback)
    {
        var at = text.IndexOf(key, StringComparison.Ordinal);
        if (at < 0)
            return fallback;
        at += key.Length;
        var value = 0;
        while (at < text.Length && char.IsAsciiDigit(text[at]))
            value = value * 10 + (text[at++] - '0');
        return value;
    }

    private static byte[] Inflate(byte[] compressed, long size)
    {
        var output = new byte[size];
        try
        {
            using var input = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
            input.ReadAtLeast(output, output.Length, throwOnEndOfStream: false);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            throw new ImageFormatException("PNG: corrupted image data.", e);
        }
        return output;
    }

    private static void Unfilter(byte filter, Span<byte> row, ReadOnlySpan<byte> prior, int bpp)
    {
        switch (filter)
        {
            case 1:
                for (var i = bpp; i < row.Length; i++)
                    row[i] += row[i - bpp];
                break;
            case 2:
                for (var i = 0; i < row.Length; i++)
                    row[i] += prior[i];
                break;
            case 3:
                for (var i = 0; i < row.Length; i++)
                    row[i] += (byte)(((i >= bpp ? row[i - bpp] : 0) + prior[i]) >> 1);
                break;
            case 4:
                for (var i = 0; i < row.Length; i++)
                {
                    int a = i >= bpp ? row[i - bpp] : 0, b = prior[i], c = i >= bpp ? prior[i - bpp] : 0;
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    row[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                }
                break;
        }
    }
}

/// <summary>Pixel arithmetic shared by the rasterizer: premultiplied RGBA packed in a <see cref="uint"/>, red in the low byte.</summary>
internal static class Pixels
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Premultiply(int r, int g, int b, int a)
    {
        if (a >= 255)
            return (uint)(r | g << 8 | b << 16) | 0xFF000000u;
        return (uint)(Div255(r * a) | Div255(g * a) << 8 | Div255(b * a) << 16 | a << 24);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Div255(int v) => (v + 128 + ((v + 128) >> 8)) >> 8;

    /// <summary>All four channels of <paramref name="pixel"/> times <paramref name="a"/> / 255 (a in 0–255).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Scale(uint pixel, uint a)
    {
        var rb = (pixel & 0x00FF00FF) * a + 0x00800080;
        rb = (rb + (rb >> 8 & 0x00FF00FF)) >> 8 & 0x00FF00FF;
        var ag = (pixel >> 8 & 0x00FF00FF) * a + 0x00800080;
        ag = (ag + (ag >> 8 & 0x00FF00FF)) & 0xFF00FF00;
        return rb | ag;
    }
}
