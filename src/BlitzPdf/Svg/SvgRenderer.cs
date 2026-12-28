using System.Globalization;
using System.Text;
using BlitzPdf.Fonts;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Text;

namespace BlitzPdf.Svg;

/// <summary>
/// Draws an <see cref="SvgDrawing"/> into a content stream whose coordinates point down (SVG and page layout alike).
/// Text uses the registered fonts: the first family of font-family that is registered, otherwise
/// <paramref name="fallbackFamily"/>.
/// </summary>
internal sealed class SvgRenderer(PdfDocumentWriter document, FontLibrary fonts, string fallbackFamily, List<TextTrace>? trace, int tracePage)
{
    private SvgBudget _budget = new();

    /// <summary>The shading of a gradient, which many shapes may use.</summary>
    private readonly Dictionary<SvgGradient, string> _shadings = [];

    public void Render(ContentStream cs, SvgDrawing drawing)
    {
        _budget = new SvgBudget();
        cs.SaveState();
        if (!drawing.ViewBox.IsIdentity)
            Transform(cs, drawing.ViewBox);
        foreach (var node in drawing.Nodes)
            Node(cs, node);
        cs.RestoreState();
        _matrix = Matrix.Identity;
    }

    /// <summary>From the current coordinates to those the stream started with: a pattern is placed in the latter.</summary>
    private Matrix _matrix = Matrix.Identity;

    private void Transform(ContentStream cs, Matrix m)
    {
        cs.Transform(m.A, m.B, m.C, m.D, m.E, m.F);
        _matrix = _matrix.Then(m);
    }

    private void Node(ContentStream cs, SvgNode node)
    {
        SvgBudget.CheckStack();
        _budget.Charge(SvgBudget.Element);
        var outer = _matrix;
        var state = !node.Transform.IsIdentity || node.Clip is not null;
        if (state)
        {
            cs.SaveState();
            if (!node.Transform.IsIdentity)
                Transform(cs, node.Transform);
            if (node.Clip is { } clip && !ApplyClip(cs, clip, node))
            {
                cs.RestoreState();
                _matrix = outer;
                return; // an empty clip hides everything
            }
        }
        switch (node)
        {
            case SvgGroup group:
                foreach (var child in group.Children)
                    Node(cs, child);
                break;
            case SvgShape shape:
                Shape(cs, shape);
                break;
            case SvgText text:
                Text(cs, text);
                break;
            case SvgRaster raster:
                Raster(cs, raster);
                break;
        }
        if (state)
            cs.RestoreState();
        _matrix = outer;
    }

    private bool ApplyClip(ContentStream cs, SvgClip clip, SvgNode node)
    {
        for (var c = clip; c is not null; c = c.Next)
        {
            var path = c.Path;
            if (c.BoundingBoxUnits)
            {
                if (node.Bounds() is not { } b || b.Width <= 0 || b.Height <= 0)
                    return false;
                var moved = new SvgPath();
                path.AppendTo(moved, new Matrix(b.Width, 0, 0, b.Height, b.X, b.Y));
                path = moved;
            }
            if (path.IsEmpty)
                return false;
            _budget.Charge(path.Ops.Count);
            WritePath(cs, path);
            if (c.EvenOdd)
                cs.ClipEvenOdd();
            else
                cs.Clip();
        }
        return true;
    }

    internal static void WritePath(ContentStream cs, SvgPath path)
    {
        var coords = path.Coords;
        var c = 0;
        foreach (var op in path.Ops)
        {
            switch (op)
            {
                case SvgPath.Move:
                    cs.MoveTo(coords[c], coords[c + 1]);
                    c += 2;
                    break;
                case SvgPath.Line:
                    cs.LineTo(coords[c], coords[c + 1]);
                    c += 2;
                    break;
                case SvgPath.Cubic:
                    cs.CurveTo(coords[c], coords[c + 1], coords[c + 2], coords[c + 3], coords[c + 4], coords[c + 5]);
                    c += 6;
                    break;
                default:
                    cs.ClosePath();
                    break;
            }
        }
    }

    // ---- Shapes ----------------------------------------------------------------------------------------

    private void Shape(ContentStream cs, SvgShape shape)
    {
        _budget.Charge(shape.Path.Ops.Count + (shape.Dash?.Length ?? 0));
        var fill = shape.FillAlpha > 0 ? shape.Fill : null;
        var stroke = shape.StrokeAlpha > 0 && shape.StrokeWidth > 0 ? shape.Stroke : null;
        if (fill is SvgFill.Gradient gradient)
        {
            Gradient(cs, shape, gradient.Value);
            fill = null;
        }
        else if (fill is SvgFill.Pattern pattern)
        {
            Pattern(cs, shape, pattern.Value);
            fill = null;
        }
        if (fill is null && stroke is null)
            return;

        cs.SaveState();
        var fillAlpha = fill is null ? 1 : shape.FillAlpha;
        var strokeAlpha = stroke is null ? 1 : shape.StrokeAlpha;
        if (fillAlpha < 1 || strokeAlpha < 1)
            cs.SetGraphicsState(document.GetAlphaState(fillAlpha, strokeAlpha));
        if (fill is not null)
            cs.SetFillColor(SolidColor(fill));
        if (stroke is not null)
        {
            cs.SetStrokeColor(SolidColor(stroke));
            cs.SetLineWidth(shape.StrokeWidth);
            if (shape.LineCap != 0)
                cs.SetLineCap(shape.LineCap);
            if (shape.LineJoin != 0)
                cs.SetLineJoin(shape.LineJoin);
            if (shape.MiterLimit != 10)
                cs.SetMiterLimit(shape.MiterLimit);
            if (shape.Dash is { } dash)
                cs.SetDash(dash, shape.DashOffset);
        }
        WritePath(cs, shape.Path);
        if (fill is not null && stroke is not null)
        {
            if (shape.EvenOdd)
                cs.FillEvenOddAndStroke();
            else
                cs.FillAndStroke();
        }
        else if (fill is not null)
        {
            if (shape.EvenOdd)
                cs.FillEvenOdd();
            else
                cs.Fill();
        }
        else
        {
            cs.Stroke();
        }
        cs.RestoreState();
    }

    /// <summary>Strokes and text cannot use a shading directly: they get the gradient's average color (a pattern: its first).</summary>
    private static Color SolidColor(SvgFill fill) => fill switch
    {
        SvgFill.Solid s => s.Color,
        SvgFill.Gradient g => g.Value.AverageColor,
        SvgFill.Pattern p => p.Value.Color,
        _ => Color.Black,
    };

    /// <summary>Fills the shape with a tiling pattern (ISO 32000-1, 8.7.3).</summary>
    private void Pattern(ContentStream cs, SvgShape shape, SvgPattern pattern)
    {
        var bounds = shape.Path.Bounds();
        var (x, y, w, h) = pattern.Tile;
        if (!pattern.UserSpace)
            (x, y, w, h) = (bounds.X + x * bounds.Width, bounds.Y + y * bounds.Height, w * bounds.Width, h * bounds.Height);
        var place = _matrix.Then(pattern.Transform).Then(Matrix.Translate(x, y));
        if (!(w > 0 && h > 0) || Math.Abs(place.A * place.D - place.B * place.C) < 1e-12)
            return;

        // From the content's units to the tile, whose corner is (0, 0).
        var content = pattern.ViewBox is { } box ? SvgValues.ViewBox(box, w, h, pattern.PreserveAspectRatio)
            : pattern.ContentInBounds ? Matrix.Scale(bounds.Width, bounds.Height)
            : Matrix.Identity;
        var name = document.GetPattern((pattern, content, w, h), w, h, new Affine(place.A, place.B, place.C, place.D, place.E, place.F), tile =>
        {
            var outer = _matrix;
            _matrix = Matrix.Identity;
            if (!content.IsIdentity)
                Transform(tile, content);
            foreach (var node in pattern.Nodes)
                Node(tile, node);
            _matrix = outer;
        });
        cs.SaveState();
        cs.SetFillPattern(name);
        WritePath(cs, shape.Path);
        if (shape.EvenOdd)
            cs.FillEvenOdd();
        else
            cs.Fill();
        cs.RestoreState();
    }

    /// <summary>Fills the shape with a gradient: the path becomes the clip, and the shading is painted in gradient space.</summary>
    private void Gradient(ContentStream cs, SvgShape shape, SvgGradient gradient)
    {
        var space = gradient.Transform;
        if (!gradient.UserSpace)
        {
            var (x, y, w, h) = shape.Path.Bounds();
            if (w <= 0 || h <= 0)
                return; // objectBoundingBox units need an area (SVG: the fill is not drawn)
            space = new Matrix(w, 0, 0, h, x, y).Then(gradient.Transform);
        }
        if (Math.Abs(space.A * space.D - space.B * space.C) < 1e-12)
            return;

        cs.SaveState();
        WritePath(cs, shape.Path);
        if (shape.EvenOdd)
            cs.ClipEvenOdd();
        else
            cs.Clip();
        Transform(cs, space);
        var alpha = shape.FillAlpha;
        if (alpha < 1)
            cs.SetGraphicsState(document.GetAlphaState(alpha, 1));
        _budget.Charge(Math.Min(gradient.Stops.Count, 10_000));
        if (!_shadings.TryGetValue(gradient, out var shading))
            _shadings[gradient] = shading = ShadingDictionary(gradient);
        cs.PaintShading(document.GetShading(shading));
        cs.RestoreState();
    }

    /// <summary>An axial or radial shading with a stitching function through the stops (pad at both ends).</summary>
    private static string ShadingDictionary(SvgGradient g)
    {
        var inv = CultureInfo.InvariantCulture;
        string N(double v) => Math.Round(v, 5).ToString("0.#####", inv);
        string Rgb(Color c) => $"{N(c.R / 255.0)} {N(c.G / 255.0)} {N(c.B / 255.0)}";

        // Points of the color function from 0 to 1 (the first and last stops extend to the ends).
        var stops = g.Stops;
        var points = new List<(double T, Color Color)>();
        if (stops[0].Offset > 0)
            points.Add((0, stops[0].Color));
        foreach (var s in stops)
        {
            var t = points.Count > 0 ? Math.Max(s.Offset, points[^1].T + 1e-4) : s.Offset;
            points.Add((Math.Min(1, t), s.Color));
        }
        if (points[^1].T < 1)
            points.Add((1, points[^1].Color));
        // Equal positions (hard stops) were nudged apart; anything pushed past 1 collapses onto the end.
        points = [.. points.Where((p, i) => i == 0 || p.T > points[i - 1].T)];
        if (points.Count == 1)
            points.Add((1, points[0].Color));
        points[0] = (0, points[0].Color);
        points[^1] = (1, points[^1].Color);

        var function = new StringBuilder();
        if (points.Count == 2)
        {
            function.Append($"<</FunctionType 2/Domain[0 1]/C0[{Rgb(points[0].Color)}]/C1[{Rgb(points[1].Color)}]/N 1>>");
        }
        else
        {
            function.Append("<</FunctionType 3/Domain[0 1]/Functions[");
            for (var i = 0; i + 1 < points.Count; i++)
                function.Append($"<</FunctionType 2/Domain[0 1]/C0[{Rgb(points[i].Color)}]/C1[{Rgb(points[i + 1].Color)}]/N 1>>");
            function.Append("]/Bounds[");
            function.Append(string.Join(' ', points.Skip(1).Take(points.Count - 2).Select(p => N(p.T))));
            function.Append("]/Encode[");
            function.Append(string.Join(' ', Enumerable.Repeat("0 1", points.Count - 1)));
            function.Append("]>>");
        }

        if (g.Radial)
        {
            // PDF draws a cone when the focus lies outside the circle; SVG moves it onto the edge.
            double fx = g.X1, fy = g.Y1;
            var dx = fx - g.X2;
            var dy = fy - g.Y2;
            var distance = Math.Sqrt(dx * dx + dy * dy);
            if (!g.TwoCircles && distance > g.R * 0.999 && distance > 0)
            {
                fx = g.X2 + dx / distance * g.R * 0.999;
                fy = g.Y2 + dy / distance * g.R * 0.999;
            }
            return $"<</ShadingType 3/ColorSpace/DeviceRGB/Coords[{N(fx)} {N(fy)} {N(g.R0)} {N(g.X2)} {N(g.Y2)} {N(g.R)}]/Function {function}/Extend[true true]>>";
        }
        return $"<</ShadingType 2/ColorSpace/DeviceRGB/Coords[{N(g.X1)} {N(g.Y1)} {N(g.X2)} {N(g.Y2)}]/Function {function}/Extend[true true]>>";
    }

    // ---- Text --------------------------------------------------------------------------------------------

    private readonly Dictionary<(string Families, int Weight, bool Italic), string> _families = [];

    /// <summary>The first registered family of the list, otherwise the fallback (generic names never match).</summary>
    private string Family(string[] families, int weight, bool italic)
    {
        var key = (string.Join(',', families), weight, italic);
        if (_families.TryGetValue(key, out var cached))
            return cached;
        var result = fallbackFamily;
        foreach (var family in families)
        {
            if (fonts.Find(family, weight, italic) is not null)
            {
                result = family;
                break;
            }
        }
        _families[key] = result;
        return result;
    }

    private void Text(ContentStream cs, SvgText text)
    {
        foreach (var chunk in text.Chunks)
        {
            var laid = new List<(SvgTextRun Run, TextLayout Layout)>();
            var total = 0.0;
            foreach (var run in chunk.Runs)
            {
                if (run.Size <= 0 || run.Alpha <= 0 || run.Text.Length == 0)
                    continue;
                var style = TextStyle.Default with
                {
                    FontFamily = Family(run.Families, run.Weight, run.Italic),
                    FontSize = run.Size,
                    FontWeight = Math.Clamp((int)Math.Round(run.Weight / 100.0) * 100, 100, 900),
                    Italic = run.Italic,
                    Color = run.Color,
                    LetterSpacing = run.LetterSpacing / run.Size,
                    Underline = run.Underline,
                    Strikethrough = run.LineThrough,
                    LineHeight = 1,
                };
                // Spaces at the ends of a run separate it from the next one: they must take up room, so they
                // become no-break spaces (an ordinary trailing space does not count in a line's width).
                var content = run.Text;
                if (content.StartsWith(' ') || content.EndsWith(' '))
                {
                    var trimmed = content.Trim(' ');
                    content = new string('\u00A0', content.Length - content.TrimStart(' ').Length) + trimmed
                        + new string('\u00A0', trimmed.Length == 0 ? 0 : content.Length - content.TrimEnd(' ').Length);
                }
                var layout = new TextBlock(content, style, TextAlignment.Left, fonts).Layout(1e9);
                if (layout.Lines.Length == 0)
                    continue;
                laid.Add((run, layout));
                total += run.Dx + layout.Lines[0].Width;
            }
            if (laid.Count == 0)
                continue;

            var x = chunk.Anchor switch
            {
                "middle" => chunk.X - total / 2,
                "end" => chunk.X - total,
                _ => chunk.X,
            };
            var y = chunk.Y;
            foreach (var (run, layout) in laid)
            {
                x += run.Dx;
                y += run.Dy;
                var line = layout.Lines[0];
                var top = y - BaselineOffset(run.Baseline, line, run.Size);
                cs.SaveState();
                if (run.Alpha < 1)
                    cs.SetGraphicsState(document.GetAlphaState(run.Alpha, run.Alpha));
                TextRenderer.Draw(cs, document, layout, 0, 1, x, top, line.Width, TextAlignment.Left, trace, tracePage);
                cs.RestoreState();
                x += line.Width;
            }
        }
    }

    /// <summary>Distance from the top of the line to the point that sits on the text's y (dominant-baseline).</summary>
    private static double BaselineOffset(string baseline, TextLine line, double size) => baseline switch
    {
        "middle" or "central" or "mathematical" => line.Baseline - size * 0.3,
        "hanging" or "text-before-edge" or "text-top" or "before-edge" => line.Baseline - size * 0.8,
        "text-after-edge" or "ideographic" or "text-bottom" or "after-edge" => line.Baseline + size * 0.2,
        _ => line.Baseline,
    };

    // ---- Images ------------------------------------------------------------------------------------------

    private void Raster(ContentStream cs, SvgRaster raster)
    {
        var image = raster.Image;
        var map = SvgValues.ViewBox((0, 0, image.Width, image.Height), raster.Width, raster.Height, raster.PreserveAspectRatio);
        cs.SaveState();
        cs.Rectangle(raster.X, raster.Y, raster.Width, raster.Height);
        cs.Clip();
        if (raster.Alpha < 1)
            cs.SetGraphicsState(document.GetAlphaState(raster.Alpha, raster.Alpha));
        var (x, y) = map.Apply(0, 0);
        var (x2, y2) = map.Apply(image.Width, image.Height);
        cs.DrawImage(document.GetImage(image), raster.X + x, raster.Y + y, x2 - x, y2 - y);
        cs.RestoreState();
    }
}
