using BlitzPdf.Layout;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Layout;

/// <summary>Content that is wider than its space is an error, not content that is silently cut off.</summary>
public class WidthTests
{
    private static byte[] Render(Action<Box> compose)
    {
        var document = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        document.AddPage(new PageSize(200, 200), 0, page => compose(page.Content));
        return document.ToArray();
    }

    private static Action<Box> Table(params string[] columns) => box => box.Table(t =>
    {
        t.Columns(columns);
        for (var i = 0; i < columns.Length; i++)
            t.Cell().Text($"cell{i}");
    });

    [Fact]
    public void Columns_wider_than_the_page_are_an_error_with_both_widths()
    {
        var error = Assert.Throws<LayoutException>(() => Render(Table("150", "150")));
        Assert.Contains("300 pt", error.Message, StringComparison.Ordinal);
        Assert.Contains("200 pt", error.Message, StringComparison.Ordinal);
        Assert.Contains("columns of the table", error.Message, StringComparison.Ordinal);
        Assert.Throws<LayoutException>(() => Render(Table("150", "60", "*")));
    }

    [Fact]
    public void A_relative_column_without_space_for_its_text_is_an_error()
    {
        var error = Assert.Throws<LayoutException>(() => Render(Table("200", "*")));
        Assert.Contains("column 2", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_relative_column_without_space_can_stay_empty()
    {
        var pdf = Render(b => b.Table(t =>
        {
            t.Columns("200", "*");
            t.Cell().Text("alpha");
            t.Cell().Empty();
        }));
        Assert.Contains("alpha", PdfRasterizer.PageText(pdf, 0), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("100", "100")]
    [InlineData("66.67", "66.67", "66.67")] // 0.01 pt too wide after rounding: nobody can see that
    public void Columns_as_wide_as_the_page_fit(params string[] columns) =>
        Assert.Contains($"cell{columns.Length - 1}", PdfRasterizer.PageText(Render(Table(columns)), 0), StringComparison.Ordinal);

    [Fact]
    public void Scale_to_fit_makes_a_wide_table_fit()
    {
        var pdf = Render(b => b.ScaleToFit().Element(Table("150", "150")));
        Assert.Contains("cell1", PdfRasterizer.PageText(pdf, 0), StringComparison.Ordinal);
    }

    [Fact]
    public void A_relative_item_without_space_next_to_long_auto_text_is_an_error()
    {
        var error = Assert.Throws<LayoutException>(() => Render(b => b.Row(r =>
        {
            r.Auto().Text(new string('i', 500));
            r.Relative().Text("Total");
        })));
        Assert.Contains("item 2", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_relative_item_without_space_can_stay_empty()
    {
        var pdf = Render(b => b.Row(r =>
        {
            r.Constant(200).Text("alpha");
            r.Relative().Empty();
        }));
        Assert.Contains("alpha", PdfRasterizer.PageText(pdf, 0), StringComparison.Ordinal);
    }
}
