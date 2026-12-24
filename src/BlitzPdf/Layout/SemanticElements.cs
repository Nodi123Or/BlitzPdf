using BlitzPdf.Pdf;

namespace BlitzPdf.Layout;

/// <summary>The semantic settings of a box (see the <c>Semantic…</c> methods of <see cref="Box"/>).</summary>
internal sealed class SemanticInfo
{
    /// <summary>Standard structure type (<c>P</c>, <c>H1</c>…); null = none (only a language or an artifact).</summary>
    public string? Type;

    public string? Alt;
    public string? Lang;

    /// <summary>The content is not part of the logical structure.</summary>
    public bool Artifact;

    /// <summary>Scope of a header cell: 0 = default, 1 = Column, 2 = Row, 3 = Both.</summary>
    public byte Scope;
}

/// <summary>
/// Gives its child a place in the logical structure of a tagged PDF: a structure element (kept across pages, so content
/// that continues on the next page stays one element), a language, or the mark "artifact". In a document that is not
/// tagged it does nothing.
/// </summary>
internal sealed class SemanticElement(Element child, SemanticInfo info) : ContainerElement(child)
{
    private StructNode? _node;

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        var tags = context.Document.Tags;
        if (tags is null || context.IsDryRun)
        {
            Child.Draw(context, x, y, width, height);
            return;
        }
        if (info.Artifact)
        {
            tags.Suppress++;
            Child.Draw(context, x, y, width, height);
            tags.Suppress--;
            return;
        }
        if (!tags.CanTag(false, context.PdfPage))
        {
            Child.Draw(context, x, y, width, height);
            return;
        }

        var language = tags.Language;
        if (info.Lang is not null)
            tags.Language = info.Lang;
        if (info.Type is null)
        {
            Child.Draw(context, x, y, width, height);
            tags.Language = language;
            return;
        }

        var node = _node ??= Open(tags, context, x, y, width, height);
        var previous = tags.Current;
        tags.Current = node;
        if (info.Type is "Figure" or "Formula")
        {
            // Everything drawn inside is the content of the figure.
            tags.BeginContent(context.Canvas, context.PdfPage!, node);
            Child.Draw(context, x, y, width, height);
            tags.EndContent(context.Canvas);
        }
        else
        {
            Child.Draw(context, x, y, width, height);
        }
        tags.Current = previous;
        tags.Language = language;
    }

    private StructNode Open(StructureBuilder tags, DrawContext context, double x, double y, double width, double height)
    {
        var type = info.Type!;
        StructNode node;
        if (type is "TH" or "TD" && tags.Current is { AutoCell: true, HasKids: false } cell)
        {
            // The cell element the table made for this cell becomes what the box says.
            node = cell;
            node.Type = type;
            node.AutoCell = false;
            node.Scope = 0;
        }
        else if (type is "Table" or "Link" && tags.Current is { HasKids: false } same && same.Type == type)
            node = same;
        else
            node = tags.NewNode(type);

        if (info.Alt is not null)
            node.Alt = info.Alt;
        if (info.Lang is not null)
            node.Lang = info.Lang;
        if (type == "TH")
            node.Scope = info.Scope == 0 ? (byte)1 : info.Scope;

        var page = context.PdfPage!;
        if (type is "Figure" or "Formula")
        {
            if (string.IsNullOrEmpty(node.Alt) && tags.RequireAlternativeText)
                throw new InvalidOperationException(
                    $"PDF/UA requires alternative text for every figure and formula: the {(type == "Figure" ? "figure" : "formula")} with the content " +
                    $"'{Child.Describe()}' on page {context.Page.PageNumber} has none (SemanticImage / SemanticFigure / SemanticFormula with a text, or SemanticIgnore for decoration).");
            var (px, py, pw, ph) = context.ToPage(x, y, width, height);
            node.BBox = [px, context.PageHeight - py - ph, px + pw, context.PageHeight - py];
        }
        else if (tags.OutlineFromHeadings && type.Length == 2 && type[0] == 'H' && type[1] is >= '1' and <= '6')
        {
            var top = context.PageHeight - context.ToPage(x, y, 0, 0).Y;
            if (!context.Document.HasBookmarkAt(page, top))
            {
                var title = info.Alt ?? TextOf(Child);
                if (title.Length > 0)
                    context.Document.AddBookmark(title, type[1] - '1', page, top);
            }
        }
        return node;
    }

    /// <summary>The text of the paragraphs in an element, for the outline entry of a heading.</summary>
    private static string TextOf(Element element)
    {
        if (element is TextElement text)
            return text.PlainText().Trim();
        string? result = null;
        foreach (var child in element.Children)
        {
            var part = TextOf(child);
            if (part.Length > 0)
                result = result is null ? part : result + " " + part;
        }
        return result ?? "";
    }

    public override void Reset()
    {
        _node = null;
        base.Reset();
    }

    public override string Describe() => info.Type is { } type ? $"Semantic({type})" : "Semantic";
}

/// <summary>The structure elements of a table while it is drawn (see <see cref="TableElement"/>).</summary>
internal sealed class TableTags(StructNode table)
{
    public StructNode Table { get; } = table;
    public StructNode? Head { get; init; }
    public required StructNode Body { get; init; }
    public StructNode? Foot { get; init; }

    /// <summary>The header (footer) was drawn once: its repetitions on the following pages are artifacts.</summary>
    public bool HeadDone, FootDone;

    /// <summary>Rows of the body that have a row element, by row number.</summary>
    public Dictionary<int, StructNode> Rows { get; } = [];

    /// <summary>Cells of the body that are not finished, by slot.</summary>
    public Dictionary<int, StructNode> Cells { get; } = [];

    /// <summary>The row element of the header or footer row being drawn.</summary>
    public StructNode? FixedRow;
    public int FixedRowIndex = -1;

    /// <summary>The element that was current before the table started drawing.</summary>
    public StructNode? Previous;

    public static TableTags Create(StructureBuilder tags, bool header, bool footer)
    {
        // A box tagged as a table (SemanticTable) directly around the table is that table.
        var table = tags.Current is { Type: "Table" } current && !HasRows(current) ? current : tags.NewNode("Table");
        return new TableTags(table)
        {
            Head = header ? tags.NewNode("THead", table) : null,
            Body = tags.NewNode("TBody", table),
            Foot = footer ? tags.NewNode("TFoot", table) : null,
        };
    }

    private static bool HasRows(StructNode table)
    {
        if (table.Kids is { } kids)
            foreach (var kid in kids)
                if (kid.Node is { Type: "THead" or "TBody" or "TFoot" or "TR" })
                    return true;
        return false;
    }
}
