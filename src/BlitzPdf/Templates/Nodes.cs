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

internal sealed class TableEmitter(TableBuilder table, bool header) : Emitter
{
    public TableBuilder Table { get; } = table;
    public bool Header { get; } = header;
}

internal enum InlineKind { Text, PageNumber, TotalPages }

internal readonly record struct InlineRun(InlineKind Kind, string Text, BoxPatch? Style);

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
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx) =>
        ((InlineEmitter)emitter).Runs.Add(new InlineRun(InlineKind.Text, text.Evaluate(scope, ctx), style?.Evaluate(scope, ctx)));
}

internal sealed class PageCounterNode(SourceLocation location, InlineKind kind, PatchProgram? style) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx) =>
        ((InlineEmitter)emitter).Runs.Add(new InlineRun(kind, "", style?.Evaluate(scope, ctx)));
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
            if (runs is [{ Kind: InlineKind.Text, Style: null } single])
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
                    switch (run.Kind)
                    {
                        case InlineKind.Text: rich.Span(run.Text, style); break;
                        case InlineKind.PageNumber: rich.PageNumber(style); break;
                        default: rich.TotalPages(style); break;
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
        box.Image(ctx.Template.ResolveImage(source.EvaluateItem(scope, ctx), Location), fit);
}

internal sealed class SvgImageNode(SourceLocation location, PatchProgram patch, Interpolation source, ImageFit fit) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) =>
        box.Svg(ctx.Template.ResolveSvg(source.EvaluateItem(scope, ctx), Location), fit);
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
    protected override void Fill(Box box, Scope? scope, RenderContext ctx) => box.Table(table =>
    {
        table.Columns(columns);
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
    protected override void Fill(Box box, Scope? scope, RenderContext ctx)
    {
        if (vertical)
            box.LineVertical(thickness, color);
        else
            box.LineHorizontal(thickness, color);
    }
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
internal sealed class CellGroupNode(SourceLocation location, bool header, Node[] children) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var table = (TableEmitter)emitter;
        EmitAll(children, header ? new TableEmitter(table.Table, true) : table, scope, ctx);
    }
}

internal sealed class CellNode(SourceLocation location, PatchProgram patch, int columnSpan, SlotContent content) : Node(location)
{
    public override void Emit(Emitter emitter, Scope? scope, RenderContext ctx)
    {
        var table = (TableEmitter)emitter;
        var box = table.Header ? table.Table.HeaderCell(columnSpan) : table.Table.Cell(columnSpan);
        patch.ApplyTo(box, scope, ctx);
        content.Fill(box, scope, ctx);
    }
}

// ---- Pages and document --------------------------------------------------------------------------

internal sealed class PageNode(SourceLocation location, PatchProgram patch, Interpolation? size, Interpolation? orientation,
    (PatchProgram Patch, SlotContent Content)? header, (PatchProgram Patch, SlotContent Content)? content,
    (PatchProgram Patch, SlotContent Content)? footer) : Node(location)
{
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
