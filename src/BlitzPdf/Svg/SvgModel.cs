using System.Runtime.CompilerServices;

namespace BlitzPdf.Svg;

/// <summary>A parsed SVG drawing: the root viewport size (in px) and the content, with styles already resolved.</summary>
internal sealed class SvgDrawing(double width, double height, Matrix viewBox, string? preserveAspectRatio, List<SvgNode> nodes)
{
    /// <summary>Width of the root viewport in px (user units of the outermost coordinate system).</summary>
    public double Width { get; } = width;

    public double Height { get; } = height;

    /// <summary>The root viewBox mapped onto the viewport.</summary>
    public Matrix ViewBox { get; } = viewBox;

    public string? PreserveAspectRatio { get; } = preserveAspectRatio;

    public List<SvgNode> Nodes { get; } = nodes;
}

internal abstract class SvgNode
{
    public Matrix Transform { get; init; } = Matrix.Identity;

    /// <summary>Clip in the node's own coordinates (after <see cref="Transform"/>).</summary>
    public SvgClip? Clip { get; init; }

    /// <summary>Bounds in the node's own coordinates (for objectBoundingBox units); null when empty.</summary>
    public abstract (double X, double Y, double Width, double Height)? Bounds();

    protected static (double, double, double, double)? Union((double X, double Y, double W, double H)? a, (double X, double Y, double W, double H)? b)
    {
        if (a is not { } p)
            return b;
        if (b is not { } q)
            return a;
        var x = Math.Min(p.X, q.X);
        var y = Math.Min(p.Y, q.Y);
        return (x, y, Math.Max(p.X + p.W, q.X + q.W) - x, Math.Max(p.Y + p.H, q.Y + q.H) - y);
    }

    protected static (double, double, double, double) Transformed(Matrix m, (double X, double Y, double W, double H) r)
    {
        var (x1, y1) = m.Apply(r.X, r.Y);
        var (x2, y2) = m.Apply(r.X + r.W, r.Y);
        var (x3, y3) = m.Apply(r.X, r.Y + r.H);
        var (x4, y4) = m.Apply(r.X + r.W, r.Y + r.H);
        var minX = Math.Min(Math.Min(x1, x2), Math.Min(x3, x4));
        var minY = Math.Min(Math.Min(y1, y2), Math.Min(y3, y4));
        return (minX, minY, Math.Max(Math.Max(x1, x2), Math.Max(x3, x4)) - minX, Math.Max(Math.Max(y1, y2), Math.Max(y3, y4)) - minY);
    }
}

internal sealed class SvgGroup : SvgNode
{
    public List<SvgNode> Children { get; } = [];

    public override (double X, double Y, double Width, double Height)? Bounds()
    {
        if (_bounds is { } known)
            return known.Value;
        (double, double, double, double)? result = null;
        foreach (var child in Children)
            if (child.Bounds() is { } b)
                result = Union(result, Transformed(child.Transform, b));
        _bounds = new(result);
        return result;
    }

    /// <summary>Asked for by drawing only, when the children are complete.</summary>
    private StrongBox<(double, double, double, double)?>? _bounds;
}

/// <summary>A resolved fill or stroke paint.</summary>
internal abstract record SvgFill
{
    public sealed record Solid(Color Color) : SvgFill;

    public sealed record Gradient(SvgGradient Value) : SvgFill;

    public sealed record Pattern(SvgPattern Value) : SvgFill;
}

/// <summary>A drawing that is repeated in both directions (&lt;pattern&gt;).</summary>
internal sealed class SvgPattern
{
    /// <summary>The first tile, in user units or (<see cref="UserSpace"/> false) in fractions of the shape's bounds.</summary>
    public (double X, double Y, double Width, double Height) Tile { get; init; }

    public bool UserSpace { get; init; }

    /// <summary>patternContentUnits="objectBoundingBox": the content is in fractions of the shape's bounds.</summary>
    public bool ContentInBounds { get; init; }

    public (double X, double Y, double Width, double Height)? ViewBox { get; init; }

    public string? PreserveAspectRatio { get; init; }

    public Matrix Transform { get; init; } = Matrix.Identity;

    public List<SvgNode> Nodes { get; } = [];

    /// <summary>A single color standing for the pattern (strokes and text use it): the first one drawn.</summary>
    public Color Color => _color ??= First(Nodes) ?? Color.Black;

    private Color? _color;

    private static Color? First(List<SvgNode> nodes)
    {
        foreach (var node in nodes)
        {
            var color = node switch
            {
                SvgGroup group => First(group.Children),
                SvgShape shape => (shape.Fill ?? shape.Stroke) switch
                {
                    SvgFill.Solid solid => solid.Color,
                    SvgFill.Gradient gradient => gradient.Value.AverageColor,
                    _ => null,
                },
                _ => null,
            };
            if (color is not null)
                return color;
        }
        return null;
    }
}

internal sealed class SvgGradient
{
    public bool Radial { get; init; }

    /// <summary>userSpaceOnUse (coordinates in user units) instead of objectBoundingBox (fractions of the shape bounds).</summary>
    public bool UserSpace { get; init; }

    public Matrix Transform { get; init; } = Matrix.Identity;

    // Linear: (X1, Y1) → (X2, Y2). Radial: center (X2, Y2) with radius R, focus (X1, Y1).
    public double X1 { get; init; }
    public double Y1 { get; init; }
    public double X2 { get; init; }
    public double Y2 { get; init; }
    public double R { get; init; }

    /// <summary>Radius at the focus (the gradients of color fonts).</summary>
    public double R0 { get; init; }

    /// <summary>The focus may lie outside the circle: between the two circles the gradient is a cone, as in fonts and PDF.</summary>
    public bool TwoCircles { get; init; }

    public required List<(double Offset, Color Color, double Alpha)> Stops { get; init; }

    /// <summary>The average stop opacity (a PDF shading has one opacity).</summary>
    public double Alpha => _alpha ??= Stops.Count == 0 ? 1 : Stops.Average(s => s.Alpha);

    /// <summary>A single color standing for the gradient (strokes and text use it).</summary>
    public Color AverageColor => _average ??= Stops.Count == 0 ? Color.Black : new Color(
        (byte)Math.Round(Stops.Average(s => (double)s.Color.R)),
        (byte)Math.Round(Stops.Average(s => (double)s.Color.G)),
        (byte)Math.Round(Stops.Average(s => (double)s.Color.B)));

    private double? _alpha;
    private Color? _average;
}

internal sealed class SvgShape : SvgNode
{
    public required SvgPath Path { get; init; }
    public SvgFill? Fill { get; init; }
    public double FillAlpha { get; init; } = 1;
    public bool EvenOdd { get; init; }
    public SvgFill? Stroke { get; init; }
    public double StrokeAlpha { get; init; } = 1;
    public double StrokeWidth { get; init; } = 1;
    public int LineCap { get; init; }
    public int LineJoin { get; init; }
    public double MiterLimit { get; init; } = 4;
    public double[]? Dash { get; init; }
    public double DashOffset { get; init; }

    public override (double X, double Y, double Width, double Height)? Bounds() => Path.IsEmpty ? null : Path.Bounds();
}

/// <summary>A clip path: the union of its shapes, in the coordinates of the clipped node.</summary>
internal sealed class SvgClip
{
    public required SvgPath Path { get; init; }
    public bool EvenOdd { get; init; }

    /// <summary>clipPathUnits="objectBoundingBox": the path is in fractions of the clipped node's bounds.</summary>
    public bool BoundingBoxUnits { get; init; }

    /// <summary>A clip-path on the clipPath element itself (both apply).</summary>
    public SvgClip? Next { get; init; }
}

internal sealed class SvgText : SvgNode
{
    public List<SvgTextChunk> Chunks { get; } = [];

    public override (double X, double Y, double Width, double Height)? Bounds()
    {
        // Approximate: text width is only known with fonts; the anchor point and the em box are enough for clips.
        (double, double, double, double)? result = null;
        foreach (var chunk in Chunks)
        {
            var size = chunk.Runs.Count > 0 ? chunk.Runs.Max(r => r.Size) : 0;
            var length = chunk.Runs.Sum(r => r.Text.Length) * size * 0.5;
            result = Union(result, (chunk.X, chunk.Y - size, length, size * 1.2));
        }
        return result;
    }
}

/// <summary>Text that starts at an absolute position; its runs follow each other.</summary>
internal sealed class SvgTextChunk
{
    public double X { get; set; }
    public double Y { get; set; }
    public string Anchor { get; init; } = "start";
    public List<SvgTextRun> Runs { get; } = [];
}

internal sealed class SvgTextRun
{
    public required string Text { get; set; }
    public required string[] Families { get; init; }
    public double Size { get; init; } = 16;
    public int Weight { get; init; } = 400;
    public bool Italic { get; init; }
    public Color Color { get; init; } = Color.Black;
    public double Alpha { get; init; } = 1;
    public double LetterSpacing { get; init; }
    public bool Underline { get; init; }
    public bool LineThrough { get; init; }
    public string Baseline { get; init; } = "auto";

    /// <summary>Shift before the run (dx, dy).</summary>
    public double Dx { get; init; }
    public double Dy { get; init; }
}

internal sealed class SvgRaster : SvgNode
{
    public required Images.Image Image { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public string? PreserveAspectRatio { get; init; }
    public double Alpha { get; init; } = 1;

    public override (double X, double Y, double Width, double Height)? Bounds() => (X, Y, Width, Height);
}
