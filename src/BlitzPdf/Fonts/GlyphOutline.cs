using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace BlitzPdf.Fonts;

/// <summary>
/// The outline of one glyph in font units (y points up): closed contours of lines, quadratic curves (TrueType) and
/// cubic curves (CFF). Immutable; the flattened forms and the SVG path text are computed once and shared.
/// </summary>
internal sealed class GlyphOutline
{
    public const byte Move = 0, Line = 1, Quad = 2, Cubic = 3, Close = 4;

    public static readonly GlyphOutline Empty = new([], [], 1000);

    private readonly int _unitsPerEm;
    private FlatOutline? _coarse;
    private FlatOutline? _fine;
    private string? _svgPath;

    public GlyphOutline(byte[] verbs, float[] coords, int unitsPerEm)
    {
        Verbs = verbs;
        Coords = coords;
        _unitsPerEm = unitsPerEm;
    }

    /// <summary>One of <see cref="Move"/> (2 coordinates), <see cref="Line"/> (2), <see cref="Quad"/> (4), <see cref="Cubic"/> (6), <see cref="Close"/> (0).</summary>
    public byte[] Verbs { get; }

    public float[] Coords { get; }

    public bool IsEmpty => Verbs.Length == 0;

    /// <summary>
    /// The outline as closed polygons, exact to about a tenth of a pixel at <paramref name="pixelsPerEm"/>.
    /// Two precisions are kept; text larger than about 500 pixels per em is flattened on each call.
    /// </summary>
    public FlatOutline Flatten(double pixelsPerEm)
    {
        if (pixelsPerEm <= 64)
            return _coarse ??= FlatOutline.Create(this, _unitsPerEm / 640f);
        if (pixelsPerEm <= 512)
            return _fine ??= FlatOutline.Create(this, _unitsPerEm / 5120f);
        return FlatOutline.Create(this, (float)(0.1 * _unitsPerEm / pixelsPerEm));
    }

    /// <summary>The outline as SVG path data (<c>M x y L x y Q … C … Z</c>), in font units with y pointing up.</summary>
    public string SvgPath => _svgPath ??= BuildSvgPath();

    private string BuildSvgPath()
    {
        var sb = new StringBuilder(Verbs.Length * 12);
        var c = 0;
        foreach (var verb in Verbs)
        {
            switch (verb)
            {
                case Move: sb.Append('M'); Numbers(sb, 2, ref c); break;
                case Line: sb.Append('L'); Numbers(sb, 2, ref c); break;
                case Quad: sb.Append('Q'); Numbers(sb, 4, ref c); break;
                case Cubic: sb.Append('C'); Numbers(sb, 6, ref c); break;
                default: sb.Append('Z'); break;
            }
        }
        return sb.ToString();
    }

    private void Numbers(StringBuilder sb, int count, ref int c)
    {
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
                sb.Append(' ');
            var v = Coords[c++];
            var rounded = MathF.Round(v * 100) / 100;
            sb.Append(rounded.ToString("0.##", CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>A glyph outline as closed polygons: points (x, y pairs, font units) and the end index of each contour.</summary>
internal sealed class FlatOutline(float[] points, int[] contourEnds)
{
    /// <summary>x, y pairs.</summary>
    public float[] Points { get; } = points;

    /// <summary>For each contour the index one past its last point (in points, not floats).</summary>
    public int[] ContourEnds { get; } = contourEnds;

    public static FlatOutline Create(GlyphOutline outline, float tolerance)
    {
        var points = new List<float>(outline.Coords.Length * 2);
        var ends = new List<int>(4);
        var coords = outline.Coords;
        var c = 0;
        float x = 0, y = 0;
        var start = 0;
        foreach (var verb in outline.Verbs)
        {
            switch (verb)
            {
                case GlyphOutline.Move:
                    if (points.Count / 2 > start)
                    {
                        ends.Add(points.Count / 2);
                        start = points.Count / 2;
                    }
                    x = coords[c]; y = coords[c + 1]; c += 2;
                    points.Add(x); points.Add(y);
                    break;
                case GlyphOutline.Line:
                    x = coords[c]; y = coords[c + 1]; c += 2;
                    points.Add(x); points.Add(y);
                    break;
                case GlyphOutline.Quad:
                {
                    float x1 = coords[c], y1 = coords[c + 1], x2 = coords[c + 2], y2 = coords[c + 3];
                    c += 4;
                    var ddx = x - 2 * x1 + x2;
                    var ddy = y - 2 * y1 + y2;
                    var n = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(0.25f * MathF.Sqrt(ddx * ddx + ddy * ddy) / tolerance)), 1, 64);
                    for (var i = 1; i <= n; i++)
                    {
                        var t = i / (float)n;
                        var u = 1 - t;
                        points.Add(u * u * x + 2 * u * t * x1 + t * t * x2);
                        points.Add(u * u * y + 2 * u * t * y1 + t * t * y2);
                    }
                    x = x2; y = y2;
                    break;
                }
                case GlyphOutline.Cubic:
                {
                    float x1 = coords[c], y1 = coords[c + 1], x2 = coords[c + 2], y2 = coords[c + 3], x3 = coords[c + 4], y3 = coords[c + 5];
                    c += 6;
                    var d1 = MathF.Sqrt(Sq(x - 2 * x1 + x2) + Sq(y - 2 * y1 + y2));
                    var d2 = MathF.Sqrt(Sq(x1 - 2 * x2 + x3) + Sq(y1 - 2 * y2 + y3));
                    var n = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(0.75f * MathF.Max(d1, d2) / tolerance)), 1, 64);
                    for (var i = 1; i <= n; i++)
                    {
                        var t = i / (float)n;
                        var u = 1 - t;
                        float b0 = u * u * u, b1 = 3 * u * u * t, b2 = 3 * u * t * t, b3 = t * t * t;
                        points.Add(b0 * x + b1 * x1 + b2 * x2 + b3 * x3);
                        points.Add(b0 * y + b1 * y1 + b2 * y2 + b3 * y3);
                    }
                    x = x3; y = y3;
                    break;
                }
            }
        }
        if (points.Count / 2 > start)
            ends.Add(points.Count / 2);
        return new FlatOutline([.. points], [.. ends]);

        static float Sq(float v) => v * v;
    }
}

/// <summary>
/// The glyph outlines of one <see cref="FontFace"/>, read from 'glyf' or 'CFF ' on first use and kept for the life of
/// the face. Thread-safe: a slot is only ever written with an equal value.
/// </summary>
internal sealed class GlyphOutlineCache
{
    private static readonly ConditionalWeakTable<FontFace, GlyphOutlineCache> s_caches = new();

    private readonly GlyphOutline?[] _outlines;
    private readonly CffOutlineReader? _cff;
    private const long MaxKept = 50_000_000;
    private long _kept;

    private GlyphOutlineCache(FontFace face)
    {
        Face = face;
        _outlines = new GlyphOutline?[face.NumGlyphs];
        if (face.IsCff && face.TryTable("CFF ", out _))
            _cff = CffOutlineReader.TryCreate(face);
    }

    public FontFace Face { get; }

    public static GlyphOutlineCache For(FontFace face) => s_caches.GetValue(face, static f => new GlyphOutlineCache(f));

    /// <summary>The outline of a glyph; empty for a glyph without one (space), outside the font or unreadable.</summary>
    public GlyphOutline Get(ushort glyphId)
    {
        if (glyphId >= _outlines.Length)
            return GlyphOutline.Empty;
        return _outlines[glyphId] ?? Load(glyphId);
    }

    private GlyphOutline Load(ushort glyphId)
    {
        GlyphOutline outline;
        try
        {
            var builder = new OutlineBuilder();
            if (Face.IsCff)
                _cff?.Read(glyphId, builder);
            else
                TrueTypeOutlineReader.Read(Face, glyphId, builder);
            outline = builder.Build(Face.UnitsPerEm);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or FontFormatException or InvalidOperationException)
        {
            outline = GlyphOutline.Empty; // a damaged glyph is left blank, like a viewer would
        }
        // Kept for the next time, but not without end: thousands of huge glyphs would fill the memory.
        if (Interlocked.Add(ref _kept, outline.Coords.Length) <= MaxKept)
            _outlines[glyphId] = outline;
        return outline;
    }
}

/// <summary>Collects the contours of a glyph; an open contour is closed when the next one starts.</summary>
internal sealed class OutlineBuilder
{
    /// <summary>
    /// The most components and lines of one glyph. A simple glyph has at most 65,536 points, but components that
    /// consist of components can multiply them without end.
    /// </summary>
    private const int MaxComponents = 10_000, MaxVerbs = 200_000;

    private readonly List<byte> _verbs = [];
    private readonly List<float> _coords = [];
    private int _components;
    private bool _open;

    /// <summary>Called for every part a glyph is put together from; the glyph is damaged when there are too many.</summary>
    public void CountComponent()
    {
        if (++_components > MaxComponents || _verbs.Count > MaxVerbs)
            throw new FontFormatException("The outline of a glyph has too many components.");
    }

    public void MoveTo(float x, float y)
    {
        ClosePath();
        _verbs.Add(GlyphOutline.Move);
        _coords.Add(x); _coords.Add(y);
        _open = true;
    }

    public void LineTo(float x, float y)
    {
        _verbs.Add(GlyphOutline.Line);
        _coords.Add(x); _coords.Add(y);
    }

    public void QuadTo(float x1, float y1, float x2, float y2)
    {
        _verbs.Add(GlyphOutline.Quad);
        _coords.Add(x1); _coords.Add(y1); _coords.Add(x2); _coords.Add(y2);
    }

    public void CubicTo(float x1, float y1, float x2, float y2, float x3, float y3)
    {
        _verbs.Add(GlyphOutline.Cubic);
        _coords.Add(x1); _coords.Add(y1); _coords.Add(x2); _coords.Add(y2); _coords.Add(x3); _coords.Add(y3);
    }

    public void ClosePath()
    {
        if (_open)
        {
            _verbs.Add(GlyphOutline.Close);
            _open = false;
        }
    }

    public bool IsOpen => _open;

    public GlyphOutline Build(int unitsPerEm)
    {
        ClosePath();
        return _verbs.Count == 0 ? GlyphOutline.Empty : new GlyphOutline([.. _verbs], [.. _coords], unitsPerEm);
    }
}

/// <summary>Reads TrueType outlines ('glyf'): simple glyphs and composites (nested, scaled and moved components).</summary>
internal static class TrueTypeOutlineReader
{
    private const int MaxDepth = 8;

    public static void Read(FontFace face, ushort glyphId, OutlineBuilder builder) =>
        Read(face, glyphId, builder, 1, 0, 0, 1, 0, 0, 0);

    private static void Read(FontFace face, ushort glyphId, OutlineBuilder builder, float a, float b, float c, float d, float e, float f, int depth)
    {
        builder.CountComponent();
        var data = face.GlyphData(glyphId);
        if (data.Length < 10)
            return;
        var contours = FontFace.ReadS16(data, 0);
        if (contours >= 0)
            Simple(data, contours, builder, a, b, c, d, e, f);
        else if (depth < MaxDepth)
            Composite(face, data, builder, a, b, c, d, e, f, depth);
    }

    private static void Simple(ReadOnlySpan<byte> data, int contours, OutlineBuilder builder, float a, float b, float c, float d, float e, float f)
    {
        if (contours == 0)
            return;
        var p = 10;
        var endPoints = data.Slice(p, contours * 2);
        p += contours * 2;
        var pointCount = FontFace.ReadU16(endPoints, (contours - 1) * 2) + 1;
        var instructionLength = FontFace.ReadU16(data, p);
        p += 2 + instructionLength;

        var flags = pointCount <= 512 ? stackalloc byte[pointCount] : new byte[pointCount];
        for (var i = 0; i < pointCount;)
        {
            var flag = data[p++];
            flags[i++] = flag;
            if ((flag & 8) != 0)
            {
                var repeat = data[p++];
                while (repeat-- > 0 && i < pointCount)
                    flags[i++] = flag;
            }
        }

        var xs = pointCount <= 512 ? stackalloc short[pointCount] : new short[pointCount];
        var ys = pointCount <= 512 ? stackalloc short[pointCount] : new short[pointCount];
        var value = 0;
        for (var i = 0; i < pointCount; i++)
        {
            var flag = flags[i];
            if ((flag & 2) != 0)
            {
                var delta = data[p++];
                value += (flag & 16) != 0 ? delta : -delta;
            }
            else if ((flag & 16) == 0)
            {
                value += FontFace.ReadS16(data, p);
                p += 2;
            }
            xs[i] = (short)value;
        }
        value = 0;
        for (var i = 0; i < pointCount; i++)
        {
            var flag = flags[i];
            if ((flag & 4) != 0)
            {
                var delta = data[p++];
                value += (flag & 32) != 0 ? delta : -delta;
            }
            else if ((flag & 32) == 0)
            {
                value += FontFace.ReadS16(data, p);
                p += 2;
            }
            ys[i] = (short)value;
        }

        var start = 0;
        for (var contour = 0; contour < contours; contour++)
        {
            var end = FontFace.ReadU16(endPoints, contour * 2);
            if (end >= pointCount || end < start)
                break;
            Contour(flags, xs, ys, start, end, builder, a, b, c, d, e, f);
            start = end + 1;
        }
    }

    private static void Contour(ReadOnlySpan<byte> flags, ReadOnlySpan<short> xs, ReadOnlySpan<short> ys, int s, int e,
        OutlineBuilder builder, float ma, float mb, float mc, float md, float me, float mf)
    {
        var n = e - s + 1;
        if (n < 2)
            return;

        float X(float x, float y) => ma * x + mc * y + me;
        float Y(float x, float y) => mb * x + md * y + mf;

        // The contour starts at an on-curve point: the first one, else the last one, else between the two.
        float startX, startY;
        int from, count;
        if ((flags[s] & 1) != 0)
        {
            (startX, startY, from, count) = (xs[s], ys[s], s + 1, n - 1);
        }
        else if ((flags[e] & 1) != 0)
        {
            (startX, startY, from, count) = (xs[e], ys[e], s, n - 1);
        }
        else
        {
            (startX, startY, from, count) = ((xs[s] + xs[e]) * 0.5f, (ys[s] + ys[e]) * 0.5f, s, n);
        }

        builder.MoveTo(X(startX, startY), Y(startX, startY));
        var hasControl = false;
        float cx = 0, cy = 0;
        for (var i = 0; i < count; i++)
        {
            var k = from + i;
            float x = xs[k], y = ys[k];
            if ((flags[k] & 1) != 0)
            {
                if (hasControl)
                    builder.QuadTo(X(cx, cy), Y(cx, cy), X(x, y), Y(x, y));
                else
                    builder.LineTo(X(x, y), Y(x, y));
                hasControl = false;
            }
            else
            {
                if (hasControl)
                {
                    float mx = (cx + x) * 0.5f, my = (cy + y) * 0.5f;
                    builder.QuadTo(X(cx, cy), Y(cx, cy), X(mx, my), Y(mx, my));
                }
                (cx, cy) = (x, y);
                hasControl = true;
            }
        }
        if (hasControl)
            builder.QuadTo(X(cx, cy), Y(cx, cy), X(startX, startY), Y(startX, startY));
        builder.ClosePath();
    }

    private static void Composite(FontFace face, ReadOnlySpan<byte> data, OutlineBuilder builder,
        float pa, float pb, float pc, float pd, float pe, float pf, int depth)
    {
        var p = 10;
        while (p + 4 <= data.Length)
        {
            var flags = FontFace.ReadU16(data, p);
            var glyph = FontFace.ReadU16(data, p + 2);
            p += 4;
            float dx = 0, dy = 0;
            if ((flags & 0x0001) != 0) // ARG_1_AND_2_ARE_WORDS
            {
                if ((flags & 0x0002) != 0)
                {
                    dx = FontFace.ReadS16(data, p);
                    dy = FontFace.ReadS16(data, p + 2);
                }
                p += 4;
            }
            else
            {
                if ((flags & 0x0002) != 0)
                {
                    dx = (sbyte)data[p];
                    dy = (sbyte)data[p + 1];
                }
                p += 2;
            }

            float a = 1, b = 0, c = 0, d = 1;
            if ((flags & 0x0008) != 0) // WE_HAVE_A_SCALE
            {
                a = d = FontFace.ReadS16(data, p) / 16384f;
                p += 2;
            }
            else if ((flags & 0x0040) != 0) // WE_HAVE_AN_X_AND_Y_SCALE
            {
                a = FontFace.ReadS16(data, p) / 16384f;
                d = FontFace.ReadS16(data, p + 2) / 16384f;
                p += 4;
            }
            else if ((flags & 0x0080) != 0) // WE_HAVE_A_TWO_BY_TWO
            {
                a = FontFace.ReadS16(data, p) / 16384f;
                b = FontFace.ReadS16(data, p + 2) / 16384f;
                c = FontFace.ReadS16(data, p + 4) / 16384f;
                d = FontFace.ReadS16(data, p + 6) / 16384f;
                p += 8;
            }

            // Component first, then the parent's transformation.
            Read(face, glyph, builder,
                pa * a + pc * b, pb * a + pd * b,
                pa * c + pc * d, pb * c + pd * d,
                pa * dx + pc * dy + pe, pb * dx + pd * dy + pf,
                depth + 1);

            if ((flags & 0x0020) == 0) // MORE_COMPONENTS
                break;
        }
    }
}
