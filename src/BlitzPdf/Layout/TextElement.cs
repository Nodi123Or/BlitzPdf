using BlitzPdf.Fonts;
using BlitzPdf.Text;

namespace BlitzPdf.Layout;

internal enum TextItemKind : byte { Text, PageNumber, TotalPages }

/// <summary>Text part: plain text or page number / total page count.</summary>
internal readonly record struct TextItem(TextItemKind Kind, string Text, TextStyle Style)
{
    public static TextItem Span(string text, TextStyle style) => new(TextItemKind.Text, text, style);
    public static TextItem PageNumber(TextStyle style) => new(TextItemKind.PageNumber, "", style);
    public static TextItem TotalPages(TextStyle style) => new(TextItemKind.TotalPages, "", style);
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
    private sealed record DynamicText(int Page, int Total, TextBlock Block);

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
        _alignment = alignment ?? TextAlignment.Left;
        _explicitAlignment = alignment is not null;
        _library = library ?? FontLibrary.Default;
        _static = TextShaper.Shape([new TextSpan(text, style)], _library);
    }

    /// <summary>Takes ownership of the array without copying (the caller no longer modifies it).</summary>
    internal static TextElement Create(TextItem[] items, TextAlignment? alignment, FontLibrary? library) => new(items, alignment, library);

    /// <summary>Takes ownership of the array without copying.</summary>
    private TextElement(TextItem[] items, TextAlignment? alignment, FontLibrary? library)
    {
        _alignment = alignment ?? TextAlignment.Left;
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

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        var layout = _locked ?? LayoutFor(page, width);
        _measured = layout;
        var lines = layout.Lines;
        if (_nextLine >= lines.Length)
            return SpacePlan.Full(0, 0);

        var (count, used, maxWidth) = Fit(lines, height);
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

        var (count, _, _) = Fit(layout.Lines, height);
        if (count == 0)
            return;

        TextRenderer.Draw(context.Canvas, context.Document, layout, _nextLine, _nextLine + count,
            x, y, width, _alignment, context.Trace, context.Page.PageNumber);
        _nextLine += count;
        _locked = _nextLine < layout.Lines.Length ? layout : null;
    }

    private (int Count, double Height, double Width) Fit(TextLine[] lines, double height)
    {
        var used = 0.0;
        var width = 0.0;
        var count = 0;
        for (var i = _nextLine; i < lines.Length; i++)
        {
            if (used + lines[i].Height > height + Epsilon)
                break;
            used += lines[i].Height;
            width = Math.Max(width, lines[i].Width);
            count++;
        }
        return (count, used, width);
    }

    /// <summary>Shapes the parts; spans are needed only during shaping, so the buffer is per thread.</summary>
    private TextBlock Shape(TextItem[] items, (int Page, int Total)? numbers)
    {
        var buffer = t_spans is { } b && b.Length >= items.Length ? b : t_spans = new TextSpan[Math.Max(items.Length, 8)];
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var text = item.Kind switch
            {
                TextItemKind.PageNumber => numbers!.Value.Page.ToString(System.Globalization.CultureInfo.InvariantCulture),
                TextItemKind.TotalPages => numbers!.Value.Total.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => item.Text,
            };
            buffer[i] = new TextSpan(text, item.Style);
        }
        try
        {
            return new TextBlock(buffer.AsSpan(0, items.Length), _alignment, _library);
        }
        finally
        {
            buffer.AsSpan(0, items.Length).Clear(); // do not keep texts and styles alive
        }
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
        if (dynamic is null || dynamic.Page != page.PageNumber || dynamic.Total != total)
            _dynamic = dynamic = new DynamicText(page.PageNumber, total, Shape(_items!, (page.PageNumber, total)));
        return dynamic.Block.Layout(width);
    }
}
