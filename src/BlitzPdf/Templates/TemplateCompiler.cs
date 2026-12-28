using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using BlitzPdf.Fonts;
using BlitzPdf.Text;

namespace BlitzPdf.Templates;

/// <summary>Where an element is located (determines the allowed children).</summary>
internal enum ChildContext { Document, Block, Row, Table, Cells, Grid, Layers, Decoration }

/// <summary>Compiled document.</summary>
internal sealed class CompiledDocument
{
    public required Dictionary<string, (Interpolation Value, SourceLocation Location)> Info { get; init; }
    public required PatchProgram TextStyle { get; init; }
    public required CultureInfo? Culture { get; init; }
    public required FontLibrary? Fonts { get; init; }
    public required Node[] Children { get; init; }
    public required Dictionary<string, ComponentDefinition> Components { get; init; }

    /// <summary><c>image-dpi</c> and <c>image-quality</c> of &lt;document&gt; (0 = not set).</summary>
    public int ImageDpi { get; init; }
    public Images.ImageCompressionQuality ImageQuality { get; init; }

    /// <summary><c>conformance</c>, <c>tagged</c> and <c>outline-from-headings</c> of &lt;document&gt;.</summary>
    public PdfAConformance PdfA { get; init; }
    public PdfUAConformance PdfUA { get; init; }
    public bool Tagged { get; init; }
    public bool OutlineFromHeadings { get; init; } = true;
}

/// <summary>XML (<c>*.blitzpdf.xml</c>) → node tree. An unknown element/attribute or an invalid expression produces an error with line and column.</summary>
internal sealed class TemplateCompiler
{
    private static readonly string[] InfoAttributes = ["title", "author", "subject", "keywords", "creator", "producer", "creation-date", "modified-date", "language"];

    private static readonly HashSet<string> InlineElements = ["span", "page-number", "total-pages", "br", "a", "section-page", "inline"];
    private static readonly HashSet<string> ControlElements = ["foreach", "if", "else", "let", "set"];
    private static readonly HashSet<string> PageMargins = ["margin", "margin-top", "margin-right", "margin-bottom", "margin-left", "margin-vertical", "margin-horizontal", "background"];

    private readonly string? _file;
    private readonly string _baseDirectory;
    private readonly ColorTable _colors = new();
    private readonly Dictionary<string, List<RawAttribute>> _styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ComponentDefinition> _components = new(StringComparer.Ordinal);
    private FontLibrary? _fonts;

    public TemplateCompiler(string? file, string baseDirectory)
    {
        _file = file;
        _baseDirectory = baseDirectory;
    }

    public CompiledDocument Compile(TextReader reader)
    {
        XDocument xml;
        try
        {
            using var xmlReader = new ShallowXmlReader(XmlReader.Create(reader, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreComments = true }));
            xml = XDocument.Load(xmlReader, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        }
        catch (XmlException e)
        {
            throw new TemplateException($"Invalid XML: {e.Message}", new SourceLocation(_file, e.LineNumber, e.LinePosition), e);
        }

        var root = xml.Root!;
        if (root.Name.LocalName != "document")
            throw Error(root, $"The root element must be <document>, not <{root.Name.LocalName}>.");

        var attributes = Gather(root, []);
        var info = new Dictionary<string, (Interpolation, SourceLocation)>();
        CultureInfo? culture = null;
        foreach (var a in attributes.ToList())
        {
            if (InfoAttributes.Contains(a.Name))
            {
                info[a.Name] = (ParseInterpolation(a), a.Location);
                attributes.Remove(a);
            }
            else if (a.Name == "culture")
            {
                try
                {
                    culture = CultureInfo.GetCultureInfo(a.Value.Trim());
                }
                catch (CultureNotFoundException)
                {
                    throw new TemplateException($"Unknown culture '{a.Value}'.", a.Location);
                }
                attributes.Remove(a);
            }
        }
        var imageDpi = Take(attributes, "image-dpi");
        var imageQuality = Take(attributes, "image-quality");
        var conformance = Take(attributes, "conformance");
        var tagged = Take(attributes, "tagged");
        var outline = Take(attributes, "outline-from-headings");
        var (pdfA, pdfUA) = conformance is null ? default : CheckConstant(conformance, () => ParseConformance(conformance.Value));
        var textStyle = CompilePatch(attributes, "document", AttributeParsers.TextAttributes);

        var children = CompileChildren(root, ChildContext.Document, []);
        return new CompiledDocument
        {
            Info = info,
            TextStyle = textStyle,
            Culture = culture,
            Fonts = _fonts,
            Children = children,
            Components = _components,
            ImageDpi = imageDpi is null ? 0 : ConstantCount(imageDpi),
            PdfA = pdfA,
            PdfUA = pdfUA,
            Tagged = tagged is not null && CheckConstant(tagged, () => AttributeParsers.Bool(tagged.Value)),
            OutlineFromHeadings = outline is null || CheckConstant(outline, () => AttributeParsers.Bool(outline.Value)),
            ImageQuality = imageQuality is null ? Images.ImageCompressionQuality.Best : CheckConstant(imageQuality, () => AttributeParsers.Choice(imageQuality.Value,
                ("best", Images.ImageCompressionQuality.Best), ("very-high", Images.ImageCompressionQuality.VeryHigh), ("high", Images.ImageCompressionQuality.High),
                ("medium", Images.ImageCompressionQuality.Medium), ("low", Images.ImageCompressionQuality.Low), ("very-low", Images.ImageCompressionQuality.VeryLow))),
        };
    }

    /// <summary><c>conformance="pdfa-3b pdfua-1"</c>: at most one PDF/A level and PDF/UA-1, separated by spaces or commas.</summary>
    private static (PdfAConformance, PdfUAConformance) ParseConformance(string value)
    {
        var pdfA = PdfAConformance.None;
        var pdfUA = PdfUAConformance.None;
        foreach (var part in value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant().Replace("/", "", StringComparison.Ordinal))
            {
                case "pdfa-2b": pdfA = PdfAConformance.PdfA2B; break;
                case "pdfa-2u": pdfA = PdfAConformance.PdfA2U; break;
                case "pdfa-2a": pdfA = PdfAConformance.PdfA2A; break;
                case "pdfa-3b": pdfA = PdfAConformance.PdfA3B; break;
                case "pdfa-3u": pdfA = PdfAConformance.PdfA3U; break;
                case "pdfa-3a": pdfA = PdfAConformance.PdfA3A; break;
                case "pdfua-1": pdfUA = PdfUAConformance.PdfUA1; break;
                case "none": break;
                default: throw new FormatException($"expected pdfa-2b, pdfa-2u, pdfa-2a, pdfa-3b, pdfa-3u, pdfa-3a and/or pdfua-1, got '{part}'.");
            }
        }
        return (pdfA, pdfUA);
    }

    private AttachmentNode CompileAttachment(XElement element)
    {
        var a = Attributes(element, "src", "name", "mime", "relationship", "description", "factur-x", "factur-x-version");
        var src = Required(element, a, "src");
        var relationship = a.TryGetValue("relationship", out var r)
            ? CheckConstant(r, () => AttributeParsers.Choice(r.Value, ("unspecified", AttachmentRelationship.Unspecified), ("data", AttachmentRelationship.Data),
                ("source", AttachmentRelationship.Source), ("alternative", AttachmentRelationship.Alternative), ("supplement", AttachmentRelationship.Supplement)))
            : (AttachmentRelationship?)null;
        var profile = a.TryGetValue("factur-x", out var f)
            ? CheckConstant(f, () => AttributeParsers.Choice(f.Value.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal),
                ("minimum", FacturXProfile.Minimum), ("basicwl", FacturXProfile.BasicWL), ("basic", FacturXProfile.Basic), ("en16931", FacturXProfile.EN16931),
                ("extended", FacturXProfile.Extended), ("xrechnung", FacturXProfile.XRechnung)))
            : (FacturXProfile?)null;
        foreach (var text in element.Nodes())
            if (text is XElement || text is XText t && !string.IsNullOrWhiteSpace(t.Value))
                throw Error(element, "<attachment> has no content.");
        return new AttachmentNode(Location(element), ParseInterpolation(src),
            a.TryGetValue("name", out var name) ? ParseInterpolation(name) : null,
            a.TryGetValue("mime", out var mime) ? ParseInterpolation(mime) : null,
            a.TryGetValue("description", out var description) ? ParseInterpolation(description) : null,
            relationship, profile,
            a.TryGetValue("factur-x-version", out var version) ? ParseInterpolation(version) : null);
    }

    // ---- Children -----------------------------------------------------------------------------------

    private Node[] CompileChildren(XElement parent, ChildContext context, List<RawAttribute> defaults)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw Error(parent, $"The template is {StackGuard.TooDeep}.");
        var nodes = new List<Node>();
        foreach (var child in parent.Nodes())
        {
            switch (child)
            {
                case XText text:
                    if (!string.IsNullOrWhiteSpace(text.Value))
                        throw Error(text, $"Text is not allowed directly in <{parent.Name.LocalName}>; put it in <text>.");
                    continue;
                case XElement element:
                    var node = CompileElement(element, context, defaults, nodes);
                    if (node is not null)
                        nodes.Add(node);
                    continue;
            }
        }
        return [.. nodes];
    }

    private Node? CompileElement(XElement element, ChildContext context, List<RawAttribute> defaults, List<Node> previous)
    {
        var name = element.Name.LocalName;
        switch (name)
        {
            case "foreach":
                return CompileForeach(element, defaults, (e, d) => CompileChildren(e, context, d));
            case "if":
                return CompileIf(element, (e, _) => CompileChildren(e, context, defaults));
            case "else":
                AttachElse(element, previous, () => CompileChildren(element, context, defaults));
                return null;
            case "let":
                return CompileLet(element);
            case "set":
                return CompileSet(element);
        }

        switch (context)
        {
            case ChildContext.Document:
                return name switch
                {
                    "styles" => CompileStyles(element),
                    "component" => CompileComponent(element),
                    "page" => CompilePage(element),
                    "attachment" => CompileAttachment(element),
                    _ => throw Unexpected(element, "allowed in <document>: styles, component, page, attachment, foreach, if, let"),
                };
            case ChildContext.Row:
                return name == "col" ? CompileCol(element, defaults) : throw Unexpected(element, "only <col> is allowed in <row> (plus foreach/if/let)");
            case ChildContext.Table:
            case ChildContext.Cells:
                return name switch
                {
                    "td" => CompileCell(element, defaults),
                    "tr" when context == ChildContext.Table => new CellGroupNode(Location(element), false,
                        CompileChildren(element, ChildContext.Cells, Gather(element, defaults))),
                    "thead" when context == ChildContext.Table => new CellGroupNode(Location(element), true,
                        CompileChildren(element, ChildContext.Cells, Gather(element, defaults))),
                    "tfoot" when context == ChildContext.Table => new CellGroupNode(Location(element), false,
                        CompileChildren(element, ChildContext.Cells, Gather(element, defaults)), footer: true),
                    _ => throw Unexpected(element, context == ChildContext.Table ? "allowed in <table>: thead, tfoot, tr, td" : "only <td> cells are allowed here"),
                };
            case ChildContext.Layers:
            {
                if (name != "layer")
                    throw Unexpected(element, "only <layer> is allowed in <layers> (plus foreach/if/let)");
                var attributes = Gather(element, defaults);
                var primary = Take(attributes, "primary");
                var specific = TakeSpecific(attributes, "spacing", "text-align");
                return new LayerNode(Location(element), CompilePatch(attributes, "layer"),
                    primary is not null && CheckConstant(primary, () => AttributeParsers.Bool(primary.Value)), CompileSlotContent(element, specific));
            }
            case ChildContext.Decoration:
            {
                if (name is not ("before" or "content" or "after"))
                    throw Unexpected(element, "allowed in <decoration>: before, content and after");
                var (patch, content) = CompileSlot(element);
                return new DecorationPartNode(Location(element), patch, name, content);
            }
            default:
                return CompileBlock(element, defaults);
        }
    }

    private Node CompileForeach(XElement element, List<RawAttribute> defaults, Func<XElement, List<RawAttribute>, Node[]> children)
    {
        var a = Attributes(element, "item", "in", "index", "zebra");
        var item = Required(element, a, "item");
        var source = ParseExpression(Required(element, a, "in"));
        string[]? zebra = null;
        if (a.TryGetValue("zebra", out var z))
        {
            zebra = AttributeParsers.Split(z.Value);
            foreach (var color in zebra)
                CheckConstant(z, () => _colors.ParseOptional(color));
            // Every direct child element of the loop gets an alternating background (unless it has its own).
            defaults = [.. defaults, new RawAttribute("background", "{$zebra}", z.Location)];
        }
        return new ForeachNode(Location(element), ValidName(item), a.GetValueOrDefault("index")?.Value, source, zebra, children(element, defaults));
    }

    private Node CompileIf(XElement element, Func<XElement, List<RawAttribute>, Node[]> children)
    {
        var a = Attributes(element, "test");
        return new IfNode(Location(element), ParseExpression(Required(element, a, "test")), children(element, []));
    }

    private void AttachElse(XElement element, List<Node> previous, Func<Node[]> children)
    {
        Attributes(element);
        if (previous.Count == 0 || previous[^1] is not IfNode ifNode || ifNode.Else.Length > 0 || PreviousElement(element)?.Name.LocalName != "if")
            throw Error(element, "<else> must immediately follow <if>.");
        ifNode.Else = children();
    }

    private static XElement? PreviousElement(XElement element)
    {
        for (var n = element.PreviousNode; n is not null; n = n.PreviousNode)
        {
            if (n is XElement e)
                return e;
            if (n is XText t && !string.IsNullOrWhiteSpace(t.Value))
                return null;
        }
        return null;
    }

    private LetNode CompileLet(XElement element)
    {
        var a = Attributes(element, "name", "value");
        return new LetNode(Location(element), ValidName(Required(element, a, "name")), ParseExpression(Required(element, a, "value")));
    }

    private SetNode CompileSet(XElement element)
    {
        var a = Attributes(element, "name", "value");
        return new SetNode(Location(element), ValidName(Required(element, a, "name")), ParseExpression(Required(element, a, "value")));
    }

    // ---- Styles, components, pages ----------------------------------------------------------------

    private Node? CompileStyles(XElement element)
    {
        Attributes(element);
        foreach (var child in element.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "color":
                {
                    var a = Attributes(child, "name", "value");
                    var value = Required(child, a, "value");
                    _colors.Add(Required(child, a, "name").Value, CheckConstant(value, () => _colors.Parse(value.Value)));
                    break;
                }
                case "style":
                {
                    var name = child.Attribute("name") ?? throw Error(child, "<style> requires the 'name' attribute.");
                    var attrs = Gather(child, [], skip: "name");
                    _styles[name.Value.Trim()] = attrs;
                    break;
                }
                case "font":
                    RegisterFont(child);
                    break;
                default:
                    throw Unexpected(child, "allowed in <styles>: color, style, font");
            }
        }
        foreach (var text in element.Nodes().OfType<XText>())
            if (!string.IsNullOrWhiteSpace(text.Value))
                throw Error(text, "Text is not allowed in <styles>.");
        return null;
    }

    private void RegisterFont(XElement element)
    {
        var a = Attributes(element, "src", "family");
        var src = Required(element, a, "src");
        var files = TemplatePaths.FindFiles(_baseDirectory, src.Value, out var pattern);
        if (files.Length == 0)
            throw new TemplateException($"Font '{src.Value}' not found (searched: {pattern}).", src.Location);

        _fonts ??= FontLibrary.Default.Clone();
        foreach (var file in files)
        {
            try
            {
                var face = FontFace.Load(file);
                if (a.TryGetValue("family", out var family))
                    _fonts.Register(face, family.Value.Trim());
                else
                    _fonts.Register(face);
            }
            catch (Exception e) when (e is not TemplateException)
            {
                throw new TemplateException($"Font '{file}' cannot be loaded: {e.Message}", src.Location, e);
            }
        }
    }

    private Node? CompileComponent(XElement element)
    {
        var a = Attributes(element, "name", "params", "spacing", "text-align");
        var name = Required(element, a, "name").Value.Trim();
        var parameters = a.TryGetValue("params", out var p) ? AttributeParsers.Split(p.Value).Select(ValidName).ToArray() : [];
        if (_components.ContainsKey(name))
            throw Error(element, $"Component '{name}' is already defined.");
        _components[name] = new ComponentDefinition(name, parameters, CompileSlotContent(element, a));
        return null;
    }

    private PageNode CompilePage(XElement element)
    {
        var attributes = Gather(element, []);
        var size = Take(attributes, "size");
        var orientation = Take(attributes, "orientation");
        var settings = new PageSettings
        {
            MinSize = Take(attributes, "min-size") is { } minSize ? ParseInterpolation(minSize) : null,
            MaxSize = Take(attributes, "max-size") is { } maxSize ? ParseInterpolation(maxSize) : null,
            ContinuousWidth = Take(attributes, "continuous-width") is { } continuous ? ParseInterpolation(continuous) : null,
            RestartPageNumbers = Take(attributes, "restart-page-numbers") is { } restart && CheckConstant(restart, () => AttributeParsers.Bool(restart.Value)),
        };
        var patch = CompilePatch(attributes, "page", new HashSet<string>([.. PageMargins, .. AttributeParsers.TextAttributes]));

        (PatchProgram, SlotContent)? header = null, content = null, footer = null, backdrop = null, foreground = null;
        foreach (var child in element.Nodes())
        {
            if (child is XText text)
            {
                if (!string.IsNullOrWhiteSpace(text.Value))
                    throw Error(text, "Text is not allowed directly in <page>; put it in <content>.");
                continue;
            }
            if (child is not XElement e)
                continue;
            var slot = CompileSlot(e);
            switch (e.Name.LocalName)
            {
                case "header" when header is null: header = slot; break;
                case "content" when content is null: content = slot; break;
                case "footer" when footer is null: footer = slot; break;
                case "backdrop" when backdrop is null: backdrop = slot; break;
                case "foreground" when foreground is null: foreground = slot; break;
                case "header" or "content" or "footer" or "backdrop" or "foreground": throw Error(e, $"<{e.Name.LocalName}> may appear only once per page.");
                default: throw Unexpected(e, "allowed in <page>: header, content, footer, backdrop and foreground");
            }
        }
        return new PageNode(Location(element), patch, size is null ? null : ParseInterpolation(size),
            orientation is null ? null : ParseInterpolation(orientation), header, content, footer)
        {
            Settings = settings,
            Backdrop = backdrop,
            Foreground = foreground,
        };
    }

    private (PatchProgram, SlotContent) CompileSlot(XElement element)
    {
        var attributes = Gather(element, []);
        var specific = TakeSpecific(attributes, "spacing", "text-align");
        return (CompilePatch(attributes, element.Name.LocalName), CompileSlotContent(element, specific));
    }

    // ---- Content elements -----------------------------------------------------------------------

    private Node CompileBlock(XElement element, List<RawAttribute> defaults)
    {
        var name = element.Name.LocalName;
        var location = Location(element);
        var attributes = Gather(element, defaults);
        switch (name)
        {
            case "text":
            {
                var align = Take(attributes, "text-align");
                var patch = CompilePatch(attributes, name);
                return new TextNode(location, patch, CompileInline(element, align is null ? null : ParseTextAlign(align)));
            }
            case "box":
            {
                var specific = TakeSpecific(attributes, "spacing", "text-align");
                return new SlotNode(location, CompilePatch(attributes, name), CompileSlotContent(element, specific));
            }
            case "image" or "svg":
            {
                var src = Take(attributes, "src") ?? throw Error(element, $"<{name}> requires the 'src' attribute.");
                var fit = Take(attributes, "fit");
                var patch = CompilePatch(attributes, name);
                NoChildren(element);
                var mode = fit is null ? ImageFit.Width : CheckConstant(fit, () => fit.Value.Trim().ToLowerInvariant() switch
                {
                    "width" => ImageFit.Width,
                    "height" => ImageFit.Height,
                    "area" => ImageFit.Area,
                    "stretch" => ImageFit.Stretch,
                    "cover" when name == "image" => ImageFit.Cover,
                    _ => throw new FormatException(name == "image" ? "expected width, height, area, stretch or cover." : "expected width, height, area or stretch."),
                });
                return name == "svg"
                    ? new SvgImageNode(location, patch, ParseInterpolation(src), mode)
                    : new ImageNode(location, patch, ParseInterpolation(src), mode);
            }
            case "column" or "stack":
            {
                var spacing = Take(attributes, "spacing");
                var patch = CompilePatch(attributes, name);
                return new ColumnNode(location, patch, spacing is null ? 0 : ConstantNumber(spacing), CompileChildren(element, ChildContext.Block, []));
            }
            case "row":
            {
                var spacing = Take(attributes, "spacing");
                var patch = CompilePatch(attributes, name);
                return new RowNode(location, patch, spacing is null ? 0 : ConstantNumber(spacing), CompileChildren(element, ChildContext.Row, []));
            }
            case "table":
            {
                var columns = Take(attributes, "columns") ?? throw Error(element, "<table> requires the 'columns' attribute (e.g. \"24, 2*, *\").");
                var specs = columns.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var spec in specs)
                {
                    var (_, _, auto) = CheckConstant(columns, () => SizeSpec.Parse(spec));
                    if (auto)
                        throw new TemplateException("A table column cannot be 'auto'.", columns.Location);
                }
                var extend = Take(attributes, "extend-last-cells");
                var split = Take(attributes, "split-columns");
                var repeated = split is null ? -1 : ConstantNumber(split);
                if (split is not null && (repeated < 0 || repeated >= specs.Length || repeated != Math.Floor(repeated)))
                    throw new TemplateException("<table split-columns> is the number of columns that are repeated: from 0 to one less than the table has.", split.Location);
                var patch = CompilePatch(attributes, name);
                return new TableNode(location, patch, specs, CompileChildren(element, ChildContext.Table, []))
                {
                    SplitColumns = (int)repeated,
                    ExtendLastCells = extend is not null && CheckConstant(extend, () => AttributeParsers.Bool(extend.Value)),
                };
            }
            case "grid":
            {
                var columns = Take(attributes, "columns") ?? throw Error(element, "<grid> requires the 'columns' attribute (number of columns).");
                var count = ConstantCount(columns);
                if (count < 1)
                    throw new TemplateException("<grid columns> must be at least 1.", columns.Location);
                var patch = CompilePatch(attributes, name);
                return new GridNode(location, patch, count, CompileChildren(element, ChildContext.Grid, []));
            }
            case "line":
            {
                var thickness = Take(attributes, "thickness");
                var color = Take(attributes, "color");
                var direction = Take(attributes, "direction");
                var dash = Take(attributes, "dash");
                var gradient = Take(attributes, "gradient");
                var patch = CompilePatch(attributes, name);
                NoChildren(element);
                var vertical = direction is not null && CheckConstant(direction, () => direction.Value.Trim().ToLowerInvariant() switch
                {
                    "horizontal" => false,
                    "vertical" => true,
                    _ => throw new FormatException("expected horizontal or vertical."),
                });
                return new LineNode(location, patch, vertical, thickness is null ? 1 : ConstantNumber(thickness),
                    color is null ? Color.Black : CheckConstant(color, () => _colors.Parse(color.Value)))
                {
                    Dash = dash is null ? null : CheckConstant(dash, () => AttributeParsers.Dash(dash.Value)),
                    Gradient = gradient is null ? null : CheckConstant(gradient, () =>
                    {
                        var colors = AttributeParsers.Split(gradient.Value).Select(_colors.Parse).ToArray();
                        return colors.Length >= 2 ? colors : throw new FormatException("expected at least two colors.");
                    }),
                };
            }
            case "qr":
            {
                var value = Take(attributes, "value") ?? throw Error(element, "<qr> requires the 'value' attribute.");
                var level = Take(attributes, "error-correction");
                var color = Take(attributes, "color");
                var patch = CompilePatch(attributes, name);
                NoChildren(element);
                return new QrNode(location, patch, ParseInterpolation(value),
                    level is null ? Barcodes.QrErrorCorrection.Medium : CheckConstant(level, () => level.Value.Trim().ToUpperInvariant() switch
                    {
                        "L" or "LOW" => Barcodes.QrErrorCorrection.Low,
                        "M" or "MEDIUM" => Barcodes.QrErrorCorrection.Medium,
                        "Q" or "QUARTILE" => Barcodes.QrErrorCorrection.Quartile,
                        "H" or "HIGH" => Barcodes.QrErrorCorrection.High,
                        _ => throw new FormatException("expected L, M, Q or H."),
                    }),
                    color is null ? Color.Black : CheckConstant(color, () => _colors.Parse(color.Value)));
            }
            case "barcode":
            {
                var type = Take(attributes, "type") ?? throw Error(element, "<barcode> requires the 'type' attribute (code128 or ean13).");
                var value = Take(attributes, "value") ?? throw Error(element, "<barcode> requires the 'value' attribute.");
                var color = Take(attributes, "color");
                var showText = Take(attributes, "show-text");
                var ean = CheckConstant(type, () => type.Value.Trim().ToLowerInvariant() switch
                {
                    "code128" => false,
                    "ean13" => true,
                    _ => throw new FormatException("expected code128 or ean13."),
                });
                var patch = CompilePatch(attributes, name);
                NoChildren(element);
                return new BarcodeNode(location, patch, ean, ParseInterpolation(value),
                    color is null ? Color.Black : CheckConstant(color, () => _colors.Parse(color.Value)),
                    showText is not null && CheckConstant(showText, () => AttributeParsers.Bool(showText.Value)));
            }
            case "chart":
                return CompileChart(element, attributes);
            case "sparkline":
                return CompileSparkline(element, attributes);
            case "page-break":
                if (attributes.Count > 0)
                    throw new TemplateException($"<page-break> has no attributes ('{attributes[0].Name}').", attributes[0].Location);
                NoChildren(element);
                return new PageBreakNode(location);
            case "empty":
                NoChildren(element);
                return new EmptyNode(location, CompilePatch(attributes, name));
            case "use":
                return CompileUse(element, attributes);
            case "layers":
                return new LayersNode(location, CompilePatch(attributes, name), CompileChildren(element, ChildContext.Layers, []));
            case "decoration":
                return new DecorationNode(location, CompilePatch(attributes, name), CompileChildren(element, ChildContext.Decoration, []));
            case "multi-column":
            {
                var columns = Take(attributes, "columns");
                var spacing = Take(attributes, "column-spacing");
                var balance = Take(attributes, "balance");
                var specific = TakeSpecific(attributes, "spacing", "text-align");
                var patch = CompilePatch(attributes, name);
                return new MultiColumnNode(location, patch, columns is null ? 2 : ConstantCount(columns), spacing is null ? 0 : ConstantNumber(spacing),
                    balance is not null && CheckConstant(balance, () => AttributeParsers.Bool(balance.Value)), CompileSlotContent(element, specific));
            }
            case "inlined":
            {
                var spacing = Take(attributes, "spacing");
                var horizontal = Take(attributes, "horizontal-spacing");
                var vertical = Take(attributes, "vertical-spacing");
                var distribute = Take(attributes, "distribute");
                var lineAlign = Take(attributes, "line-align");
                var patch = CompilePatch(attributes, name);
                var both = spacing is null ? 0 : ConstantNumber(spacing);
                return new InlinedNode(location, patch, horizontal is null ? both : ConstantNumber(horizontal), vertical is null ? both : ConstantNumber(vertical),
                    distribute is null ? InlinedAlignment.Left : CheckConstant(distribute, () => AttributeParsers.Choice(distribute.Value,
                        ("left", InlinedAlignment.Left), ("center", InlinedAlignment.Center), ("right", InlinedAlignment.Right),
                        ("justify", InlinedAlignment.Justify), ("space-around", InlinedAlignment.SpaceAround))),
                    lineAlign is null ? VAlign.Top : CheckConstant(lineAlign, () => AttributeParsers.Choice(lineAlign.Value,
                        ("top", VAlign.Top), ("middle", VAlign.Middle), ("bottom", VAlign.Bottom))),
                    CompileChildren(element, ChildContext.Block, []));
            }
            case "placeholder":
            {
                var label = Take(attributes, "label");
                var patch = CompilePatch(attributes, name);
                NoChildren(element);
                return new PlaceholderNode(location, patch, label is null ? null : ParseInterpolation(label));
            }
            default:
                throw Unexpected(element, "content elements are: text, box, image, svg, qr, barcode, chart, sparkline, column, row, table, grid, line, layers, decoration, multi-column, inlined, placeholder, page-break, empty, use (plus foreach/if/let/set)");
        }
    }

    private static readonly string[] SeriesAttributes =
        ["type", "data", "argument", "value", "series-by", "argument-format", "name", "color", "dash", "markers", "line-width", "labels", "label-format", "donut"];

    private Node CompileChart(XElement element, List<RawAttribute> attributes)
    {
        var location = Location(element);
        // Chart options.
        var title = Take(attributes, "title");
        var legend = Take(attributes, "legend");
        var stacking = Take(attributes, "stacking");
        var aspect = Take(attributes, "aspect-ratio");
        var palette = Take(attributes, "palette");
        var chartSpec = new ChartSpec
        {
            Title = title is null ? null : ParseInterpolation(title),
            Legend = legend is null ? Charts.ChartLegendPosition.Auto : CheckConstant(legend, () => legend.Value.Trim().ToLowerInvariant() switch
            {
                "auto" => Charts.ChartLegendPosition.Auto,
                "top" => Charts.ChartLegendPosition.Top,
                "bottom" => Charts.ChartLegendPosition.Bottom,
                "right" => Charts.ChartLegendPosition.Right,
                "none" => Charts.ChartLegendPosition.None,
                _ => throw new FormatException("expected auto, top, bottom, right or none."),
            }),
            Stacking = stacking is null ? Charts.ChartStacking.None : CheckConstant(stacking, () => stacking.Value.Trim().ToLowerInvariant() switch
            {
                "none" => Charts.ChartStacking.None,
                "stacked" => Charts.ChartStacking.Stacked,
                "percent" => Charts.ChartStacking.Percent,
                _ => throw new FormatException("expected none, stacked or percent."),
            }),
            AspectRatio = aspect is null ? null : CheckConstant(aspect, () => ConstantDouble(aspect) is var r && r > 0 && r <= 10 ? r : throw new FormatException("expected a ratio greater than 0 and at most 10.")),
            Palette = palette is null ? null : CheckConstant(palette, () =>
            {
                var colors = palette.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                return colors.Length > 0 ? colors.Select(_colors.Parse).ToArray() : throw new FormatException("expected a comma-separated list of colors.");
            }),
            ValueAxis = CompileAxis(attributes, "value"),
            ArgumentAxis = CompileAxis(attributes, "argument"),
        };

        // Single-series shorthand on the chart itself; its data and argument are also the defaults of <series>.
        var own = new Dictionary<string, RawAttribute>();
        foreach (var name in SeriesAttributes)
            if (name != "color" && Take(attributes, name) is { } a)
                own[name] = a;
        var patch = CompilePatch(attributes, "chart");

        var series = new List<ChartSeriesSpec>();
        if (own.ContainsKey("type"))
            series.Add(CompileSeries(element, own, null));
        else
        {
            foreach (var key in own.Keys.Where(k => k is not ("data" or "argument" or "argument-format")))
                throw new TemplateException($"Attribute '{key}' on <chart> needs 'type' (a chart with one series), or belongs on <series>.", own[key].Location);
        }
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XElement child when child.Name.LocalName == "series":
                {
                    NoChildren(child);
                    series.Add(CompileSeries(child, Attributes(child, SeriesAttributes), own));
                    break;
                }
                case XElement child:
                    throw Unexpected(child, "<chart> contains only <series> elements");
                case XText text when !string.IsNullOrWhiteSpace(text.Value):
                    throw Error(text, "<chart> cannot contain text (put it in the 'title' attribute).");
            }
        }
        if (series.Count == 0)
            throw Error(element, "<chart> needs a series: a 'type' attribute (with data, argument and value) or <series> elements.");

        var types = series.Select(x => x.Type).Distinct().ToList();
        if (types.Contains(Charts.ChartSeriesType.Pie) && (series.Count > 1 || series[0].SeriesBy is not null))
            throw Error(element, "A pie chart has exactly one series; it cannot be combined with other series or use 'series-by'.");
        if (types.Contains(Charts.ChartSeriesType.Scatter) && types.Count > 1)
            throw Error(element, "Scatter series can only be combined with other scatter series.");
        if (types.Contains(Charts.ChartSeriesType.Bar) && types.Count > 1)
            throw Error(element, "Bar series can only be combined with other bar series (use column series to combine with lines and areas).");
        if (chartSpec.ValueAxis.Min >= chartSpec.ValueAxis.Max)
            throw Error(element, "'value-min' must be less than 'value-max'.");
        if (chartSpec.ArgumentAxis.Min >= chartSpec.ArgumentAxis.Max)
            throw Error(element, "'argument-min' must be less than 'argument-max'.");
        return new ChartNode(location, patch, chartSpec, [.. series]);
    }

    private AxisSpec CompileAxis(List<RawAttribute> attributes, string prefix)
    {
        var title = Take(attributes, prefix + "-title");
        // argument-format belongs to the series (it formats the arguments), so only the value axis takes it here.
        var format = prefix == "value" ? Take(attributes, "value-format") : null;
        var min = Take(attributes, prefix + "-min");
        var max = Take(attributes, prefix + "-max");
        var grid = Take(attributes, prefix + "-gridlines");
        return new AxisSpec
        {
            Title = title is null ? null : ParseInterpolation(title),
            Format = format?.Value.Trim() is { Length: > 0 } f ? f : null,
            Min = min is null ? null : ConstantDouble(min),
            Max = max is null ? null : ConstantDouble(max),
            GridLines = grid is null ? null : CheckConstant(grid, () => AttributeParsers.Bool(grid.Value)),
        };
    }

    private ChartSeriesSpec CompileSeries(XElement element, Dictionary<string, RawAttribute> a, Dictionary<string, RawAttribute>? chart)
    {
        RawAttribute? Get(string name) => a.GetValueOrDefault(name) ?? (name is "data" or "argument" or "argument-format" ? chart?.GetValueOrDefault(name) : null);
        RawAttribute Need(string name) => Get(name) ?? throw Error(element, $"<{element.Name.LocalName}> requires the '{name}' attribute{(chart is null ? "" : " (on the series or the chart)")}.");

        var typeAttribute = Need("type");
        var type = CheckConstant(typeAttribute, () => typeAttribute.Value.Trim().ToLowerInvariant() switch
        {
            "column" => Charts.ChartSeriesType.Column,
            "bar" => Charts.ChartSeriesType.Bar,
            "line" => Charts.ChartSeriesType.Line,
            "area" => Charts.ChartSeriesType.Area,
            "pie" => Charts.ChartSeriesType.Pie,
            "scatter" => Charts.ChartSeriesType.Scatter,
            _ => throw new FormatException("expected column, bar, line, area, pie or scatter."),
        });
        var seriesBy = Get("series-by");
        var color = Get("color");
        var dash = Get("dash");
        var markers = Get("markers");
        var width = Get("line-width");
        var labels = Get("labels");
        var labelFormat = Get("label-format");
        var donut = Get("donut");
        var name = Get("name");
        if (donut is not null && type != Charts.ChartSeriesType.Pie)
            throw new TemplateException("'donut' applies only to pie series.", donut.Location);
        if (seriesBy is not null && name is not null)
            throw new TemplateException("'name' cannot be combined with 'series-by' (the series are named after the 'series-by' values).", name.Location);
        var argumentFormat = Get("argument-format");
        return new ChartSeriesSpec
        {
            Location = Location(element),
            Type = type,
            Data = ParseExpression(Need("data")),
            Argument = FieldPath(Need("argument")),
            Value = FieldPath(Need("value")),
            SeriesBy = seriesBy is null ? null : FieldPath(seriesBy),
            ArgumentFormat = argumentFormat?.Value.Trim() is { Length: > 0 } f ? f : null,
            Name = name is null ? null : ParseInterpolation(name),
            Color = color is null ? null : CheckConstant(color, () => _colors.Parse(color.Value)),
            Dashed = dash is not null && CheckConstant(dash, () => AttributeParsers.Bool(dash.Value)),
            Markers = markers is null ? null : CheckConstant(markers, () => AttributeParsers.Bool(markers.Value)),
            LineWidth = width is null ? null : CheckConstant(width, () => ConstantDouble(width) is var w && w is >= 0 and <= 50 ? w : throw new FormatException("expected a width from 0 to 50.")),
            Labels = labelFormat is not null || labels is not null && CheckConstant(labels, () => AttributeParsers.Bool(labels.Value)),
            LabelFormat = labelFormat?.Value.Trim() is { Length: > 0 } lf ? lf : null,
            Donut = donut is null ? 0 : CheckConstant(donut, () => donut.Value.Trim().ToLowerInvariant() switch
            {
                "true" or "yes" or "1" => 0.55,
                "false" or "no" or "0" or "" => 0,
                var v when double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var hole) && hole is > 0 and < 1 => hole,
                _ => throw new FormatException("expected true, false or the hole as a fraction (e.g. 0.6)."),
            }),
        };
    }

    private Node CompileSparkline(XElement element, List<RawAttribute> attributes)
    {
        var location = Location(element);
        var values = Take(attributes, "values") ?? throw Error(element, "<sparkline> requires the 'values' attribute (a list, e.g. \"{shop.Sales}\", or numbers such as \"3, 5, 2\").");
        var value = Take(attributes, "value");
        var type = Take(attributes, "type");
        var color = Take(attributes, "color");
        var negative = Take(attributes, "negative-color");
        var highlight = Take(attributes, "highlight");
        var highlightColor = Take(attributes, "highlight-color");
        var width = Take(attributes, "line-width");
        var min = Take(attributes, "min");
        var max = Take(attributes, "max");
        var reference = Take(attributes, "reference");
        var patch = CompilePatch(attributes, "sparkline");
        NoChildren(element);

        var spec = new SparklineSpec
        {
            Values = ParseInterpolation(values),
            Value = value is null ? null : FieldPath(value),
            Type = type is null ? Charts.SparklineType.Line : CheckConstant(type, () => type.Value.Trim().ToLowerInvariant() switch
            {
                "line" => Charts.SparklineType.Line,
                "area" => Charts.SparklineType.Area,
                "column" => Charts.SparklineType.Column,
                "winloss" or "win-loss" => Charts.SparklineType.WinLoss,
                _ => throw new FormatException("expected line, area, column or winloss."),
            }),
            Color = color is null ? null : CheckConstant(color, () => _colors.Parse(color.Value)),
            NegativeColor = negative is null ? null : CheckConstant(negative, () => _colors.Parse(negative.Value)),
            Highlight = highlight is null ? Charts.SparklinePoints.None : CheckConstant(highlight, () =>
            {
                var points = Charts.SparklinePoints.None;
                foreach (var part in highlight.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    points |= part.ToLowerInvariant() switch
                    {
                        "high" => Charts.SparklinePoints.High,
                        "low" => Charts.SparklinePoints.Low,
                        "first" => Charts.SparklinePoints.First,
                        "last" => Charts.SparklinePoints.Last,
                        "negative" => Charts.SparklinePoints.Negative,
                        "all" => Charts.SparklinePoints.All,
                        "none" => Charts.SparklinePoints.None,
                        _ => throw new FormatException("expected a comma-separated list of high, low, first, last, negative, all or none."),
                    };
                return points;
            }),
            HighlightColor = highlightColor is null ? null : CheckConstant(highlightColor, () => _colors.Parse(highlightColor.Value)),
            LineWidth = width is null ? null : CheckConstant(width, () => ConstantDouble(width) is var w && w is >= 0.1 and <= 10 ? w : throw new FormatException("expected a width from 0.1 to 10.")),
            Min = min is null ? null : ConstantDouble(min),
            Max = max is null ? null : ConstantDouble(max),
            Reference = reference is null ? null : ConstantDouble(reference),
        };
        if (spec.Min >= spec.Max)
            throw Error(element, "'min' must be less than 'max'.");
        return new SparklineNode(location, patch, spec);
    }

    /// <summary>A field path such as <c>Revenue</c> or <c>Totals.Net</c>, relative to each data item.</summary>
    private static string[] FieldPath(RawAttribute attribute)
    {
        var path = attribute.Value.Trim().Split('.');
        foreach (var part in path)
            if (part.Length == 0 || !(char.IsLetter(part[0]) || part[0] == '_') || !part.All(c => char.IsLetterOrDigit(c) || c == '_'))
                throw new TemplateException($"Attribute '{attribute.Name}' = '{attribute.Value}': expected a field name of the data items (e.g. Revenue or Totals.Net).", attribute.Location);
        return path;
    }

    private static double ConstantDouble(RawAttribute attribute)
    {
        if (attribute.Value.Contains('{'))
            throw new TemplateException($"Attribute '{attribute.Name}' does not support expressions.", attribute.Location);
        return double.TryParse(attribute.Value.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : throw new TemplateException($"Attribute '{attribute.Name}' = '{attribute.Value}': expected a number.", attribute.Location);
    }

    private Node CompileUse(XElement element, List<RawAttribute> attributes)
    {
        var component = Take(attributes, "component") ?? throw Error(element, "<use> requires the 'component' attribute.");
        var name = component.Value.Trim();
        NoChildren(element);
        // Parameters: the component's declared parameters; for C# components, every attribute that is not a box/text attribute.
        var declared = _components.TryGetValue(name, out var definition) ? definition.Parameters : null;
        var arguments = new List<(string, Interpolation)>();
        foreach (var a in attributes.ToList())
        {
            var isParameter = declared is not null
                ? declared.Contains(a.Name)
                : !AttributeParsers.BoxAttributes.Contains(a.Name) && !AttributeParsers.TextAttributes.Contains(a.Name);
            if (isParameter)
            {
                arguments.Add((a.Name, ParseInterpolation(a)));
                attributes.Remove(a);
            }
        }
        return new UseNode(Location(element), CompilePatch(attributes, "use"), name, [.. arguments]);
    }

    private ColNode CompileCol(XElement element, List<RawAttribute> defaults)
    {
        var attributes = Gather(element, defaults);
        var width = Take(attributes, "width");
        var spec = width?.Value.Trim() ?? "*";
        if (width is not null)
            CheckConstant(width, () => SizeSpec.Parse(spec));
        var specific = TakeSpecific(attributes, "spacing", "text-align");
        return new ColNode(Location(element), CompilePatch(attributes, "col"), spec, CompileSlotContent(element, specific));
    }

    private CellNode CompileCell(XElement element, List<RawAttribute> defaults)
    {
        var attributes = Gather(element, defaults);
        var colspan = Take(attributes, "colspan");
        var rowspan = Take(attributes, "rowspan");
        var row = Take(attributes, "row");
        var column = Take(attributes, "column");
        var span = colspan is null ? 1 : ConstantCount(colspan);
        if ((row is null) != (column is null))
            throw new TemplateException("'row' and 'column' place a cell together: give both (1-based) or neither.", (row ?? column)!.Location);
        var specific = TakeSpecific(attributes, "spacing", "text-align");
        return new CellNode(Location(element), CompilePatch(attributes, "td"), span, CompileSlotContent(element, specific))
        {
            RowSpan = rowspan is null ? 1 : ConstantCount(rowspan),
            Row = row is null ? 0 : ConstantCount(row),
            Column = column is null ? 0 : ConstantCount(column),
        };
    }

    /// <summary>Box content: inline text (if there is text or spans) or elements.</summary>
    private SlotContent CompileSlotContent(XElement element, Dictionary<string, RawAttribute> specific)
    {
        if (IsInline(element))
        {
            var align = specific.GetValueOrDefault("text-align");
            return SlotContent.Inline(CompileInline(element, align is null ? null : ParseTextAlign(align)));
        }
        if (specific.TryGetValue("text-align", out var ta))
            throw new TemplateException("text-align applies only to text; use align for elements.", ta.Location);
        var spacing = specific.TryGetValue("spacing", out var s) ? ConstantNumber(s) : 0;
        return SlotContent.Blocks(CompileChildren(element, ChildContext.Block, []), spacing);
    }

    private static bool IsInline(XElement element) =>
        element.Nodes().Any(n => n is XText t && !string.IsNullOrWhiteSpace(t.Value)
                                 || n is XElement e && (InlineElements.Contains(e.Name.LocalName)
                                                        || e.Name.LocalName is "foreach" or "if" or "else" && IsInline(e)));

    // ---- Inline content (text, span, page number) -----------------------------------------------

    /// <summary>
    /// Whitespace rules (like HTML, but more predictable): whitespace containing a newline (XML indentation)
    /// becomes a single space, and disappears at the start/end of the text and next to existing whitespace.
    /// Whitespace within a line stays exactly as written (e.g. <c>"  ("</c>).
    /// </summary>
    private InlineContent CompileInline(XElement element, TextAlignment? alignment) => new(CompileInlineNodes(element), alignment);

    private const char Soft = '\u0001';

    private sealed class InlinePiece(string text, XObject source, PatchProgram? style, InlineKind kind, Node? control)
    {
        public string Text { get; set; } = text;
        public XObject Source { get; } = source;
        public PatchProgram? Style { get; } = style;
        public InlineKind Kind { get; } = kind;
        public Node? Control { get; } = control;
        public bool IsText => Control is null && Kind == InlineKind.Text && Extra is null;

        /// <summary>A link, a number format, a section name or an element in the line.</summary>
        public InlineExtra? Extra { get; init; }
    }

    private Node[] CompileInlineNodes(XElement element)
    {
        var pieces = new List<InlinePiece>();
        var nodes = new List<Node>();
        foreach (var child in element.Nodes())
        {
            switch (child)
            {
                case XText text:
                    pieces.Add(new InlinePiece(MarkSoft(text.Value), text, null, InlineKind.Text, null));
                    break;
                case XElement e:
                    var name = e.Name.LocalName;
                    switch (name)
                    {
                        case "span":
                        {
                            var attributes = Gather(e, []);
                            var style = CompilePatch(attributes, "span", AttributeParsers.TextAttributes);
                            if (e.Elements().FirstOrDefault() is { } nested)
                                throw Error(nested, "<span> may contain only text.");
                            pieces.Add(new InlinePiece(MarkSoft(string.Concat(e.Nodes().OfType<XText>().Select(t => t.Value))), e, style.IsEmpty ? null : style, InlineKind.Text, null));
                            break;
                        }
                        case "br":
                            Attributes(e);
                            pieces.Add(new InlinePiece("\n", e, null, InlineKind.Text, null));
                            break;
                        case "page-number" or "total-pages":
                        {
                            var attributes = Gather(e, []);
                            var format = Take(attributes, "format");
                            var style = CompilePatch(attributes, name, AttributeParsers.TextAttributes);
                            NoChildren(e);
                            pieces.Add(new InlinePiece("", e, style.IsEmpty ? null : style, name == "page-number" ? InlineKind.PageNumber : InlineKind.TotalPages, null)
                            {
                                Extra = format is null ? null : new InlineExtra { Format = CheckConstant(format, () => NumberFormat(format.Value)) },
                            });
                            break;
                        }
                        case "section-page":
                        {
                            var attributes = Gather(e, []);
                            var section = Take(attributes, "section") ?? throw Error(e, "<section-page> requires the 'section' attribute (the name given with section=\"…\").");
                            var show = Take(attributes, "show");
                            var format = Take(attributes, "format");
                            var style = CompilePatch(attributes, name, AttributeParsers.TextAttributes);
                            NoChildren(e);
                            var kind = show is null ? InlineKind.SectionBegin : CheckConstant(show, () => AttributeParsers.Choice(show.Value,
                                ("begin", InlineKind.SectionBegin), ("end", InlineKind.SectionEnd), ("number", InlineKind.SectionPage), ("total", InlineKind.SectionTotal)));
                            pieces.Add(new InlinePiece("", e, style.IsEmpty ? null : style, kind, null)
                            {
                                Extra = new InlineExtra { Target = ParseInterpolation(section), Format = format is null ? null : CheckConstant(format, () => NumberFormat(format.Value)) },
                            });
                            break;
                        }
                        case "a":
                        {
                            var attributes = Gather(e, []);
                            var href = Take(attributes, "href");
                            var section = Take(attributes, "section");
                            if ((href is null) == (section is null))
                                throw Error(e, "<a> requires either 'href' (a URI) or 'section' (the name of a section of this document).");
                            var style = CompilePatch(attributes, "a", AttributeParsers.TextAttributes);
                            if (e.Elements().FirstOrDefault() is { } nested)
                                throw Error(nested, "<a> may contain only text.");
                            pieces.Add(new InlinePiece(MarkSoft(string.Concat(e.Nodes().OfType<XText>().Select(t => t.Value))), e, style.IsEmpty ? null : style, InlineKind.Text, null)
                            {
                                Extra = new InlineExtra { Target = ParseInterpolation((href ?? section)!), IsSection = section is not null },
                            });
                            break;
                        }
                        case "inline":
                        {
                            var attributes = Gather(e, []);
                            var align = Take(attributes, "inline-align");
                            var specific = TakeSpecific(attributes, "spacing", "text-align");
                            var patch = CompilePatch(attributes, "inline");
                            pieces.Add(new InlinePiece("", e, null, InlineKind.Element, null)
                            {
                                Extra = new InlineExtra
                                {
                                    Patch = patch,
                                    Content = CompileSlotContent(e, specific),
                                    Alignment = align is null ? InlineAlignment.AboveBaseline : CheckConstant(align, () => AttributeParsers.Choice(align.Value,
                                        ("baseline", InlineAlignment.AboveBaseline), ("bottom", InlineAlignment.Bottom), ("middle", InlineAlignment.Middle), ("top", InlineAlignment.Top))),
                                },
                            });
                            break;
                        }
                        case "foreach":
                            pieces.Add(new InlinePiece("", e, null, InlineKind.Text, CompileForeach(e, [], (x, _) => CompileInlineNodes(x))));
                            break;
                        case "if":
                            pieces.Add(new InlinePiece("", e, null, InlineKind.Text, CompileIf(e, (x, _) => CompileInlineNodes(x))));
                            break;
                        case "else":
                        {
                            var previousIf = pieces.LastOrDefault(p => p.Control is not null)?.Control as IfNode;
                            var lastNonBlank = pieces.LastOrDefault(p => !(p.IsText && string.IsNullOrWhiteSpace(p.Text.Replace(Soft, ' '))));
                            if (previousIf is null || lastNonBlank?.Control != previousIf || previousIf.Else.Length > 0)
                                throw Error(e, "<else> must immediately follow <if>.");
                            Attributes(e);
                            previousIf.Else = CompileInlineNodes(e);
                            break;
                        }
                        case "let":
                            pieces.Add(new InlinePiece("", e, null, InlineKind.Text, CompileLet(e)));
                            break;
                        case "set":
                            pieces.Add(new InlinePiece("", e, null, InlineKind.Text, CompileSet(e)));
                            break;
                        default:
                            throw Unexpected(e, "allowed in text: span, a, br, page-number, total-pages, section-page, inline (plus foreach/if/let/set)");
                    }
                    break;
            }
        }

        ResolveSoftSpaces(pieces);

        foreach (var piece in pieces)
        {
            if (piece.Control is not null)
                nodes.Add(piece.Control);
            else if (piece.Kind != InlineKind.Text)
                nodes.Add(new PageCounterNode(LocationOf(piece.Source), piece.Kind, piece.Style) { Extra = piece.Extra });
            else if (piece.Text.Length > 0)
                nodes.Add(new TextRunNode(LocationOf(piece.Source), ParseInterpolation(piece.Text, LocationOf(piece.Source)), piece.Style) { Extra = piece.Extra });
        }
        return [.. nodes];
    }

    /// <summary>decimal, roman, ROMAN, letters, LETTERS, or zeros for padding ("000").</summary>
    private static Func<int, string>? NumberFormat(string value)
    {
        var s = value.Trim();
        return s switch
        {
            "" or "decimal" or "1" => null,
            "roman" or "i" => PageNumberFormat.RomanLower,
            "ROMAN" or "Roman" or "I" => PageNumberFormat.Roman,
            "letters" or "a" => PageNumberFormat.LettersLower,
            "LETTERS" or "Letters" or "A" => PageNumberFormat.Letters,
            _ when s.All(c => c == '0') => PageNumberFormat.Padded(s.Length),
            _ => throw new FormatException("expected decimal, roman, ROMAN, letters, LETTERS or zeros such as 000."),
        };
    }

    private static string MarkSoft(string text)
    {
        if (text.IndexOfAny(['\n', '\r']) < 0)
            return text;
        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                sb.Append(text[i++]);
                continue;
            }
            var start = i;
            var newline = false;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
                newline |= text[i++] is '\n' or '\r';
            if (newline)
                sb.Append(Soft);
            else
                sb.Append(text, start, i - start);
        }
        return sb.ToString();
    }

    /// <summary>A soft space is kept only between two non-whitespace characters (across span boundaries).</summary>
    private static void ResolveSoftSpaces(List<InlinePiece> pieces)
    {
        // Flat sequence of "characters": text char by char, a page number / control as a single non-whitespace.
        var flat = new List<(int Piece, int Index, char Char)>();
        for (var p = 0; p < pieces.Count; p++)
        {
            if (pieces[p].IsText)
            {
                var text = pieces[p].Text;
                for (var i = 0; i < text.Length; i++)
                    flat.Add((p, i, text[i]));
            }
            else if (pieces[p].Control is not LetNode and not SetNode)
            {
                flat.Add((p, -1, 'x'));
            }
        }

        var keep = new HashSet<(int, int)>();
        for (var k = 0; k < flat.Count; k++)
        {
            if (flat[k].Char != Soft)
                continue;
            var before = k > 0 ? flat[k - 1].Char : ' ';
            var after = NextNonSoft(flat, k);
            if (!char.IsWhiteSpace(before) && before != Soft && after is { } a && !char.IsWhiteSpace(a))
                keep.Add((flat[k].Piece, flat[k].Index));
        }

        for (var p = 0; p < pieces.Count; p++)
        {
            if (!pieces[p].IsText || !pieces[p].Text.Contains(Soft))
                continue;
            var text = pieces[p].Text;
            var sb = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] != Soft)
                    sb.Append(text[i]);
                else if (keep.Contains((p, i)))
                    sb.Append(' ');
            }
            pieces[p].Text = sb.ToString();
        }

        static char? NextNonSoft(List<(int, int, char Char)> flat, int k)
        {
            for (var j = k + 1; j < flat.Count; j++)
                if (flat[j].Char != Soft)
                    return flat[j].Char;
            return null;
        }
    }

    // ---- Attributes ---------------------------------------------------------------------------------

    /// <summary>
    /// Element attributes in order: inherited (from &lt;tr&gt;, &lt;thead&gt;, zebra), then styles from <c>style="a b"</c>,
    /// then its own. Later ones take precedence.
    /// </summary>
    private List<RawAttribute> Gather(XElement element, List<RawAttribute> inherited, string? skip = null)
    {
        var result = new List<RawAttribute>(inherited);
        var own = new List<RawAttribute>();
        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace != XNamespace.None)
                continue;
            var name = attribute.Name.LocalName;
            if (name == skip)
                continue;
            if (name == "style")
            {
                foreach (var styleName in AttributeParsers.Split(attribute.Value))
                    ExpandStyle(styleName, LocationOf(attribute), result, []);
                continue;
            }
            own.Add(new RawAttribute(name, attribute.Value, LocationOf(attribute)));
        }
        result.AddRange(own);
        return result;
    }

    private void ExpandStyle(string name, SourceLocation location, List<RawAttribute> into, HashSet<string> visiting)
    {
        if (!_styles.TryGetValue(name, out var attributes))
            throw new TemplateException($"Style '{name}' is not defined in <styles> (define it before use).", location);
        if (!visiting.Add(name))
            throw new TemplateException($"Style '{name}' inherits from itself (circular reference).", location);
        into.AddRange(attributes);
        visiting.Remove(name);
    }

    private static RawAttribute? Take(List<RawAttribute> attributes, string name)
    {
        RawAttribute? last = null;
        for (var i = attributes.Count - 1; i >= 0; i--)
        {
            if (attributes[i].Name != name)
                continue;
            last ??= attributes[i];
            attributes.RemoveAt(i);
        }
        return last;
    }

    private static Dictionary<string, RawAttribute> TakeSpecific(List<RawAttribute> attributes, params string[] names)
    {
        var result = new Dictionary<string, RawAttribute>();
        foreach (var name in names)
            if (Take(attributes, name) is { } a)
                result[name] = a;
        return result;
    }

    /// <summary>Attributes of control elements (no styles or box model).</summary>
    private Dictionary<string, RawAttribute> Attributes(XElement element, params string[] allowed)
    {
        var result = new Dictionary<string, RawAttribute>();
        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration || attribute.Name.Namespace != XNamespace.None)
                continue;
            var name = attribute.Name.LocalName;
            if (!allowed.Contains(name))
            {
                throw new TemplateException(allowed.Length == 0
                    ? $"<{element.Name.LocalName}> has no attributes ('{name}')."
                    : $"Unknown attribute '{name}' on <{element.Name.LocalName}>. Allowed: {string.Join(", ", allowed)}.", LocationOf(attribute));
            }
            result[name] = new RawAttribute(name, attribute.Value, LocationOf(attribute));
        }
        return result;
    }

    private PatchProgram CompilePatch(List<RawAttribute> attributes, string element, IReadOnlySet<string>? allowed = null)
    {
        var constant = new BoxPatch();
        var dynamic = new List<(Action<BoxPatch, string>, Interpolation, RawAttribute)>();
        foreach (var a in attributes)
        {
            var known = allowed?.Contains(a.Name) ?? AttributeParsers.BoxAttributes.Contains(a.Name) || AttributeParsers.TextAttributes.Contains(a.Name);
            var setter = known ? AttributeParsers.Setter(a.Name, _colors) : null;
            if (setter is null)
            {
                var hint = Suggestions(a.Name, allowed ?? AttributeParsers.BoxAttributes.Concat(AttributeParsers.TextAttributes));
                throw new TemplateException($"Unknown attribute '{a.Name}' on <{element}>.{hint}", a.Location);
            }
            var value = ParseInterpolation(a);
            if (value.Constant is { } text)
                CheckConstant(a, () => { setter(constant, text); return true; });
            else
                dynamic.Add((setter, value, a));
        }
        return new PatchProgram(constant, [.. dynamic]);
    }

    private static string Suggestions(string name, IEnumerable<string> candidates)
    {
        var close = candidates.Where(c => c.Contains(name, StringComparison.Ordinal) || name.Contains(c, StringComparison.Ordinal)
                                          || Distance(c, name) <= 2).Order().Take(3).ToList();
        return close.Count > 0 ? $" Did you mean: {string.Join(", ", close)}?" : "";
    }

    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    // ---- Helpers --------------------------------------------------------------------------------------

    private static T CheckConstant<T>(RawAttribute attribute, Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (FormatException e)
        {
            throw new TemplateException($"Attribute '{attribute.Name}' = '{attribute.Value}': {e.Message}", attribute.Location, e);
        }
    }

    private static double ConstantNumber(RawAttribute attribute)
    {
        if (attribute.Value.Contains('{'))
            throw new TemplateException($"Attribute '{attribute.Name}' does not support expressions.", attribute.Location);
        return CheckConstant(attribute, () => AttributeParsers.Length(attribute.Value));
    }

    /// <summary>Integer ≥ 1 (column count, colspan).</summary>
    private static int ConstantCount(RawAttribute attribute)
    {
        var value = ConstantNumber(attribute);
        return value >= 1 && value <= 10_000 && value == Math.Floor(value)
            ? (int)value
            : throw new TemplateException($"Attribute '{attribute.Name}' = '{attribute.Value}': expected an integer from 1 to 10000.", attribute.Location);
    }

    private static TextAlignment ParseTextAlign(RawAttribute attribute) =>
        CheckConstant(attribute, () => AttributeParsers.TextAlign(attribute.Value));

    private Interpolation ParseInterpolation(RawAttribute attribute) => ParseInterpolation(attribute.Value, attribute.Location, attribute.Name);

    private static Interpolation ParseInterpolation(string text, SourceLocation location, string? attribute = null)
    {
        try
        {
            return Interpolation.Parse(text);
        }
        catch (ExpressionException e)
        {
            var where = attribute is null ? "" : $" in attribute '{attribute}'";
            throw new TemplateException($"Expression error{where} (character {e.Position + 1} in \"{Shorten(text)}\"): {e.Message}", location);
        }
    }

    private static Expr ParseExpression(RawAttribute attribute)
    {
        var text = attribute.Value.Trim();
        // in="{shops}" is also allowed (as in other attributes).
        if (text.Length > 1 && text[0] == '{' && text[^1] == '}' && !text.StartsWith("{{", StringComparison.Ordinal))
            text = text[1..^1];
        try
        {
            return ExpressionParser.Parse(text);
        }
        catch (ExpressionException e)
        {
            throw new TemplateException($"Expression error in '{attribute.Name}' (character {e.Position + 1} in \"{Shorten(text)}\"): {e.Message}", attribute.Location);
        }
    }

    private static string Shorten(string text) => text.Length <= 80 ? text : text[..77] + "...";

    private RawAttribute Required(XElement element, Dictionary<string, RawAttribute> attributes, string name) =>
        attributes.TryGetValue(name, out var a)
            ? a
            : throw new TemplateException($"<{element.Name.LocalName}> requires the '{name}' attribute.", LocationOf(element));

    private static string ValidName(RawAttribute attribute)
    {
        var name = attribute.Value.Trim();
        return ValidName(name, attribute.Location);
    }

    private string ValidName(string name) => ValidName(name, default);

    private static string ValidName(string name, SourceLocation location) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_')
            ? name
            : throw new TemplateException($"Invalid variable name '{name}' (letters, digits and _, starting with a letter).", location);

    private void NoChildren(XElement element)
    {
        if (element.Elements().FirstOrDefault() is { } child)
            throw Error(child, $"<{element.Name.LocalName}> cannot have content.");
        if (element.Nodes().OfType<XText>().FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Value)) is { } text)
            throw Error(text, $"<{element.Name.LocalName}> cannot have content.");
    }

    private SourceLocation Location(XObject node) => LocationOf(node);

    private SourceLocation LocationOf(XObject node) =>
        node is IXmlLineInfo info && info.HasLineInfo() ? new SourceLocation(_file, info.LineNumber, info.LinePosition) : new SourceLocation(_file, 0, 0);

    private TemplateException Error(XObject node, string message) => new(message, LocationOf(node));

    private TemplateException Unexpected(XElement element, string allowed) =>
        Error(element, $"Element <{element.Name.LocalName}> is not allowed here: {allowed}.");
}
