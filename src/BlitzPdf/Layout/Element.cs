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

    /// <summary>
    /// The content was given less than half of the width of a single letter: it would be drawn over its neighbours, or
    /// outside the page. (Slightly too narrow, such as an icon of 12 pt in 10 pt, is allowed.)
    /// </summary>
    public bool TooWideFor(double width) => Height > 0 && Width > 1 && width < Width / 2;
}

/// <summary>The pages a named section covers (indexes are absolute, numbers are the printed page numbers).</summary>
internal readonly record struct SectionPages(int FirstIndex, int LastIndex, int FirstNumber, int LastNumber);

/// <summary>State shared by all elements of one rendering: named sections and captured positions.</summary>
internal sealed class DocumentState
{
    /// <summary>Sections seen so far in this pass.</summary>
    public Dictionary<(SectionScope? Scope, string Name), SectionPages> Sections { get; } = [];

    /// <summary>Sections of the previous layout pass (a document that prints section page numbers is laid out twice).</summary>
    public Dictionary<(SectionScope? Scope, string Name), SectionPages>? KnownSections { get; set; }

    /// <summary>Some text prints the pages of a section, so the page numbers must be known before the final pass.</summary>
    public bool UsesSectionPages { get; set; }

    public Dictionary<string, List<ContentPosition>> Positions { get; } = new(StringComparer.Ordinal);

    /// <summary>The section with this name in the document of <paramref name="scope"/>, else in the ones around it.</summary>
    public bool TryGetSection(SectionScope? scope, string name, out SectionPages pages)
    {
        for (; ; scope = scope.Parent)
        {
            if (KnownSections is { } known && known.TryGetValue((scope, name), out pages) || Sections.TryGetValue((scope, name), out pages))
                return true;
            if (scope is null)
                return false;
        }
    }

    public void MarkSection(SectionScope? scope, string name, int pageIndex, int pageNumber)
    {
        for (; ; scope = scope.Parent)
        {
            Sections[(scope, name)] = Sections.TryGetValue((scope, name), out var s)
                ? s with { LastIndex = Math.Max(s.LastIndex, pageIndex), LastNumber = pageIndex >= s.LastIndex ? pageNumber : s.LastNumber }
                : new SectionPages(pageIndex, pageIndex, pageNumber, pageNumber);
            if (scope is null)
                return;
        }
    }
}

/// <summary>Page state during layout/drawing.</summary>
internal sealed class PageContext
{
    /// <summary>Page number (1-based).</summary>
    public int PageNumber { get; set; }

    /// <summary>Total pages; 0 while the document is still being laid out (an estimate is used for measuring).</summary>
    public int TotalPages { get; set; }

    /// <summary>Index of the page in the whole document (0-based; never restarts).</summary>
    public int PageIndex { get; set; }

    /// <summary>
    /// Nothing fit on an empty page, so the page is laid out again with soft constraints lifted
    /// (<see cref="Box.KeepTogether"/>, <see cref="Box.EnsureSpace"/>): content splits instead of failing.
    /// </summary>
    public bool Relaxed { get; set; }

    /// <summary>The document being written (for trial runs that draw aside while measuring); null in isolated measuring.</summary>
    public PdfDocumentWriter? Document { get; set; }

    /// <summary>Height of the current page in pt.</summary>
    public double PageHeight { get; set; }

    /// <summary>Set while the reason of a layout failure is being looked for: collects the elements that did not fit.</summary>
    public LayoutDiagnostics? Diagnostics { get; set; }

    public DocumentState State { get; set; } = new();

    /// <summary>The merged document the current page comes from (see <see cref="SectionScope"/>); null = not merged.</summary>
    public SectionScope? Scope { get; set; }

    /// <summary>The content being measured or drawn reads from right to left (<c>Box.ContentFromRightToLeft</c>).</summary>
    public bool RightToLeft { get; set; }
}

/// <summary>The elements that reported "does not fit" while a failed page was measured again, outermost first.</summary>
internal sealed class LayoutDiagnostics
{
    private readonly List<(Element Element, double Width, double Height)> _wrapped = [];
    private string? _reason;

    public void Wrapped(Element element, double width, double height) => _wrapped.Add((element, width, height));

    /// <summary>Why an element does not fit, when it is not simply too high (the first reason is kept).</summary>
    public void Because(string reason) => _reason ??= reason;

    public void TooWide(string what, double needed, double available) =>
        Because($"{what} needs a width of {needed:0.##} pt, but only {available:0.##} pt are available.");

    public string? Reason => _reason;

    /// <summary>The path to the innermost element that did not fit, with the space it was offered.</summary>
    public string Describe()
    {
        var reason = _reason is null ? "" : $" {_reason}";
        if (_wrapped.Count == 0)
            return reason;
        // Elements are reported innermost first (a container reports its child after measuring it).
        var (element, width, height) = _wrapped[0];
        var path = string.Join(" > ", _wrapped.AsEnumerable().Reverse().Select(w => w.Element.Describe()).Where(n => n.Length > 0));
        var space = double.IsInfinity(height) ? $"{width:0.##} pt wide" : $"{width:0.##} × {height:0.##} pt";
        return $" Element that does not fit: {element.Describe()} (offered {space}).{reason} Path: {path}.";
    }
}

/// <summary>2D affine transformation (PDF order: <c>x' = a·x + c·y + e</c>, <c>y' = b·x + d·y + f</c>).</summary>
internal readonly record struct Affine(double A, double B, double C, double D, double E, double F)
{
    public static readonly Affine Identity = new(1, 0, 0, 1, 0, 0);

    /// <summary>The transformation that applies <paramref name="inner"/> first, then this one.</summary>
    public Affine Then(in Affine inner) => new(
        inner.A * A + inner.B * C, inner.A * B + inner.B * D,
        inner.C * A + inner.D * C, inner.C * B + inner.D * D,
        inner.E * A + inner.F * C + E, inner.E * B + inner.F * D + F);

    public (double X, double Y) Apply(double x, double y) => (A * x + C * y + E, B * x + D * y + F);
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

    /// <summary>The output is discarded: elements only advance their state (no bookmarks, sections or positions are recorded).</summary>
    public bool IsDryRun { get; init; }

    /// <summary>Content streams of this page that are painted under (z &lt; 0) or over (z &gt; 0) everything else.</summary>
    public PageLayers? Layers { get; init; }

    /// <summary>The z-layer this context draws into.</summary>
    public int ZIndex { get; init; }

    /// <summary>Transformation from the current coordinates to page coordinates (set by rotate/scale/offset elements).</summary>
    public Affine Matrix { get; private set; } = Affine.Identity;

    public bool HasTransform { get; private set; }

    /// <summary>Starts a transformed part (<c>q … cm</c>); returns what <see cref="PopTransform"/> needs.</summary>
    public (Affine Matrix, bool Has) PushTransform(in Affine local)
    {
        var previous = (Matrix, HasTransform);
        Canvas.SaveState();
        Canvas.Transform(local.A, local.B, local.C, local.D, local.E, local.F);
        Matrix = Matrix.Then(local);
        HasTransform = true;
        return previous;
    }

    public void PopTransform((Affine Matrix, bool Has) previous)
    {
        Canvas.RestoreState();
        (Matrix, HasTransform) = previous;
    }

    /// <summary>The bounding box of a rectangle in page coordinates (y down).</summary>
    public (double X, double Y, double Width, double Height) ToPage(double x, double y, double width, double height)
    {
        if (!HasTransform)
            return (x, y, width, height);
        var m = Matrix;
        var (x1, y1) = m.Apply(x, y);
        var (x2, y2) = m.Apply(x + width, y);
        var (x3, y3) = m.Apply(x, y + height);
        var (x4, y4) = m.Apply(x + width, y + height);
        var left = Math.Min(Math.Min(x1, x2), Math.Min(x3, x4));
        var top = Math.Min(Math.Min(y1, y2), Math.Min(y3, y4));
        return (left, top, Math.Max(Math.Max(x1, x2), Math.Max(x3, x4)) - left, Math.Max(Math.Max(y1, y2), Math.Max(y3, y4)) - top);
    }

    public void AddLink(double x, double y, double width, double height, string uri, bool isInternal = false)
    {
        if (IsDryRun)
            return;
        if (HasTransform)
            (x, y, width, height) = ToPage(x, y, width, height);
        Links.Add(new PdfLink(x, PageHeight - y - height, width, height, uri) { IsInternal = isInternal, Scope = isInternal ? Page.Scope : null });
        if (Document.Tags is { } tags && PdfPage is { } page && ReferenceEquals(Links, page.Links))
            tags.AddLink(page, Links.Count - 1, uri);
    }

    /// <summary>A context that draws into another z-layer of the same page, at the same position and transformation.</summary>
    public DrawContext ForLayer(int z, ContentStream layerCanvas) => new(layerCanvas, Document, Page, PageHeight)
    {
        PdfPage = PdfPage,
        Links = Links,
        Trace = Trace,
        IsDryRun = IsDryRun,
        Layers = Layers,
        ZIndex = z,
        Matrix = Matrix,
        HasTransform = HasTransform,
    };

    /// <summary>A context whose output is thrown away (used to advance the state of content while measuring).</summary>
    public static DrawContext DryRun(ContentStream scratch, PdfDocumentWriter document, PageContext page, double pageHeight) =>
        new(scratch, document, page, pageHeight) { IsDryRun = true };
}

/// <summary>The extra content streams of one page, by z-index (see <see cref="ZIndexElement"/>). Reused for every page.</summary>
internal sealed class PageLayers
{
    private SortedDictionary<int, ContentStream>? _streams;
    private double _pageHeight;

    public void Begin(double pageHeight) => _pageHeight = pageHeight;

    public ContentStream Get(int z, PdfDocumentWriter document)
    {
        _streams ??= [];
        if (!_streams.TryGetValue(z, out var stream))
        {
            stream = new ContentStream { Resources = document };
            document.Tags?.BeginStream(stream);
            stream.SaveState();
            stream.Transform(1, 0, 0, -1, 0, _pageHeight);
            _streams.Add(z, stream);
        }
        return stream;
    }

    /// <summary>Writes the streams used on this page and forgets them.</summary>
    public void Flush(PdfDocumentWriter writer, PendingPage page)
    {
        if (_streams is not { Count: > 0 } streams)
            return;
        foreach (var (z, stream) in streams)
        {
            stream.RestoreState();
            writer.Tags?.EndStream(stream);
            writer.AddLayerContent(page, stream, z);
            stream.Dispose();
        }
        streams.Clear();
    }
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

    /// <summary>
    /// The element is drawn again on every page its container spans and never holds the container back
    /// (see <see cref="Box.Repeat"/>).
    /// </summary>
    public virtual bool Repeats => false;

    /// <summary>
    /// Nothing is left but a page break that has already ended its page. When nothing follows it in the document
    /// section, no empty page is added for it.
    /// </summary>
    public virtual bool OnlyPageBreakLeft => false;

    private bool _drawnOnce;

    /// <summary>For elements without pagination: marks them as drawn.</summary>
    protected void MarkDrawn() => _drawnOnce = true;

    protected void ResetDrawn() => _drawnOnce = false;

    protected bool DrawnOnce
    {
        get => _drawnOnce;
        set => _drawnOnce = value;
    }

    /// <summary>
    /// The drawing state (what <see cref="Draw"/> advanced), to return to with <see cref="Rollback"/> after a trial
    /// run. Elements with their own state override both; null = the initial state of an element without children.
    /// Two states are equal (<see cref="object.Equals(object)"/>) when nothing was drawn between them: the renderer
    /// finds pages without progress with it.
    /// </summary>
    public virtual object? Snapshot() => _drawnOnce ? DrawnState : null;

    /// <summary>Returns to a state taken with <see cref="Snapshot"/> (from this element, since its last <see cref="Reset"/>).</summary>
    public virtual void Rollback(object? state) => _drawnOnce = ReferenceEquals(state, DrawnState);

    protected static readonly object DrawnState = new();

    /// <summary>Children, for diagnostics (the path to the element that does not fit).</summary>
    public virtual IEnumerable<Element> Children => [];

    /// <summary>Short description for layout error messages.</summary>
    public virtual string Describe() => GetType().Name.Replace("Element", "", StringComparison.Ordinal);
}

/// <summary>Element with a single child; by default passes measuring and drawing through.</summary>
internal abstract class ContainerElement(Element child) : Element
{
    public Element Child { get; } = child;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(page, width, height);
        if (plan.IsWrap)
            page.Diagnostics?.Wrapped(Child, width, height);
        return plan;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        Child.Draw(context, x, y, width, height);
    }

    public override void Reset() => Child.Reset();

    public override bool IsComplete => Child.IsComplete;

    public override bool Repeats => Child.Repeats;

    public override bool OnlyPageBreakLeft => Child.OnlyPageBreakLeft;

    public override object? Snapshot() => Child.Snapshot();

    public override void Rollback(object? state) => Child.Rollback(state);

    public override IEnumerable<Element> Children => [Child];
}

/// <summary>Content does not fit even on an empty page.</summary>
public sealed class LayoutException(string message) : Exception(message)
{
    /// <summary>The message already names the box (<see cref="Box.DebugPointer"/>) the error comes from.</summary>
    internal bool Named { get; init; }
}
