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

    /// <summary>Builds the full-page layers under the content of one page; null = no layers on any page.</summary>
    public Func<PageInfo, IReadOnlyList<Element>>? Backdrop { get; init; }

    /// <summary>Page numbers start at 1 again with this section, and totals count up to the next restart.</summary>
    public bool RestartPageNumbers { get; init; }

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

    public static void Render(PdfDocumentWriter writer, IReadOnlyList<PageTemplate> sections, List<TextTrace>? trace = null)
    {
        var pages = new List<PageEntry>();
        var groupStart = 0; // index of the first page that counts as page 1
        var pageContext = new PageContext();
        var linkCount = 0;
        using var canvas = new ContentStream();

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
            var first = true;
            while (first || !section.Content.IsComplete)
            {
                first = false;
                pageContext.PageNumber = pages.Count - groupStart + 1;
                pageContext.TotalPages = 0;

                var (x, y, width, height) = ContentArea(section, pageContext);
                var page = writer.BeginPage(section.Size.Width, section.Size.Height);
                page.Links.EnsureCapacity(linkCount); // pages of one document usually have about as many links
                var context = new DrawContext(canvas, writer, pageContext, section.Size.Height) { Trace = trace, PdfPage = page, Links = page.Links };

                canvas.Clear();
                BeginPage(canvas, section, background: section.Backdrop is null);
                var plan = section.Content.Measure(pageContext, width, height);
                // The content gets the whole space (page-level AlignMiddle/Background).
                if (!plan.IsWrap)
                    section.Content.Draw(context, x, y, width, height);
                canvas.RestoreState();
                writer.AddContent(page, canvas);
                linkCount = page.Links.Count;
                pages.Add(new PageEntry(section, page, pageContext.PageNumber, pages.Count - sectionStart + 1));

                if (plan.IsWrap)
                {
                    if (++stalled >= MaxStalledPages)
                        throw new LayoutException(
                            $"Content does not fit on an empty page ({width:0.##} × {height:0.##} pt), page {pageContext.PageNumber}.");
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

        // Backdrop and header/footer: the page counts are now known.
        foreach (var entry in pages)
        {
            var (section, page) = (entry.Section, entry.Page);
            pageContext.PageNumber = entry.Number;
            pageContext.TotalPages = entry.Total;
            if (section.Backdrop is { } backdrop)
            {
                var context = new DrawContext(canvas, writer, pageContext, section.Size.Height) { Trace = trace, PdfPage = page, Links = page.Links };
                canvas.Clear();
                BeginPage(canvas, section);
                foreach (var layer in backdrop(new PageInfo(entry.SectionNumber, entry.SectionCount)))
                {
                    if (layer.Measure(pageContext, section.Size.Width, section.Size.Height).Kind != PlanKind.Full)
                        throw new LayoutException($"The backdrop does not fit on the page, page {entry.Number}.");
                    layer.Draw(context, 0, 0, section.Size.Width, section.Size.Height);
                }
                canvas.RestoreState();
                writer.AddContent(page, canvas, first: true); // written last, painted first
            }
            if (section.Header is not null || section.Footer is not null)
            {
                var context = new DrawContext(canvas, writer, pageContext, section.Size.Height) { Trace = trace, PdfPage = page, Links = page.Links };
                canvas.Clear();
                BeginPage(canvas, section, background: false);
                var innerWidth = section.Size.Width - section.MarginLeft - section.MarginRight;
                if (section.Header is { } header)
                {
                    header.Reset();
                    var plan = header.Measure(pageContext, innerWidth, section.Size.Height);
                    header.Draw(context, section.MarginLeft, section.MarginTop, innerWidth, plan.Height);
                }
                if (section.Footer is { } footer)
                {
                    footer.Reset();
                    var plan = footer.Measure(pageContext, innerWidth, section.Size.Height);
                    footer.Draw(context, section.MarginLeft, section.Size.Height - section.MarginBottom - plan.Height, innerWidth, plan.Height);
                }
                canvas.RestoreState();
                writer.AddContent(page, canvas);
            }
            writer.CompletePage(page);
        }
    }

    /// <summary>One laid-out page, waiting for the page counts.</summary>
    private sealed class PageEntry(PageTemplate section, PendingPage page, int number, int sectionNumber)
    {
        public PageTemplate Section { get; } = section;
        public PendingPage Page { get; } = page;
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

    private static void BeginPage(ContentStream canvas, PageTemplate section, bool background = true)
    {
        canvas.SaveState();
        canvas.Transform(1, 0, 0, -1, 0, section.Size.Height); // y points down, as in the layout
        if (background && section.Background is { } color)
            canvas.FillRectangle(0, 0, section.Size.Width, section.Size.Height, color);
    }

    /// <summary>Content area = page − margins − header − footer (heights for this page).</summary>
    private static (double X, double Y, double Width, double Height) ContentArea(PageTemplate section, PageContext page)
    {
        var width = section.Size.Width - section.MarginLeft - section.MarginRight;
        var height = section.Size.Height - section.MarginTop - section.MarginBottom;
        var headerHeight = MeasureFixed(section.Header, page, width, height);
        var footerHeight = MeasureFixed(section.Footer, page, width, height);
        return (section.MarginLeft, section.MarginTop + headerHeight, width, Math.Max(0, height - headerHeight - footerHeight));
    }

    private static double MeasureFixed(Element? element, PageContext page, double width, double height)
    {
        if (element is null)
            return 0;
        element.Reset();
        var plan = element.Measure(page, width, height);
        if (plan.Kind != PlanKind.Full)
            throw new LayoutException("Header/footer does not fit on the page.");
        return plan.Height;
    }
}
