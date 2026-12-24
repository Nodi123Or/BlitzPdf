using System.Globalization;
using System.Text;
using BlitzPdf.Fonts;
using BlitzPdf.Images;

namespace BlitzPdf.Rendering;

/// <summary>
/// Writes a page as a standalone SVG document (units: pt, y pointing down). Shapes keep their own coordinates and
/// carry the transformation as an attribute; clips are nested groups; text is glyph outlines defined once in
/// &lt;defs&gt; and placed with &lt;use&gt;, so the file needs no fonts and matches the PDF exactly; images are embedded
/// as data URIs (the original PNG or JPEG file), each once.
/// </summary>
internal sealed class SvgBackend(double width, double height) : RenderBackend
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly StringBuilder _defs = new(4096);
    private readonly StringBuilder _body = new(16 * 1024);
    private readonly List<int> _openGroups = [0];
    private readonly Dictionary<GlyphOutlineCache, int> _fonts = [];
    private readonly HashSet<int> _glyphs = [];
    private readonly Dictionary<CapturedImage, int> _images = [];
    private int _nextId;

    /// <summary>The transformation from PDF page space (origin bottom left) to the SVG's (origin top left).</summary>
    public Affine BaseTransform => new(1, 0, 0, -1, 0, height);

    public string Finish()
    {
        for (var level = _openGroups.Count - 1; level >= 0; level--)
            CloseGroups(level);
        var sb = new StringBuilder(_defs.Length + _body.Length + 256);
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"");
        Number(sb, width);
        sb.Append("pt\" height=\"");
        Number(sb, height);
        sb.Append("pt\" viewBox=\"0 0 ");
        Number(sb, width);
        sb.Append(' ');
        Number(sb, height);
        sb.Append("\">\n");
        if (_defs.Length > 0)
            sb.Append("<defs>\n").Append(_defs).Append("</defs>\n");
        sb.Append(_body);
        sb.Append("</svg>\n");
        return sb.ToString();
    }

    // ---- State ---------------------------------------------------------------------------------------

    public override void Save() => _openGroups.Add(0);

    public override void Restore()
    {
        if (_openGroups.Count <= 1)
            return;
        CloseGroups(_openGroups.Count - 1);
        _openGroups.RemoveAt(_openGroups.Count - 1);
    }

    private void CloseGroups(int level)
    {
        for (var i = _openGroups[level]; i > 0; i--)
            _body.Append("</g>\n");
        _openGroups[level] = 0;
    }

    public override void Clip(PathData path, in Affine transform, bool evenOdd)
    {
        var id = ++_nextId;
        _body.Append("<clipPath id=\"c").Append(id).Append("\">");
        Shape(_body, path, transform);
        if (evenOdd)
            _body.Append(" clip-rule=\"evenodd\"");
        _body.Append("/></clipPath>\n<g clip-path=\"url(#c").Append(id).Append(")\">\n");
        _openGroups[^1]++;
    }

    // ---- Shapes --------------------------------------------------------------------------------------

    public override void Fill(PathData path, in Affine transform, bool evenOdd, Color color, double alpha)
    {
        if (alpha <= 0)
            return;
        Shape(_body, path, transform);
        FillAttributes(color, alpha, evenOdd && !path.IsRectangle);
        _body.Append("/>\n");
    }

    public override void Stroke(PathData path, in Affine transform, in StrokeStyle style, Color color, double alpha)
    {
        if (alpha <= 0)
            return;
        Shape(_body, path, transform);
        _body.Append(" fill=\"none\"");
        StrokeAttributes(path, style, color, alpha);
        _body.Append("/>\n");
    }

    public override void FillAndStroke(PathData path, in Affine transform, bool evenOdd, Color fill, double fillAlpha,
        in StrokeStyle style, Color stroke, double strokeAlpha)
    {
        Shape(_body, path, transform);
        if (fillAlpha > 0)
            FillAttributes(fill, fillAlpha, evenOdd && !path.IsRectangle);
        else
            _body.Append(" fill=\"none\"");
        if (strokeAlpha > 0)
            StrokeAttributes(path, style, stroke, strokeAlpha);
        _body.Append("/>\n");
    }

    private void FillAttributes(Color color, double alpha, bool evenOdd)
    {
        if (color != Color.Black)
        {
            _body.Append(" fill=\"");
            Hex(_body, color);
            _body.Append('"');
        }
        if (alpha < 1)
        {
            _body.Append(" fill-opacity=\"");
            Number(_body, alpha);
            _body.Append('"');
        }
        if (evenOdd)
            _body.Append(" fill-rule=\"evenodd\"");
    }

    private void StrokeAttributes(PathData path, in StrokeStyle style, Color color, double alpha)
    {
        var sb = _body;
        sb.Append(" stroke=\"");
        Hex(sb, color);
        sb.Append("\" stroke-width=\"");
        Number(sb, style.Width > 0 ? style.Width : 0.1); // PDF draws width 0 as the thinnest line; SVG would draw nothing
        sb.Append('"');
        if (alpha < 1)
        {
            sb.Append(" stroke-opacity=\"");
            Number(sb, alpha);
            sb.Append('"');
        }
        if (style.Cap is 1 or 2)
            sb.Append(style.Cap == 1 ? " stroke-linecap=\"round\"" : " stroke-linecap=\"square\"");
        if (style.Join is 1 or 2)
        {
            sb.Append(style.Join == 1 ? " stroke-linejoin=\"round\"" : " stroke-linejoin=\"bevel\"");
        }
        else if (path.Verbs.Length > 2)
        {
            // SVG's default limit is 4, PDF's 10: a corner must be written out.
            sb.Append(" stroke-miterlimit=\"");
            Number(sb, style.MiterLimit > 0 ? style.MiterLimit : 10);
            sb.Append('"');
        }
        if (style.Dash is { Length: > 0 } dash)
        {
            sb.Append(" stroke-dasharray=\"");
            for (var i = 0; i < dash.Length; i++)
            {
                if (i > 0)
                    sb.Append(' ');
                Number(sb, dash[i]);
            }
            sb.Append('"');
            if (style.DashPhase != 0)
            {
                sb.Append(" stroke-dashoffset=\"");
                Number(sb, style.DashPhase);
                sb.Append('"');
            }
        }
    }

    /// <summary>Opens a &lt;rect&gt; or &lt;path&gt; element with its geometry and transformation (the caller closes it).</summary>
    private static void Shape(StringBuilder sb, PathData path, in Affine transform)
    {
        if (path.IsRectangle)
        {
            var (x, y, w, h) = path.RectangleBounds;
            if (w < 0)
                (x, w) = (x + w, -w);
            if (h < 0)
                (y, h) = (y + h, -h);
            sb.Append("<rect x=\"");
            Number(sb, x);
            sb.Append("\" y=\"");
            Number(sb, y);
            sb.Append("\" width=\"");
            Number(sb, w);
            sb.Append("\" height=\"");
            Number(sb, h);
            sb.Append('"');
        }
        else
        {
            sb.Append("<path d=\"");
            var coords = path.Coords;
            var c = 0;
            foreach (var verb in path.Verbs)
            {
                switch (verb)
                {
                    case PathData.Move:
                        sb.Append('M');
                        Numbers(sb, coords.Slice(c, 2));
                        c += 2;
                        break;
                    case PathData.Line:
                        sb.Append('L');
                        Numbers(sb, coords.Slice(c, 2));
                        c += 2;
                        break;
                    case PathData.Cubic:
                        sb.Append('C');
                        Numbers(sb, coords.Slice(c, 6));
                        c += 6;
                        break;
                    default:
                        sb.Append('Z');
                        break;
                }
            }
            sb.Append('"');
        }
        TransformAttribute(sb, "transform", transform);
    }

    private static void Numbers(StringBuilder sb, ReadOnlySpan<double> values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            if (i > 0)
                sb.Append(' ');
            Number(sb, values[i]);
        }
    }

    private static void TransformAttribute(StringBuilder sb, string attribute, in Affine m)
    {
        if (Math.Abs(m.A - 1) < 1e-7 && Math.Abs(m.B) < 1e-7 && Math.Abs(m.C) < 1e-7 && Math.Abs(m.D - 1) < 1e-7
            && Math.Abs(m.E) < 5e-4 && Math.Abs(m.F) < 5e-4)
            return;
        sb.Append(' ').Append(attribute).Append("=\"");
        Matrix(sb, m);
        sb.Append('"');
    }

    private static void Matrix(StringBuilder sb, in Affine m)
    {
        sb.Append("matrix(");
        Precise(sb, m.A); sb.Append(' ');
        Precise(sb, m.B); sb.Append(' ');
        Precise(sb, m.C); sb.Append(' ');
        Precise(sb, m.D); sb.Append(' ');
        Number(sb, m.E); sb.Append(' ');
        Number(sb, m.F);
        sb.Append(')');
    }

    private static void Number(StringBuilder sb, double value)
    {
        var rounded = Math.Round(value, 3);
        if (rounded == 0)
            sb.Append('0'); // also for -0
        else
            sb.Append(Inv, $"{rounded:0.###}");
    }

    private static void Precise(StringBuilder sb, double value)
    {
        var rounded = Math.Round(value, 8);
        if (rounded == 0)
            sb.Append('0');
        else
            sb.Append(Inv, $"{rounded:0.########}");
    }

    private static void Hex(StringBuilder sb, Color c)
    {
        const string Digits = "0123456789abcdef";
        sb.Append('#');
        sb.Append(Digits[c.R >> 4]).Append(Digits[c.R & 15]);
        sb.Append(Digits[c.G >> 4]).Append(Digits[c.G & 15]);
        sb.Append(Digits[c.B >> 4]).Append(Digits[c.B & 15]);
    }

    // ---- Text ----------------------------------------------------------------------------------------

    public override void DrawGlyphs(GlyphOutlineCache font, double fontSize, in Affine textTransform,
        ReadOnlySpan<ushort> glyphs, ReadOnlySpan<double> offsets, Color color, double alpha)
    {
        if (alpha <= 0 || fontSize == 0)
            return;
        if (!_fonts.TryGetValue(font, out var fontIndex))
        {
            fontIndex = _fonts.Count;
            _fonts.Add(font, fontIndex);
        }
        var unit = fontSize / font.Face.UnitsPerEm;
        var opened = false;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var glyph = glyphs[i];
            var outline = font.Get(glyph);
            if (outline.IsEmpty)
                continue;
            if (_glyphs.Add(fontIndex << 16 | glyph))
            {
                _defs.Append("<path id=\"g").Append(fontIndex).Append('_').Append(glyph).Append("\" d=\"")
                    .Append(outline.SvgPath).Append("\"/>\n");
            }
            if (!opened)
            {
                // Font units (y up) → text space → page: one group per run, glyphs placed along its x axis.
                opened = true;
                _body.Append("<g transform=\"");
                Matrix(_body, new Affine(unit * textTransform.A, unit * textTransform.B, unit * textTransform.C, unit * textTransform.D,
                    textTransform.E, textTransform.F));
                _body.Append('"');
                FillAttributes(color, alpha, false);
                _body.Append('>');
            }
            _body.Append("<use xlink:href=\"#g").Append(fontIndex).Append('_').Append(glyph).Append('"');
            var x = Math.Round(offsets[i] / unit, 2);
            if (x != 0)
                _body.Append(" x=\"").Append(Inv, $"{x:0.##}").Append('"');
            _body.Append("/>");
        }
        if (opened)
            _body.Append("</g>\n");
    }

    // ---- Images and gradients ------------------------------------------------------------------------

    public override void DrawImage(CapturedImage image, in Affine transform, double alpha)
    {
        if (alpha <= 0)
            return;
        var source = image.Source;
        if (!_images.TryGetValue(image, out var id))
        {
            id = ++_nextId;
            _images.Add(image, id);
            _defs.Append("<image id=\"i").Append(id).Append("\" width=\"").Append(source.Width).Append("\" height=\"").Append(source.Height)
                .Append("\" preserveAspectRatio=\"none\" xlink:href=\"data:")
                .Append(source.Format == ImageFormat.Jpeg ? "image/jpeg" : "image/png").Append(";base64,")
                .Append(Convert.ToBase64String(source.SourceData)).Append("\"/>\n");
        }
        // Image pixels (y down) → unit square (y up) → page.
        var placed = new Affine(1.0 / source.Width, 0, 0, -1.0 / source.Height, 0, 1).Then(transform);
        _body.Append("<use xlink:href=\"#i").Append(id).Append('"');
        TransformAttribute(_body, "transform", placed);
        if (alpha < 1)
        {
            _body.Append(" opacity=\"");
            Number(_body, alpha);
            _body.Append('"');
        }
        _body.Append("/>\n");
    }

    public override void PaintShading(CapturedShading shading, in Affine transform, double alpha)
    {
        if (alpha <= 0)
            return;
        var id = ++_nextId;
        var c = shading.Coords;
        var element = shading.Radial ? "radialGradient" : "linearGradient";
        _defs.Append('<').Append(element).Append(" id=\"s").Append(id).Append("\" gradientUnits=\"userSpaceOnUse\"");
        if (shading.Radial)
        {
            Attribute(_defs, "fx", c[0]);
            Attribute(_defs, "fy", c[1]);
            if (c[2] > 0)
                Attribute(_defs, "fr", c[2]);
            Attribute(_defs, "cx", c[3]);
            Attribute(_defs, "cy", c[4]);
            Attribute(_defs, "r", c[5]);
        }
        else
        {
            Attribute(_defs, "x1", c[0]);
            Attribute(_defs, "y1", c[1]);
            Attribute(_defs, "x2", c[2]);
            Attribute(_defs, "y2", c[3]);
        }
        TransformAttribute(_defs, "gradientTransform", transform);
        _defs.Append('>');
        foreach (var (offset, color) in shading.Stops)
        {
            _defs.Append("<stop offset=\"");
            _defs.Append(Inv, $"{Math.Round(offset, 5):0.#####}");
            _defs.Append("\" stop-color=\"");
            Hex(_defs, color);
            _defs.Append("\"/>");
        }
        _defs.Append("</").Append(element).Append(">\n");

        // The shading covers the whole clip: a rectangle over the page, cut by the enclosing clip groups.
        _body.Append("<rect x=\"0\" y=\"0\" width=\"");
        Number(_body, width);
        _body.Append("\" height=\"");
        Number(_body, height);
        _body.Append("\" fill=\"url(#s").Append(id).Append(")\"");
        if (alpha < 1)
        {
            _body.Append(" fill-opacity=\"");
            Number(_body, alpha);
            _body.Append('"');
        }
        _body.Append("/>\n");
    }

    private static void Attribute(StringBuilder sb, string name, double value)
    {
        sb.Append(' ').Append(name).Append("=\"");
        sb.Append(Inv, $"{Math.Round(value, 5):0.#####}");
        sb.Append('"');
    }
}
