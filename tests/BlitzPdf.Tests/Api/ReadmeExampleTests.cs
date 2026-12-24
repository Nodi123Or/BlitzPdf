using BlitzPdf.Images;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Api;

/// <summary>The example from README.md (except loading the logo from a file) must work without changes.</summary>
public class ReadmeExampleTests
{
    [Fact]
    public void Readme_example_produces_valid_pdf()
    {
        var logo = Image.FromBytes(Samples.SampleImages.Logo());
        var doc = new PdfDocument { Info = { Title = "Invoice 2026-118" } };
        doc.TextStyle = doc.TextStyle.WithSize(9.5);

        doc.AddPage(PageSize.A4, 40, page =>
        {
            page.Header.PaddingBottom(18).Row(row =>
            {
                row.Constant(48).Image(logo);
                row.Relative().AlignRight().Text("INVOICE", s => s.WithSize(20).Bold());
            });

            page.Content.Table(t =>
            {
                t.Columns("24", "5*", "1.5*");
                t.HeaderCellStyle = c => c.Background("#1F4E79").Padding(6, 4).TextStyle(s => s.WithColor(Color.White).SemiBold());
                t.CellStyle = c => c.BorderBottom(0.5, Color.FromHex("#D5DEE8")).Padding(5, 4);
                t.Header("#", "Description", "Amount");
                t.Row("1", "Web application development", "1,250.00");
            });

            page.Footer.AlignRight().Text(t => { t.Span("Page "); t.PageNumber(); t.Span(" / "); t.TotalPages(); });
        });

        var pdf = doc.ToArray();
        PdfStructure.Parse(pdf);
        var text = PdfRasterizer.PageText(pdf, 0);
        Assert.Contains("INVOICE", text, StringComparison.Ordinal);
        Assert.Contains("Web application development", text, StringComparison.Ordinal);
        Assert.Contains("Page 1 / 1", text, StringComparison.Ordinal);
    }
}
