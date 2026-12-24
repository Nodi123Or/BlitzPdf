using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Layout;

/// <summary>Tables: row spans, explicit placement, footer, extending the last row.</summary>
public class TableFeatureTests
{
    private static (byte[] Pdf, List<TextTrace> Trace) Render(Action<Box> compose, double height = 200)
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        doc.AddPage(new PageSize(200, height), 10, page => compose(page.Content));
        var trace = new List<TextTrace>();
        using var ms = new MemoryStream();
        doc.WriteTo(ms, trace);
        return (ms.ToArray(), trace);
    }

    private static TextTrace Find(List<TextTrace> trace, string text) => trace.Single(t => t.Text == text);

    private static readonly Color Red = new(255, 0, 0);

    [Fact]
    public void Row_span_skips_the_covered_places_in_following_rows()
    {
        var (_, trace) = Render(b => b.Table(t =>
        {
            t.Columns("60", "60", "60");
            t.Cell(rowSpan: 2).Text("A");
            t.Cell().Text("B");
            t.Cell().Text("C");
            t.Cell().Text("D"); // second row: the first column is taken by A
            t.Cell().Text("E");
            t.Cell().Text("F"); // third row, first column
        }));
        Assert.Equal(Find(trace, "B").Baseline, Find(trace, "A").Baseline, 3);
        Assert.Equal(Find(trace, "B").X, Find(trace, "D").X, 3);
        Assert.Equal(Find(trace, "C").X, Find(trace, "E").X, 3);
        Assert.True(Find(trace, "D").Baseline > Find(trace, "B").Baseline);
        Assert.Equal(Find(trace, "A").X, Find(trace, "F").X, 3);
        Assert.True(Find(trace, "F").Baseline > Find(trace, "D").Baseline);
    }

    [Fact]
    public void Row_span_cell_gets_the_height_of_all_its_rows()
    {
        var (pdf, _) = Render(b => b.Table(t =>
        {
            t.Columns("60", "60");
            t.Cell(rowSpan: 2).Background(Red);
            t.Cell().Height(30).Text("1");
            t.Cell().Height(30).Text("2");
        }));
        var page = PdfRasterizer.Render(pdf, 0, 1.0);
        Assert.True(page.Pixel(30, 15).R > 200 && page.Pixel(30, 15).G < 60);
        Assert.True(page.Pixel(30, 65).R > 200 && page.Pixel(30, 65).G < 60);
        Assert.True(page.Pixel(30, 75).G > 240);
    }

    [Fact]
    public void Tall_row_span_cell_stretches_its_last_row()
    {
        var (_, trace) = Render(b => b.Table(t =>
        {
            t.Columns("60", "60");
            t.Cell(rowSpan: 2).Text("a\nb\nc\nd\ne\nf");
            t.Cell().Text("1");
            t.Cell().Text("2");
            t.Cell(2).Text("after");
        }));
        // Six lines of 12 pt = 72 pt: the row after the span starts below them.
        Assert.True(Find(trace, "after").Baseline > Find(trace, "f").Baseline);
        Assert.True(Find(trace, "2").Baseline < Find(trace, "c").Baseline);
    }

    [Fact]
    public void Row_span_group_breaks_between_rows_and_the_spanning_cell_continues()
    {
        var (pdf, trace) = Render(b => b.Table(t =>
        {
            t.Columns("60", "60");
            t.Cell(rowSpan: 30).Text(string.Join("\n", Enumerable.Range(0, 30).Select(i => $"s{i}")));
            for (var i = 0; i < 30; i++)
                t.Cell().Text($"r{i}");
        }));
        Assert.Equal(2, PdfRasterizer.PageCount(pdf));
        Assert.Equal(30, trace.Count(t => t.Text.StartsWith('s')));
        Assert.Equal(30, trace.Count(t => t.Text.StartsWith('r')));
        Assert.Equal(2, Find(trace, "s29").Page);
        Assert.Equal(1, Find(trace, "r0").Page);
        Assert.Equal(2, Find(trace, "r29").Page);
    }

    [Fact]
    public void Cell_at_places_cells_anywhere_and_they_may_overlap()
    {
        var (_, trace) = Render(b => b.Table(t =>
        {
            t.Columns("60", "60", "60");
            t.CellAt(2, 3).Text("last");
            t.CellAt(1, 1).Text("first");
            t.CellAt(1, 1, columnSpan: 2).AlignRight().Text("over");
        }));
        Assert.True(Find(trace, "first").Baseline < Find(trace, "last").Baseline);
        Assert.True(Find(trace, "last").X > 125);
        Assert.Equal(Find(trace, "first").Baseline, Find(trace, "over").Baseline, 3);
        Assert.True(Find(trace, "over").X > 70);
    }

    [Fact]
    public void Footer_repeats_at_the_bottom_of_the_table_on_every_page()
    {
        var (pdf, trace) = Render(b => b.Table(t =>
        {
            t.Columns("*");
            t.Header("HEAD");
            t.Footer("FOOT");
            for (var i = 0; i < 30; i++)
                t.Row($"r{i}");
        }));
        var pages = PdfRasterizer.PageCount(pdf);
        Assert.True(pages >= 3);
        Assert.Equal(pages, trace.Count(t => t.Text == "HEAD"));
        Assert.Equal(pages, trace.Count(t => t.Text == "FOOT"));
        Assert.Equal(30, trace.Count(t => t.Text.StartsWith('r')));
        foreach (var page in trace.GroupBy(t => t.Page))
            Assert.Equal("FOOT", page.OrderBy(t => t.Baseline).Last().Text);
    }

    [Fact]
    public void Extend_last_cells_to_bottom_fills_the_given_height()
    {
        var (pdf, _) = Render(b => b.Height(150).Table(t =>
        {
            t.Columns("*");
            t.ExtendLastCellsToBottom = true;
            t.Cell().Text("one");
            t.Cell().Background(Red).Text("two");
        }));
        var page = PdfRasterizer.Render(pdf, 0, 1.0);
        Assert.True(page.Pixel(100, 150).R > 200 && page.Pixel(100, 150).G < 60);
        Assert.True(page.Pixel(100, 170).G > 240);
    }

    [Fact]
    public void Large_table_with_row_spans_is_complete()
    {
        var (_, trace) = Render(b => b.Table(t =>
        {
            t.Columns("40", "*");
            for (var g = 0; g < 100; g++)
            {
                t.Cell(rowSpan: 3).Text($"g{g}");
                for (var i = 0; i < 3; i++)
                    t.Cell().Text($"g{g}r{i}");
            }
        }));
        Assert.Equal(400, trace.Count);
        Assert.Equal(400, trace.Select(t => t.Text).Distinct().Count());
    }

    [Fact]
    public void Row_span_is_validated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TableBuilder().Cell(rowSpan: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TableBuilder().CellAt(0, 1));
    }
}
