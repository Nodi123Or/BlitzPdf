using BlitzPdf.Images;
using BlitzPdf.Samples;

namespace BlitzPdf.Tests.Standards;

/// <summary>
/// A realistic document for the standards tests: headings, paragraphs with links and inline styles, a list, a table
/// with header and footer over several pages, images with and without alternative text, decorated boxes,
/// transparency, page header and footer, bookmarks. The same content is validated outside the test suite with veraPDF
/// (profiles 2b, 2u, 2a, 3b, 3u, 3a and ua1).
/// </summary>
internal static class StandardsSample
{
    public static readonly byte[] InvoiceXml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<rsm:CrossIndustryInvoice xmlns:rsm=\"urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100\"/>\n"u8.ToArray();

    public static PdfDocument Create(PdfAConformance pdfA = PdfAConformance.None, PdfUAConformance pdfUA = PdfUAConformance.None,
        bool tagged = false, bool attachment = false, int rows = 120)
    {
        var doc = new PdfDocument
        {
            Info =
            {
                Title = "Standards sample", Author = "BlitzPdf tests", Subject = "PDF/A & PDF/UA <sample>", Keywords = "pdfa, pdfua, tagged",
                Creator = "BlitzPdf.Tests", Language = "en-US",
                CreationDate = new DateTimeOffset(2026, 1, 15, 10, 30, 0, TimeSpan.FromHours(1)),
                ModifiedDate = new DateTimeOffset(2026, 1, 16, 8, 0, 0, TimeSpan.Zero),
            },
            PdfA = pdfA,
            PdfUA = pdfUA,
            Tagged = tagged,
        };
        if (attachment)
            doc.AddFacturX(InvoiceXml, FacturXProfile.EN16931);

        var logo = Image.FromBytes(SampleImages.Logo());
        var figure = Image.FromBytes(SampleImages.Figure());

        doc.AddPage(PageSize.A4, 36, page =>
        {
            page.Background = Color.FromHex("#FFFEFA");
            page.Backdrop = (layers, _) => layers.Layer().AlignCenter().AlignMiddle().Rotate(-30).Text("SAMPLE", s => s.WithSize(90).WithColor(Color.FromHex("#1F4E79").WithAlpha(0.06)));
            page.Foreground = (layers, info) => layers.Layer().Padding(12).AlignRight().AlignTop().ShowIf(info.IsFirst).Text("DRAFT", s => s.WithSize(8).WithColor(Color.FromHex("#C0392B")));

            page.Header.PaddingBottom(8).BorderBottom(0.5, Color.FromHex("#CCCCCC")).Row(row =>
            {
                row.Constant(24).Image(logo);
                row.Relative().PaddingLeft(8).AlignMiddle().Text("Standards sample", s => s.SemiBold());
                row.Auto().AlignMiddle().Link("https://example.com/").Text("example.com", s => s.WithColor(Color.FromHex("#1F4E79")));
            });
            page.Footer.AlignRight().Text(t => { t.Span("Page "); t.PageNumber(); t.Span(" / "); t.TotalPages(); });

            page.Content.PaddingVertical(10).Column(col =>
            {
                col.Spacing = 8;
                col.Item().SemanticHeading1().Text("Quarterly report", s => s.WithSize(22).Bold());
                col.Item().Text(t =>
                {
                    t.Span("This paragraph has ");
                    t.Span("bold", s => s.Bold());
                    t.Span(", ");
                    t.Span("italic", s => s.Italicized());
                    t.Span(" and ");
                    t.Span("underlined", s => s.Underlined());
                    t.Span(" text, a ");
                    t.Hyperlink("hyperlink", "https://example.com/report?a=1&b=2", s => s.WithColor(Color.FromHex("#1F4E79")));
                    t.Span(" and a ");
                    t.SectionLink("link to the table", "table", s => s.WithColor(Color.FromHex("#1F4E79")));
                    t.Span(". It is long enough to wrap over several lines, so that the paragraph is more than one line of marked content on the page.");
                });

                col.Item().Text(t =>
                {
                    t.Line("An address block");
                    t.Line("with line breaks,\ttabs and soft\u00ADhyphens");
                    t.Span("and non-breaking\u00A0spaces — “quotes”, ligatures (office, affine) and accents: čćžšđ ÄÖÜß éèê.");
                });

                col.Item().Section("list").SemanticHeading2().Text("A list", s => s.WithSize(16).SemiBold());
                col.Item().SemanticList().Column(list =>
                {
                    list.Spacing = 2;
                    foreach (var item in new[] { "First item", "Second item, in German: Guten Tag", "Third item" })
                    {
                        list.Item().SemanticListItem().Row(row =>
                        {
                            row.Constant(14).SemanticListLabel().Text("•");
                            row.Relative().SemanticListItemBody().Text(item);
                        });
                    }
                });

                col.Item().SemanticHeading2().Text("Figures", s => s.WithSize(16).SemiBold());
                col.Item().Row(row =>
                {
                    row.Spacing = 10;
                    row.Constant(90).SemanticImage("A chart made of four green squares").Image(figure);
                    row.Constant(40).Image(logo); // no alternative text: decoration
                    row.Relative().SemanticLanguage("de-DE").Text("Dieser Absatz ist deutsch.");
                });
                col.Item().SemanticFigure("A bar chart of three values").Height(80).Chart(c =>
                {
                    c.Column(new[] { ("Q1", 3.0), ("Q2", 5.0), ("Q3", 4.0) }, v => v.Item1, v => v.Item2);
                });

                col.Item().Background(Color.FromHex("#F2F6FA")).Border(1, Color.FromHex("#1F4E79")).CornerRadius(6).Padding(8)
                    .Text("A rounded box with a border.");
                col.Item().BackgroundGradient(0, Color.FromHex("#DCEBF7"), Color.FromHex("#FFFFFF")).Shadow(0, 2, 6, 0, Color.Black.WithAlpha(0.3)).CornerRadius(4).Padding(8)
                    .Text("A box with a gradient and a shadow.", s => s.WithColor(Color.Black.WithAlpha(0.8)));
                col.Item().LineHorizontal(0.75, Color.FromHex("#999999"));
                col.Item().SemanticBlockQuote().PaddingLeft(12).BorderLeft(2, Color.FromHex("#999999")).Text("A quotation in a block of its own.", s => s.Italicized());
                col.Item().Link("https://example.com/box").SemanticLink("The example site").Text("A link on a whole box");

                col.Item().Section("table").Bookmark("The table", 1).SemanticHeading2().Text("A long table", s => s.WithSize(16).SemiBold());
                col.Item().Table(t =>
                {
                    t.Columns("30", "3*", "*", "*");
                    t.HeaderCellStyle = c => c.Background(Color.FromHex("#1F4E79")).Padding(4).TextStyle(s => s.Bold().WithColor(Color.White));
                    t.FooterCellStyle = c => c.BorderTop(1).Padding(4).TextStyle(s => s.SemiBold());
                    t.CellStyle = c => c.BorderBottom(0.25, Color.FromHex("#DDDDDD")).Padding(4);
                    t.Header("#", "Description", "Qty", "Amount");
                    for (var i = 1; i <= rows; i++)
                    {
                        t.Cell().Apply(t.CellStyle!).SemanticHorizontalHeader().Text(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        t.Cell().Apply(t.CellStyle!).Text(i % 7 == 0 ? $"Item {i} with a description that is long enough to wrap onto a second line of its cell in the table" : $"Item {i}");
                        t.Cell().Apply(t.CellStyle!).AlignRight().Text((i % 5 + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                        t.Cell().Apply(t.CellStyle!).AlignRight().Text($"{i * 3.5:0.00}");
                    }
                    t.Footer("", "Total", "", "999.00");
                });
                col.Item().SemanticHeading3().Text("After the table", s => s.WithSize(13).SemiBold());
                col.Item().Text("The last paragraph of the document.");
            });
        });
        return doc;
    }
}
