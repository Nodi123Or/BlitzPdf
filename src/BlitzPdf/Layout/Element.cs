using BlitzPdf.Pdf;
using BlitzPdf.Text;

namespace BlitzPdf.Layout;

/// <summary>Result of measuring an element for a given space.</summary>
internal enum PlanKind : byte
{
    /// <summary>Nothing fits (or the element has no more content); moves to the next page.</summary>
    Wrap,

    /// <summary>Part fits; the rest goes to the next page.</summary>
    Partial,

    /// <summary>Everything fits (the element's remaining content).</summary>
    Full,
}

internal readonly record struct SpacePlan(PlanKind Kind, double Width, double Height)
{
    public static readonly SpacePlan Wrap = new(PlanKind.Wrap, 0, 0);

    public static SpacePlan Full(double width, double height) => new(PlanKind.Full, width, height);

    public static SpacePlan Partial(double width, double height) => new(PlanKind.Partial, width, height);

    public bool IsWrap => Kind == PlanKind.Wrap;
}

/// <summary>Page state during layout/drawing.</summary>
internal sealed class PageContext
{
    /// <summary>Page number (1-based).</summary>
    public int PageNumber { get; set; }

    /// <summary>Total pages; 0 while the document is still being laid out (an estimate is used for measuring).</summary>
    public int TotalPages { get; set; }
}

/// <summary>Everything an element needs for drawing. Coordinates: pt, origin top-left, y pointing down.</summary>
internal sealed class DrawContext(ContentStream canvas, PdfDocumentWriter document, PageContext page, double pageHeight)
{
    /// <summary>Page being built (for bookmarks and internal links).</summary>
    public PendingPage? PdfPage { get; init; }

    public ContentStream Canvas { get; } = canvas;
    public PdfDocumentWriter Document { get; } = document;
    public PageContext Page { get; } = page;
    public double PageHeight { get; } = pageHeight;

    /// <summary>Page links (already converted to PDF coordinates).</summary>
    public List<PdfLink> Links { get; init; } = [];

    /// <summary>Optional record of drawn text (tests, diagnostics).</summary>
    public List<TextTrace>? Trace { get; init; }

    public void AddLink(double x, double y, double width, double height, string uri) =>
        Links.Add(new PdfLink(x, PageHeight - y - height, width, height, uri));
}

/// <summary>
/// Layout element. Model: <see cref="Measure"/> does not change state and reports how much fits in the given
/// space; <see cref="Draw"/> draws what fits and ADVANCES the state (e.g. next line of text, next
/// table row), so the next page continues where the previous one stopped.
/// </summary>
internal abstract class Element
{
    public abstract SpacePlan Measure(PageContext page, double width, double height);

    public abstract void Draw(DrawContext context, double x, double y, double width, double height);

    /// <summary>Resets the element to the start (header/footer are redrawn from scratch on every page).</summary>
    public virtual void Reset() { }

    /// <summary>Whether all content has been drawn.</summary>
    public virtual bool IsComplete => _drawnOnce;

    private bool _drawnOnce;

    /// <summary>For elements without pagination: marks them as drawn.</summary>
    protected void MarkDrawn() => _drawnOnce = true;

    protected void ResetDrawn() => _drawnOnce = false;
}

/// <summary>Element with a single child; by default passes measuring and drawing through.</summary>
internal abstract class ContainerElement(Element child) : Element
{
    public Element Child { get; } = child;

    public override SpacePlan Measure(PageContext page, double width, double height) => Child.Measure(page, width, height);

    public override void Draw(DrawContext context, double x, double y, double width, double height) =>
        Child.Draw(context, x, y, width, height);

    public override void Reset() => Child.Reset();

    public override bool IsComplete => Child.IsComplete;
}

/// <summary>Content does not fit even on an empty page.</summary>
public sealed class LayoutException(string message) : Exception(message);
