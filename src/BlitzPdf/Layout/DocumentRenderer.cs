using BlitzPdf.Pdf;
using BlitzPdf.Text;

namespace BlitzPdf.Layout;

/// <summary>Page description of one document section: size, margins, header, content and footer.</summary>
internal sealed class PageTemplate
{
    public required PageSize Size { get; init; }
    public double MarginTop { get; init; }
    public double MarginRight { get; init; }
    public double MarginBottom { get; init; }
    public double MarginLeft { get; init; }
    public Color? Background { get; init; }

    /// <summary>
    /// The page is as large as its content, between this size and <see cref="Size"/> (null = every page is <see cref="Size"/>).
    /// A receipt of fixed width and any length has the same width in both and a very high <see cref="Size"/>.
    /// </summary>
    public PageSize? MinSize { get; init; }

    /// <summary>Builds the full-page layers under the content of one page; null = no layers on any page.</summary>
    public Func<PageInfo, IReadOnlyList<Element>>? Backdrop { get; init; }

    /// <summary>Builds the full-page layers over everything else of one page; null = none.</summary>
    public Func<PageInfo, IReadOnlyList<Element>>? Foreground { get; init; }

    /// <summary>Page numbers start at 1 again with this section, and totals count up to the next restart.</summary>
    public bool RestartPageNumbers { get; init; }

    /// <summary>The merged document these pages come from; null = not merged.</summary>
    public SectionScope? Scope { get; init; }

    public Element? Header { get; init; }
    public required Element Content { get; init; }
    public Element? Footer { get; init; }

    public double Margin
    {
        init => MarginTop = MarginRight = MarginBottom = MarginLeft = value;
    }
}

/// <summary>
/// Lays out sections into pages and writes them to the PDF. Page content is written (and compressed) as soon as
/// the page is laid out; header and footer are drawn at the end, once the total page count is known
/// (so "Page N / M" does not require laying out the document twice).
/// </summary>
internal static class DocumentRenderer
{
    /// <summary>How many consecutive pages without progress are tolerated before failing.</summary>
    private const int MaxStalledPages = 3;

    /// <summary>One page in this many is checked for progress (comparing the state of the content costs a little).</summary>
    private const int ProgressCheckInterval = 32;

    public static void Render(PdfDocumentWriter writer, IReadOnlyList<PageTemplate> sections, List<TextTrace>? trace = null, DocumentState? state = null,
        CancellationToken cancellationToken = default)
    {
        var pages = new List<PageEntry>();
        var groupStart = 0; // index of the first page that counts as page 1
        var pageContext = new PageContext { Document = writer };
        if (state is not null)
            pageContext.State = state;
        var linkCount = 0;
        using var canvas = new ContentStream { Resources = writer };
        var layers = new PageLayers();
        var tags = writer.Tags; // null unless the document is tagged

        foreach (var section in sections)
        {
            section.Content.Reset();
            var sectionStart = pages.Count;
            if (section.RestartPageNumbers)
            {
                CloseNumbering(pages, groupStart);
                groupStart = pages.Count;
            }
            var stalled = 0;
            var unchanged = 0; // pages in a row that said something fits but drew nothing new
            var first = true;
            pageContext.Scope = section.Scope;
            while (first || !section.Content.IsComplete && !section.Content.OnlyPageBreakLeft)
            {
                cancellationToken.ThrowIfCancellationRequested();
                first = false;
                pageContext.PageIndex = pages.Count;
                pageContext.PageNumber = pages.Count - groupStart + 1;
                pageContext.TotalPages = 0;
                pageContext.Relaxed = false;

                var size = section.Size;
                pageContext.PageHeight = size.Height;
                var (x, y, width, height) = ContentArea(section, pageContext, size);
                var plan = section.Content.Measure(pageContext, width, height);
                if (plan.IsWrap)
                {
                    // Nothing fits on an empty page: soft constraints (keep together, ensure space) give way.
                    pageContext.Relaxed = true;
                    plan = section.Content.Measure(pageContext, width, height);
                }
                if (section.MinSize is { } min)
                {
                    // The page shrinks to its content: first the width, then (for that width) the height.
                    var pageWidth = plan.IsWrap ? size.Width : Math.Clamp(plan.Width + section.MarginLeft + section.MarginRight, min.Width, size.Width);
                    if (pageWidth != size.Width)
                    {
                        (x, y, width, height) = ContentArea(section, pageContext, new PageSize(pageWidth, size.Height));
                        plan = section.Content.Measure(pageContext, width, height);
                    }
                    var chrome = size.Height - height;
                    var pageHeight = plan.IsWrap ? size.Height : Math.Clamp(plan.Height + chrome, min.Height, size.Height);
                    size = new PageSize(pageWidth, pageHeight);
                    height = pageHeight - chrome;
                    pageContext.PageHeight = size.Height;
                }

                var page = writer.BeginPage(size.Width, size.Height);
                page.Links.EnsureCapacity(linkCount); // pages of one document usually have about as many links
                layers.Begin(size.Height);
                var context = new DrawContext(canvas, writer, pageContext, size.Height) { Trace = trace, PdfPage = page, Links = page.Links, Layers = layers };

                canvas.Clear();
                tags?.BeginStream(canvas);
                BeginPage(canvas, section, size, background: false);
                // The content gets the whole space (page-level AlignMiddle/Background).
                if (!plan.IsWrap)
                {
                    var check = unchanged > 0 || (pages.Count - sectionStart + 1) % ProgressCheckInterval == 0;
                    var before = check ? section.Content.Snapshot() : null;
                    section.Content.Draw(context, x, y, width, height);
                    // An error in the layout must not add pages until the memory is full.
                    unchanged = check && !section.Content.IsComplete && Equals(before, section.Content.Snapshot()) ? unchanged + 1 : 0;
                    if (unchanged >= MaxStalledPages)
                        throw new LayoutException(
                            $"The document would never end: page {pageContext.PageNumber} and the ones before it show nothing new of the remaining content " +
                            $"({width:0.##} × {height:0.##} pt per page). This is an error in BlitzPdf; please report it with the layout.");
                }
                canvas.RestoreState();
                tags?.EndStream(canvas);
                writer.AddContent(page, canvas);
                layers.Flush(writer, page);
                linkCount = page.Links.Count;
                pages.Add(new PageEntry(section, page, size, pageContext.PageNumber, pages.Count - sectionStart + 1));

                if (plan.IsWrap)
                {
                    if (++stalled >= MaxStalledPages)
                    {
                        // Measured once more, this time recording which element says that it does not fit.
                        var diagnostics = pageContext.Diagnostics = new LayoutDiagnostics();
                        section.Content.Measure(pageContext, width, height);
                        diagnostics.Wrapped(section.Content, width, height);
                        throw new LayoutException(
                            $"Content does not fit on an empty page ({width:0.##} × {height:0.##} pt), page {pageContext.PageNumber - MaxStalledPages + 1}.{diagnostics.Describe()}");
                    }
                }
                else
                {
                    stalled = 0;
                }
            }
            for (var i = sectionStart; i < pages.Count; i++)
                pages[i].SectionCount = pages.Count - sectionStart;
        }
        CloseNumbering(pages, groupStart);
        pageContext.Relaxed = false;

        // Backdrop and header/footer: the page counts are now known. In a tagged document they are artifacts.
        if (tags is not null)
            tags.Suppress++;
        for (var index = 0; index < pages.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = pages[index];
            var (section, page, size) = (entry.Section, entry.Page, entry.Size);
            pageContext.Scope = section.Scope;
            pageContext.PageIndex = index;
            pageContext.PageNumber = entry.Number;
            pageContext.TotalPages = entry.Total;
            pageContext.PageHeight = size.Height;
            var backdrop = section.Backdrop;
            if (backdrop is not null || section.Background is not null)
            {
                var context = new DrawContext(canvas, writer, pageContext, size.Height) { Trace = trace, PdfPage = page, Links = page.Links };
                canvas.Clear();
                if (tags is not null)
                {
                    tags.Artifact = ArtifactKind.Background;
                    tags.BeginStream(canvas);
                }
                BeginPage(canvas, section, size);
                if (backdrop is not null)
                    DrawLayers(backdrop(new PageInfo(entry.SectionNumber, entry.SectionCount)), context, pageContext, size, entry.Number, "backdrop");
                canvas.RestoreState();
                tags?.EndStream(canvas);
                writer.AddContent(page, canvas, first: true); // written last, painted first
            }
            if (section.Header is not null || section.Footer is not null)
            {
                layers.Begin(size.Height);
                var context = new DrawContext(canvas, writer, pageContext, size.Height) { Trace = trace, PdfPage = page, Links = page.Links, Layers = layers };
                canvas.Clear();
                if (tags is not null)
                {
                    tags.Artifact = section.Header is not null ? ArtifactKind.Header : ArtifactKind.Footer;
                    tags.BeginStream(canvas);
                }
                BeginPage(canvas, section, size, background: false);
                var innerWidth = size.Width - section.MarginLeft - section.MarginRight;
                if (section.Header is { } header)
                {
                    header.Reset();
                    var plan = header.Measure(pageContext, innerWidth, size.Height);
                    header.Draw(context, section.MarginLeft, section.MarginTop, innerWidth, plan.Height);
                }
                if (section.Footer is { } footer)
                {
                    if (tags is not null && section.Header is not null)
                    {
                        // The footer is its own artifact (the graphics state stays as it is).
                        tags.EndStream(canvas);
                        tags.Artifact = ArtifactKind.Footer;
                        tags.BeginStream(canvas);
                    }
                    footer.Reset();
                    var plan = footer.Measure(pageContext, innerWidth, size.Height);
                    footer.Draw(context, section.MarginLeft, size.Height - section.MarginBottom - plan.Height, innerWidth, plan.Height);
                }
                canvas.RestoreState();
                tags?.EndStream(canvas);
                writer.AddContent(page, canvas);
                layers.Flush(writer, page);
            }
            if (section.Foreground is { } foreground)
            {
                var context = new DrawContext(canvas, writer, pageContext, size.Height) { Trace = trace, PdfPage = page, Links = page.Links };
                canvas.Clear();
                if (tags is not null)
                {
                    tags.Artifact = ArtifactKind.Plain;
                    tags.BeginStream(canvas);
                }
                BeginPage(canvas, section, size, background: false);
                DrawLayers(foreground(new PageInfo(entry.SectionNumber, entry.SectionCount)), context, pageContext, size, entry.Number, "foreground");
                canvas.RestoreState();
                tags?.EndStream(canvas);
                writer.AddContent(page, canvas);
            }
            writer.CompletePage(page);
        }
        if (tags is not null)
        {
            tags.Suppress--;
            tags.Artifact = ArtifactKind.Plain;
        }
    }

    private static void DrawLayers(IReadOnlyList<Element> elements, DrawContext context, PageContext pageContext, PageSize size, int number, string what)
    {
        foreach (var layer in elements)
        {
            if (layer.Measure(pageContext, size.Width, size.Height).Kind != PlanKind.Full)
                throw new LayoutException($"The {what} does not fit on the page, page {number}.");
            layer.Draw(context, 0, 0, size.Width, size.Height);
        }
    }

    /// <summary>One laid-out page, waiting for the page counts.</summary>
    private sealed class PageEntry(PageTemplate section, PendingPage page, PageSize size, int number, int sectionNumber)
    {
        public PageTemplate Section { get; } = section;
        public PendingPage Page { get; } = page;
        public PageSize Size { get; } = size;
        public int Number { get; } = number;
        public int SectionNumber { get; } = sectionNumber;
        public int Total { get; set; }
        public int SectionCount { get; set; }
    }

    /// <summary>Sets the total of all pages numbered together (from <paramref name="start"/> to the end of the list).</summary>
    private static void CloseNumbering(List<PageEntry> pages, int start)
    {
        for (var i = start; i < pages.Count; i++)
            pages[i].Total = pages.Count - start;
    }

    private static void BeginPage(ContentStream canvas, PageTemplate section, PageSize size, bool background = true)
    {
        canvas.SaveState();
        canvas.Transform(1, 0, 0, -1, 0, size.Height); // y points down, as in the layout
        if (background && section.Background is { } color)
            canvas.FillRectangle(0, 0, size.Width, size.Height, color);
    }

    /// <summary>Content area = page − margins − header − footer (heights for this page).</summary>
    private static (double X, double Y, double Width, double Height) ContentArea(PageTemplate section, PageContext page, PageSize size)
    {
        var width = size.Width - section.MarginLeft - section.MarginRight;
        var height = size.Height - section.MarginTop - section.MarginBottom;
        var headerHeight = MeasureFixed(section.Header, "header", page, width, height);
        var footerHeight = MeasureFixed(section.Footer, "footer", page, width, height);
        return (section.MarginLeft, section.MarginTop + headerHeight, width, Math.Max(0, height - headerHeight - footerHeight));
    }

    private static double MeasureFixed(Element? element, string what, PageContext page, double width, double height)
    {
        if (element is null)
            return 0;
        element.Reset();
        var plan = element.Measure(page, width, height);
        if (plan.Kind != PlanKind.Full)
        {
            var diagnostics = page.Diagnostics = new LayoutDiagnostics();
            element.Measure(page, width, height);
            page.Diagnostics = null;
            diagnostics.Wrapped(element, width, height);
            throw new LayoutException(
                $"The {what} does not fit on page {page.PageNumber}, which has {width:0.##} × {height:0.##} pt inside its margins.{diagnostics.Describe()}");
        }
        return plan.Height;
    }
}
