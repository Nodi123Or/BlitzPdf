using System.Collections.Concurrent;
using BlitzPdf.Svg;

namespace BlitzPdf.Fonts;

/// <summary>A color glyph as a drawing. Its coordinates are font units from the top left corner of its bounds, with y down.</summary>
/// <param name="Drawing">The layers, from back to front.</param>
/// <param name="Left">The left edge of the drawing, from the origin of the glyph.</param>
/// <param name="Top">The top edge above the baseline.</param>
internal sealed record ColorGlyph(SvgDrawing Drawing, double Left, double Top);

/// <summary>
/// The color glyphs of a font (emoji): tables 'COLR' and 'CPAL'. Glyphs made of plain colored layers (version 0) are
/// preferred; those with gradients and transformations (version 1) are used where a glyph has nothing else.
/// </summary>
/// <remarks>
/// A few things have no counterpart in the drawing model: a sweep gradient becomes its average color, a gradient that
/// fades out gets its average opacity, and gradients that repeat end with their last color. Blend modes other than the
/// ones that cut one layer by another are drawn as layers above each other.
/// </remarks>
internal sealed class ColorGlyphs
{
    private const int MaxDepth = 32, MaxNodes = 5000;
    private const ushort Foreground = 0xFFFF;

    private readonly FontFace _face;
    private readonly ReadOnlyMemory<byte> _colr;
    private readonly (Color Color, double Alpha)[] _palette;
    private readonly Dictionary<ushort, (int First, int Count)> _layered = [];
    private readonly Dictionary<ushort, int> _painted = [];
    private readonly int _layerRecords, _layerList;
    private readonly ConcurrentDictionary<(ushort Glyph, Color Text), ColorGlyph?> _drawings = new();

    private ColorGlyphs(FontFace face, ReadOnlyMemory<byte> colr, (Color, double)[] palette)
    {
        _face = face;
        _colr = colr;
        _palette = palette;
        var version = U16(0);
        int count = U16(2), records = I32(4);
        _layerRecords = I32(8);
        for (var i = 0; i < count; i++)
        {
            var at = records + 6 * i;
            if (U16(at + 4) > 0)
                _layered[(ushort)U16(at)] = (U16(at + 2), U16(at + 4));
        }
        if (version == 0)
            return;
        var list = I32(14);
        _layerList = I32(18);
        if (list == 0)
            return;
        var glyphs = I32(list);
        for (var i = 0; i < glyphs; i++)
        {
            var at = list + 4 + 6 * i;
            _painted[(ushort)U16(at)] = list + I32(at + 2);
        }
    }

    /// <summary>The color glyphs of the font; null when it has none (or its tables are damaged: it is then a font without colors).</summary>
    public static ColorGlyphs? Read(FontFace face)
    {
        // CFF fonts are embedded whole, with the plain glyphs that would lie under the colored ones.
        if (face.IsCff || !face.TryTableMemory("COLR", out var colr) || !face.TryTable("CPAL", out var cpal))
            return null;
        try
        {
            var entries = FontFace.ReadU16(cpal, 2);
            var records = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(cpal[8..]);
            var first = FontFace.ReadU16(cpal, 12); // the first palette is the default one
            var palette = new (Color, double)[entries];
            for (var i = 0; i < entries; i++)
            {
                var c = cpal.Slice(records + 4 * (first + i), 4); // blue, green, red, alpha
                palette[i] = (new Color(c[2], c[1], c[0]), c[3] / 255.0);
            }
            var result = new ColorGlyphs(face, colr, palette);
            return result._layered.Count + result._painted.Count > 0 ? result : null;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>The glyph has colors: its own outline is not drawn and not embedded.</summary>
    public bool Contains(ushort glyph) => _layered.ContainsKey(glyph) || _painted.ContainsKey(glyph);

    /// <summary>The drawing of a glyph; null if it is empty or damaged.</summary>
    /// <param name="glyph">A glyph with colors.</param>
    /// <param name="text">The color of the text, which some layers take.</param>
    public ColorGlyph? Get(ushort glyph, Color text) => _drawings.GetOrAdd((glyph, text), static (key, colors) => colors.Build(key.Glyph, key.Text), this);

    private ColorGlyph? Build(ushort glyph, Color text)
    {
        var nodes = new List<SvgNode>();
        try
        {
            if (_layered.TryGetValue(glyph, out var layers))
            {
                for (var i = 0; i < layers.Count; i++)
                {
                    var at = _layerRecords + 4 * (layers.First + i);
                    var (color, alpha) = Entry(U16(at + 2), 1, text);
                    if (Outline((ushort)U16(at)) is { IsEmpty: false } path)
                        nodes.Add(new SvgShape { Path = path, Fill = new SvgFill.Solid(color), FillAlpha = alpha });
                }
            }
            else if (_painted.TryGetValue(glyph, out var paint))
            {
                var budget = MaxNodes;
                Paint(paint, nodes, text, 0, ref budget);
            }
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null;
        }
        var root = new SvgGroup();
        root.Children.AddRange(nodes);
        if (root.Bounds() is not { } b || !(b.Width > 0 && b.Height > 0))
            return null;
        // Font units have y up.
        return new ColorGlyph(new SvgDrawing(b.Width, b.Height, new Matrix(1, 0, 0, -1, -b.X, b.Y + b.Height), null, nodes), b.X, b.Y + b.Height);
    }

    private (Color Color, double Alpha) Entry(int index, double alpha, Color text)
    {
        if (index == Foreground)
            return (text, alpha);
        var (color, own) = index < _palette.Length ? _palette[index] : (text, 1);
        return (color, own * alpha);
    }

    private SvgPath Outline(ushort glyph)
    {
        var outline = GlyphOutlineCache.For(_face).Get(glyph);
        var path = new SvgPath();
        var c = outline.Coords;
        var at = 0;
        double x = 0, y = 0;
        foreach (var verb in outline.Verbs)
        {
            switch (verb)
            {
                case GlyphOutline.Move:
                    path.MoveTo(x = c[at], y = c[at + 1]);
                    at += 2;
                    break;
                case GlyphOutline.Line:
                    path.LineTo(x = c[at], y = c[at + 1]);
                    at += 2;
                    break;
                case GlyphOutline.Quad:
                {
                    double qx = c[at], qy = c[at + 1], ex = c[at + 2], ey = c[at + 3];
                    path.CubicTo(x + (qx - x) * 2 / 3, y + (qy - y) * 2 / 3, ex + (qx - ex) * 2 / 3, ey + (qy - ey) * 2 / 3, ex, ey);
                    (x, y) = (ex, ey);
                    at += 4;
                    break;
                }
                case GlyphOutline.Cubic:
                    path.CubicTo(c[at], c[at + 1], c[at + 2], c[at + 3], x = c[at + 4], y = c[at + 5]);
                    at += 6;
                    break;
                default:
                    path.ClosePath();
                    break;
            }
        }
        return path;
    }

    // ---- Version 1: a tree of paints ------------------------------------------------------------------------

    /// <summary>Adds what the paint at <paramref name="at"/> draws.</summary>
    private void Paint(int at, List<SvgNode> target, Color text, int depth, ref int budget)
    {
        if (depth > MaxDepth || --budget < 0)
            return;
        var format = U8(at);
        switch (format)
        {
            case 1: // layers
            {
                var count = U8(at + 1);
                var first = I32(at + 2);
                for (var i = 0; i < count; i++)
                    Paint(_layerList + I32(_layerList + 4 + 4 * (first + i)), target, text, depth + 1, ref budget);
                break;
            }
            case 10: // a glyph filled with a paint
            {
                var path = Outline((ushort)U16(at + 4));
                if (path.IsEmpty)
                    return;
                var child = at + U24(at + 1);
                var place = Matrix.Identity;
                var inner = child;
                for (var i = 0; i < MaxDepth && Transform(inner) is { } t; i++, inner += U24(inner + 1))
                    place = place.Then(t);
                if (Fill(inner, place, text) is { } fill)
                {
                    target.Add(new SvgShape { Path = path, Fill = fill.Fill, FillAlpha = fill.Alpha });
                    return;
                }
                var group = new SvgGroup { Clip = new SvgClip { Path = path } };
                Paint(child, group.Children, text, depth + 1, ref budget);
                if (group.Children.Count > 0)
                    target.Add(group);
                break;
            }
            case 11: // another color glyph
                if (_painted.TryGetValue((ushort)U16(at + 1), out var other))
                    Paint(other, target, text, depth + 1, ref budget);
                break;
            case 32:
                Composite(at, target, text, depth, ref budget);
                break;
            default:
                if (Transform(at) is { } matrix)
                {
                    var group = new SvgGroup { Transform = matrix };
                    Paint(at + U24(at + 1), group.Children, text, depth + 1, ref budget);
                    if (group.Children.Count > 0)
                        target.Add(group);
                }
                else if (Fill(at, Matrix.Identity, text) is { } fill)
                {
                    // A paint without a shape covers everything; the glyph around it cuts it.
                    target.Add(new SvgShape { Path = Everything(), Fill = fill.Fill, FillAlpha = fill.Alpha });
                }
                break;
        }
    }

    private SvgPath Everything()
    {
        var box = _face.BoundingBox;
        var path = new SvgPath();
        path.MoveTo(box.XMin, box.YMin);
        path.LineTo(box.XMax, box.YMin);
        path.LineTo(box.XMax, box.YMax);
        path.LineTo(box.XMin, box.YMax);
        path.ClosePath();
        return path;
    }

    private void Composite(int at, List<SvgNode> target, Color text, int depth, ref int budget)
    {
        int source = at + U24(at + 1), mode = U8(at + 4), backdrop = at + U24(at + 5);
        List<SvgNode> above = [], below = [];
        if (mode is not (0 or 2))
            Paint(source, above, text, depth + 1, ref budget);
        if (mode is not (0 or 1))
            Paint(backdrop, below, text, depth + 1, ref budget);
        switch (mode)
        {
            case 4: // destination over
                target.AddRange(above);
                target.AddRange(below);
                break;
            case 5: // source in: what the backdrop covers
                Cut(above, below, inside: true);
                break;
            case 6:
                Cut(below, above, inside: true);
                break;
            case 7: // source out
                Cut(above, below, inside: false);
                break;
            case 8:
                Cut(below, above, inside: false);
                break;
            case 9: // source atop
                target.AddRange(below);
                Cut(above, below, inside: true);
                break;
            case 10:
                target.AddRange(above);
                Cut(below, above, inside: true);
                break;
            case 11: // xor
                Cut(below, above, inside: false);
                Cut(above, below, inside: false);
                break;
            default:
                target.AddRange(below);
                target.AddRange(above);
                break;
        }

        void Cut(List<SvgNode> nodes, List<SvgNode> shape, bool inside)
        {
            // A paint that covers everything only gives its opacity.
            if (shape is [SvgShape { Fill: SvgFill.Solid } whole] && IsEverything(whole.Path))
            {
                target.AddRange(nodes.Select(n => Faded(n, inside ? whole.FillAlpha : 1 - whole.FillAlpha)));
                return;
            }
            var clip = new SvgPath();
            if (!inside)
                Everything().AppendTo(clip, Matrix.Identity);
            foreach (var node in shape)
                Collect(node, Matrix.Identity, clip);
            if (clip.IsEmpty)
                return;
            var group = new SvgGroup { Clip = new SvgClip { Path = clip, EvenOdd = !inside } };
            group.Children.AddRange(nodes);
            target.Add(group);
        }
    }

    private bool IsEverything(SvgPath path) => path.Coords.SequenceEqual(Everything().Coords);

    /// <summary>The outlines of a drawing as one path.</summary>
    internal static void Collect(SvgNode node, Matrix outer, SvgPath target)
    {
        var place = outer.Then(node.Transform);
        if (node.Clip is { } clip)
            clip.Path.AppendTo(target, place); // the content only fills it
        else if (node is SvgShape shape)
            shape.Path.AppendTo(target, place);
        else if (node is SvgGroup group)
            foreach (var child in group.Children)
                Collect(child, place, target);
    }

    private static SvgNode Faded(SvgNode node, double alpha)
    {
        if (node is SvgShape shape)
            return new SvgShape { Path = shape.Path, Fill = shape.Fill, FillAlpha = shape.FillAlpha * alpha, Transform = shape.Transform, Clip = shape.Clip };
        var group = new SvgGroup { Transform = node.Transform, Clip = node.Clip };
        group.Children.AddRange(((SvgGroup)node).Children.Select(n => Faded(n, alpha)));
        return group;
    }

    /// <summary>The matrix of a paint that moves or turns another one; null for other paints. The variable formats have the same start.</summary>
    private Matrix? Transform(int at)
    {
        var format = U8(at);
        if (format is < 12 or > 31)
            return null;
        double Angle(int offset) => F2Dot14(at + offset) * 180; // stored in half turns
        Matrix Around(Matrix m, int offset) => Matrix.Translate(S16(at + offset), S16(at + offset + 2)).Then(m).Then(Matrix.Translate(-S16(at + offset), -S16(at + offset + 2)));
        Matrix Skew(int offset) => new(1, Math.Tan(Angle(offset + 2) * Math.PI / 180), Math.Tan(-Angle(offset) * Math.PI / 180), 1, 0, 0);
        switch (format & ~1)
        {
            case 12:
                var m = at + U24(at + 4);
                return new Matrix(Fixed(m), Fixed(m + 4), Fixed(m + 8), Fixed(m + 12), Fixed(m + 16), Fixed(m + 20));
            case 14:
                return Matrix.Translate(S16(at + 4), S16(at + 6));
            case 16:
                return Matrix.Scale(F2Dot14(at + 4), F2Dot14(at + 6));
            case 18:
                return Around(Matrix.Scale(F2Dot14(at + 4), F2Dot14(at + 6)), 8);
            case 20:
                return Matrix.Scale(F2Dot14(at + 4), F2Dot14(at + 4));
            case 22:
                return Around(Matrix.Scale(F2Dot14(at + 4), F2Dot14(at + 4)), 6);
            case 24:
                return Matrix.Rotate(Angle(4));
            case 26:
                return Around(Matrix.Rotate(Angle(4)), 6);
            case 28:
                return Skew(4);
            default:
                return Around(Skew(4), 8);
        }
    }

    /// <summary>A color or gradient; null for other paints.</summary>
    private (SvgFill Fill, double Alpha)? Fill(int at, Matrix place, Color text)
    {
        var format = U8(at);
        if (format is 2 or 3)
        {
            var (color, alpha) = Entry(U16(at + 1), F2Dot14(at + 3), text);
            return (new SvgFill.Solid(color), alpha);
        }
        if (format is < 4 or > 9)
            return null;

        var line = at + U24(at + 1);
        var stops = new List<(double Offset, Color Color, double Alpha)>();
        var size = (format & 1) != 0 ? 10 : 6; // the stops of a variable gradient are longer
        for (var i = 0; i < U16(line + 1); i++)
        {
            var stop = line + 3 + size * i;
            var (color, alpha) = Entry(U16(stop + 2), F2Dot14(stop + 4), text);
            stops.Add((F2Dot14(stop), color, alpha));
        }
        if (stops.Count == 0)
            return (new SvgFill.Solid(text), 0);
        stops.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        var average = new SvgGradient { Stops = stops };
        if (format >= 8 || stops[0].Offset == stops[^1].Offset)
            return (new SvgFill.Solid(format >= 8 ? average.AverageColor : stops[^1].Color), average.Alpha);

        // Stops may lie outside 0–1: the gradient then goes from the first to the last one.
        double from = Math.Min(0, stops[0].Offset), to = Math.Max(1, stops[^1].Offset);
        if (from < 0 || to > 1)
            stops = [.. stops.Select(s => ((s.Offset - from) / (to - from), s.Color, s.Alpha))];
        double Along(double a, double b, double t) => a + (b - a) * t;

        SvgGradient gradient;
        if (format <= 5)
        {
            double x0 = S16(at + 4), y0 = S16(at + 6), x1 = S16(at + 8), y1 = S16(at + 10), x2 = S16(at + 12) - x0, y2 = S16(at + 14) - y0;
            // The third point gives the direction of the lines of equal color: the end moves onto the normal of it.
            var length2 = x2 * x2 + y2 * y2;
            if (length2 > 0)
            {
                var t = ((x1 - x0) * x2 + (y1 - y0) * y2) / length2;
                (x1, y1) = (x1 - t * x2, y1 - t * y2);
            }
            if (x1 == x0 && y1 == y0)
                return (new SvgFill.Solid(stops[^1].Color), average.Alpha);
            gradient = new SvgGradient
            {
                UserSpace = true, Transform = place, Stops = stops,
                X1 = Along(x0, x1, from), Y1 = Along(y0, y1, from), X2 = Along(x0, x1, to), Y2 = Along(y0, y1, to),
            };
        }
        else
        {
            double x0 = S16(at + 4), y0 = S16(at + 6), r0 = U16(at + 8), x1 = S16(at + 10), y1 = S16(at + 12), r1 = U16(at + 14);
            gradient = new SvgGradient
            {
                Radial = true, UserSpace = true, Transform = place, Stops = stops, TwoCircles = true,
                X1 = Along(x0, x1, from), Y1 = Along(y0, y1, from), R0 = Math.Max(0, Along(r0, r1, from)),
                X2 = Along(x0, x1, to), Y2 = Along(y0, y1, to), R = Math.Max(0, Along(r0, r1, to)),
            };
        }
        return (new SvgFill.Gradient(gradient), average.Alpha);
    }

    // ---- Numbers --------------------------------------------------------------------------------------------

    private int U8(int at) => _colr.Span[at];
    private int U16(int at) => FontFace.ReadU16(_colr.Span, at);
    private int S16(int at) => FontFace.ReadS16(_colr.Span, at);
    private int U24(int at) => U8(at) << 16 | U16(at + 1);
    private int I32(int at) => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(_colr.Span[at..]);
    private double Fixed(int at) => I32(at) / 65536.0;
    private double F2Dot14(int at) => S16(at) / 16384.0;
}
