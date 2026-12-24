using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BlitzPdf.Fonts;

namespace BlitzPdf.Rendering;

/// <summary>
/// An anti-aliased software rasterizer into premultiplied RGBA (one <see cref="uint"/> per pixel, red in the low byte).
/// </summary>
/// <remarks>
/// <para>
/// Coverage is exact area coverage, accumulated per scanline: every edge adds its signed area to the pixels it
/// crosses and the running sum along the row is the winding-weighted coverage (the method of font-rs and
/// stb_truetype, here with an active edge list so that only one row of accumulators exists and only the touched part
/// of a row is visited). Nonzero and even-odd rules are both a function of that sum.
/// </para>
/// <para>
/// A rectangular clip costs nothing: edges are cut at its sides while they are added, which is exact also for
/// fractional sides. Any other clip is an 8-bit coverage mask over its bounding box. Strokes become outlines
/// (<see cref="Stroker"/>); gradients and images are filled through the same coverage, one row of source pixels at a time.
/// </para>
/// </remarks>
internal sealed class RasterCanvas : RenderBackend, IDisposable
{
    private const float FlattenTolerance = 0.1f; // pixels

    private readonly int _width;
    private readonly int _height;
    private uint[] _pixels;

    // ---- Clip ----------------------------------------------------------------------------------------
    private struct ClipState
    {
        public float X0, Y0, X1, Y1;
        public byte[]? Mask;
        public int MaskX, MaskY, MaskWidth, MaskHeight;
        public bool OwnsMask;
    }

    private ClipState _clip;
    private ClipState[] _clipStack = new ClipState[16];
    private int _clipDepth;

    // ---- Edges ---------------------------------------------------------------------------------------
    private struct Edge
    {
        public float X0, Y0, Y1, DxDy, Direction;
    }

    private Edge[] _edges = new Edge[256];
    private int _edgeCount;
    private float _minX, _minY, _maxX, _maxY;
    private int[] _rowStart = new int[256];
    private int[] _order = new int[256];
    private int[] _active = new int[256];
    private readonly float[] _accumulator;
    private readonly byte[] _coverage;
    private readonly byte[] _coverageCopy;
    private readonly uint[] _source;

    // ---- Paint ---------------------------------------------------------------------------------------
    private enum Paint { Solid, Shading, Image, Mask }

    private Paint _paint;
    private uint _color;
    private bool _opaque;
    private int _paintAlpha = 255;

    private byte[]? _maskTarget;
    private int _maskTargetX, _maskTargetY, _maskTargetWidth;

    private CapturedShading? _shading;
    private uint[] _shadingLut = [];
    private Affine _toShading;

    private DecodedImage? _image;
    private Affine _toImage;

    private readonly Stroker _stroker = new();
    private readonly PathData _outline = new();

    // Glyph coverage shared by everything drawn for one export (null = every glyph is rasterized where it stands).
    private readonly GlyphMaskCache? _masks;
    private GlyphMaskCache.SizedFont? _lastSized;
    private float[] _glyphPoints = new float[512];

    private readonly bool _ownsPixels;

    /// <summary>A canvas of its own, cleared to white or to transparent.</summary>
    public RasterCanvas(int width, int height, bool transparent)
        : this(width, height, transparent, clear: true, masks: null)
    {
    }

    /// <param name="clear">False when bands (<see cref="Band"/>) will clear their own rows.</param>
    /// <param name="masks">Glyph coverage shared with other canvases of the same export (other pages, other bands).</param>
    public RasterCanvas(int width, int height, bool transparent, bool clear, GlyphMaskCache? masks)
    {
        _masks = masks;
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        _width = width;
        _height = height;
        _ownsPixels = true;
        _pixels = ArrayPool<uint>.Shared.Rent(checked(width * height));
        if (clear)
            _pixels.AsSpan(0, width * height).Fill(transparent ? 0u : 0xFFFFFFFFu);
        _accumulator = new float[width + 4];
        _coverage = new byte[width + 4];
        _coverageCopy = new byte[width + 4];
        _source = new uint[width + 4];
        _clip = new ClipState { X1 = width, Y1 = height };
    }

    private RasterCanvas(RasterCanvas owner, int top, int bottom, bool transparent)
    {
        _width = owner._width;
        _height = owner._height;
        _pixels = owner._pixels;
        _masks = owner._masks;
        _pixels.AsSpan(top * _width, (bottom - top) * _width).Fill(transparent ? 0u : 0xFFFFFFFFu);
        _accumulator = new float[_width + 4];
        _coverage = new byte[_width + 4];
        _coverageCopy = new byte[_width + 4];
        _source = new uint[_width + 4];
        _clip = new ClipState { X1 = _width, Y0 = top, Y1 = bottom };
    }

    /// <summary>
    /// A canvas that draws only the rows from <paramref name="top"/> to <paramref name="bottom"/> of this one's
    /// pixels (and clears them first). Bands that do not overlap can be drawn on different threads, each from the
    /// same content: what falls outside a band is cut away like by a clip.
    /// </summary>
    public RasterCanvas Band(int top, int bottom, bool transparent) => new(this, top, bottom, transparent);

    public int Width => _width;

    public int Height => _height;

    /// <summary>The pixels, premultiplied, rows from the top.</summary>
    public ReadOnlySpan<uint> PixelSpan => _pixels.AsSpan(0, _width * _height);

    /// <summary>
    /// Copies the pixels as RGBA bytes without premultiplication (what image encoders expect).
    /// </summary>
    public void CopyRgba(Span<byte> destination)
    {
        var source = PixelSpan;
        var target = MemoryMarshal.Cast<byte, uint>(destination);
        if (!BitConverter.IsLittleEndian)
        {
            for (var i = 0; i < source.Length; i++)
            {
                var p = Unpremultiply(source[i]);
                destination[i * 4] = (byte)p;
                destination[i * 4 + 1] = (byte)(p >> 8);
                destination[i * 4 + 2] = (byte)(p >> 16);
                destination[i * 4 + 3] = (byte)(p >> 24);
            }
            return;
        }
        for (var i = 0; i < source.Length; i++)
        {
            var p = source[i];
            target[i] = p >= 0xFF000000u ? p : Unpremultiply(p);
        }
    }

    private static uint Unpremultiply(uint p)
    {
        var a = p >> 24;
        if (a == 0)
            return 0;
        if (a == 255)
            return p;
        var r = Math.Min(255, ((p & 0xFF) * 255 + a / 2) / a);
        var g = Math.Min(255, ((p >> 8 & 0xFF) * 255 + a / 2) / a);
        var b = Math.Min(255, ((p >> 16 & 0xFF) * 255 + a / 2) / a);
        return r | g << 8 | b << 16 | a << 24;
    }

    public void Dispose()
    {
        while (_clipDepth > 0)
            Restore();
        ReleaseMask(ref _clip);
        if (_ownsPixels && _pixels.Length > 0)
            ArrayPool<uint>.Shared.Return(_pixels);
        _pixels = [];
    }

    // ---- State ---------------------------------------------------------------------------------------

    public override void Save()
    {
        if (_clipDepth == _clipStack.Length)
            Array.Resize(ref _clipStack, _clipDepth * 2);
        _clipStack[_clipDepth++] = _clip;
        _clip.OwnsMask = false;
    }

    public override void Restore()
    {
        if (_clipDepth == 0)
            return;
        ReleaseMask(ref _clip);
        _clip = _clipStack[--_clipDepth];
    }

    private static void ReleaseMask(ref ClipState clip)
    {
        if (clip.OwnsMask && clip.Mask is { } mask)
            ArrayPool<byte>.Shared.Return(mask);
        clip.Mask = null;
        clip.OwnsMask = false;
    }

    private bool ClipIsEmpty => !(_clip.X1 > _clip.X0 && _clip.Y1 > _clip.Y0);

    public override void Clip(PathData path, in Affine transform, bool evenOdd)
    {
        if (ClipIsEmpty)
            return;
        if (path.IsRectangle && transform.KeepsRectangles)
        {
            var (x0, y0, x1, y1) = DeviceRectangle(path, transform);
            _clip.X0 = MathF.Max(_clip.X0, x0);
            _clip.Y0 = MathF.Max(_clip.Y0, y0);
            _clip.X1 = MathF.Min(_clip.X1, x1);
            _clip.Y1 = MathF.Min(_clip.Y1, y1);
            return;
        }

        // Any other shape: its coverage (times the mask so far) becomes the new mask.
        BeginEdges();
        AddPath(path, transform);
        if (_edgeCount == 0)
        {
            _clip.X1 = _clip.X0;
            return;
        }
        var bx0 = Math.Max(0, (int)MathF.Floor(_minX));
        var by0 = Math.Max(0, (int)MathF.Floor(_minY));
        var bx1 = Math.Min(_width, (int)MathF.Ceiling(_maxX));
        var by1 = Math.Min(_height, (int)MathF.Ceiling(_maxY));
        if (bx1 <= bx0 || by1 <= by0)
        {
            _clip.X1 = _clip.X0;
            return;
        }
        int bw = bx1 - bx0, bh = by1 - by0;
        var mask = ArrayPool<byte>.Shared.Rent(bw * bh);
        mask.AsSpan(0, bw * bh).Clear();
        _paint = Paint.Mask;
        (_maskTarget, _maskTargetX, _maskTargetY, _maskTargetWidth) = (mask, bx0, by0, bw);
        Rasterize(evenOdd);
        _maskTarget = null;

        ReleaseMask(ref _clip);
        _clip.Mask = mask;
        _clip.OwnsMask = true;
        (_clip.MaskX, _clip.MaskY, _clip.MaskWidth, _clip.MaskHeight) = (bx0, by0, bw, bh);
        _clip.X0 = MathF.Max(_clip.X0, bx0);
        _clip.Y0 = MathF.Max(_clip.Y0, by0);
        _clip.X1 = MathF.Min(_clip.X1, bx1);
        _clip.Y1 = MathF.Min(_clip.Y1, by1);
    }

    private static (float X0, float Y0, float X1, float Y1) DeviceRectangle(PathData path, in Affine m)
    {
        var (x, y, w, h) = path.RectangleBounds;
        double ax = m.X(x, y), ay = m.Y(x, y), bx = m.X(x + w, y + h), by = m.Y(x + w, y + h);
        return ((float)Math.Min(ax, bx), (float)Math.Min(ay, by), (float)Math.Max(ax, bx), (float)Math.Max(ay, by));
    }

    // ---- Drawing -------------------------------------------------------------------------------------

    private bool SetSolid(Color color, double alpha)
    {
        var a = (int)(Math.Clamp(alpha, 0, 1) * 255 + 0.5);
        if (a == 0 || ClipIsEmpty)
            return false;
        _paint = Paint.Solid;
        _color = Pixels.Premultiply(color.R, color.G, color.B, a);
        _opaque = a == 255;
        return true;
    }

    public override void Fill(PathData path, in Affine transform, bool evenOdd, Color color, double alpha)
    {
        if (!SetSolid(color, alpha))
            return;
        if (path.IsRectangle && transform.KeepsRectangles)
        {
            var (x0, y0, x1, y1) = DeviceRectangle(path, transform);
            FillRectangle(x0, y0, x1, y1);
            return;
        }
        BeginEdges();
        AddPath(path, transform);
        Rasterize(evenOdd);
    }

    public override void Stroke(PathData path, in Affine transform, in StrokeStyle style, Color color, double alpha)
    {
        if (!SetSolid(color, alpha))
            return;
        var scale = transform.MeanScale;
        if (!(scale > 0))
            return;
        var width = style.Width > 0 ? style.Width : 1 / scale; // zero = the thinnest line the device draws

        // A straight horizontal or vertical line (rules, table borders) is a rectangle.
        var verbs = path.Verbs;
        if (verbs.Length == 2 && verbs[1] == PathData.Line && style.Cap != 1 && style.Dash is not { Length: > 0 } && transform.KeepsRectangles)
        {
            var c = path.Coords;
            double x0 = c[0], y0 = c[1], x1 = c[2], y1 = c[3];
            if (x0 == x1 || y0 == y1)
            {
                var half = width / 2;
                var along = style.Cap == 2 ? half : 0;
                if (x0 == x1 && y0 == y1)
                {
                    if (along == 0)
                        return;
                    (x0, x1) = (x0 - half, x0 + half);
                    (y0, y1) = (y0 - half, y0 + half);
                }
                else if (y0 == y1)
                {
                    (x0, x1) = (Math.Min(x0, x1) - along, Math.Max(x0, x1) + along);
                    (y0, y1) = (y0 - half, y0 + half);
                }
                else
                {
                    (y0, y1) = (Math.Min(y0, y1) - along, Math.Max(y0, y1) + along);
                    (x0, x1) = (x0 - half, x0 + half);
                }
                double ax = transform.X(x0, y0), ay = transform.Y(x0, y0), bx = transform.X(x1, y1), by = transform.Y(x1, y1);
                FillRectangle((float)Math.Min(ax, bx), (float)Math.Min(ay, by), (float)Math.Max(ax, bx), (float)Math.Max(ay, by));
                return;
            }
        }

        var adjusted = style;
        adjusted.Width = width;
        _outline.Clear();
        _stroker.Stroke(path, adjusted, FlattenTolerance / scale, _outline);
        if (_outline.IsEmpty)
            return;
        BeginEdges();
        AddPath(_outline, transform);
        Rasterize(evenOdd: false);
    }

    public override void DrawGlyphs(GlyphOutlineCache font, double fontSize, in Affine textTransform,
        ReadOnlySpan<ushort> glyphs, ReadOnlySpan<double> offsets, Color color, double alpha)
    {
        if (!SetSolid(color, alpha))
            return;
        var face = font.Face;
        var unit = fontSize / face.UnitsPerEm;
        float a = (float)(unit * textTransform.A), b = (float)(unit * textTransform.B),
            c = (float)(unit * textTransform.C), d = (float)(unit * textTransform.D);
        var pixelsPerEm = fontSize * textTransform.MeanScale;
        if (!(pixelsPerEm > 0))
            return;

        // The font's bounding box around the glyph origin, in pixels: glyphs wholly outside the clip are skipped.
        var box = face.BoundingBox;
        float bx0 = float.MaxValue, by0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue;
        for (var corner = 0; corner < 4; corner++)
        {
            float ux = (corner & 1) == 0 ? box.XMin : box.XMax, uy = (corner & 2) == 0 ? box.YMin : box.YMax;
            float px = a * ux + c * uy, py = b * ux + d * uy;
            bx0 = MathF.Min(bx0, px); bx1 = MathF.Max(bx1, px);
            by0 = MathF.Min(by0, py); by1 = MathF.Max(by1, py);
        }
        var boxKnown = box.XMax > box.XMin && box.YMax > box.YMin;

        // Text of ordinary size is drawn from cached coverage: one mask per glyph and quarter-pixel position.
        var sized = _masks is not null && pixelsPerEm <= GlyphMaskCache.MaxPixelsPerEm ? Sized(font, a, b, c, d) : null;

        for (var i = 0; i < glyphs.Length; i++)
        {
            var e = (float)(offsets[i] * textTransform.A + textTransform.E);
            var f = (float)(offsets[i] * textTransform.B + textTransform.F);
            if (boxKnown && (e + bx1 < _clip.X0 - 2 || e + bx0 > _clip.X1 + 2 || f + by1 < _clip.Y0 - 2 || f + by0 > _clip.Y1 + 2))
                continue;
            var glyph = glyphs[i];
            if (sized is not null)
            {
                // The origin snaps to quarter pixels, also for a glyph that is then drawn without the cache
                // (cut by a clip or a band), so that a glyph looks the same either way.
                var qx = MathF.Floor(e * 4f + 0.5f);
                var qy = MathF.Floor(f * 4f + 0.5f);
                var ix = (int)MathF.Floor(qx * 0.25f);
                var iy = (int)MathF.Floor(qy * 0.25f);
                var phase = ((int)qx - ix * 4) | ((int)qy - iy * 4) << 2;
                e = qx * 0.25f;
                f = qy * 0.25f;
                var mask = sized.Get(glyph, phase) ?? BuildMask(sized, font, glyph, phase, pixelsPerEm, a, b, c, d);
                if (mask is not null && (mask.Width == 0 || Blit(mask, ix, iy)))
                    continue;
            }
            var outline = font.Get(glyph);
            if (outline.IsEmpty)
                continue;
            var flat = outline.Flatten(pixelsPerEm);
            var points = flat.Points;
            BeginEdges();
            var start = 0;
            foreach (var end in flat.ContourEnds)
            {
                if (end - start >= 2)
                {
                    float lastX = points[(end - 1) * 2], lastY = points[(end - 1) * 2 + 1];
                    float px = a * lastX + c * lastY + e, py = b * lastX + d * lastY + f;
                    for (var k = start; k < end; k++)
                    {
                        float ux = points[k * 2], uy = points[k * 2 + 1];
                        float qx = a * ux + c * uy + e, qy = b * ux + d * uy + f;
                        AddLine(px, py, qx, qy);
                        (px, py) = (qx, qy);
                    }
                }
                start = end;
            }
            Rasterize(evenOdd: false);
        }
    }

    private GlyphMaskCache.SizedFont Sized(GlyphOutlineCache font, float a, float b, float c, float d)
    {
        var last = _lastSized;
        if (last is not null && last.Matches(font, a, b, c, d))
            return last;
        return _lastSized = _masks!.Get(font, a, b, c, d);
    }

    /// <summary>
    /// Rasterizes a glyph at one of the 16 quarter-pixel positions into a mask of its own (through the same scan
    /// conversion, in a corner of this canvas's coordinate space). Null when the glyph is larger than the canvas.
    /// </summary>
    private GlyphMask? BuildMask(GlyphMaskCache.SizedFont sized, GlyphOutlineCache font, ushort glyph, int phase, double pixelsPerEm,
        float a, float b, float c, float d)
    {
        var outline = font.Get(glyph);
        if (outline.IsEmpty)
            return sized.Set(glyph, phase, GlyphMask.Empty);
        var flat = outline.Flatten(pixelsPerEm);
        var source = flat.Points;
        if (_glyphPoints.Length < source.Length)
            _glyphPoints = new float[source.Length];
        var points = _glyphPoints;
        float e = (phase & 3) * 0.25f, f = (phase >> 2) * 0.25f;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (var k = 0; k < source.Length; k += 2)
        {
            float x = a * source[k] + c * source[k + 1] + e, y = b * source[k] + d * source[k + 1] + f;
            points[k] = x;
            points[k + 1] = y;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        var left = (int)MathF.Floor(minX);
        var top = (int)MathF.Floor(minY);
        var width = (int)MathF.Ceiling(maxX) - left;
        var height = (int)MathF.Ceiling(maxY) - top;
        if (width <= 0 || height <= 0)
            return sized.Set(glyph, phase, GlyphMask.Empty);
        if (width > _width || height > _height)
            return null;

        var data = new byte[width * height];
        var (savedClip, savedPaint) = (_clip, _paint);
        _clip = new ClipState { X1 = width, Y1 = height };
        _paint = Paint.Mask;
        (_maskTarget, _maskTargetX, _maskTargetY, _maskTargetWidth) = (data, 0, 0, width);
        BeginEdges();
        var start = 0;
        foreach (var end in flat.ContourEnds)
        {
            if (end - start >= 2)
            {
                float px = points[(end - 1) * 2] - left, py = points[(end - 1) * 2 + 1] - top;
                for (var k = start; k < end; k++)
                {
                    float qx = points[k * 2] - left, qy = points[k * 2 + 1] - top;
                    AddLine(px, py, qx, qy);
                    (px, py) = (qx, qy);
                }
            }
            start = end;
        }
        Rasterize(evenOdd: false);
        _maskTarget = null;
        (_clip, _paint) = (savedClip, savedPaint);
        return sized.Set(glyph, phase, new GlyphMask(data, width, height, left, top));
    }

    /// <summary>
    /// Paints the part of a glyph mask that is inside the clip, with the glyph origin at a whole pixel. False when
    /// the clip cuts the glyph in the middle of a pixel (the caller then draws the outline).
    /// </summary>
    private bool Blit(GlyphMask mask, int originX, int originY)
    {
        int x = originX + mask.Left, y = originY + mask.Top, w = mask.Width;
        int x0 = x, x1 = x + w, y0 = y, y1 = y + mask.Height;
        // Only whole pixels can be cut off; the sides of a band always are whole.
        if (x0 < _clip.X0)
        {
            x0 = (int)MathF.Ceiling(_clip.X0);
            if (x0 != _clip.X0)
                return false;
        }
        if (x1 > _clip.X1)
        {
            x1 = (int)MathF.Floor(_clip.X1);
            if (x1 != _clip.X1)
                return false;
        }
        if (y0 < _clip.Y0)
        {
            y0 = (int)MathF.Ceiling(_clip.Y0);
            if (y0 != _clip.Y0)
                return false;
        }
        if (y1 > _clip.Y1)
        {
            y1 = (int)MathF.Floor(_clip.Y1);
            if (y1 != _clip.Y1)
                return false;
        }
        if (x0 >= x1 || y0 >= y1)
            return true;
        var data = mask.Data;
        var count = x1 - x0;
        if (_clip.Mask is null)
        {
            var color = _color;
            var opaque = _opaque;
            for (var row = y0; row < y1; row++)
                BlendSolid(_pixels.AsSpan(row * _width + x0, count), data.AsSpan((row - y) * w + x0 - x, count), color, opaque);
            return true;
        }
        var copy = _coverageCopy.AsSpan(0, count);
        for (var row = y0; row < y1; row++)
        {
            data.AsSpan((row - y) * w + x0 - x, count).CopyTo(copy);
            EmitRow(row, x0, copy);
        }
        return true;
    }

    public override void DrawImage(CapturedImage image, in Affine transform, double alpha)
    {
        if (ClipIsEmpty || !transform.TryInvert(out var inverse))
            return;
        var a = (int)(Math.Clamp(alpha, 0, 1) * 255 + 0.5);
        if (a == 0)
            return;
        var decoded = image.Decode();

        // Drawn much smaller than it is: start from a halved copy, so that every source pixel still counts.
        var ratio = Math.Sqrt((double)decoded.Width * decoded.Height / Math.Abs(transform.Determinant));
        while (ratio > 2 && (decoded.Width > 1 || decoded.Height > 1))
        {
            decoded = decoded.Half;
            ratio /= 2;
        }

        // Pixels → unit square → image pixels (the image's top row is at y = 1).
        _toImage = inverse.Then(new Affine(decoded.Width, 0, 0, -decoded.Height, 0, decoded.Height));
        _image = decoded;
        _paint = Paint.Image;
        _paintAlpha = a;

        if (transform.KeepsRectangles)
        {
            double ax = transform.X(0, 0), ay = transform.Y(0, 0), bx = transform.X(1, 1), by = transform.Y(1, 1);
            FillRectangle((float)Math.Min(ax, bx), (float)Math.Min(ay, by), (float)Math.Max(ax, bx), (float)Math.Max(ay, by));
        }
        else
        {
            BeginEdges();
            float x0 = (float)transform.X(0, 0), y0 = (float)transform.Y(0, 0), x1 = (float)transform.X(1, 0), y1 = (float)transform.Y(1, 0);
            float x2 = (float)transform.X(1, 1), y2 = (float)transform.Y(1, 1), x3 = (float)transform.X(0, 1), y3 = (float)transform.Y(0, 1);
            AddLine(x0, y0, x1, y1);
            AddLine(x1, y1, x2, y2);
            AddLine(x2, y2, x3, y3);
            AddLine(x3, y3, x0, y0);
            Rasterize(evenOdd: false);
        }
        _image = null;
    }

    public override void PaintShading(CapturedShading shading, in Affine transform, double alpha)
    {
        if (ClipIsEmpty || alpha <= 0 || !transform.TryInvert(out var inverse))
            return;
        _toShading = inverse;
        _shading = shading;
        _shadingLut = shading.Lut(Math.Clamp(alpha, 0, 1));
        _paint = Paint.Shading;
        FillRectangle(_clip.X0, _clip.Y0, _clip.X1, _clip.Y1);
        _shading = null;
    }

    // ---- Rectangles (no edges needed) ----------------------------------------------------------------

    private void FillRectangle(float x0, float y0, float x1, float y1)
    {
        x0 = MathF.Max(x0, _clip.X0);
        y0 = MathF.Max(y0, _clip.Y0);
        x1 = MathF.Min(x1, _clip.X1);
        y1 = MathF.Min(y1, _clip.Y1);
        if (!(x1 > x0 && y1 > y0))
            return;

        var ix0 = (int)x0;
        var ix1 = Math.Min(_width, (int)MathF.Ceiling(x1));
        var iy0 = (int)y0;
        var iy1 = Math.Min(_height, (int)MathF.Ceiling(y1));
        var n = ix1 - ix0;
        if (n <= 0 || iy1 <= iy0)
            return;

        // Coverage of one full-height row: partial at the two ends, whole between.
        var row = _coverage.AsSpan(0, n);
        row.Fill(255);
        row[0] = ToByte(MathF.Min(x1, ix0 + 1) - x0);
        if (n > 1)
            row[n - 1] = ToByte(x1 - (ix1 - 1));

        var direct = _paint == Paint.Solid && _clip.Mask is null;
        var copy = _coverageCopy.AsSpan(0, n);
        for (var y = iy0; y < iy1; y++)
        {
            var cy = MathF.Min(y1, y + 1) - MathF.Max(y0, y);
            if (cy >= 0.999f)
            {
                if (direct)
                {
                    BlendSolid(_pixels.AsSpan(y * _width + ix0, n), row, _color, _opaque);
                    continue;
                }
                row.CopyTo(copy);
            }
            else
            {
                var scale = (uint)(cy * 256 + 0.5f);
                for (var i = 0; i < n; i++)
                    copy[i] = (byte)(row[i] * scale >> 8);
            }
            EmitRow(y, ix0, copy);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ToByte(float coverage) => (byte)(Math.Clamp(coverage, 0f, 1f) * 255f + 0.5f);

    // ---- Edges ---------------------------------------------------------------------------------------

    private void BeginEdges()
    {
        _edgeCount = 0;
        _minX = _minY = float.MaxValue;
        _maxX = _maxY = float.MinValue;
    }

    /// <summary>Adds the path's subpaths as closed polygons in pixels, curves flattened to a tenth of a pixel.</summary>
    private void AddPath(PathData path, in Affine m)
    {
        var coords = path.Coords;
        var c = 0;
        float startX = 0, startY = 0, x = 0, y = 0;
        var open = false;
        foreach (var verb in path.Verbs)
        {
            switch (verb)
            {
                case PathData.Move:
                    if (open)
                        AddLine(x, y, startX, startY);
                    x = startX = (float)m.X(coords[c], coords[c + 1]);
                    y = startY = (float)m.Y(coords[c], coords[c + 1]);
                    c += 2;
                    open = true;
                    break;
                case PathData.Line:
                {
                    var nx = (float)m.X(coords[c], coords[c + 1]);
                    var ny = (float)m.Y(coords[c], coords[c + 1]);
                    c += 2;
                    AddLine(x, y, nx, ny);
                    (x, y) = (nx, ny);
                    break;
                }
                case PathData.Cubic:
                {
                    float x1 = (float)m.X(coords[c], coords[c + 1]), y1 = (float)m.Y(coords[c], coords[c + 1]);
                    float x2 = (float)m.X(coords[c + 2], coords[c + 3]), y2 = (float)m.Y(coords[c + 2], coords[c + 3]);
                    float x3 = (float)m.X(coords[c + 4], coords[c + 5]), y3 = (float)m.Y(coords[c + 4], coords[c + 5]);
                    c += 6;
                    var d1 = MathF.Sqrt(Sq(x - 2 * x1 + x2) + Sq(y - 2 * y1 + y2));
                    var d2 = MathF.Sqrt(Sq(x1 - 2 * x2 + x3) + Sq(y1 - 2 * y2 + y3));
                    var n = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(0.75f * MathF.Max(d1, d2) / FlattenTolerance)), 1, 500);
                    float px = x, py = y;
                    for (var i = 1; i <= n; i++)
                    {
                        var t = i / (float)n;
                        var u = 1 - t;
                        float b0 = u * u * u, b1 = 3 * u * u * t, b2 = 3 * u * t * t, b3 = t * t * t;
                        float qx = b0 * x + b1 * x1 + b2 * x2 + b3 * x3, qy = b0 * y + b1 * y1 + b2 * y2 + b3 * y3;
                        AddLine(px, py, qx, qy);
                        (px, py) = (qx, qy);
                    }
                    (x, y) = (x3, y3);
                    break;
                }
                default: // Close
                    if (open)
                        AddLine(x, y, startX, startY);
                    (x, y) = (startX, startY);
                    break;
            }
        }
        if (open)
            AddLine(x, y, startX, startY);

        static float Sq(float v) => v * v;
    }

    /// <summary>
    /// Adds one edge, cut to the clip rectangle: the parts above and below are dropped, the parts left and right
    /// are moved onto the side (where they still count for the coverage of everything to their right).
    /// </summary>
    private void AddLine(float x0, float y0, float x1, float y1)
    {
        if (y0 == y1 || !(MathF.Abs(x0) < 1e7f && MathF.Abs(x1) < 1e7f && MathF.Abs(y0) < 1e7f && MathF.Abs(y1) < 1e7f))
            return;
        var direction = 1f;
        if (y0 > y1)
        {
            (x0, y0, x1, y1) = (x1, y1, x0, y0);
            direction = -1f;
        }
        float top = _clip.Y0, bottom = _clip.Y1;
        if (y1 <= top || y0 >= bottom)
            return;
        var dxdy = (x1 - x0) / (y1 - y0);
        if (y0 < top)
        {
            x0 += (top - y0) * dxdy;
            y0 = top;
        }
        if (y1 > bottom)
        {
            x1 = x0 + (bottom - y0) * dxdy;
            y1 = bottom;
        }
        if (!(y1 > y0))
            return;

        float left = _clip.X0, right = _clip.X1;
        if (x0 >= left && x0 <= right && x1 >= left && x1 <= right)
        {
            PushEdge(x0, y0, y1, dxdy, direction);
            return;
        }
        if (x0 <= left && x1 <= left)
        {
            PushEdge(left, y0, y1, 0, direction);
            return;
        }
        if (x0 >= right && x1 >= right)
        {
            PushEdge(right, y0, y1, 0, direction);
            return;
        }

        // Crosses one or both sides: up to three pieces in order of y; each is inside or wholly beyond one side.
        Span<float> ys = stackalloc float[4];
        ys[0] = y0;
        var n = 1;
        if ((x0 < left) != (x1 < left))
        {
            var yl = y0 + (left - x0) / dxdy;
            if (yl > y0 && yl < y1)
                ys[n++] = yl;
        }
        if ((x0 > right) != (x1 > right))
        {
            var yr = y0 + (right - x0) / dxdy;
            if (yr > y0 && yr < y1)
                ys[n++] = yr;
        }
        if (n == 3 && ys[1] > ys[2])
            (ys[1], ys[2]) = (ys[2], ys[1]);
        ys[n++] = y1;
        for (var k = 0; k + 1 < n; k++)
        {
            float ya = ys[k], yb = ys[k + 1];
            if (!(yb > ya))
                continue;
            var middle = x0 + ((ya + yb) * 0.5f - y0) * dxdy;
            if (middle < left)
                PushEdge(left, ya, yb, 0, direction);
            else if (middle > right)
                PushEdge(right, ya, yb, 0, direction);
            else
                PushEdge(Math.Clamp(x0 + (ya - y0) * dxdy, left, right), ya, yb, dxdy, direction);
        }
    }

    private void PushEdge(float x0, float y0, float y1, float dxdy, float direction)
    {
        if (!(y1 > y0))
            return;
        if (_edgeCount == _edges.Length)
            Array.Resize(ref _edges, _edgeCount * 2);
        ref var e = ref _edges[_edgeCount++];
        e.X0 = x0;
        e.Y0 = y0;
        e.Y1 = y1;
        e.DxDy = dxdy;
        e.Direction = direction;
        var x1 = x0 + (y1 - y0) * dxdy;
        if (y0 < _minY) _minY = y0;
        if (y1 > _maxY) _maxY = y1;
        var lo = MathF.Min(x0, x1);
        var hi = MathF.Max(x0, x1);
        if (lo < _minX) _minX = lo;
        if (hi > _maxX) _maxX = hi;
    }

    // ---- Scan conversion -----------------------------------------------------------------------------

    private void Rasterize(bool evenOdd)
    {
        var count = _edgeCount;
        if (count == 0)
            return;
        var yStart = Math.Max(0, (int)_minY);
        var yEnd = Math.Min(_height, (int)MathF.Ceiling(_maxY));
        var rows = yEnd - yStart;
        if (rows <= 0)
            return;

        // Edges in order of their first row (a counting sort: rows are few and known).
        if (_rowStart.Length < rows + 2)
            _rowStart = new int[Math.Max(rows + 2, _rowStart.Length * 2)];
        if (_order.Length < count)
        {
            _order = new int[Math.Max(count, _order.Length * 2)];
            _active = new int[_order.Length];
        }
        var rowStart = _rowStart.AsSpan(0, rows + 2);
        rowStart.Clear();
        var edges = _edges.AsSpan(0, count);
        for (var i = 0; i < count; i++)
            rowStart[Math.Clamp((int)edges[i].Y0 - yStart, 0, rows - 1) + 2]++;
        for (var r = 2; r < rowStart.Length; r++)
            rowStart[r] += rowStart[r - 1];
        var order = _order;
        for (var i = 0; i < count; i++)
            order[rowStart[Math.Clamp((int)edges[i].Y0 - yStart, 0, rows - 1) + 1]++] = i;

        var active = _active;
        var activeCount = 0;
        var acc = _accumulator;
        var maxX = (float)_width;
        var widthLimit = _width;
        var coverage = _coverage;

        for (var r = 0; r < rows; r++)
        {
            for (var k = rowStart[r]; k < rowStart[r + 1]; k++)
                active[activeCount++] = order[k];
            if (activeCount == 0)
                continue;

            var y = yStart + r;
            float rowTop = y, rowBottom = y + 1;
            int touchedMin = int.MaxValue, touchedMax = int.MinValue;

            for (var k = activeCount - 1; k >= 0; k--)
            {
                ref var e = ref edges[active[k]];
                var ya = MathF.Max(e.Y0, rowTop);
                var yb = MathF.Min(e.Y1, rowBottom);
                if (e.Y1 <= rowBottom)
                    active[k] = active[--activeCount];
                var d = (yb - ya) * e.Direction;
                if (d == 0)
                    continue;
                var xa = e.X0 + (ya - e.Y0) * e.DxDy;
                var xb = e.X0 + (yb - e.Y0) * e.DxDy;
                if (xa > xb)
                    (xa, xb) = (xb, xa);
                xa = MathF.Min(MathF.Max(xa, 0f), maxX);
                xb = MathF.Min(MathF.Max(xb, 0f), maxX);

                var x0i = (int)xa;
                var x1i = (int)xb;
                if (x1i < xb)
                    x1i++;
                if (x1i <= x0i + 1)
                {
                    // Within one pixel column: a trapezoid.
                    var xmf = 0.5f * (xa + xb) - x0i;
                    acc[x0i] += d - d * xmf;
                    acc[x0i + 1] += d * xmf;
                    if (x0i < touchedMin) touchedMin = x0i;
                    if (x0i + 1 > touchedMax) touchedMax = x0i + 1;
                }
                else
                {
                    var s = 1f / (xb - xa);
                    var x0f = xa - x0i;
                    var x1f = xb - x1i + 1f;
                    var a0 = 0.5f * s * (1f - x0f) * (1f - x0f);
                    var am = 0.5f * s * x1f * x1f;
                    acc[x0i] += d * a0;
                    if (x1i == x0i + 2)
                    {
                        acc[x0i + 1] += d * (1f - a0 - am);
                    }
                    else
                    {
                        var a1 = s * (1.5f - x0f);
                        acc[x0i + 1] += d * (a1 - a0);
                        var ds = d * s;
                        for (var xi = x0i + 2; xi < x1i - 1; xi++)
                            acc[xi] += ds;
                        var a2 = a1 + (x1i - x0i - 3) * s;
                        acc[x1i - 1] += d * (1f - a2 - am);
                    }
                    acc[x1i] += d * am;
                    if (x0i < touchedMin) touchedMin = x0i;
                    if (x1i > touchedMax) touchedMax = x1i;
                }
            }

            if (touchedMax < touchedMin)
                continue;

            // Running sum → coverage. The accumulators are cleared on the way, also the one past the last pixel.
            var end = Math.Min(touchedMax, widthLimit - 1);
            var sum = 0f;
            var length = end - touchedMin + 1;
            if (length > 0)
            {
                ref var accRef = ref acc[touchedMin];
                ref var covRef = ref coverage[0];
                if (!evenOdd)
                {
                    for (var i = 0; i < length; i++)
                    {
                        ref var slot = ref Unsafe.Add(ref accRef, i);
                        sum += slot;
                        slot = 0;
                        var v = MathF.Min(MathF.Abs(sum), 1f);
                        Unsafe.Add(ref covRef, i) = (byte)(v * 255f + 0.5f);
                    }
                }
                else
                {
                    for (var i = 0; i < length; i++)
                    {
                        ref var slot = ref Unsafe.Add(ref accRef, i);
                        sum += slot;
                        slot = 0;
                        var v = MathF.Abs(sum);
                        v -= 2f * MathF.Floor(v * 0.5f);
                        if (v > 1f)
                            v = 2f - v;
                        Unsafe.Add(ref covRef, i) = (byte)(v * 255f + 0.5f);
                    }
                }
            }
            for (var i = Math.Max(end + 1, touchedMin); i <= touchedMax; i++)
                acc[i] = 0;
            if (length > 0)
                EmitRow(y, touchedMin, coverage.AsSpan(0, length));
        }

        // Edges that end exactly on the last row boundary stay in the list; nothing to clean up but the count.
    }

    // ---- Rows → pixels -------------------------------------------------------------------------------

    /// <summary>Paints one row of coverage (0–255 per pixel, may be modified) starting at pixel (x, y).</summary>
    private void EmitRow(int y, int x, Span<byte> coverage)
    {
        if (_clip.Mask is { } mask)
        {
            var from = Math.Max(x, _clip.MaskX);
            var to = Math.Min(x + coverage.Length, _clip.MaskX + _clip.MaskWidth);
            if (to <= from || y < _clip.MaskY || y >= _clip.MaskY + _clip.MaskHeight)
                return;
            coverage = coverage.Slice(from - x, to - from);
            x = from;
            var maskRow = mask.AsSpan((y - _clip.MaskY) * _clip.MaskWidth + (x - _clip.MaskX), coverage.Length);
            for (var i = 0; i < coverage.Length; i++)
                coverage[i] = (byte)Pixels.Div255(coverage[i] * maskRow[i]);
        }

        switch (_paint)
        {
            case Paint.Solid:
                BlendSolid(_pixels.AsSpan(y * _width + x, coverage.Length), coverage, _color, _opaque);
                break;
            case Paint.Mask:
            {
                // The row may reach one pixel past the path's bounding box (with no coverage there).
                var from = Math.Max(x, _maskTargetX);
                var to = Math.Min(x + coverage.Length, _maskTargetX + _maskTargetWidth);
                if (to > from)
                    coverage.Slice(from - x, to - from).CopyTo(_maskTarget.AsSpan((y - _maskTargetY) * _maskTargetWidth + (from - _maskTargetX), to - from));
                break;
            }
            case Paint.Shading:
            {
                var source = _source.AsSpan(0, coverage.Length);
                ShadingRow(y, x, source);
                BlendSource(_pixels.AsSpan(y * _width + x, coverage.Length), source, coverage);
                break;
            }
            case Paint.Image:
            {
                var source = _source.AsSpan(0, coverage.Length);
                ImageRow(y, x, source);
                if (_paintAlpha < 255)
                {
                    var a = _paintAlpha;
                    for (var i = 0; i < coverage.Length; i++)
                        coverage[i] = (byte)Pixels.Div255(coverage[i] * a);
                }
                BlendSource(_pixels.AsSpan(y * _width + x, coverage.Length), source, coverage);
                break;
            }
        }
    }

    private static void BlendSolid(Span<uint> destination, ReadOnlySpan<byte> coverage, uint color, bool opaque)
    {
        var n = coverage.Length;
        var inverseAlpha = 255 - (color >> 24);
        var i = 0;
        while (i < n)
        {
            var c = coverage[i];
            if (c == 0)
            {
                if (i + 1 < n && coverage[i + 1] == 0)
                {
                    var skip = coverage[i..].IndexOfAnyExcept((byte)0);
                    if (skip < 0)
                        return;
                    i += skip;
                }
                else
                {
                    i++;
                }
                continue;
            }
            if (c == 255)
            {
                var run = 1;
                if (i + 1 < n && coverage[i + 1] == 255)
                {
                    run = coverage[i..].IndexOfAnyExcept((byte)255);
                    if (run < 0)
                        run = n - i;
                }
                var target = destination.Slice(i, run);
                if (opaque)
                {
                    target.Fill(color);
                }
                else
                {
                    for (var k = 0; k < target.Length; k++)
                        target[k] = color + Pixels.Scale(target[k], inverseAlpha);
                }
                i += run;
                continue;
            }
            var s = Pixels.Scale(color, c);
            destination[i] = s + Pixels.Scale(destination[i], 255 - (s >> 24));
            i++;
        }
    }

    private static void BlendSource(Span<uint> destination, ReadOnlySpan<uint> source, ReadOnlySpan<byte> coverage)
    {
        for (var i = 0; i < coverage.Length; i++)
        {
            var c = coverage[i];
            if (c == 0)
                continue;
            var s = c == 255 ? source[i] : Pixels.Scale(source[i], c);
            var a = s >> 24;
            if (a == 255)
                destination[i] = s;
            else if (a != 0)
                destination[i] = s + Pixels.Scale(destination[i], 255 - a);
        }
    }

    private void ShadingRow(int y, int x, Span<uint> row)
    {
        var shading = _shading!;
        var lut = _shadingLut;
        var m = _toShading;
        // Shading-space position of the first pixel's center, and its step per pixel.
        var sx = m.X(x + 0.5, y + 0.5);
        var sy = m.Y(x + 0.5, y + 0.5);
        double dsx = m.A, dsy = m.B;
        var c = shading.Coords;
        const int Last = CapturedShading.LutSize - 1;
        bool extendStart = shading.ExtendStart, extendEnd = shading.ExtendEnd;

        if (!shading.Radial)
        {
            double ax = c[2] - c[0], ay = c[3] - c[1];
            var length2 = ax * ax + ay * ay;
            if (length2 <= 0)
            {
                row.Clear();
                return;
            }
            var t = ((sx - c[0]) * ax + (sy - c[1]) * ay) / length2;
            var dt = (dsx * ax + dsy * ay) / length2;
            for (var i = 0; i < row.Length; i++)
            {
                var v = t + i * dt;
                if (v < 0)
                    row[i] = extendStart ? lut[0] : 0;
                else if (v > 1)
                    row[i] = extendEnd ? lut[Last] : 0;
                else
                    row[i] = lut[(int)(v * Last + 0.5)];
            }
            return;
        }

        // Radial: circles from the focus (radius r0) to (cx, cy, r1); t is the largest solution of
        // |p − (f + t·(c − f))| = r0 + t·(r1 − r0).
        double fx = c[0], fy = c[1], r0 = c[2], cdx = c[3] - c[0], cdy = c[4] - c[1], dr = c[5] - c[2];
        var qa = cdx * cdx + cdy * cdy - dr * dr;
        for (var i = 0; i < row.Length; i++)
        {
            double px = sx + i * dsx - fx, py = sy + i * dsy - fy;
            var qb = px * cdx + py * cdy + r0 * dr;
            var qc = px * px + py * py - r0 * r0;
            double t;
            if (Math.Abs(qa) < 1e-12)
            {
                if (Math.Abs(qb) < 1e-12)
                {
                    row[i] = 0;
                    continue;
                }
                t = qc / (2 * qb);
            }
            else
            {
                var disc = qb * qb - qa * qc;
                if (disc < 0)
                {
                    row[i] = 0;
                    continue;
                }
                var root = Math.Sqrt(disc);
                var t1 = (qb + root) / qa;
                var t2 = (qb - root) / qa;
                t = Math.Max(t1, t2);
                if (r0 + t * dr < 0)
                    t = Math.Min(t1, t2);
            }
            if (t < 0)
                row[i] = extendStart ? lut[0] : 0;
            else if (t > 1)
                row[i] = extendEnd ? lut[Last] : 0;
            else
                row[i] = lut[(int)(t * Last + 0.5)];
        }
    }

    private void ImageRow(int y, int x, Span<uint> row)
    {
        var image = _image!;
        var pixels = image.Pixels;
        int w = image.Width, h = image.Height;
        var m = _toImage;
        // Position of the first pixel's center in image pixels (sample centers are at half pixels).
        var fx = (float)(m.X(x + 0.5, y + 0.5) - 0.5);
        var fy = (float)(m.Y(x + 0.5, y + 0.5) - 0.5);
        float dx = (float)m.A, dy = (float)m.B;

        if (dy == 0)
        {
            // No rotation: the two source rows and their weights are the same along the row.
            var iy = (int)MathF.Floor(fy);
            var ty = (uint)((fy - iy) * 256f);
            var rowA = pixels.AsSpan(Math.Clamp(iy, 0, h - 1) * w, w);
            var rowB = pixels.AsSpan(Math.Clamp(iy + 1, 0, h - 1) * w, w);
            var last = w - 1;
            for (var i = 0; i < row.Length; i++)
            {
                var px = fx + i * dx;
                var ix = (int)MathF.Floor(px);
                var tx = (uint)((px - ix) * 256f);
                var xa = ix < 0 ? 0 : ix > last ? last : ix;
                var xb = ix + 1 < 0 ? 0 : ix + 1 > last ? last : ix + 1;
                var top = Lerp(rowA[xa], rowA[xb], tx);
                var bottom = Lerp(rowB[xa], rowB[xb], tx);
                row[i] = Lerp(top, bottom, ty);
            }
            return;
        }

        for (var i = 0; i < row.Length; i++)
        {
            float px = fx + i * dx, py = fy + i * dy;
            int ix = (int)MathF.Floor(px), iy = (int)MathF.Floor(py);
            uint tx = (uint)((px - ix) * 256f), ty = (uint)((py - iy) * 256f);
            int xa = Math.Clamp(ix, 0, w - 1), xb = Math.Clamp(ix + 1, 0, w - 1);
            int ya = Math.Clamp(iy, 0, h - 1) * w, yb = Math.Clamp(iy + 1, 0, h - 1) * w;
            var top = Lerp(pixels[ya + xa], pixels[ya + xb], tx);
            var bottom = Lerp(pixels[yb + xa], pixels[yb + xb], tx);
            row[i] = Lerp(top, bottom, ty);
        }
    }

    /// <summary>a + (b − a)·t/256 on all four channels (t in 0–256).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Lerp(uint a, uint b, uint t)
    {
        if (a == b)
            return a;
        var s = 256 - t;
        var rb = ((a & 0x00FF00FF) * s + (b & 0x00FF00FF) * t) >> 8 & 0x00FF00FF;
        var ag = ((a >> 8 & 0x00FF00FF) * s + (b >> 8 & 0x00FF00FF) * t) & 0xFF00FF00;
        return rb | ag;
    }
}

/// <summary>The coverage of one glyph at one size and sub-pixel position: 0–255 per pixel, rows from the top.</summary>
internal sealed class GlyphMask(byte[] data, int width, int height, int left, int top)
{
    public static readonly GlyphMask Empty = new([], 0, 0, 0, 0);

    public byte[] Data { get; } = data;
    public int Width { get; } = width;
    public int Height { get; } = height;

    /// <summary>Position of the mask's first pixel relative to the pixel of the glyph origin.</summary>
    public int Left { get; } = left;
    public int Top { get; } = top;
}

/// <summary>
/// Glyph coverage for one export, shared by all its pages and threads: a page of text draws a few dozen distinct
/// glyphs thousands of times. Keyed by font, by the transformation from font units to pixels (size, direction) and
/// by quarter-pixel position. Slots are only ever written with equal masks, so no locks are needed.
/// </summary>
internal sealed class GlyphMaskCache
{
    /// <summary>Larger text is rare and its masks are large: it is rasterized directly.</summary>
    public const double MaxPixelsPerEm = 160;

    /// <summary>Past this many bytes of masks nothing more is kept (what is kept is still used).</summary>
    private const long MaxBytes = 96 * 1024 * 1024;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(GlyphOutlineCache Font, float A, float B, float C, float D), SizedFont> _fonts = new();
    private long _bytes;

    public SizedFont Get(GlyphOutlineCache font, float a, float b, float c, float d) =>
        _fonts.GetOrAdd((font, a, b, c, d), static (key, cache) => new SizedFont(cache, key.Font, key.A, key.B, key.C, key.D), this);

    internal sealed class SizedFont(GlyphMaskCache owner, GlyphOutlineCache font, float a, float b, float c, float d)
    {
        private readonly GlyphMask?[]?[] _glyphs = new GlyphMask?[]?[font.Face.NumGlyphs];

        public bool Matches(GlyphOutlineCache other, float a2, float b2, float c2, float d2) =>
            ReferenceEquals(font, other) && a == a2 && b == b2 && c == c2 && d == d2;

        public GlyphMask? Get(ushort glyph, int phase) =>
            glyph < _glyphs.Length && _glyphs[glyph] is { } phases ? phases[phase] : null;

        public GlyphMask Set(ushort glyph, int phase, GlyphMask mask)
        {
            if (glyph >= _glyphs.Length)
                return mask;
            if (mask.Data.Length > 0 && Interlocked.Add(ref owner._bytes, mask.Data.Length) > MaxBytes)
                return mask;
            var phases = _glyphs[glyph] ?? Interlocked.CompareExchange(ref _glyphs[glyph], new GlyphMask?[16], null) ?? _glyphs[glyph]!;
            phases[phase] = mask;
            return mask;
        }
    }
}
