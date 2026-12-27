using BlitzPdf.Layout;
using BlitzPdf.Templates;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Layout;

/// <summary>A table wider than the page that continues with its other columns below (<see cref="TableBuilder.SplitColumns"/>).</summary>
public class SplitColumnsTests
{
    /// <summary>The words of every page, line by line (one line per row of a table).</summary>
    private static List<List<string>> Lines(Action<TableBuilder> table, double height = 400, double width = 220)
    {
        var trace = new List<TextTrace>();
        new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(width, height);
            page.Margin = 10;
            page.Content.Table(table);
        }).WriteTo(Stream.Null, trace);
        return [.. trace.GroupBy(t => t.Page).OrderBy(p => p.Key).Select(p =>
            p.GroupBy(t => Math.Round(t.Baseline, 1)).OrderBy(l => l.Key).Select(l => string.Join(' ', l.OrderBy(t => t.X).Select(t => t.Text))).ToList())];
    }

    private static void Numbers(TableBuilder table, int columns, int rows)
    {
        for (var c = 0; c < columns; c++)
            table.ConstantColumn(50);
        table.Header([.. Enumerable.Range(0, columns).Select(c => $"H{c}")]);
        for (var r = 1; r <= rows; r++)
            table.Row([.. Enumerable.Range(0, columns).Select(c => $"{r}.{c}")]);
    }

    [Fact]
    public void Columns_that_do_not_fit_follow_below_with_the_first_one_repeated()
    {
        var pages = Lines(t => { Numbers(t, 8, 2); t.SplitColumns(); }); // 200 pt: 4 columns of 50
        Assert.Equal(["H0 H1 H2 H3", "1.0 1.1 1.2 1.3", "2.0 2.1 2.2 2.3",
            "H0 H4 H5 H6", "1.0 1.4 1.5 1.6", "2.0 2.4 2.5 2.6",
            "H0 H7", "1.0 1.7", "2.0 2.7"], Assert.Single(pages));
    }

    [Theory]
    [InlineData(0, "H0 H1 H2 H3|H4 H5 H6 H7")]
    [InlineData(2, "H0 H1 H2 H3|H0 H1 H4 H5|H0 H1 H6 H7")]
    [InlineData(3, "H0 H1 H2 H3|H0 H1 H2 H4|H0 H1 H2 H5|H0 H1 H2 H6|H0 H1 H2 H7")]
    public void The_number_of_repeated_columns_is_free(int repeat, string expected)
    {
        var lines = Lines(t => { Numbers(t, 8, 0); t.SplitColumns(repeat); t.Row([.. Enumerable.Repeat("x", 8)]); });
        Assert.Equal(expected, string.Join('|', lines.SelectMany(p => p).Where(l => l.StartsWith('H'))));
    }

    [Fact]
    public void Every_part_runs_over_as_many_pages_as_it_needs()
    {
        var pages = Lines(t => { Numbers(t, 6, 300); t.SplitColumns(); });
        var rows = pages.SelectMany(p => p).Where(l => l[0] != 'H').ToList();
        Assert.Equal([.. Enumerable.Range(1, 300).Select(r => $"{r}.0 {r}.1 {r}.2 {r}.3"), .. Enumerable.Range(1, 300).Select(r => $"{r}.0 {r}.4 {r}.5")], rows);
        Assert.True(pages.Count > 10);
        Assert.All(pages, p => Assert.StartsWith("H0", p[0])); // the header is on every page
    }

    [Fact]
    public void A_table_that_fits_is_drawn_as_without_the_setting()
    {
        Assert.Equal(Lines(t => Numbers(t, 4, 50)), Lines(t => { Numbers(t, 4, 50); t.SplitColumns(); }));
        byte[] Pdf(bool split) => new PdfDocument().AddPage(p => p.Content.Table(t => { if (split) t.SplitColumns(); t.Columns("50", "*", "2*"); t.Row("a", "b", "c", "d", "e"); })).ToArray();
        Assert.Equal(Infrastructure.PdfRasterizer.Render(Pdf(false), 0, 1).Bgra, Infrastructure.PdfRasterizer.Render(Pdf(true), 0, 1).Bgra);
    }

    [Fact]
    public void Cells_across_columns_and_rows_go_with_their_columns()
    {
        var pages = Lines(t =>
        {
            for (var c = 0; c < 6; c++)
                t.ConstantColumn(50);
            t.SplitColumns();
            t.HeaderCell().Text("H");
            t.HeaderCell(5).Text("Months");
            t.Cell(rowSpan: 2).Text("A");
            t.Cell(3).Text("1-3");
            t.Cell(2).Text("4-5");
            t.CellAt(2, 3).Text("only 2");
            t.CellAt(2, 6).Text("only 5");
            t.FooterCell(6).Text("end");
        });
        // Columns 0-3 and then 0, 4, 5.
        Assert.Equal(["H Months", "A 1-3", "only 2", "end", "H Months", "A 4-5", "only 5", "end"], Assert.Single(pages));
    }

    [Fact]
    public void Relative_columns_get_the_rest_of_their_part()
    {
        // 200 pt: the first part has 100 + (40 …) twice, the second 100 + one relative column that gets 100 pt.
        var trace = new List<TextTrace>();
        new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(220, 300);
            page.Margin = 10;
            page.Content.Table(t => t.Columns("100", "*", "*", "*").SplitColumns(spacing: 20).Row("a", "b", "c", "d"));
        }).WriteTo(Stream.Null, trace);
        Assert.Equal([("a", 10), ("b", 110), ("c", 160), ("a", 10), ("d", 110)], trace.Select(t => (t.Text, (int)Math.Round(t.X))));
    }

    [Fact]
    public void Cells_that_continue_on_the_next_page_are_complete()
    {
        var words = string.Join(' ', Enumerable.Range(0, 200).Select(i => $"w{i}"));
        var pages = Lines(t =>
        {
            t.Columns("60", "140", "140").SplitColumns();
            t.Cell().Text("k");
            t.Cell().Text(words);
            t.Cell().Text(words.Replace('w', 'v'));
        }, height: 200);
        var all = string.Join(' ', pages.SelectMany(p => p)).Split(' ').Where(w => w != "k").ToList();
        Assert.Equal([.. words.Split(' '), .. words.Replace('w', 'v').Split(' ')], all);
    }

    [Fact]
    public void Too_wide_columns_and_wrong_numbers_are_errors()
    {
        var error = Assert.Throws<LayoutException>(() => Lines(t => { t.Columns("150", "20", "120"); t.SplitColumns(); t.Row("a", "b", "c"); }));
        Assert.Contains("The columns of the table need 270 pt, but only 200 pt", error.Message);
        Assert.Throws<InvalidOperationException>(() => Lines(t => { t.Columns("50", "50"); t.SplitColumns(2); t.Row("a", "b"); }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TableBuilder().SplitColumns(-1));
    }

    [Fact]
    public void Template_attribute()
    {
        static byte[] Pdf(string attribute) => PdfTemplate.Parse($"""
            <document><page size="220,300" margin="10"><content><table columns="50,50,50,50,50,50" {attribute}><tr><td>a</td><td>b</td><td>c</td><td>d</td><td>e</td><td>f</td></tr></table></content></page></document>
            """).CreateDocument().ToArray();
        var text = Infrastructure.PdfRasterizer.PageText(Pdf("split-columns=\"1\""), 0);
        Assert.Equal("abcdaef", string.Concat(text.Where(char.IsLetter)));
        Assert.Contains("0 to one less", Assert.Throws<TemplateException>(() => Pdf("split-columns=\"6\"")).Message);
        Assert.Throws<LayoutException>(() => Pdf(""));
    }
}
