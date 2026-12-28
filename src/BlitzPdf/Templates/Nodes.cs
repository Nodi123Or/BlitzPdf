using BlitzPdf.Data;
using BlitzPdf.Text;

namespace BlitzPdf.Templates;

// Compiled template: a node tree that calls the public Box API when rendered (the same path as C# code).
// An "emitter" is where a node writes its result: a column, row, table, inline text or the document.

internal abstract class Emitter;

/// <summary>Single content of a box (header, cell, col…): the element gets a nested box.</summary>
internal sealed class SlotEmitter(Box box) : Emitter
{
    private bool _used;

    public Box Take(SourceLocation location)
    {
        if (_used)
            throw new TemplateException("Only one element is allowed here (use <column> for more).", location);
        _used = true;
        var inner = new Box();
        box.Nest(inner);
        return inner;
    }
}

internal sealed class ColumnEmitter(ColumnBuilder column) : Emitter
{
    public ColumnBuilder Column { get; } = column;
}

internal sealed class GridEmitter(TableBuilder table) : Emitter
{
    public TableBuilder Table { get; } = table;
}

internal sealed class RowEmitter(RowBuilder row) : Emitter
{
    public RowBuilder Row { get; } = row;
}

internal sealed class TableEmitter(TableBuilder table, bool header, bool footer = false) : Emitter
{
    public TableBuilder Table { get; } = table;
    public bool Header { get; } = header;
    public bool Footer { get; } = footer;
}

internal sealed class LayersEmitter(LayersBuilder layers) : Emitter
{
    public LayersBuilder Layers { get; } = layers;
}

internal sealed class DecorationEmitter(DecorationBuilder decoration) : Emitter
{
    public DecorationBuilder Decoration { get; } = decoration;
    public HashSet<string> Used { get; } = [];
}

internal sealed class InlinedEmitter(InlinedBuilder inlined) : Emitter
{
    public InlinedBuilder Inlined { get; } = inlined;
}

internal enum InlineKind { Text, PageNumber, TotalPages, SectionBegin, SectionEnd, SectionPage, SectionTotal, Element }

/// <summary>What a piece of text carries beyond text and style: a link, a number format, a section, or an element in the line.</summary>
internal sealed class InlineExtra
{
    /// <summary>URI or section name of a link; the section name of a section page number.</summary>
    public Interpolation? Target { get; init; }
    public bool IsSection { get; init; }
    public Func<int, string>? Format { get; init; }
    public PatchProgram? Patch { get; init; }
    public SlotContent? Content { get; init; }
    public InlineAlignment Alignment { get; init; }
}

internal readonly record struct InlineRun(InlineKind Kind, string Text, BoxPatch? Style)
{
    public InlineExtra? Extra { get; init; }

    /// <summary>The evaluated <see cref="InlineExtra.Target"/>.</summary>
    public string? Target { get; init; }

    /// <summary>Fills the box of an element in the line (evaluated where the run was made, with its variables).</summary>
    public Action<Box>? Compose { get; init; }
}

internal sealed class InlineEmitter : Emitter
{
    public List<InlineRun> Runs { get; } = [];
}

internal sealed class DocumentEmitter(PdfDocument document) : Emitter
{
    public PdfDocument Document { get; } = document;
}

internal abstract class Node(SourceLocation location)
{
    public SourceLocation Location { get; } = location;

    public abstract void Emit(Emitter emitter, Scope? scope, RenderContext ctx);

    /// <summary>Children in order; &lt;let&gt; introduces a variable for the following siblings.</summary>
    public static void EmitAll(Node[] nodes, Emitter emitter, Scope? scope, RenderContext ctx)
    {
        StackGuard.Check();
        foreach (var node in nodes)
        {
            try
            {
                if (node is LetNode let)
                    scope = new Scope(scope, let.Name, let.Value.Eval(scope, ctx));
                else
                    node.Emit(emitter, scope, ctx);
            }
            catch (Exception e) when (e is not TemplateException)
            {
                var message = e is ArgumentException { ParamName: { } param } ? e.Message.Replace($" (Parameter '{param}')", "", StringComparison.Ordinal) : e.Message;
                throw new TemplateException(message, node.Location, e);
            }
        }
    }
}

// ---- Control flow ----------------------------------------------------------------------------------

internal sealed class LetNode(SourceLocation location, string name, Expr value) : Node(location)
{
    public string Name { get; } = name;
    public Expr Value { get; } = value;

    // Handled by EmitAll (changes the scope for siblings).
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx) { }
}

internal sealed class SetNode(SourceLocation location, string name, Expr value) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var target = Scope.Find(scope, name)
                     ?? throw new TemplateException($"<set>: variable '{name}' is not defined with <let> in this or a parent scope.", Location);
        target.Value = value.Eval(scope, ctx);
    }
}

internal sealed class ForeachNode(SourceLocation location, string item, string? index, Expr source, string[]? zebra, Node[] children) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var list = source.Eval(scope, ctx);
        var i = 0;
        foreach (var value in list.Items)
        {
            var inner = new Scope(scope, item, value);
            inner = new Scope(inner, "$index", DataItem.From(i));
            inner = new Scope(inner, "$number", DataItem.From(i + 1));
            if (index is not null)
                inner = new Scope(inner, index, DataItem.From(i));
            if (zebra is not null)
                inner = new Scope(inner, "$zebra", DataItem.From(zebra[i % zebra.Length]));
            EmitAll(children, emitter, inner, ctx);
            i++;
        }
    }
}

internal sealed class IfNode(SourceLocation location, Expr test, Node[] then) : Node(location)
{
    public Node[] Else { get; set; } = [];

    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx) =>
        EmitAll(Values.IsTruthy(test.Eval(scope, ctx)) ? then : Else, emitter, scope, ctx);
}

// ---- Inline (text content) ------------------------------------------------------------------------

internal sealed class TextRunNode(SourceLocation location, Interpolation text, PatchProgram? style) : Node(location)
{
    public InlineExtra? Extra { get; init; }

    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx) =>
        ((InlineEmitter)emitter).Runs.Add(new InlineRun(InlineKind.Text, text.Evaluate(scope, ctx), style?.Evaluate(scope, ctx))
        {
            Extra = Extra,
            Target = Extra?.Target?.Evaluate(scope, ctx),
        });
}

internal sealed class PageCounterNode(SourceLocation location, InlineKind kind, PatchProgram? style) : Node(location)
{
    public InlineExtra? Extra { get; init; }

    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var extra = Extra;
        ((InlineEmitter)emitter).Runs.Add(new InlineRun(kind, "", style?.Evaluate(scope, ctx))
        {
            Extra = extra,
            Target = extra?.Target?.Evaluate(scope, ctx),
            Compose = extra?.Content is { } content
                ? box =>
                {
                    extra.Patch?.ApplyTo(box, scope, ctx);
                    content.Fill(box, scope, ctx);
                }
                : null,
        });
    }
}

/// <summary>Text content: a single string → <see cref="Box.Text(string, Func{TextStyle, TextStyle}?, TextAlignment?)"/>, otherwise RichText.</summary>
internal sealed class InlineContent(Node[] nodes, TextAlignment? alignment)
{
    public void Fill(Box box, Scope? scope, RenderContext ctx)
    {
        // Runs are needed only until the box is filled (RichText copies them immediately), so the emitter is per thread.
        var emitter = t_emitter ?? new InlineEmitter();
        t_emitter = null; // nested filling (if it ever happens) gets its own emitter
        var runs = emitter.Runs;
        runs.Clear();
        try
        {
            Node.EmitAll(nodes, emitter, scope, ctx);
            if (runs.Count == 0)
            {
                box.Text("", null, alignment);
                return;
            }
            if (runs is [{ Kind: InlineKind.Text, Style: null, Extra: null } single])
            {
                box.Text(single.Text, null, alignment);
                return;
            }
            box.Text(rich =>
            {
                rich.Alignment = alignment;
                foreach (var run in runs)
                {
                    Func<TextStyle, TextStyle>? style = run.Style is { HasText: true } patch ? patch.ApplyText : null;
                    var format = run.Extra?.Format;
                    switch (run.Kind)
                    {
                        case InlineKind.Text when run.Target is { Length: > 0 } target:
                            if (run.Extra!.IsSection)
                                rich.SectionLink(run.Text, target, style);
                            else
                                rich.Hyperlink(run.Text, target, style);
                            break;
                        case InlineKind.Text: rich.Span(run.Text, style); break;
                        case InlineKind.PageNumber: rich.PageNumber(style, format); break;
                        case InlineKind.TotalPages: rich.TotalPages(style, format); break;
                        case InlineKind.SectionBegin: rich.BeginPageNumberOfSection(run.Target!, style, format); break;
                        case InlineKind.SectionEnd: rich.EndPageNumberOfSection(run.Target!, style, format); break;
                        case InlineKind.SectionPage: rich.PageNumberWithinSection(run.Target!, style, format); break;
                        case InlineKind.SectionTotal: rich.TotalPagesWithinSection(run.Target!, style, format); break;
                        default: rich.Element(run.Compose!, run.Extra!.Alignment); break;
                    }
                }
            });
        }
        finally
        {
            runs.Clear(); // do not keep texts and patches alive
            t_emitter = emitter;
        }
    }

    [ThreadStatic]
    private static InlineEmitter? t_emitter;
}

/// <summary>Box content: empty, inline text, one element or several elements (implicit column).</summary>
internal sealed class SlotContent
{
    private readonly InlineContent? _inline;
    private readonly Node[] _nodes;
    private readonly bool _single;
    private readonly double _spacing;

    public static readonly SlotContent Empty = new(null, [], false, 0);

    private SlotContent(InlineContent? inline, Node[] nodes, bool single, double spacing)
    {
        _inline = inline;
        _nodes = nodes;
        _single = single;
        _spacing = spacing;
    }

    public static SlotContent Inline(InlineContent inline) => new(inline, [], false, 0);

    /// <summary>A single element (plus any let/set) goes directly into the box; several go into a column with spacing.</summary>
    public static SlotContent Blocks(Node[] nodes, double spacing)
    {
        var boxes = nodes.Count(n => n is not LetNode and not SetNode);
        if (boxes == 0 && nodes.Length == 0)
            return Empty;
        var single = boxes == 1 && nodes.Single(n => n is not LetNode and not SetNode) is BoxNode;
        return new SlotContent(null, nodes, single, spacing);
    }

    public void Fill(Box box, Scope? scope, RenderContext ctx)
    {
        if (_inline is not null)
        {
            _inline.Fill(box, scope, ctx);
        }
        else if (_single)
        {
            Node.EmitAll(_nodes, new SlotEmitter(box), scope, ctx);
        }
        else if (_nodes.Length > 0)
        {
            box.Column(column =>
            {
                column.Spacing = _spacing;
                Node.EmitAll(_nodes, new ColumnEmitter(column), scope, ctx);
            });
        }
    }
}

// ---- Box elements --------------------------------------------------------------------------------

/// <summary>Element that occupies a box (column item, grid cell or the sole content of a slot).</summary>
internal abstract class BoxNode(SourceLocation location, PatchProgram patch) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var box = emitter switch
        {
            SlotEmitter slot => slot.Take(Location),
            ColumnEmitter column => column.Column.Item(),
            GridEmitter grid => grid.Table.Cell(),
            InlinedEmitter inlined => inlined.Inlined.Item(),
            _ => throw new TemplateException("Element is not allowed here.", Location),
        };
        patch.ApplyTo(box, scope, ctx);
        Fill(box, scope, ctx);
    }

    protected abstract void Fill(Box box, Scope? scope, RenderContext ctx);
}

internal sealed class TextNode(SourceLocation location, PatchProgram patch, InlineContent content) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => content.Fill(box, scope, ctx);
}

/// <summary>&lt;box&gt;: just the box model around the content.</summary>
internal sealed class SlotNode(SourceLocation location, PatchProgram patch, SlotContent content) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => content.Fill(box, scope, ctx);
}

internal sealed class ImageNode(SourceLocation location, PatchProgram patch, Interpolation source, ImageFit fit) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) =>
        box.Image(ctx.Template.ResolveImage(source.EvaluateItem(scope, ctx), Location, fromData: !source.IsConstant), fit);
}

internal sealed class SvgImageNode(SourceLocation location, PatchProgram patch, Interpolation source, ImageFit fit) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) =>
        box.Svg(ctx.Template.ResolveSvg(source.EvaluateItem(scope, ctx), Location, fromData: !source.IsConstant), fit);
}

internal sealed class ColumnNode(SourceLocation location, PatchProgram patch, double spacing, Node[] children) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => box.Column(column =>
    {
        column.Spacing = spacing;
        EmitAll(children, new ColumnEmitter(column), scope, ctx);
    });
}

internal sealed class RowNode(SourceLocation location, PatchProgram patch, double spacing, Node[] children) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => box.Row(row =>
    {
        row.Spacing = spacing;
        EmitAll(children, new RowEmitter(row), scope, ctx);
    });
}

internal sealed class TableNode(SourceLocation location, PatchProgram patch, string[] columns, Node[] children) : BoxNode(location, patch)
{
    public bool ExtendLastCells { get; init; }

    /// <summary>How many columns are repeated when the table is wider than its space; -1 = it is not split.</summary>
    public int SplitColumns { get; init; } = -1;

    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => box.Table(table =>
    {
        table.Columns(columns);
        if (SplitColumns >= 0)
            table.SplitColumns(SplitColumns);
        table.ExtendLastCellsToBottom = ExtendLastCells;
        EmitAll(children, new TableEmitter(table, false), scope, ctx);
    });
}

internal sealed class GridNode(SourceLocation location, PatchProgram patch, int columns, Node[] children) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => box.Table(table =>
    {
        for (var i = 0; i < columns; i++)
            table.RelativeColumn();
        EmitAll(children, new GridEmitter(table), scope, ctx);
    });
}

internal sealed class LineNode(SourceLocation location, PatchProgram patch, bool vertical, double thickness, Color color) : BoxNode(location, patch)
{
    public double[]? Dash { get; init; }
    public Color[]? Gradient { get; init; }

    protected override void Fill(Box box, Scope? scope, RenderContext ctx)
    {
        if (Gradient is { } gradient)
        {
            if (vertical)
                box.LineVertical(thickness, gradient, Dash);
            else
                box.LineHorizontal(thickness, gradient, Dash);
        }
        else if (vertical)
            box.LineVertical(thickness, color, Dash);
        else
            box.LineHorizontal(thickness, color, Dash);
    }
}

/// <summary>&lt;layers&gt;: its &lt;layer&gt; children drawn over each other.</summary>
internal sealed class LayersNode(SourceLocation location, PatchProgram patch, Node[] children) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) =>
        box.Layers(layers => EmitAll(children, new LayersEmitter(layers), scope, ctx));
}

internal sealed class LayerNode(SourceLocation location, PatchProgram patch, bool primary, SlotContent content) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var layers = ((LayersEmitter)emitter).Layers;
        var box = primary ? layers.PrimaryLayer() : layers.Layer();
        patch.ApplyTo(box, scope, ctx);
        content.Fill(box, scope, ctx);
    }
}

/// <summary>&lt;decoration&gt;: &lt;before&gt; and &lt;after&gt; repeat on every page its &lt;content&gt; spans.</summary>
internal sealed class DecorationNode(SourceLocation location, PatchProgram patch, Node[] children) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) =>
        box.Decoration(decoration => EmitAll(children, new DecorationEmitter(decoration), scope, ctx));
}

internal sealed class DecorationPartNode(SourceLocation location, PatchProgram patch, string part, SlotContent content) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var decoration = (DecorationEmitter)emitter;
        if (!decoration.Used.Add(part))
            throw new TemplateException($"<{part}> may appear only once in <decoration>.", Location);
        var box = part switch { "before" => decoration.Decoration.Before, "after" => decoration.Decoration.After, _ => decoration.Decoration.Content };
        patch.ApplyTo(box, scope, ctx);
        content.Fill(box, scope, ctx);
    }
}

internal sealed class MultiColumnNode(SourceLocation location, PatchProgram patch, int columns, double spacing, bool balance, SlotContent content)
    : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => box.MultiColumn(multi =>
    {
        multi.Columns = columns;
        multi.Spacing = spacing;
        multi.BalanceHeight = balance;
        content.Fill(multi.Content, scope, ctx);
    });
}

internal sealed class InlinedNode(SourceLocation location, PatchProgram patch, double horizontalSpacing, double verticalSpacing,
    InlinedAlignment alignment, VAlign lineAlignment, Node[] children) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => box.Inlined(inlined =>
    {
        inlined.HorizontalSpacing = horizontalSpacing;
        inlined.VerticalSpacing = verticalSpacing;
        inlined.Alignment = alignment;
        inlined.LineAlignment = lineAlignment;
        EmitAll(children, new InlinedEmitter(inlined), scope, ctx);
    });
}

internal sealed class PlaceholderNode(SourceLocation location, PatchProgram patch, Interpolation? label) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => box.Placeholder(label?.Evaluate(scope, ctx));
}

internal sealed class QrNode(SourceLocation location, PatchProgram patch, Interpolation value, Barcodes.QrErrorCorrection errorCorrection, Color color)
    : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) =>
        box.QrCode(value.Evaluate(scope, ctx), errorCorrection, color);
}

internal sealed class BarcodeNode(SourceLocation location, PatchProgram patch, bool ean13, Interpolation value, Color color, bool showText)
    : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx)
    {
        var text = value.Evaluate(scope, ctx);
        if (ean13)
            box.Ean13(text, color, showText);
        else
            box.Code128(text, color, showText);
    }
}

internal sealed class PageBreakNode(SourceLocation location) : BoxNode(location, PatchProgram.Empty)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => box.PageBreak();
}

internal sealed class EmptyNode(SourceLocation location, PatchProgram patch) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => box.Empty();
}

/// <summary>&lt;use component="name" param="…"/&gt;: a template component or a registered C# component.</summary>
internal sealed class UseNode(SourceLocation location, PatchProgram patch, string component, (string Name, Interpolation Value)[] arguments)
    : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx)
    {
        if (ctx.Template.FindComponent(component) is { } definition)
        {
            // A component sees only its parameters (+ render variables and the root), not the caller's local variables.
            Scope? inner = null;
            foreach (var name in definition.Parameters)
            {
                var value = arguments.FirstOrDefault(a => a.Name == name).Value;
                inner = new Scope(inner, name, value is null ? DataItem.Null : value.EvaluateItem(scope, ctx));
            }
            var inner2 = new Box();
            box.Nest(inner2);
            definition.Body.Fill(inner2, inner, ctx);
            return;
        }
        if (ctx.Template.FindCodeComponent(component) is { } compose)
        {
            var args = arguments.ToDictionary(a => a.Name, a => a.Value.EvaluateItem(scope, ctx), StringComparer.OrdinalIgnoreCase);
            box.Component(new DelegateComponent(compose, args));
            return;
        }
        throw new TemplateException($"Component '{component}' is not defined (<component name=\"{component}\"> or PdfTemplate.RegisterComponent).", Location);
    }

    private sealed class DelegateComponent(Action<Box, IReadOnlyDictionary<string, DataItem>> compose, IReadOnlyDictionary<string, DataItem> args) : IComponent
    {
        public void Compose(Box box) => compose(box, args);
    }
}

internal sealed class ComponentDefinition(string name, string[] parameters, SlotContent body)
{
    public string Name { get; } = name;
    public string[] Parameters { get; } = parameters;
    public SlotContent Body { get; } = body;
}

// ---- Row and table -------------------------------------------------------------------------------

internal sealed class ColNode(SourceLocation location, PatchProgram patch, string width, SlotContent content) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var box = ((RowEmitter)emitter).Row.Col(width);
        patch.ApplyTo(box, scope, ctx);
        content.Fill(box, scope, ctx);
    }
}

/// <summary>&lt;tr&gt; only groups cells (its attributes are already copied into the cells); &lt;thead&gt; sends them to the header.</summary>
internal sealed class CellGroupNode(SourceLocation location, bool header, Node[] children, bool footer = false) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var table = (TableEmitter)emitter;
        EmitAll(children, header || footer ? new TableEmitter(table.Table, header, footer) : table, scope, ctx);
    }
}

internal sealed class CellNode(SourceLocation location, PatchProgram patch, int columnSpan, SlotContent content) : Node(location)
{
    public int RowSpan { get; init; } = 1;
    public int Row { get; init; }
    public int Column { get; init; }

    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var table = (TableEmitter)emitter;
        if (Row > 0 && (table.Header || table.Footer))
            throw new TemplateException("'row' and 'column' apply to body cells only.", Location);
        var box = table.Header ? table.Table.HeaderCell(columnSpan, RowSpan)
            : table.Footer ? table.Table.FooterCell(columnSpan, RowSpan)
            : Row > 0 ? table.Table.CellAt(Row, Column, columnSpan, RowSpan)
            : table.Table.Cell(columnSpan, RowSpan);
        patch.ApplyTo(box, scope, ctx);
        content.Fill(box, scope, ctx);
    }
}

// ---- Pages and document --------------------------------------------------------------------------

internal sealed class PageNode(SourceLocation location, PatchProgram patch, Interpolation? size, Interpolation? orientation,
    (PatchProgram Patch, SlotContent Content)? header, (PatchProgram Patch, SlotContent Content)? content,
    (PatchProgram Patch, SlotContent Content)? footer) : Node(location)
{
    public PageSettings Settings { get; init; } = new();
    public (PatchProgram Patch, SlotContent Content)? Backdrop { get; init; }
    public (PatchProgram Patch, SlotContent Content)? Foreground { get; init; }

    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var document = ((DocumentEmitter)emitter).Document;
        var p = patch.Evaluate(scope, ctx);
        document.AddPage(page =>
        {
            if (size is not null)
                page.Size = Parse("size", size.Evaluate(scope, ctx), AttributeParsers.PageSize);
            if (orientation is not null)
            {
                var o = orientation.Evaluate(scope, ctx).Trim().ToLowerInvariant();
                page.Size = o switch
                {
                    "landscape" => page.Size.Landscape(),
                    "portrait" => page.Size.Portrait(),
                    _ => throw new TemplateException($"orientation: expected portrait or landscape, got '{o}'.", Location),
                };
            }
            if (Settings.MinSize is { } minSize)
                page.MinSize = Parse("min-size", minSize.Evaluate(scope, ctx), AttributeParsers.PageSize);
            if (Settings.MaxSize is { } maxSize)
                page.MaxSize = Parse("max-size", maxSize.Evaluate(scope, ctx), AttributeParsers.PageSize);
            if (Settings.ContinuousWidth is { } continuous)
                page.ContinuousSize(Parse("continuous-width", continuous.Evaluate(scope, ctx), AttributeParsers.Positive));
            page.RestartPageNumbers = Settings.RestartPageNumbers;
            if (Backdrop is { } backdrop)
                page.Backdrop = (layers, _) => Fill(layers.Layer(), backdrop);
            if (Foreground is { } foreground)
                page.Foreground = (layers, _) => Fill(layers.Layer(), foreground);
            var m = page.Margin;
            page.Margin = new Margins(p.MarginTop ?? m.Top, p.MarginRight ?? m.Right, p.MarginBottom ?? m.Bottom, p.MarginLeft ?? m.Left);
            if (p.Background is { } background)
                page.Background = background;
            if (p.HasText)
                page.TextStyle = p.ApplyText;

            Fill(page.Header, header);
            Fill(page.Content, content);
            Fill(page.Footer, footer);
        });

        void Fill(Box box, (PatchProgram Patch, SlotContent Content)? slot)
        {
            if (slot is not { } s)
                return;
            s.Patch.ApplyTo(box, scope, ctx);
            s.Content.Fill(box, scope, ctx);
        }
    }

    private T Parse<T>(string attribute, string value, Func<string, T> parser)
    {
        try
        {
            return parser(value);
        }
        catch (FormatException e)
        {
            throw new TemplateException($"Attribute '{attribute}': {e.Message}", Location, e);
        }
    }
}

/// <summary>Page attributes beyond size and margins.</summary>
internal sealed class PageSettings
{
    public Interpolation? MinSize { get; init; }
    public Interpolation? MaxSize { get; init; }
    public Interpolation? ContinuousWidth { get; init; }
    public bool RestartPageNumbers { get; init; }
}

/// <summary><c>&lt;attachment&gt;</c> of &lt;document&gt;: a file embedded in the PDF, or the XML of a Factur-X / ZUGFeRD invoice.</summary>
internal sealed class AttachmentNode(SourceLocation location, Interpolation source, Interpolation? name, Interpolation? mime, Interpolation? description,
    AttachmentRelationship? relationship, FacturXProfile? facturX, Interpolation? facturXVersion) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var document = ((DocumentEmitter)emitter).Document;
        var (data, fileName) = ctx.Template.ResolveAttachment(source.EvaluateItem(scope, ctx), Location, fromData: !source.IsConstant);
        if (facturX is { } profile)
        {
            document.AddFacturX(data, profile, facturXVersion?.Evaluate(scope, ctx), relationship);
            return;
        }
        fileName = name?.Evaluate(scope, ctx) is { Length: > 0 } given ? given : fileName;
        if (string.IsNullOrEmpty(fileName))
            throw new TemplateException("<attachment> requires the 'name' attribute when 'src' is not a file path.", Location);
        document.AddAttachment(new AttachmentOptions
        {
            FileName = fileName,
            Data = data,
            MimeType = mime?.Evaluate(scope, ctx),
            Description = description?.Evaluate(scope, ctx),
            Relationship = relationship ?? AttachmentRelationship.Unspecified,
        });
    }
}
