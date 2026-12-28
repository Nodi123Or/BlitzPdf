using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace BlitzPdf.Svg;

/// <summary>
/// Reads an SVG document into an <see cref="SvgDrawing"/>. Supported: svg (nested too), g, a, switch, defs, symbol,
/// use, path, rect, circle, ellipse, line, polyline, polygon, text, tspan, textPath (as plain text), image (PNG and
/// JPEG, data URIs or files next to the SVG), linearGradient, radialGradient, clipPath, style (simple selectors),
/// pattern, marker, presentation attributes and the style attribute. Elements that cannot be drawn in PDF without
/// rasterizing (filter, mask, foreignObject, script, animation) are skipped.
/// </summary>
internal sealed class SvgParser
{
    private const string XLink = "http://www.w3.org/1999/xlink";
    private const int MaxDepth = 256;
    private const int MaxUseDepth = 32;

    private readonly Dictionary<string, XElement> _ids = new(StringComparer.Ordinal);
    private readonly SvgCss _css = new();
    private readonly SvgBudget _budget = new();
    private readonly Dictionary<XElement, SvgStyle> _styles = [];
    private readonly HashSet<XElement> _useStack = [];
    private readonly string? _baseDirectory;
    private int _useDepth;

    private SvgParser(string? baseDirectory) => _baseDirectory = baseDirectory;

    /// <summary>Viewport size for percentages: width, height and the normalized diagonal.</summary>
    private readonly record struct Viewport(double Width, double Height)
    {
        public double Diagonal => Math.Sqrt((Width * Width + Height * Height) / 2);
    }

    public static SvgDrawing Parse(TextReader reader, string? baseDirectory)
    {
        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                MaxCharactersFromEntities = 0,
            };
            using var xml = new ShallowXmlReader(XmlReader.Create(reader, settings));
            document = XDocument.Load(xml, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException e)
        {
            throw new Images.ImageFormatException($"The SVG is not valid XML: {e.Message}", e);
        }
        var root = document.Root;
        if (root is null || root.Name.LocalName != "svg")
            throw new Images.ImageFormatException($"The document is not an SVG image (the root element is <{root?.Name.LocalName}>, expected <svg>).");
        return new SvgParser(baseDirectory).Read(root);
    }

    private SvgDrawing Read(XElement root)
    {
        foreach (var e in root.DescendantsAndSelf())
        {
            if (Attr(e, "id") is { Length: > 0 } id)
                _ids.TryAdd(id, e);
            if (e.Name.LocalName == "style")
                _css.Add(e.Value);
        }

        var viewBox = SvgValues.ViewBoxValue(Attr(root, "viewBox"));
        var width = Size(Attr(root, "width"));
        var height = Size(Attr(root, "height"));
        if (width is null && height is null)
            (width, height) = viewBox is { } vb ? (vb.Width, vb.Height) : (300, 150);
        else if (width is null)
            width = viewBox is { } vb ? height!.Value * vb.Width / vb.Height : 300;
        else if (height is null)
            height = viewBox is { } vb ? width.Value * vb.Height / vb.Width : 150;

        var preserve = Attr(root, "preserveAspectRatio");
        var map = viewBox is { } box ? SvgValues.ViewBox(box, width!.Value, height!.Value, preserve) : Matrix.Identity;
        var viewport = viewBox is { } v ? new Viewport(v.Width, v.Height) : new Viewport(width!.Value, height!.Value);
        var style = StyleOf(root, SvgStyle.Initial);
        var nodes = new List<SvgNode>();
        Children(root, style, style.Opacity, viewport, nodes, 0);
        return new SvgDrawing(width!.Value, height!.Value, map, preserve, nodes);

        // Width and height of the root in px; percentages and invalid values mean "take it from the viewBox".
        static double? Size(string? text) =>
            SvgValues.Length(text) is { } l && l.Unit is SvgUnit.User or SvgUnit.Em or SvgUnit.Ex && l.ToUser(16, 0) is var v && v > 0 ? v : null;
    }

    private static string? Attr(XElement e, string name) => e.Attribute(name)?.Value;

    private static double Number(XElement e, string name, double fallback = 0) =>
        SvgValues.Number(Attr(e, name)) ?? fallback;

    private static double Length(XElement e, string name, SvgStyle style, double reference, double fallback = 0) =>
        SvgValues.Length(Attr(e, name)) is { } l ? l.ToUser(style.FontSize, reference) : fallback;

    // ---- Styles ------------------------------------------------------------------------------------

    private SvgStyle StyleOf(XElement e, SvgStyle parent)
    {
        if (_useStack.Count == 0 && _styles.TryGetValue(e, out var cached))
            return cached;
        var style = parent.Inherit();
        foreach (var a in e.Attributes())
            if (a.Name.Namespace == XNamespace.None && SvgStyle.Properties.Contains(a.Name.LocalName))
                style = style.Apply(a.Name.LocalName, a.Value, parent);
        if (!_css.IsEmpty)
        {
            var classes = (Attr(e, "class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var (name, value) in _css.For(e.Name.LocalName, Attr(e, "id"), classes, _budget))
                style = style.Apply(name, value, parent);
        }
        if (Attr(e, "style") is { } inline)
            foreach (var (name, value) in SvgCss.Declarations(inline))
                style = style.Apply(name, value, parent);
        if (_useStack.Count == 0)
            _styles[e] = style; // inside <use> the parent differs per use, so it is not cached
        return style;
    }

    // ---- Structure -----------------------------------------------------------------------------------

    private void Children(XElement parent, SvgStyle style, double opacity, Viewport viewport, List<SvgNode> output, int depth)
    {
        foreach (var child in parent.Elements())
            if (Element(child, style, opacity, viewport, depth + 1) is { } node)
                output.Add(node);
    }

    private SvgNode? Element(XElement e, SvgStyle parentStyle, double parentOpacity, Viewport viewport, int depth)
    {
        _budget.Charge(e);
        if (depth > MaxDepth)
            return null;
        SvgBudget.CheckStack();
        var name = e.Name.LocalName;
        if (name is "defs" or "clipPath" or "linearGradient" or "radialGradient" or "pattern" or "mask" or "marker" or "symbol"
            or "style" or "title" or "desc" or "metadata" or "script" or "foreignObject" or "filter" or "font" or "font-face"
            or "animate" or "animateTransform" or "animateMotion" or "set" or "cursor" or "view")
            return null;
        if (Attr(e, "requiredExtensions") is { Length: > 0 })
            return null;

        var style = StyleOf(e, parentStyle);
        if (!style.Display)
            return null;
        var opacity = parentOpacity * style.Opacity;
        var transform = SvgValues.Transform(Attr(e, "transform"));

        SvgNode? node = name switch
        {
            "g" or "a" => Group(e, style, opacity, viewport, depth, transform),
            "switch" => Switch(e, style, opacity, viewport, depth, transform),
            "svg" => NestedSvg(e, style, opacity, viewport, depth, transform),
            "use" => Use(e, style, opacity, viewport, depth, transform),
            "path" or "rect" or "circle" or "ellipse" or "line" or "polyline" or "polygon" => Shape(e, style, opacity, viewport, transform),
            "text" => Text(e, style, opacity, viewport, transform),
            "image" => Raster(e, style, opacity, viewport, transform),
            _ => null,
        };
        return node;
    }

    private readonly Dictionary<(XElement Element, Viewport Viewport, int Depth), SvgClip?> _clips = [];

    /// <summary>The clip path of a style; made once for all elements that use it.</summary>
    private SvgClip? ClipOf(SvgStyle style, Viewport viewport, int depth = 0)
    {
        if (style.ClipPath is not { } id || !_ids.TryGetValue(id, out var element) || element.Name.LocalName != "clipPath" || depth > 8)
            return null;
        if (!_clips.TryGetValue((element, viewport, depth), out var clip))
            _clips[(element, viewport, depth)] = clip = Clip(element, viewport, depth);
        return clip;
    }

    private SvgClip Clip(XElement element, Viewport viewport, int depth)
    {
        var clipStyle = StyleOf(element, SvgStyle.Initial);
        var path = new SvgPath();
        var evenOdd = false;
        foreach (var child in element.Elements())
        {
            _budget.Charge(child);
            var childStyle = StyleOf(child, clipStyle);
            if (!childStyle.Display || !childStyle.Visible)
                continue;
            SvgNode? shape = child.Name.LocalName switch
            {
                "use" => Use(child, childStyle, 1, viewport, 0, SvgValues.Transform(Attr(child, "transform"))),
                "text" => null, // text clips are not supported
                _ => Shape(child, childStyle, 1, viewport, SvgValues.Transform(Attr(child, "transform")), clip: true),
            };
            Flatten(shape, Matrix.Identity, path);
            evenOdd |= childStyle.ClipEvenOdd;
        }
        var units = Attr(element, "clipPathUnits") == "objectBoundingBox";
        var own = SvgValues.Transform(Attr(element, "transform"));
        if (!own.IsIdentity)
        {
            var moved = new SvgPath();
            path.AppendTo(moved, own);
            path = moved;
        }
        return new SvgClip
        {
            Path = path,
            EvenOdd = evenOdd,
            BoundingBoxUnits = units,
            Next = ClipOf(clipStyle, viewport, depth + 1),
        };

        static void Flatten(SvgNode? node, Matrix m, SvgPath target)
        {
            switch (node)
            {
                case SvgShape s:
                    s.Path.AppendTo(target, m.Then(s.Transform));
                    break;
                case SvgGroup g:
                    foreach (var child in g.Children)
                        Flatten(child, m.Then(g.Transform), target);
                    break;
            }
        }
    }

    private SvgGroup Group(XElement e, SvgStyle style, double opacity, Viewport viewport, int depth, Matrix transform)
    {
        var group = new SvgGroup { Transform = transform, Clip = ClipOf(style, viewport) };
        Children(e, style, opacity, viewport, group.Children, depth);
        return group;
    }

    /// <summary>&lt;switch&gt;: the first child without unsupported requirements.</summary>
    private SvgGroup Switch(XElement e, SvgStyle style, double opacity, Viewport viewport, int depth, Matrix transform)
    {
        var group = new SvgGroup { Transform = transform, Clip = ClipOf(style, viewport) };
        foreach (var child in e.Elements())
        {
            _budget.Charge(child);
            if (Attr(child, "requiredExtensions") is { Length: > 0 } || Attr(child, "systemLanguage") is { Length: > 0 } language && !language.Split(',').Any(l => l.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (Element(child, style, opacity, viewport, depth + 1) is { } node)
                group.Children.Add(node);
            break;
        }
        return group;
    }

    /// <summary>A nested viewport (&lt;svg&gt; inside the content, or a &lt;symbol&gt; used by &lt;use&gt;).</summary>
    private SvgGroup NestedSvg(XElement e, SvgStyle style, double opacity, Viewport viewport, int depth, Matrix transform,
        double? useWidth = null, double? useHeight = null)
    {
        var x = Length(e, "x", style, viewport.Width);
        var y = Length(e, "y", style, viewport.Height);
        var width = useWidth ?? Length(e, "width", style, viewport.Width, viewport.Width);
        var height = useHeight ?? Length(e, "height", style, viewport.Height, viewport.Height);
        var viewBox = SvgValues.ViewBoxValue(Attr(e, "viewBox"));
        var map = viewBox is { } box ? SvgValues.ViewBox(box, width, height, Attr(e, "preserveAspectRatio")) : Matrix.Identity;
        var inner = viewBox is { } b ? new Viewport(b.Width, b.Height) : new Viewport(width, height);

        var group = new SvgGroup { Transform = map };
        Children(e, style, opacity, inner, group.Children, depth);
        var clipped = style.Overflow is "hidden" or "scroll" or "clip";
        return new SvgGroup
        {
            Transform = transform.Then(Matrix.Translate(x, y)),
            Clip = clipped && width > 0 && height > 0 ? new SvgClip { Path = SvgPath.Rectangle(0, 0, width, height, 0, 0) } : null,
            Children = { group },
        };
    }

    private SvgNode? Use(XElement e, SvgStyle style, double opacity, Viewport viewport, int depth, Matrix transform)
    {
        var href = Attr(e, "href") ?? e.Attribute(XName.Get("href", XLink))?.Value;
        if (href is null || !href.StartsWith('#') || !_ids.TryGetValue(href[1..], out var target))
            return null;
        if (_useStack.Contains(target) || _useDepth >= MaxUseDepth)
            return null; // a reference cycle
        var x = Length(e, "x", style, viewport.Width);
        var y = Length(e, "y", style, viewport.Height);
        _useStack.Add(target);
        _useDepth++;
        try
        {
            SvgNode? content;
            if (target.Name.LocalName == "symbol")
            {
                var w = SvgValues.Length(Attr(e, "width"))?.ToUser(style.FontSize, viewport.Width);
                var h = SvgValues.Length(Attr(e, "height"))?.ToUser(style.FontSize, viewport.Height);
                var symbolStyle = StyleOf(target, style);
                content = NestedSvg(target, symbolStyle, opacity * symbolStyle.Opacity, viewport, depth, SvgValues.Transform(Attr(target, "transform")), w, h);
            }
            else
            {
                content = Element(target, style, opacity, viewport, depth + 1);
            }
            if (content is null)
                return null;
            return new SvgGroup
            {
                Transform = transform.Then(Matrix.Translate(x, y)),
                Clip = ClipOf(style, viewport),
                Children = { content },
            };
        }
        finally
        {
            _useStack.Remove(target);
            _useDepth--;
        }
    }

    // ---- Shapes --------------------------------------------------------------------------------------

    /// <summary>Paths are read once, however often they are used (nothing changes a path that is finished).</summary>
    private readonly Dictionary<XElement, SvgPath?> _paths = [];

    private SvgPath? PathOf(XElement e)
    {
        if (!_paths.TryGetValue(e, out var path))
            _paths[e] = path = e.Name.LocalName == "path"
                ? SvgPath.Parse(Attr(e, "d"))
                : SvgPath.Poly(Attr(e, "points"), close: e.Name.LocalName == "polygon");
        return path;
    }

    private SvgNode? Shape(XElement e, SvgStyle style, double opacity, Viewport viewport, Matrix transform, bool clip = false)
    {
        var w = viewport.Width;
        var h = viewport.Height;
        var d = viewport.Diagonal;
        var path = e.Name.LocalName switch
        {
            "path" or "polyline" or "polygon" => PathOf(e),
            "rect" => RectPath(e, style, w, h),
            "circle" => Length(e, "r", style, d) is var r && r > 0
                ? SvgPath.Ellipse(Length(e, "cx", style, w), Length(e, "cy", style, h), r, r) : null,
            "ellipse" => EllipsePath(e, style, w, h),
            "line" => LinePath(e, style, w, h),
            _ => null,
        };
        if (path is null || path.IsEmpty)
            return null;
        if (clip)
            return new SvgShape { Path = path, Transform = transform };

        var visible = style.Visible;
        var fill = visible ? Resolve(style.Fill, style, viewport, style.FillOpacity * opacity) : null;
        var stroke = visible ? Resolve(style.Stroke, style, viewport) : null;
        var strokeWidth = style.StrokeWidth.ToUser(style.FontSize, d);
        if (strokeWidth <= 0)
            stroke = null;
        if (e.Name.LocalName == "line")
            fill = null; // a line has no area
        var markers = visible ? Markers(e, path, style, opacity, strokeWidth) : null;
        if (fill is null && stroke is null && markers is null)
            return null;

        double[]? dash = null;
        if (style.Dash is { } pattern)
        {
            _budget.Charge(pattern.Length);
            dash = [.. pattern.Select(l => l.ToUser(style.FontSize, d))];
            if (dash.Length % 2 == 1)
                dash = [.. dash, .. dash]; // an odd list repeats (SVG)
        }
        var clipPath = ClipOf(style, viewport);
        var shape = new SvgShape
        {
            Path = path,
            Transform = markers is null ? transform : Matrix.Identity,
            Clip = markers is null ? clipPath : null,
            Fill = fill?.Fill,
            FillAlpha = (fill?.Alpha ?? 1) * style.FillOpacity * opacity,
            EvenOdd = style.FillEvenOdd,
            Stroke = stroke?.Fill,
            StrokeAlpha = (stroke?.Alpha ?? 1) * style.StrokeOpacity * opacity,
            StrokeWidth = strokeWidth,
            LineCap = style.LineCap,
            LineJoin = style.LineJoin,
            MiterLimit = style.MiterLimit,
            Dash = dash,
            DashOffset = style.DashOffset.ToUser(style.FontSize, d),
        };
        if (markers is null)
            return shape;
        var group = new SvgGroup { Transform = transform, Clip = clipPath, Children = { shape } };
        group.Children.AddRange(markers);
        return group;
    }

    // ---- Markers -------------------------------------------------------------------------------------

    private int _markerDepth;

    /// <summary>The markers of a path, line, polyline or polygon at its points; null if it has none.</summary>
    private List<SvgNode>? Markers(XElement e, SvgPath path, SvgStyle style, double opacity, double strokeWidth)
    {
        if (style.MarkerStart is null && style.MarkerMid is null && style.MarkerEnd is null
            || e.Name.LocalName is not ("path" or "line" or "polyline" or "polygon") || _markerDepth >= 2)
            return null;
        var start = Marker(style.MarkerStart, opacity);
        var mid = Marker(style.MarkerMid, opacity);
        var end = Marker(style.MarkerEnd, opacity);
        if (start is null && mid is null && end is null)
            return null;

        var result = new List<SvgNode>();
        var points = path.Vertices();
        for (var i = 0; i < points.Count; i++)
        {
            if (i == 0)
                Place(start, points[i], first: true);
            if (i > 0 && i < points.Count - 1)
                Place(mid, points[i], first: false);
            if (i == points.Count - 1)
                Place(end, points[i], first: false);
        }
        return result.Count == 0 ? null : result;

        void Place((XElement Element, SvgGroup Content, bool ByStroke, long Cost)? marker, (double X, double Y, double Angle) at, bool first)
        {
            if (marker is not { } m)
                return;
            var angle = Attr(m.Element, "orient")?.Trim() switch
            {
                "auto" => at.Angle,
                "auto-start-reverse" => first ? at.Angle + 180 : at.Angle,
                { } text when text.EndsWith("deg", StringComparison.OrdinalIgnoreCase) => SvgValues.Number(text[..^3]) ?? 0,
                var text => SvgValues.Number(text) ?? 0,
            };
            var scale = m.ByStroke ? strokeWidth : 1;
            if (scale <= 0)
                return;
            _budget.Charge(m.Cost);
            result.Add(new SvgGroup
            {
                Transform = Matrix.Translate(at.X, at.Y).Then(Matrix.Rotate(angle)).Then(Matrix.Scale(scale, scale)),
                Children = { m.Content },
            });
        }
    }

    /// <summary>The content of a marker with its reference point at (0, 0).</summary>
    private (XElement Element, SvgGroup Content, bool ByStroke, long Cost)? Marker(string? id, double opacity)
    {
        if (id is null || !_ids.TryGetValue(id, out var element) || element.Name.LocalName != "marker")
            return null;
        var style = StyleOf(element, SvgStyle.Initial);
        var width = Length(element, "markerWidth", style, 3, 3);
        var height = Length(element, "markerHeight", style, 3, 3);
        if (!style.Display || width <= 0 || height <= 0)
            return null;
        var viewBox = SvgValues.ViewBoxValue(Attr(element, "viewBox"));
        var map = viewBox is { } box ? SvgValues.ViewBox(box, width, height, Attr(element, "preserveAspectRatio")) : Matrix.Identity;
        var size = viewBox is { } b ? new Viewport(b.Width, b.Height) : new Viewport(width, height);
        var (refX, refY) = map.Apply(Reference("refX", size.Width), Reference("refY", size.Height));

        var content = new SvgGroup { Transform = map };
        var before = _budget.Left;
        _budget.Charge(element);
        _markerDepth++;
        Children(element, style, opacity * style.Opacity, size, content.Children, 0);
        _markerDepth--;
        if (content.Children.Count == 0)
            return null;
        var clipped = style.Overflow is "hidden" or "scroll" or "clip";
        return (element, new SvgGroup
        {
            Transform = Matrix.Translate(-refX, -refY),
            Clip = clipped ? new SvgClip { Path = SvgPath.Rectangle(0, 0, width, height, 0, 0) } : null,
            Children = { content },
        }, Attr(element, "markerUnits") != "userSpaceOnUse", before - _budget.Left);

        double Reference(string name, double extent) => Attr(element, name)?.Trim() switch
        {
            "left" or "top" => 0,
            "center" => extent / 2,
            "right" or "bottom" => extent,
            _ => Length(element, name, style, extent),
        };
    }

    private static SvgPath? RectPath(XElement e, SvgStyle style, double w, double h)
    {
        var width = Length(e, "width", style, w);
        var height = Length(e, "height", style, h);
        if (width <= 0 || height <= 0)
            return null;
        var rx = SvgValues.Length(Attr(e, "rx"))?.ToUser(style.FontSize, w);
        var ry = SvgValues.Length(Attr(e, "ry"))?.ToUser(style.FontSize, h);
        var (cornerX, cornerY) = (rx ?? ry ?? 0, ry ?? rx ?? 0);
        return SvgPath.Rectangle(Length(e, "x", style, w), Length(e, "y", style, h), width, height, Math.Max(0, cornerX), Math.Max(0, cornerY));
    }

    private static SvgPath? EllipsePath(XElement e, SvgStyle style, double w, double h)
    {
        var rx = SvgValues.Length(Attr(e, "rx"))?.ToUser(style.FontSize, w);
        var ry = SvgValues.Length(Attr(e, "ry"))?.ToUser(style.FontSize, h);
        (rx, ry) = (rx ?? ry, ry ?? rx); // "auto"
        return rx is > 0 && ry is > 0 ? SvgPath.Ellipse(Length(e, "cx", style, w), Length(e, "cy", style, h), rx.Value, ry.Value) : null;
    }

    private static SvgPath LinePath(XElement e, SvgStyle style, double w, double h)
    {
        var p = new SvgPath();
        p.MoveTo(Length(e, "x1", style, w), Length(e, "y1", style, h));
        p.LineTo(Length(e, "x2", style, w), Length(e, "y2", style, h));
        return p;
    }

    // ---- Paint -----------------------------------------------------------------------------------------

    /// <param name="opacity">The opacity of the fill: a pattern takes it into its content, so the fill itself has none.</param>
    private (SvgFill Fill, double Alpha)? Resolve(SvgPaint paint, SvgStyle style, Viewport viewport, double opacity = 1)
    {
        switch (paint)
        {
            case SvgPaint.ColorPaint c:
                return c.Alpha > 0 ? (new SvgFill.Solid(c.Color), c.Alpha) : null;
            case SvgPaint.CurrentColor:
                return style.CurrentColorAlpha > 0 ? (new SvgFill.Solid(style.CurrentColor), style.CurrentColorAlpha) : null;
            case SvgPaint.Reference r:
                if (_ids.TryGetValue(r.Id, out var element) && GradientOf(element, viewport) is { } gradient)
                {
                    if (gradient.Stops.Count == 0)
                        return null;
                    if (gradient.Stops.Count == 1)
                        return (new SvgFill.Solid(gradient.Stops[0].Color), gradient.Stops[0].Alpha);
                    return (new SvgFill.Gradient(gradient), gradient.Alpha);
                }
                if (element?.Name.LocalName == "pattern")
                    return Pattern(element, viewport, opacity) is { } pattern ? (new SvgFill.Pattern(pattern), 1) : null;
                return Resolve(r.Fallback, style, viewport, opacity);
            default:
                return null;
        }
    }

    private readonly Dictionary<(XElement Element, Viewport Viewport, double Opacity, int Depth), SvgPattern?> _patterns = [];
    private readonly Dictionary<(XElement Element, Viewport Viewport), SvgGradient?> _gradients = [];
    private int _patternDepth;

    /// <summary>The element and the ones its href leads to: attributes and content not set come from there.</summary>
    private List<XElement> References(XElement element)
    {
        var chain = new List<XElement>();
        for (var e = element; e is not null && chain.Count < 16 && !chain.Contains(e);)
        {
            chain.Add(e);
            var href = Attr(e, "href") ?? e.Attribute(XName.Get("href", XLink))?.Value;
            e = href is { Length: > 1 } && href[0] == '#' && _ids.TryGetValue(href[1..], out var next) ? next : null;
        }
        return chain;
    }

    /// <summary>A pattern with its content; null (nothing is painted) if it has no area or uses itself.</summary>
    private SvgPattern? Pattern(XElement element, Viewport viewport, double opacity)
    {
        if (_patternDepth >= 3)
            return null;
        if (_patterns.TryGetValue((element, viewport, opacity, _patternDepth), out var known))
            return known;
        _budget.Charge(element);
        var chain = References(element);
        string? Get(string attribute) => chain.Select(e => Attr(e, attribute)).FirstOrDefault(v => v is not null);

        var userSpace = Get("patternUnits") == "userSpaceOnUse";
        double Coordinate(string attribute, double reference) => SvgValues.Length(Get(attribute)) is not { } length ? 0
            : userSpace ? length.ToUser(16, reference) : length.Unit == SvgUnit.Percent ? length.Value / 100 : length.Value;

        var viewBox = SvgValues.ViewBoxValue(Get("viewBox"));
        var pattern = new SvgPattern
        {
            Tile = (Coordinate("x", viewport.Width), Coordinate("y", viewport.Height), Coordinate("width", viewport.Width), Coordinate("height", viewport.Height)),
            UserSpace = userSpace,
            ContentInBounds = Get("patternContentUnits") == "objectBoundingBox",
            ViewBox = viewBox,
            PreserveAspectRatio = Get("preserveAspectRatio"),
            Transform = SvgValues.Transform(Get("patternTransform")),
        };
        if (pattern.Tile.Width > 0 && pattern.Tile.Height > 0 && chain.FirstOrDefault(e => e.Elements().Any()) is { } source)
        {
            _patternDepth++;
            Children(source, StyleOf(source, SvgStyle.Initial), opacity, viewBox is { } b ? new Viewport(b.Width, b.Height) : viewport, pattern.Nodes, 0);
            _patternDepth--;
        }
        var result = pattern.Nodes.Count == 0 ? null : pattern;
        _patterns[(element, viewport, opacity, _patternDepth)] = result;
        return result;
    }

    /// <summary>A gradient is made once for all shapes that use it.</summary>
    private SvgGradient? GradientOf(XElement element, Viewport viewport)
    {
        if (!_gradients.TryGetValue((element, viewport), out var gradient))
            _gradients[(element, viewport)] = gradient = Gradient(element, viewport);
        return gradient;
    }

    /// <summary>A gradient with its attributes and stops, following href chains (attributes not set are inherited).</summary>
    private SvgGradient? Gradient(XElement element, Viewport viewport)
    {
        var name = element.Name.LocalName;
        if (name is not ("linearGradient" or "radialGradient"))
            return null;
        var radial = name == "radialGradient";

        var chain = References(element); // attributes and stops may come from referenced gradients
        string? Get(string attribute) => chain.Select(e => Attr(e, attribute)).FirstOrDefault(v => v is not null);

        var userSpace = Get("gradientUnits") == "userSpaceOnUse";
        double Coordinate(string attribute, string fallback, double reference)
        {
            var length = SvgValues.Length(Get(attribute) ?? fallback);
            if (length is not { } l)
                length = SvgValues.Length(fallback)!;
            return userSpace ? length.Value.ToUser(16, reference) : length.Value.Unit == SvgUnit.Percent ? length.Value.Value / 100 : length.Value.Value;
        }

        foreach (var e in chain)
            _budget.Charge(e.Elements().Count());
        var stopsElement = chain.FirstOrDefault(e => e.Elements().Any(c => c.Name.LocalName == "stop"));
        var stops = new List<(double, Color, double)>();
        if (stopsElement is not null)
        {
            var gradientStyle = StyleOf(stopsElement, SvgStyle.Initial);
            var last = 0.0;
            foreach (var stop in stopsElement.Elements().Where(c => c.Name.LocalName == "stop"))
            {
                _budget.Charge(stop);
                var s = StyleOf(stop, gradientStyle);
                var offsetText = Attr(stop, "offset")?.Trim() ?? "0";
                var offset = offsetText.EndsWith('%') ? (SvgValues.Number(offsetText[..^1]) ?? 0) / 100 : SvgValues.Number(offsetText) ?? 0;
                offset = Math.Max(last, Math.Clamp(offset, 0, 1));
                last = offset;
                stops.Add((offset, s.StopColor, s.StopOpacity));
            }
        }

        var w = viewport.Width;
        var h = viewport.Height;
        if (radial)
        {
            var cx = Coordinate("cx", "50%", w);
            var cy = Coordinate("cy", "50%", h);
            var r = Coordinate("r", "50%", viewport.Diagonal);
            var fx = Get("fx") is null ? cx : Coordinate("fx", "50%", w);
            var fy = Get("fy") is null ? cy : Coordinate("fy", "50%", h);
            return new SvgGradient
            {
                Radial = true,
                UserSpace = userSpace,
                Transform = SvgValues.Transform(Get("gradientTransform")),
                X1 = fx,
                Y1 = fy,
                X2 = cx,
                Y2 = cy,
                R = Math.Max(0, r),
                Stops = stops,
            };
        }
        return new SvgGradient
        {
            UserSpace = userSpace,
            Transform = SvgValues.Transform(Get("gradientTransform")),
            X1 = Coordinate("x1", "0%", w),
            Y1 = Coordinate("y1", "0%", h),
            X2 = Coordinate("x2", "100%", w),
            Y2 = Coordinate("y2", "0%", h),
            Stops = stops,
        };
    }

    // ---- Text --------------------------------------------------------------------------------------------

    private SvgText? Text(XElement e, SvgStyle style, double opacity, Viewport viewport, Matrix transform)
    {
        var text = new SvgText { Transform = transform, Clip = ClipOf(style, viewport) };
        var chunk = new SvgTextChunk
        {
            X = First(e, "x", style, viewport.Width) ?? 0,
            Y = First(e, "y", style, viewport.Height) ?? 0,
            Anchor = style.TextAnchor,
        };
        chunk.X += First(e, "dx", style, viewport.Width) ?? 0;
        chunk.Y += First(e, "dy", style, viewport.Height) ?? 0;
        text.Chunks.Add(chunk);
        Content(e, style, opacity, viewport, text, 0);

        // Whitespace (xml:space="default"): collapsed inside the runs, trimmed at the ends of each chunk.
        foreach (var c in text.Chunks)
        {
            if (c.Runs.Count == 0)
                continue;
            c.Runs[0].Text = c.Runs[0].Text.TrimStart();
            c.Runs[^1].Text = c.Runs[^1].Text.TrimEnd();
            for (var i = 1; i < c.Runs.Count; i++)
                if (c.Runs[i - 1].Text.EndsWith(' ') && c.Runs[i].Text.StartsWith(' '))
                    c.Runs[i].Text = c.Runs[i].Text.TrimStart();
            c.Runs.RemoveAll(r => r.Text.Length == 0);
        }
        text.Chunks.RemoveAll(c => c.Runs.Count == 0);
        return text.Chunks.Count == 0 ? null : text;
    }

    private void Content(XElement e, SvgStyle style, double opacity, Viewport viewport, SvgText text, int depth)
    {
        if (depth > 32)
            return;
        foreach (var node in e.Nodes())
        {
            if (node is XElement inner)
                _budget.Charge(inner);
            switch (node)
            {
                case XText t:
                    _budget.Charge(t.Value.Length);
                    AddRun(text.Chunks[^1], Collapse(t.Value), style, opacity, viewport, 0, 0);
                    break;
                case XElement child when child.Name.LocalName is "tspan" or "textPath" or "a":
                {
                    var childStyle = StyleOf(child, style);
                    if (!childStyle.Display)
                        break;
                    var x = First(child, "x", childStyle, viewport.Width);
                    var y = First(child, "y", childStyle, viewport.Height);
                    var dx = First(child, "dx", childStyle, viewport.Width) ?? 0;
                    var dy = First(child, "dy", childStyle, viewport.Height) ?? 0;
                    if (x is not null || y is not null)
                    {
                        // An absolute position starts a new chunk (it is anchored on its own).
                        var previous = text.Chunks[^1];
                        text.Chunks.Add(new SvgTextChunk
                        {
                            X = (x ?? Advance(previous)) + dx,
                            Y = (y ?? previous.Y + previous.Runs.Sum(r => r.Dy)) + dy,
                            Anchor = childStyle.TextAnchor,
                        });
                        (dx, dy) = (0, 0);
                    }
                    var start = text.Chunks[^1].Runs.Count;
                    Content(child, childStyle, opacity * childStyle.Opacity, viewport, text, depth + 1);
                    var runs = text.Chunks[^1].Runs;
                    if ((dx != 0 || dy != 0) && start < runs.Count)
                    {
                        var first = runs[start];
                        runs[start] = new SvgTextRun
                        {
                            Text = first.Text, Families = first.Families, Size = first.Size, Weight = first.Weight, Italic = first.Italic,
                            Color = first.Color, Alpha = first.Alpha, LetterSpacing = first.LetterSpacing, Underline = first.Underline,
                            LineThrough = first.LineThrough, Baseline = first.Baseline, Dx = first.Dx + dx, Dy = first.Dy + dy,
                        };
                    }
                    break;
                }
            }
        }

        // Without fonts the width of the previous chunk is unknown; a following tspan with only y continues at its x.
        static double Advance(SvgTextChunk chunk) => chunk.X;
    }

    private void AddRun(SvgTextChunk chunk, string content, SvgStyle style, double opacity, Viewport viewport, double dx, double dy)
    {
        if (content.Length == 0 || !style.Visible)
            return;
        var fill = Resolve(style.Fill, style, viewport);
        if (fill is null)
            return; // stroked-only text is not drawn
        _budget.Charge(SvgBudget.Element + style.FontFamily.Length);
        var color = fill.Value.Fill switch
        {
            SvgFill.Solid s => s.Color,
            SvgFill.Gradient g => g.Value.AverageColor,
            SvgFill.Pattern p => p.Value.Color,
            _ => Color.Black,
        };
        chunk.Runs.Add(new SvgTextRun
        {
            Text = content,
            Families = style.FontFamily,
            Size = style.FontSize,
            Weight = style.FontWeight,
            Italic = style.Italic,
            Color = color,
            Alpha = fill.Value.Alpha * style.FillOpacity * opacity,
            LetterSpacing = style.LetterSpacing,
            Underline = style.Underline,
            LineThrough = style.LineThrough,
            Baseline = style.Baseline,
            Dx = dx,
            Dy = dy,
        });
    }

    /// <summary>The first value of a coordinate list such as x="10 17.5 24" (per-glyph positions are not used).</summary>
    private static double? First(XElement e, string name, SvgStyle style, double reference)
    {
        var text = Attr(e, name);
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var first = text.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return SvgValues.Length(first)?.ToUser(style.FontSize, reference);
    }

    private static string Collapse(string text)
    {
        var b = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (c is '\n' or '\r')
                continue;
            if (c is ' ' or '\t')
            {
                if (!space)
                    b.Append(' ');
                space = true;
                continue;
            }
            b.Append(c);
            space = false;
        }
        return b.ToString();
    }

    // ---- Images ------------------------------------------------------------------------------------------

    private SvgRaster? Raster(XElement e, SvgStyle style, double opacity, Viewport viewport, Matrix transform)
    {
        if (!style.Visible)
            return null;
        var href = (Attr(e, "href") ?? e.Attribute(XName.Get("href", XLink))?.Value)?.Trim();
        if (string.IsNullOrEmpty(href))
            return null;
        if (!_images.TryGetValue(href, out var image))
            _images[href] = image = Load(href);
        if (image is null)
            return null;

        var width = SvgValues.Length(Attr(e, "width"))?.ToUser(style.FontSize, viewport.Width);
        var height = SvgValues.Length(Attr(e, "height"))?.ToUser(style.FontSize, viewport.Height);
        // A missing size comes from the image (in px at 96 dpi), keeping its aspect ratio.
        (width, height) = (width, height) switch
        {
            (null, null) => (image.Width, image.Height),
            (null, { } hh) => (hh * image.AspectRatio, hh),
            ({ } ww, null) => (ww, ww / image.AspectRatio),
            var both => both,
        };
        if (width <= 0 || height <= 0)
            return null;
        return new SvgRaster
        {
            Image = image,
            Transform = transform,
            Clip = ClipOf(style, viewport),
            X = Length(e, "x", style, viewport.Width),
            Y = Length(e, "y", style, viewport.Height),
            Width = width!.Value,
            Height = height!.Value,
            PreserveAspectRatio = Attr(e, "preserveAspectRatio"),
            Alpha = opacity,
        };
    }

    private readonly Dictionary<string, Images.Image?> _images = new(StringComparer.Ordinal);

    /// <summary>
    /// The image behind a data URI or a relative path; null when there is none to show. Only files in the folder of the
    /// SVG and below it are read, and remote URLs are never fetched.
    /// </summary>
    private Images.Image? Load(string href)
    {
        try
        {
            if (href.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = href.IndexOf(',');
                if (comma < 0 || !href[..comma].Contains(";base64", StringComparison.OrdinalIgnoreCase))
                    return null;
                return Images.Image.FromBytes(Convert.FromBase64String(href[(comma + 1)..].Trim()));
            }
            if (_baseDirectory is null || href.Contains(':') || href.StartsWith('/') || href.StartsWith('\\'))
                return null;
            var path = Path.GetFullPath(Path.Combine(_baseDirectory, href.Replace('\\', '/')));
            return Templates.TemplatePaths.IsInside(_baseDirectory, path) && File.Exists(path) ? Images.Image.FromFile(path) : null;
        }
        catch (Exception e) when (e is FormatException or Images.ImageFormatException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
