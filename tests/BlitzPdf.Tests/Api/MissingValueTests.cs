using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Api;

public class MissingValueTests
{
    [Fact]
    public void Null_is_empty_text()
    {
        string? missing = null;
        byte[] Render(string? value)
        {
            var document = new PdfDocument();
            document.AddPage(page => page.Content.Column(c =>
            {
                c.Item().Text(value);
                c.Item().Text(t => t.Span(value).Line(value).Hyperlink(value, "https://example.com").SectionLink(value, "a").Span("end"));
                c.Item().Section("a").Table(t =>
                {
                    t.Columns("*", "*");
                    t.Header("Name", value);
                    t.Row(value, "b");
                    t.Footer(value, value);
                });
            }));
            return document.ToArray();
        }
        Assert.Equal(Render(""), Render(missing));
    }

    private static int Pages(Action<ColumnBuilder> compose)
    {
        var document = new PdfDocument();
        document.AddPage(new PageSize(200, 200), 10, page => page.Content.Column(compose));
        return PdfRasterizer.PageCount(document.ToArray());
    }

    [Fact]
    public void Page_break_at_the_end_adds_no_empty_page()
    {
        Assert.Equal(1, Pages(c => { c.Item().Text("a"); c.Item().PageBreak(); }));
        Assert.Equal(1, Pages(c => c.Item().PageBreak()));
        // Every item followed by a break: the usual loop over letters or invoices.
        Assert.Equal(3, Pages(c =>
        {
            for (var i = 0; i < 3; i++)
                c.Item().Column(inner => { inner.Item().Text($"{i}"); inner.Item().PageBreak(); });
        }));
        // Two breaks ask for an empty page.
        Assert.Equal(2, Pages(c => { c.Item().Text("a"); c.Item().PageBreak(); c.Item().PageBreak(); }));
        // A break with something after it.
        Assert.Equal(2, Pages(c => { c.Item().PageBreak(); c.Item().Text("a"); }));
        Assert.Equal(2, Pages(c => { c.Item().Column(i => { i.Item().Text("a"); i.Item().PageBreak(); }); c.Item().Text("b"); }));
    }
}
