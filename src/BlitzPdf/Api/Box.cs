using BlitzPdf.Barcodes;
using BlitzPdf.Images;
using BlitzPdf.Layout;
using BlitzPdf.Text;

namespace BlitzPdf;

/// <summary>Horizontal alignment of content inside a box.</summary>
public enum HAlign { Left, Center, Right }

/// <summary>Vertical alignment of content inside a box.</summary>
public enum VAlign { Top, Middle, Bottom }

/// <summary>How an image fits into the available space.</summary>
public enum ImageFit
{
    /// <summary>Full width, height from the aspect ratio (default).</summary>
    Width,

    /// <summary>Full height, width from the aspect ratio.</summary>
    Height,

    /// <summary>Largest size that fits, preserving the aspect ratio.</summary>
    Area,

    /// <summary>Stretch to fill the whole space.</summary>
    Stretch,
}

/// <summary>Reusable part of a document (address block, line-item table…).</summary>
public interface IComponent
{
    /// <summary>Describes the component's content in the given box.</summary>
    void Compose(Box box);
}

/// <summary>
/// A rectangular slot for ONE piece of content (text, image, column, row, table…) with a CSS-like
/// box model, from the outside in:
/// <c>size → margin → background + border → padding → link → alignment → content</c>.
/// Styling methods return the same box, so they can be chained:
/// <code>cell.Background("#FAF7F8").BorderBottom(0.5, border).Padding(4).Text(shop.Name, s => s.SemiBold());</code>
/// The border takes up no space (it is drawn centered on the edge).
/// </summary>
public sealed class Box
{
    // Rarely used properties live in lazily allocated objects: a box is created for every
    // Item()/Cell(), and most have only content (fewer allocations while describing a document).
    private BoxEdges? _edges;
    private BoxExtras? _size;
    private string? _link;
    private Func<TextStyle, TextStyle>? _textStyle;

    // Content: a string (plain text, styled by _contentStyle) or a Func<BuildContext, Element>. Plain text is by far
    // the most common content, and keeping it in fields saves a closure and a delegate per box.
    private object? _content;
    private Func<TextStyle, TextStyle>? _contentStyle;
    private Color? _background;

    // 0 = not set, otherwise the enum value + 1.
    private byte _hAlign;
    private byte _vAlign;
    private byte _contentAlignment;

    internal bool IsEmpty => _content is null && _background is null && _size?.Height is null && _size?.MinHeight is null;

    // ---- Margin (space outside the background and border) --------------------------------------

    public Box Margin(double all) => Margin(all, all, all, all);

    public Box Margin(double vertical, double horizontal) => Margin(vertical, horizontal, vertical, horizontal);

    public Box Margin(double top, double right, double bottom, double left)
    {
        (E.MT, E.MR, E.MB, E.ML) = (Guard.Length(top), Guard.Length(right), Guard.Length(bottom), Guard.Length(left));
        return this;
    }

    public Box MarginTop(double value) { E.MT = Guard.Length(value); return this; }
    public Box MarginRight(double value) { E.MR = Guard.Length(value); return this; }
    public Box MarginBottom(double value) { E.MB = Guard.Length(value); return this; }
    public Box MarginLeft(double value) { E.ML = Guard.Length(value); return this; }
    public Box MarginVertical(double value) { E.MT = E.MB = Guard.Length(value); return this; }
    public Box MarginHorizontal(double value) { E.ML = E.MR = Guard.Length(value); return this; }

    // ---- Padding (space inside the background and border) ---------------------------------------

    public Box Padding(double all) => Padding(all, all, all, all);

    public Box Padding(double vertical, double horizontal) => Padding(vertical, horizontal, vertical, horizontal);

    public Box Padding(double top, double right, double bottom, double left)
    {
        (E.PT, E.PR, E.PB, E.PL) = (Guard.Length(top), Guard.Length(right), Guard.Length(bottom), Guard.Length(left));
        return this;
    }

    public Box PaddingTop(double value) { E.PT = Guard.Length(value); return this; }
    public Box PaddingRight(double value) { E.PR = Guard.Length(value); return this; }
    public Box PaddingBottom(double value) { E.PB = Guard.Length(value); return this; }
    public Box PaddingLeft(double value) { E.PL = Guard.Length(value); return this; }
    public Box PaddingVertical(double value) { E.PT = E.PB = Guard.Length(value); return this; }
    public Box PaddingHorizontal(double value) { E.PL = E.PR = Guard.Length(value); return this; }

    // ---- Background and border ------------------------------------------------------------------

    public Box Background(Color color) { _background = color; return this; }

    public Box Background(string hex) => Background(Color.FromHex(hex));

    public Box Border(double width, Color? color = null)
    {
        E.BT = E.BR = E.BB = E.BL = Guard.Length(width);
        if (color is { } c) E.BorderColor = c;
        return this;
    }

    public Box BorderTop(double width, Color? color = null) { E.BT = Guard.Length(width); if (color is { } c) E.BorderColor = c; return this; }
    public Box BorderRight(double width, Color? color = null) { E.BR = Guard.Length(width); if (color is { } c) E.BorderColor = c; return this; }
    public Box BorderBottom(double width, Color? color = null) { E.BB = Guard.Length(width); if (color is { } c) E.BorderColor = c; return this; }
    public Box BorderLeft(double width, Color? color = null) { E.BL = Guard.Length(width); if (color is { } c) E.BorderColor = c; return this; }
    public Box BorderColor(Color color) { E.BorderColor = color; return this; }

    // ---- Alignment and size ---------------------------------------------------------------------

    /// <summary>Content takes its natural size and is aligned within the box. Text inherits the same alignment.</summary>
    public Box Align(HAlign? horizontal = null, VAlign? vertical = null)
    {
        if (horizontal is { } h) _hAlign = (byte)((int)h + 1);
        if (vertical is { } v) _vAlign = (byte)((int)v + 1);
        return this;
    }

    public Box AlignLeft() => Align(HAlign.Left);
    public Box AlignCenter() => Align(HAlign.Center);
    public Box AlignRight() => Align(HAlign.Right);
    public Box AlignTop() => Align(vertical: VAlign.Top);
    public Box AlignMiddle() => Align(vertical: VAlign.Middle);
    public Box AlignBottom() => Align(vertical: VAlign.Bottom);

    /// <summary>Fixed box width (includes margin).</summary>
    public Box Width(double value) { S.Width = Guard.Length(value); return this; }
    public Box MinWidth(double value) { S.MinWidth = Guard.Length(value); return this; }
    public Box MaxWidth(double value) { S.MaxWidth = Guard.Length(value); return this; }

    /// <summary>Fixed box height (includes margin).</summary>
    public Box Height(double value) { S.Height = Guard.Length(value); return this; }
    public Box MinHeight(double value) { S.MinHeight = Guard.Length(value); return this; }
    public Box MaxHeight(double value) { S.MaxHeight = Guard.Length(value); return this; }

    // ---- Behaviour --------------------------------------------------------------------------------

    /// <summary>Clickable URI link over the content (inside the padding).</summary>
    public Box Link(string uri) { _link = uri; return this; }

    /// <summary>Content is not split across pages: it fits whole or moves to the next page.</summary>
    public Box KeepTogether() { S.KeepTogether = true; return this; }

    /// <summary>Entry in the PDF outline (bookmarks), at the place where the box first appears.</summary>
    public Box Bookmark(string title, int level = 0)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        S.Bookmark = title;
        S.BookmarkLevel = level;
        return this;
    }

    /// <summary>Modifies the default text style for all content of this box.</summary>
    public Box TextStyle(Func<TextStyle, TextStyle> modify)
    {
        var previous = _textStyle;
        _textStyle = previous is null ? modify : s => modify(previous(s));
        return this;
    }

    // ---- Content (exactly one) ------------------------------------------------------------------

    /// <summary>Text in the inherited style, optionally modified (<c>s => s.Bold().WithSize(10)</c>).</summary>
    public void Text(string text, Func<TextStyle, TextStyle>? style = null, TextAlignment? alignment = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_content is not null)
            throw new InvalidOperationException("The box already has content. Use Column or Row for multiple elements.");
        _content = text;
        _contentStyle = style;
        _contentAlignment = alignment is { } a ? (byte)((int)a + 1) : (byte)0;
    }

    /// <summary>Paragraph made of several differently styled parts, with page number and total page count.</summary>
    public void Text(Action<RichText> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var rich = new RichText();
        compose(rich);
        SetContent(rich.Build);
    }

    public void Image(Image image, ImageFit fit = ImageFit.Width)
    {
        ArgumentNullException.ThrowIfNull(image);
        var scaling = fit switch
        {
            ImageFit.Height => ImageScaling.FitHeight,
            ImageFit.Area => ImageScaling.FitArea,
            ImageFit.Stretch => ImageScaling.Resize,
            _ => ImageScaling.FitWidth,
        };
        SetContent(_ => new ImageElement(image, scaling));
    }

    /// <summary>
    /// SVG vector image, sized like <see cref="Image(Images.Image, ImageFit)"/> (full width by default). Text in the
    /// SVG uses registered fonts: the first registered family of its font-family, otherwise the inherited font.
    /// </summary>
    public void Svg(Images.SvgImage svg, ImageFit fit = ImageFit.Width)
    {
        ArgumentNullException.ThrowIfNull(svg);
        var scaling = fit switch
        {
            ImageFit.Height => ImageScaling.FitHeight,
            ImageFit.Area => ImageScaling.FitArea,
            ImageFit.Stretch => ImageScaling.Resize,
            _ => ImageScaling.FitWidth,
        };
        SetContent(ctx => new Svg.SvgElement(svg, scaling, ctx.Fonts, ctx.Style.FontFamily));
    }

    /// <summary>SVG from markup (the text of an .svg file, not a path: use <see cref="Images.SvgImage.FromFile"/> for files).</summary>
    /// <exception cref="Images.ImageFormatException">The text is not an SVG document.</exception>
    public void Svg(string svgMarkup, ImageFit fit = ImageFit.Width) => Svg(Images.SvgImage.Parse(svgMarkup), fit);

    /// <summary>Elements stacked vertically; splits across pages.</summary>
    public void Column(Action<ColumnBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var column = new ColumnBuilder();
        compose(column);
        SetContent(column.Build);
    }

    /// <summary>Elements side by side (constant, relative and auto widths).</summary>
    public void Row(Action<RowBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var row = new RowBuilder();
        compose(row);
        SetContent(row.Build);
    }

    /// <summary>Table with a repeated header; rows split across pages.</summary>
    public void Table(Action<TableBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var table = new TableBuilder();
        compose(table);
        SetContent(table.Build);
    }

    public void LineHorizontal(double thickness, Color? color = null) =>
        SetContent(_ => new LineElement(true, thickness, color ?? Color.Black));

    public void LineVertical(double thickness, Color? color = null) =>
        SetContent(_ => new LineElement(false, thickness, color ?? Color.Black));

    /// <summary>
    /// QR code (vector, with quiet zone): the largest square that fits in the box. Set the size
    /// with <see cref="Width"/>/<see cref="Height"/>, e.g. <c>box.Width(90).QrCode(url)</c>.
    /// </summary>
    public void QrCode(string text, QrErrorCorrection errorCorrection = QrErrorCorrection.Medium, Color? color = null)
    {
        var code = Barcodes.QrCode.Encode(text, errorCorrection);
        SetContent(_ => new QrCodeElement(code, color ?? Color.Black));
    }

    /// <summary>Code 128 barcode across the full width (height 20 % of width, or <see cref="Height"/>).</summary>
    /// <param name="showText">Text centered below the bars (in the inherited style).</param>
    public void Code128(string text, Color? color = null, bool showText = false) =>
        Barcode(Barcodes.Code128.Encode(text), color, 0.2, showText);

    /// <summary>EAN-13 barcode (12 digits + computed check digit, or 13 with validation).</summary>
    public void Ean13(string digits, Color? color = null, bool showText = false) =>
        Barcode(Barcodes.Ean13.Encode(digits), color, 0.6, showText);

    private void Barcode(LinearBarcode code, Color? color, double aspect, bool showText) => SetContent(ctx =>
    {
        var bars = new LinearBarcodeElement(code, color ?? Color.Black, aspect);
        if (!showText)
            return bars;
        var text = new TextElement(code.Text, ctx.Style, TextAlignment.Center, ctx.Fonts);
        return new LabeledBarcodeElement(bars, text, aspect, ctx.Style.FontSize * 0.15);
    });

    /// <summary>
    /// Chart (column, bar, line, area, pie/donut or scatter), drawn as vector graphics in the inherited text style.
    /// Without a box height it takes the full width and width × aspect ratio in height (see
    /// <see cref="Charts.ChartBuilder.AspectRatio"/>); with <see cref="Height"/> or <see cref="MaxHeight"/> it fills that height.
    /// A chart is never split across pages.
    /// </summary>
    /// <exception cref="InvalidOperationException">The series cannot be combined (e.g. a pie with other series).</exception>
    public void Chart(Action<Charts.ChartBuilder> describe)
    {
        ArgumentNullException.ThrowIfNull(describe);
        var chart = new Charts.ChartBuilder();
        describe(chart);
        chart.Validate();
        SetContent(ctx => new Charts.ChartElement(chart, ctx.Style, ctx.Fonts, _size?.Height is not null || _size?.MaxHeight is not null));
    }

    /// <summary>
    /// Sparkline: a small chart without axes or labels, e.g. a trend in a table cell. It takes the full width;
    /// its height is <see cref="Height"/> when set, otherwise one line of the inherited text (1.2 × the font size).
    /// <see cref="double.NaN"/> values leave a gap.
    /// </summary>
    /// <example><c>cell.Sparkline(shop.MonthlySales, s => s.Column().Highlight(SparklinePoints.High));</c></example>
    public void Sparkline<TValue>(IEnumerable<TValue> values, Action<Charts.SparklineBuilder>? describe = null)
        where TValue : System.Numerics.INumberBase<TValue>
    {
        var spark = new Charts.SparklineBuilder(Charts.SparklineBuilder.ToValues(values));
        describe?.Invoke(spark);
        SetContent(ctx => new Charts.SparklineElement(spark, ctx.Style.FontSize * 1.2, _size?.Height is not null || _size?.MaxHeight is not null));
    }

    /// <summary>The rest of the page stays empty; content continues on the next one.</summary>
    public void PageBreak() => SetContent(_ => new PageBreakElement());

    public void Component(IComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        var inner = new Box();
        component.Compose(inner);
        SetContent(inner.Build);
    }

    /// <summary>Empty content (the box still draws its background/border and takes its specified size).</summary>
    public void Empty() => SetContent(_ => new EmptyElement());

    /// <summary>Content is another box (nested; a box without styling adds nothing to the layout).</summary>
    internal void Nest(Box inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        SetContent(inner.Build);
    }

    private void SetContent(Func<BuildContext, Element> content)
    {
        if (_content is not null)
            throw new InvalidOperationException("The box already has content. Use Column or Row for multiple elements.");
        _content = content;
    }

    // ---- Conversion to layout ---------------------------------------------------------------------

    internal Element Build(BuildContext context)
    {
        if (_textStyle is { } modify)
            context = context with { Style = context.Apply(modify, context.Style) };

        Element element = _content switch
        {
            string text => new TextElement(text,
                _contentStyle is { } style ? context.Apply(style, context.Style) : context.Style,
                _contentAlignment == 0 ? null : (TextAlignment)(_contentAlignment - 1), context.Fonts),
            Func<BuildContext, Element> build => build(context),
            _ => new EmptyElement(),
        };

        if (_hAlign != 0 || _vAlign != 0)
            element = new AlignmentElement(element,
                _hAlign == 0 ? null : (HorizontalAlignment)(_hAlign - 1),
                _vAlign == 0 ? null : (VerticalAlignment)(_vAlign - 1));
        if (_link is { } uri)
            element = new HyperlinkElement(element, uri);

        // Padding, border, background and (when nothing sits between them) margin are one element.
        var edges = _edges;
        var size = _size;
        var padding = edges is not null && (edges.PT != 0 || edges.PR != 0 || edges.PB != 0 || edges.PL != 0);
        var border = edges is not null && (edges.BT != 0 || edges.BR != 0 || edges.BB != 0 || edges.BL != 0);
        var margin = edges is not null && (edges.MT != 0 || edges.MR != 0 || edges.MB != 0 || edges.ML != 0);
        var between = size is not null && (size.Bookmark is not null || size.KeepTogether);
        if (padding || border || _background is not null || (margin && !between))
            element = new BoxElement(element, edges ?? BoxEdges.None, _background, padding, border, margin && !between);
        if (between)
        {
            if (size!.Bookmark is { } title)
                element = new BookmarkElement(element, title, size.BookmarkLevel);
            if (size.KeepTogether)
                element = new ShowEntireElement(element);
            if (margin)
                element = new PaddingElement(element, edges!.MT, edges.MR, edges.MB, edges.ML);
        }
        if (size is not null && (size.Width is not null || size.MinWidth is not null || size.MaxWidth is not null || size.Height is not null || size.MinHeight is not null || size.MaxHeight is not null))
        {
            element = new ConstrainedElement(element)
            {
                MinWidth = size.Width ?? size.MinWidth,
                MaxWidth = size.Width ?? size.MaxWidth,
                MinHeight = size.Height ?? size.MinHeight,
                MaxHeight = size.Height ?? size.MaxHeight,
            };
        }
        return element;
    }

    private BoxEdges E => _edges ??= new BoxEdges();

    private BoxExtras S => _size ??= new BoxExtras();

    /// <summary>Rarely used settings: size constraints, bookmark and keep-together.</summary>
    private sealed class BoxExtras
    {
        public double? Width, MinWidth, MaxWidth, Height, MinHeight, MaxHeight;
        public string? Bookmark;
        public int BookmarkLevel;
        public bool KeepTogether;
    }
}

/// <summary>Paragraph made of parts (spans) with their own styles.</summary>
public sealed class RichText
{
    private readonly List<(TextItemKind Kind, string Text, Func<TextStyle, TextStyle>? Style)> _items = [];
    private Func<TextStyle, TextStyle>? _style;

    /// <summary>Line alignment (if unset: inherited from <see cref="Box.Align"/> or left).</summary>
    public TextAlignment? Alignment { get; set; }

    /// <summary>Modifies the style of all parts of this paragraph.</summary>
    public RichText Style(Func<TextStyle, TextStyle> modify)
    {
        _style = modify;
        return this;
    }

    public RichText Span(string text, Func<TextStyle, TextStyle>? style = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        _items.Add((TextItemKind.Text, text, style));
        return this;
    }

    /// <summary>Current page number.</summary>
    public RichText PageNumber(Func<TextStyle, TextStyle>? style = null)
    {
        _items.Add((TextItemKind.PageNumber, "", style));
        return this;
    }

    /// <summary>Total number of pages in the document.</summary>
    public RichText TotalPages(Func<TextStyle, TextStyle>? style = null)
    {
        _items.Add((TextItemKind.TotalPages, "", style));
        return this;
    }

    internal Element Build(BuildContext context)
    {
        var baseStyle = _style is null ? context.Style : context.Apply(_style, context.Style);
        if (_items.Count == 0)
            return new TextElement("", baseStyle, Alignment, context.Fonts);
        var items = new TextItem[_items.Count];
        for (var i = 0; i < items.Length; i++)
        {
            var (kind, text, modify) = _items[i];
            items[i] = new TextItem(kind, text, modify is null ? baseStyle : context.Apply(modify, baseStyle));
        }
        return TextElement.Create(items, Alignment, context.Fonts);
    }
}

/// <summary>Column: elements stacked vertically.</summary>
public sealed class ColumnBuilder
{
    private readonly List<Box> _items = [];

    /// <summary>Spacing between elements in pt.</summary>
    public double Spacing { get; set => field = Guard.Length(value); }

    /// <summary>New column element.</summary>
    public Box Item()
    {
        var box = new Box();
        _items.Add(box);
        return box;
    }

    internal Element Build(BuildContext context)
    {
        var items = _items;
        return new ColumnElement(ElementSource.Create(items.Count, i => items[i].Build(context)), Spacing);
    }
}

/// <summary>Row: elements side by side.</summary>
public sealed class RowBuilder
{
    private readonly List<(RowItemKind Kind, double Size, Box Box)> _items = [];

    /// <summary>Spacing between elements in pt.</summary>
    public double Spacing { get; set => field = Guard.Length(value); }

    /// <summary>Constant width in pt.</summary>
    public Box Constant(double width) => Add(RowItemKind.Constant, Guard.Length(width));

    /// <summary>Share of the remaining width proportional to the weight.</summary>
    public Box Relative(double weight = 1) => Add(RowItemKind.Relative, Guard.Positive(weight));

    /// <summary>Width of the content.</summary>
    public Box Auto() => Add(RowItemKind.Auto, 0);

    /// <summary>Width from a spec string: <c>"120"</c> (pt), <c>"*"</c> / <c>"2.5*"</c> (relative), <c>"auto"</c>.</summary>
    public Box Col(string spec)
    {
        var (relative, size, auto) = SizeSpec.Parse(spec);
        return auto ? Auto() : relative ? Relative(size) : Constant(size);
    }

    /// <inheritdoc cref="Constant"/>
    public Box Col(double width) => Constant(width);

    private Box Add(RowItemKind kind, double size)
    {
        var box = new Box();
        _items.Add((kind, size, box));
        return box;
    }

    internal Element Build(BuildContext context)
    {
        var children = new RowItem[_items.Count];
        for (var i = 0; i < children.Length; i++)
        {
            var (kind, size, box) = _items[i];
            children[i] = new RowItem(kind, size, box.Build(context));
        }
        return new RowElement(children, Spacing);
    }
}

/// <summary>Table: columns, header (repeated on every page) and cells row by row.</summary>
public sealed class TableBuilder
{
    private readonly List<TableColumn> _columns = [];
    private readonly List<(Box Box, int Span)> _header = [];
    private readonly List<(Box Box, int Span)> _cells = [];

    /// <summary>Styling of cells created by <see cref="Header(string[])"/> (e.g. background, padding, bold).</summary>
    public Action<Box>? HeaderCellStyle { get; set; }

    /// <summary>Styling of cells created by <see cref="Row(string[])"/>.</summary>
    public Action<Box>? CellStyle { get; set; }

    /// <summary>Columns from spec strings: <c>"24"</c> (pt) or <c>"*"</c> / <c>"2.2*"</c> (relative).</summary>
    public TableBuilder Columns(params string[] specs)
    {
        foreach (var spec in specs)
        {
            var (relative, size, auto) = SizeSpec.Parse(spec);
            if (auto)
                throw new ArgumentException("A table column cannot be 'auto'.", nameof(specs));
            _columns.Add(relative ? TableColumn.Relative(size) : TableColumn.Constant(size));
        }
        return this;
    }

    public TableBuilder ConstantColumn(double width)
    {
        _columns.Add(TableColumn.Constant(Guard.Length(width)));
        return this;
    }

    public TableBuilder RelativeColumn(double weight = 1)
    {
        _columns.Add(TableColumn.Relative(Guard.Positive(weight)));
        return this;
    }

    /// <summary>Header cell (the header is drawn at the top of the table on every page).</summary>
    public Box HeaderCell(int columnSpan = 1)
    {
        CheckSpan(columnSpan);
        var box = new Box();
        _header.Add((box, columnSpan));
        return box;
    }

    /// <summary>Header made of texts, one per column (styling from <see cref="HeaderCellStyle"/>).</summary>
    public TableBuilder Header(params string[] titles)
    {
        foreach (var title in titles)
        {
            var cell = HeaderCell();
            HeaderCellStyle?.Invoke(cell);
            cell.Text(title);
        }
        return this;
    }

    /// <summary>Next cell (filled row by row, left to right).</summary>
    public Box Cell(int columnSpan = 1)
    {
        CheckSpan(columnSpan);
        var box = new Box();
        _cells.Add((box, columnSpan));
        return box;
    }

    /// <summary>Row made of texts (styling from <see cref="CellStyle"/>).</summary>
    public TableBuilder Row(params string[] texts)
    {
        foreach (var text in texts)
        {
            var cell = Cell();
            CellStyle?.Invoke(cell);
            cell.Text(text);
        }
        return this;
    }

    internal Element Build(BuildContext context)
    {
        if (_columns.Count == 0)
            throw new InvalidOperationException("The table has no columns (Columns / ConstantColumn / RelativeColumn).");
        foreach (var (_, span) in _header.Concat(_cells))
            CheckSpan(span);
        var cells = _cells;
        var spans = new int[cells.Count];
        for (var i = 0; i < spans.Length; i++)
            spans[i] = cells[i].Span;
        return new TableElement(_columns, BuildCells(_header, context),
            spans, ElementSource.Create(cells.Count, i => cells[i].Box.Build(context)));
    }

    /// <summary>colspan from 1 to the number of columns (checked immediately if columns are already defined, otherwise in Build).</summary>
    private void CheckSpan(int columnSpan)
    {
        if (columnSpan < 1)
            throw new ArgumentOutOfRangeException(nameof(columnSpan), columnSpan, "colspan must be at least 1.");
        if (_columns.Count > 0 && columnSpan > _columns.Count)
            throw new ArgumentOutOfRangeException(nameof(columnSpan), columnSpan, $"colspan {columnSpan} is greater than the number of table columns ({_columns.Count}).");
    }

    private static TableCell[] BuildCells(List<(Box Box, int Span)> cells, BuildContext context)
    {
        var built = new TableCell[cells.Count];
        for (var i = 0; i < built.Length; i++)
            built[i] = new TableCell(cells[i].Box.Build(context), cells[i].Span);
        return built;
    }
}

internal static class SizeSpec
{
    public static (bool Relative, double Size, bool Auto) Parse(string spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var s = spec.Trim();
        if (s.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return (false, 0, true);
        if (s.EndsWith('*'))
        {
            var weight = s.Length == 1 ? 1 : Number(s[..^1], spec);
            return weight > 0 ? (true, weight, false) : throw new FormatException($"Relative width '{spec}' must be greater than 0.");
        }
        return (false, Number(s, spec), false);

        static double Number(string text, string spec) =>
            double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0
                ? v
                : throw new FormatException($"Invalid width '{spec}' (expected e.g. \"120\", \"*\", \"2.5*\", \"auto\").");
    }
}
