using BlitzPdf.Fonts;
using BlitzPdf.Text;

namespace BlitzPdf.Layout;

internal enum TextItemKind : byte
{
    Text,
    PageNumber,
    TotalPages,

    /// <summary>The page a section starts on (<see cref="TextItem.Text"/> = the section name).</summary>
    SectionFirstPage,

    /// <summary>The page a section ends on.</summary>
    SectionLastPage,

    /// <summary>The number of the current page counted from the start of the section.</summary>
    PageInSection,

    /// <summary>The number of pages of a section.</summary>
    PagesInSection,

    /// <summary>An element placed in the line (<see cref="TextItem.Inline"/>).</summary>
    Inline,
}

/// <summary>Text part: plain text, a number that depends on the page, or an element placed in the line.</summary>
internal readonly record struct TextItem(TextItemKind Kind, string Text, TextStyle Style)
{
    /// <summary>Formats a page number (null = decimal digits).</summary>
    public Func<int, string>? Format { get; init; }

    public string? Link { get; init; }

    public bool IsSectionLink { get; init; }

    public InlineElement? Inline { get; init; }

    public static TextItem Span(string text, TextStyle style) => new(TextItemKind.Text, text, style);
    public static TextItem PageNumber(TextStyle style) => new(TextItemKind.PageNumber, "", style);
    public static TextItem TotalPages(TextStyle style) => new(TextItemKind.TotalPages, "", style);
}

/// <summary>An element placed in a line of text: measured before the text is shaped, drawn with the line.</summary>
internal sealed class InlineElement(Element element, InlineAlignment alignment)
{
    /// <summary>An inline element is given this much room to measure its natural size.</summary>
    private const double Room = 10_000;

    public InlineAlignment Alignment { get; } = alignment;
    public double Width { get; private set; }
    public double Height { get; private set; }

    public void Measure(PageContext page)
    {
        element.Reset();
        var plan = element.Measure(page, Room, Room);
        (Width, Height) = plan.Kind == PlanKind.Full ? (plan.Width, plan.Height) : (0, 0);
    }

    public void Draw(DrawContext context, double x, double y, double width, double height)
    {
        element.Reset();
        if (width > 0 && height > 0 && !element.Measure(context.Page, width, height).IsWrap)
            element.Draw(context, x, y, width, height);
    }
}

/// <summary>
/// Paragraph. Splits by lines across pages (state = first line not yet drawn).
/// Measured width = widest line (so alignment can shift it right or center it).
/// </summary>
internal sealed class TextElement : Element
{
    /// <summary>Height tolerance.</summary>
    private const double Epsilon = 1e-3;

    /// <summary>The parts, kept only for text with a page number or page count (it is shaped again for every page).</summary>
    private readonly TextItem[]? _items;
    private TextAlignment _alignment;
    private readonly bool _explicitAlignment;

    /// <summary>Text without page numbers: shaped once, with its last layout (the width rarely changes).</summary>
    private readonly ShapedParagraph? _static;
    private TextLayout? _staticLayout;
    private readonly FontLibrary _library;
    private DynamicText? _dynamic;
    private TextLayout? _measured;
    private int _nextLine;

    /// <summary>Text with page numbers as shaped for one page.</summary>
    private sealed record DynamicText(int PageIndex, int Page, int Total, TextBlock Block);

    /// <summary>Layout of partially drawn text: the rest is drawn with the SAME line breaks (even in a narrower space).</summary>
    private TextLayout? _locked;

    /// <param name="alignment">
    /// Line alignment. Without it, text inherits the horizontal alignment of the nearest
    /// <see cref="AlignmentElement"/> above, otherwise left.
    /// </param>
    public TextElement(IReadOnlyList<TextItem> items, TextAlignment? alignment = null, FontLibrary? library = null)
        : this([.. items], alignment, library)
    {
    }

    public TextElement(string text, TextStyle style, TextAlignment? alignment = null, FontLibrary? library = null)
    {
        _alignment = alignment ?? TextAlignment.Start;
        _explicitAlignment = alignment is not null;
        _library = library ?? FontLibrary.Default;
        _static = TextShaper.Shape([new TextSpan(text, style)], _library);
    }

    /// <summary>Takes ownership of the array without copying (the caller no longer modifies it).</summary>
    internal static TextElement Create(TextItem[] items, TextAlignment? alignment, FontLibrary? library) => new(items, alignment, library);

    /// <summary>Takes ownership of the array without copying.</summary>
    private TextElement(TextItem[] items, TextAlignment? alignment, FontLibrary? library)
    {
        _alignment = alignment ?? TextAlignment.Start;
        _explicitAlignment = alignment is not null;
        _library = library ?? FontLibrary.Default;
        foreach (var item in items)
        {
            if (item.Kind != TextItemKind.Text)
            {
                _items = items; // page number: shaped per page (LayoutFor)
                return;
            }
        }
        _static = Shape(items, null).Paragraph;
    }

    /// <summary>Sets the inherited alignment (unless specified explicitly).</summary>
    internal void InheritAlignment(TextAlignment alignment)
    {
        if (_explicitAlignment || alignment == _alignment)
            return;
        // Line breaks do not depend on alignment (TextRenderer receives it when drawing), so no reshaping is needed.
        _alignment = alignment;
    }

    public override bool IsComplete => _measured is not null && _nextLine >= _measured.Lines.Length;

    public override void Reset()
    {
        _nextLine = 0;
        _locked = null;
    }

    private sealed record State(int NextLine, TextLayout? Locked);

    public override object? Snapshot() => _nextLine == 0 && _locked is null ? null : new State(_nextLine, _locked);

    public override void Rollback(object? state) => (_nextLine, _locked) = state is State s ? (s.NextLine, s.Locked) : (0, null);

    public override string Describe() => "Text";

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        var layout = _locked ?? LayoutFor(page, width);
        _measured = layout;
        var lines = layout.Lines;
        if (_nextLine >= lines.Length)
            return SpacePlan.Full(0, 0);

        var (count, used, maxWidth) = Fit(layout, height);
        if (count == 0)
            return SpacePlan.Wrap;
        return _nextLine + count == lines.Length ? SpacePlan.Full(maxWidth, used) : SpacePlan.Partial(maxWidth, used);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        // Alignment gives exactly the measured width: then the layout from measuring is used (same line breaks).
        var layout = _locked
            ?? (_measured is { } m && width >= m.Width - Epsilon && width <= m.MaxWidth + Epsilon && _dynamic is null
                ? m
                : LayoutFor(context.Page, width));
        _measured = layout;

        var (count, _, _) = Fit(layout, height);
        if (count == 0)
            return;

        if (context.Document.Tags is { } tags && tags.CanTag(context.IsDryRun, context.PdfPage) && layout.Paragraph.Count > 0)
            DrawTagged(tags, context, layout, count, x, y, width);
        else
            TextRenderer.Draw(context.Canvas, context.Document, layout, _nextLine, _nextLine + count,
                x, y, width, _alignment, context.Trace, context.Page.PageNumber, context);
        _nextLine += count;
        _locked = _nextLine < layout.Lines.Length ? layout : null;
    }

    // ---- Tagged PDF (only for a document with PdfDocumentWriter.Tags) --------------------------------------

    /// <summary>
    /// Draws the lines as marked content of a structure element: the current one when it takes text (a heading, a
    /// paragraph, a table cell…), otherwise a paragraph of its own, which stays the same element on the next page.
    /// </summary>
    private void DrawTagged(Pdf.StructureBuilder tags, DrawContext context, TextLayout layout, int count, double x, double y, double width)
    {
        var previous = tags.Current;
        var node = tags.TextNode(this, _nextLine > 0);
        tags.Current = node; // links and elements in the text belong to it
        tags.BeginContent(context.Canvas, context.PdfPage!, node);
        TextRenderer.Draw(context.Canvas, context.Document, layout, _nextLine, _nextLine + count,
            x, y, width, _alignment, context.Trace, context.Page.PageNumber, context);
        tags.EndContent(context.Canvas);
        tags.Current = previous;
        if (!ReferenceEquals(node, previous))
            tags.Continue(this, node, _nextLine + count < layout.Lines.Length);
    }

    /// <summary>The characters of the text as they were shaped (for the outline entry of a semantic heading).</summary>
    internal string PlainText()
    {
        var paragraph = _static ?? _measured?.Paragraph;
        if (paragraph is null || paragraph.Count == 0)
            return "";
        if (paragraph.Complex is { } complex)
            return complex.Text.Replace('\n', ' ').Replace("\u00AD", "", StringComparison.Ordinal).Replace("\uFFFC", "", StringComparison.Ordinal);
        var sb = new System.Text.StringBuilder(paragraph.Count);
        foreach (ref readonly var glyph in paragraph.Span)
        {
            if ((glyph.Flags & GlyphFlags.SoftHyphen) != 0)
                continue;
            if ((glyph.Flags & GlyphFlags.Newline) != 0 || glyph.CodePoint < ' ')
                sb.Append(' ');
            else if (glyph.CodePoint != 0xFFFC)
                sb.Append(char.ConvertFromUtf32(glyph.CodePoint));
        }
        return sb.ToString();
    }

    private (int Count, double Height, double Width) Fit(TextLayout layout, double height)
    {
        var lines = layout.Lines;
        var indent = layout.FirstLineIndent;
        var used = 0.0;
        var width = 0.0;
        var count = 0;
        for (var i = _nextLine; i < lines.Length; i++)
        {
            if (used + lines[i].Height > height + Epsilon)
                break;
            used += lines[i].Height;
            var lineWidth = lines[i].Width;
            if (indent != 0 && (i == 0 || lines[i - 1].IsHardEnd))
                lineWidth += indent;
            width = Math.Max(width, lineWidth);
            count++;
        }
        return (count, used, width);
    }

    /// <summary>Shapes the parts; spans are needed only during shaping, so the buffer is per thread.</summary>
    private TextBlock Shape(TextItem[] items, PageContext? page)
    {
        var buffer = t_spans is { } b && b.Length >= items.Length ? b : t_spans = new TextSpan[Math.Max(items.Length, 8)];
        t_spans = null; // an element placed in the text may shape text itself
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            if (item.Kind == TextItemKind.Inline)
            {
                item.Inline!.Measure(page!);
                buffer[i] = new TextSpan("\uFFFC", item.Style) { Inline = item.Inline };
                continue;
            }
            var text = item.Kind == TextItemKind.Text ? item.Text : Number(item, page!);
            buffer[i] = item.Link is null ? new TextSpan(text, item.Style) : new TextSpan(text, item.Style) { Link = item.Link, IsSectionLink = item.IsSectionLink };
        }
        try
        {
            return new TextBlock(buffer.AsSpan(0, items.Length), _alignment, _library);
        }
        finally
        {
            buffer.AsSpan(0, items.Length).Clear(); // do not keep texts and styles alive
            t_spans = buffer;
        }
    }

    /// <summary>The text of a part that depends on the page; a section that is not known (yet) prints "?".</summary>
    private static string Number(in TextItem item, PageContext page)
    {
        int? value;
        switch (item.Kind)
        {
            case TextItemKind.PageNumber:
                value = page.PageNumber;
                break;
            case TextItemKind.TotalPages:
                value = page.TotalPages > 0 ? page.TotalPages : page.PageNumber;
                break;
            default:
                value = page.State.TryGetSection(page.Scope, item.Text, out var section)
                    ? item.Kind switch
                    {
                        TextItemKind.SectionFirstPage => section.FirstNumber,
                        TextItemKind.SectionLastPage => section.LastNumber,
                        TextItemKind.PagesInSection => section.LastIndex - section.FirstIndex + 1,
                        _ => page.PageIndex >= section.FirstIndex ? page.PageIndex - section.FirstIndex + 1 : null,
                    }
                    : null;
                break;
        }
        if (value is not { } number)
            return "?";
        return item.Format is { } format ? format(number) : number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    [ThreadStatic]
    private static TextSpan[]? t_spans;

    private TextLayout LayoutFor(PageContext page, double width)
    {
        if (_static is { } paragraph)
        {
            var last = _staticLayout;
            return last is not null && last.MaxWidth == width ? last : _staticLayout = LineBreaker.Layout(paragraph, width);
        }

        var total = page.TotalPages > 0 ? page.TotalPages : page.PageNumber;
        var dynamic = _dynamic;
        if (dynamic is null || dynamic.PageIndex != page.PageIndex || dynamic.Page != page.PageNumber || dynamic.Total != total)
            _dynamic = dynamic = new DynamicText(page.PageIndex, page.PageNumber, total, Shape(_items!, page));
        return dynamic.Block.Layout(width);
    }
}
