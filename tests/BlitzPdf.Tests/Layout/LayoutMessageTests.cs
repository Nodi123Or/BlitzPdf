using BlitzPdf.Layout;

namespace BlitzPdf.Tests.Layout;

/// <summary>The message of a layout error says which element does not fit, and that the width is the reason.</summary>
public class LayoutMessageTests
{
    private static string Error(Action<Page> compose)
    {
        var document = new PdfDocument();
        document.AddPage(new PageSize(200, 200), 0, compose);
        return Assert.Throws<LayoutException>(() => document.ToArray()).Message;
    }

    private static void Contains(string message, params string[] parts)
    {
        foreach (var part in parts)
            Assert.Contains(part, message, StringComparison.Ordinal);
    }

    private static void Wide(Box box) => box.Row(r =>
    {
        r.Spacing = 10;
        r.Constant(150).Text("a");
        r.Constant(140).Text("b");
    });

    [Fact]
    public void Row_with_constant_widths()
    {
        Contains(Error(p => Wide(p.Content)), "does not fit: Row", "need 300 pt", "only 200 pt");
        Contains(Error(p => p.Content.Column(c => Wide(c.Item().DebugPointer("prices")))), "need 300 pt", "Column > \"prices\" > Row");
    }

    [Fact]
    public void Box_with_a_width() =>
        Contains(Error(p => p.Content.DebugPointer("wide").Width(600).Text("a")), "width of 600 pt", "only 200 pt", "\"wide\"");

    [Fact]
    public void Box_with_a_height() =>
        Contains(Error(p => p.Content.MinHeight(600).Text("a")), "height of 600 pt", "only 200 pt");

    [Fact]
    public void Padding_and_margin()
    {
        Contains(Error(p => p.Content.Padding(120).Text("a")), "padding needs a width of 240 pt", "only 200 pt");
        Contains(Error(p => p.Content.Margin(120).Text("a")), "margin needs a width of 240 pt", "only 200 pt");
    }

    [Fact]
    public void Two_long_auto_items_name_the_row_and_its_pointer() =>
        Contains(Error(p => p.Content.DebugPointer("names").Row(r =>
        {
            r.Auto().Text(new string('i', 400));
            r.Auto().Width(50).Text("b");
        })), "width", "\"names\" > Row");

    [Fact]
    public void Content_of_a_table_cell() =>
        Contains(Error(p => p.Content.Table(t =>
        {
            t.Columns("80", "80");
            t.Cell().Text("a");
            t.Cell().Table(inner =>
            {
                inner.Columns("70", "70");
                inner.Cell().Text("a");
                inner.Cell().Text("b");
            });
        })), "column 2", "80 pt wide", "need 140 pt");

    [Fact]
    public void Header_and_footer_are_named()
    {
        Contains(Error(p => { p.Header.Height(300).Text("a"); p.Content.Text("b"); }), "The header", "page 1", "height of 300 pt");
        Contains(Error(p => { Wide(p.Footer.DebugPointer("foot")); p.Content.Text("b"); }), "The footer", "need 300 pt", "\"foot\" > Row");
    }
}
