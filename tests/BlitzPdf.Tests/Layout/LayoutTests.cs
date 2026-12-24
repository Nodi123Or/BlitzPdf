using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Layout;

/// <summary>Layout and page-break rules on small examples that can be computed by hand.</summary>
public class LayoutTests
{
    private static readonly TextStyle S = new() { FontSize = 9 };   // line = 10.8 pt
    private const double Line = 10.8;

    /// <summary>A 200 × 100 page without margins (unless specified): content is 100 pt high.</summary>
    private static (byte[] Pdf, List<TextTrace> Trace) Render(Element content, Element? header = null, Element? footer = null,
        double width = 200, double height = 100, double margin = 0)
    {
        var trace = new List<TextTrace>();
        using var ms = new MemoryStream();
        using (var writer = new PdfDocumentWriter(ms))
        {
            DocumentRenderer.Render(writer,
            [
                new PageTemplate { Size = new PageSize(width, height), Margin = margin, Header = header, Content = content, Footer = footer },
            ], trace);
            writer.Close();
        }
        return (ms.ToArray(), trace);
    }

    private static TextElement T(string text, TextStyle? style = null) => new(text, style ?? S);

    private static Element Box(double height) => new ConstrainedElement(new EmptyElement()) { MinHeight = height, MaxHeight = height };

    private static double Baseline(int line) => line * Line + 8.883;

    [Fact]
    public void Column_moves_item_that_does_not_fit_to_next_page()
    {
        // 40 + 10 + 40 + 10 + 10.8 = 110.8 > 100: the text (and everything after it) moves to the second page.
        var column = new ColumnElement([Box(40), Box(40), T("third"), Box(40)], 10);
        var (pdf, trace) = Render(column);

        Assert.Equal(2, PdfRasterizer.PageCount(pdf));
        var third = Assert.Single(trace);
        Assert.Equal(2, third.Page);
        Assert.Equal(Baseline(0), third.Baseline, 6);
    }

    [Fact]
    public void Column_spacing_is_not_added_at_top_of_next_page()
    {
        var column = new ColumnElement([Box(60), Box(30), T("bottom")], 10);
        var (pdf, trace) = Render(column);

        Assert.Equal(2, PdfRasterizer.PageCount(pdf));
        var t = Assert.Single(trace);
        Assert.Equal(2, t.Page);
        Assert.Equal(Baseline(0), t.Baseline, 6);
    }

    [Fact]
    public void Long_text_continues_line_by_line_on_next_pages()
    {
        // 20 lines × 10.8 = 216 pt; a page holds 9 lines (97.2 pt).
        var text = string.Join("\n", Enumerable.Range(1, 20).Select(i => $"line {i}"));
        var (pdf, trace) = Render(T(text));

        Assert.Equal(3, PdfRasterizer.PageCount(pdf));
        Assert.Equal([9, 9, 2], trace.GroupBy(t => t.Page).Select(g => g.Count()));
        Assert.Equal("line 10", trace[9].Text);
        Assert.Equal(Baseline(0), trace[9].Baseline, 6);
    }

    [Fact]
    public void Table_repeats_header_and_splits_rows_between_pages()
    {
        var header = new[] { new TableCell(T("H1")), new TableCell(T("H2")) };
        var cells = Enumerable.Range(1, 20).SelectMany(i => new[] { new TableCell(T($"a{i}")), new TableCell(T($"b{i}")) }).ToList();
        var table = new TableElement([TableColumn.Constant(50), TableColumn.Relative()], header, cells);
        var (pdf, trace) = Render(table);

        // Header + 8 rows per page (9 × 10.8 = 97.2): 20 rows → 3 pages.
        Assert.Equal(3, PdfRasterizer.PageCount(pdf));
        foreach (var page in trace.GroupBy(t => t.Page))
        {
            Assert.Equal(["H1", "H2"], page.Where(t => t.Baseline < Line).Select(t => t.Text));
        }
        Assert.Equal(50, trace.First(t => t.Text == "b1").X, 6);
        Assert.Equal(Baseline(1), trace.First(t => t.Text == "a9").Baseline, 6); // first row on page 2
    }

    [Fact]
    public void Table_row_is_split_and_only_unfinished_cells_continue()
    {
        // 8 single-line rows (86.4 pt), then a row with a 3-line cell: 1 line fits (up to 97.2).
        var cells = new List<TableCell>();
        for (var i = 0; i < 8; i++)
            cells.AddRange([new TableCell(T($"r{i}")), new TableCell(T("x"))]);
        cells.AddRange([new TableCell(T("first\nsecond\nthird")), new TableCell(T("short"))]);
        var table = new TableElement([TableColumn.Relative(), TableColumn.Relative()], [], cells);
        var (_, trace) = Render(table);

        Assert.Equal(1, trace.Single(t => t.Text == "first").Page);
        Assert.Equal(1, trace.Single(t => t.Text == "short").Page);
        var second = trace.Where(t => t.Page == 2).Select(t => t.Text).ToList();
        Assert.Equal(["second", "third"], second); // "short" is not repeated
    }

    [Fact]
    public void Row_distributes_constant_auto_and_relative_widths()
    {
        var row = new RowElement(
        [
            RowItem.Constant(30, T("c")),
            RowItem.Auto(T("auto")),
            RowItem.Relative(1, T("r1")),
            RowItem.Relative(3, T("r3")),
        ], 10);
        var (_, trace) = Render(row);

        var autoWidth = new TextBlock("auto", S).Layout(1000).Width;
        var free = 200 - 30 - autoWidth - 3 * 10;
        Assert.Equal(0, trace.Single(t => t.Text == "c").X, 6);
        Assert.Equal(40, trace.Single(t => t.Text == "auto").X, 6);
        Assert.Equal(40 + autoWidth + 10, trace.Single(t => t.Text == "r1").X, 6);
        Assert.Equal(40 + autoWidth + 10 + free / 4 + 10, trace.Single(t => t.Text == "r3").X, 6);
    }

    [Fact]
    public void Padding_and_alignment_position_content()
    {
        var content = new PaddingElement(
            new AlignmentElement(T("right"), HorizontalAlignment.Right, VerticalAlignment.Bottom), 10, 20, 30, 40);
        var (_, trace) = Render(content);

        var width = new TextBlock("right", S).Layout(1000).Width;
        var t = Assert.Single(trace);
        Assert.Equal(200 - 20 - width, t.X, 6);
        Assert.Equal(100 - 30 - Line + 8.883, t.Baseline, 6);
    }

    [Fact]
    public void Header_and_footer_take_space_and_show_page_numbers()
    {
        var footer = new AlignmentElement(new TextElement(
        [
            TextItem.Span("Page ", S), TextItem.PageNumber(S), TextItem.Span(" / ", S), TextItem.TotalPages(S),
        ]), HorizontalAlignment.Right, null);
        var text = string.Join("\n", Enumerable.Range(1, 12).Select(i => $"row {i}"));
        var (pdf, trace) = Render(T(text), header: T("Title"), footer: footer, margin: 5);

        // Content: 100 − 10 (margins) − 2 × 10.8 = 68.4 → 6 lines per page.
        Assert.Equal(2, PdfRasterizer.PageCount(pdf));
        Assert.Equal(5 + Line + 8.883, trace.First(t => t.Text == "row 1").Baseline, 6);
        var footers = trace.Where(t => t.Baseline > 80).GroupBy(t => t.Page).Select(g => string.Concat(g.Select(t => t.Text)));
        Assert.Equal(["Page 1 / 2", "Page 2 / 2"], footers);
        Assert.Equal(100 - 5 - Line + 8.883, trace.First(t => t.Text.StartsWith("Page", StringComparison.Ordinal)).Baseline, 6);
        Assert.Equal(2, trace.Count(t => t.Text == "Title"));
    }

    [Fact]
    public void Page_break_starts_new_page()
    {
        var (pdf, trace) = Render(new ColumnElement([T("first"), new PageBreakElement(), T("second")], 0));
        Assert.Equal(2, PdfRasterizer.PageCount(pdf));
        Assert.Equal(2, trace.Single(t => t.Text == "second").Page);
        Assert.Equal(Baseline(0), trace.Single(t => t.Text == "second").Baseline, 6);
    }

    [Fact]
    public void Content_larger_than_page_throws()
    {
        var ex = Assert.Throws<LayoutException>(() => Render(new ShowEntireElement(Box(150))));
        Assert.Contains("does not fit", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Background_and_border_do_not_change_layout()
    {
        var plain = Render(new ColumnElement([T("a"), T("b")], 0)).Trace;
        var decorated = Render(new ColumnElement(
        [
            new BorderElement(new BackgroundElement(T("a"), Color.FromHex("#EEEEEE")), 1, 1, 1, 1, Color.Black),
            T("b"),
        ], 0)).Trace;
        Assert.Equal(plain.Select(t => (t.X, t.Baseline)), decorated.Select(t => (t.X, t.Baseline)));
    }

    [Fact]
    public void Hyperlink_creates_annotation_over_its_area()
    {
        var (pdf, _) = Render(new PaddingElement(new HyperlinkElement(T("link"), "https://example.com"), 10, 10, 10, 10));
        var s = PdfStructure.Parse(pdf);
        var annot = s.DictionaryOf(Assert.Single(s.FindObjects("/Subtype/Link")));
        // PDF coordinates: x 10..190, y (100 − 10 − 80)..(100 − 10)
        Assert.Contains("/Rect[10 10 190 90]", annot, StringComparison.Ordinal);
        Assert.Contains("(https://example.com)", annot, StringComparison.Ordinal);
    }

    [Fact]
    public void Pages_with_header_have_two_content_streams()
    {
        var (pdf, _) = Render(T("body"), header: T("header"));
        var s = PdfStructure.Parse(pdf); // validates the xref and all objects
        var page = s.DictionaryOf(s.FindObjects("/Type/Page/").First());
        Assert.Matches(@"/Contents\[\d+ 0 R \d+ 0 R\]", page);
        Assert.Contains("body", PdfRasterizer.PageText(pdf, 0), StringComparison.Ordinal);
        Assert.Contains("header", PdfRasterizer.PageText(pdf, 0), StringComparison.Ordinal);
    }

    [Fact]
    public void Writer_rejects_unfinished_pages()
    {
        using var ms = new MemoryStream();
        using var writer = new PdfDocumentWriter(ms);
        writer.BeginPage(100, 100);
        Assert.Throws<InvalidOperationException>(writer.Close);
    }
}
