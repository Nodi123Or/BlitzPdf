using BlitzPdf.Text;

namespace BlitzPdf.Samples;

/// <summary>
/// The "Report" scenario written with the BlitzPdf API,
/// plus bookmarks for sections and subsections.
/// </summary>
internal static class ReportDocument
{
    private static readonly Color Primary = Color.FromHex("#2E5E4E");
    private static readonly Color Muted = Color.FromHex("#707070");

    public static PdfDocument Create(Report report, Images.Image figure)
    {
        var doc = new PdfDocument
        {
            Info =
            {
                Title = report.Title,
                Author = report.Author,
                Creator = "BlitzPdf.Samples",
                CreationDate = new DateTimeOffset(report.Date, TimeSpan.Zero),
                ModifiedDate = new DateTimeOffset(report.Date, TimeSpan.Zero),
            },
        };
        doc.TextStyle = doc.TextStyle.WithSize(10.5).WithColor("#1E1E1E");

        doc.AddPage(InvoiceDocument.A4, 50, page =>
        {
            page.Header.PaddingBottom(14).Column(c =>
            {
                c.Item().AlignRight().Text(report.Title, s => s.WithSize(8).WithColor(Muted));
                c.Item().PaddingTop(3).LineHorizontal(0.5, Muted);
            });

            page.Content.Column(col =>
            {
                col.Spacing = 8;
                col.Item().Text(report.Title, s => s.WithSize(24).Bold().WithColor(Primary));
                col.Item().Text(report.Subtitle, s => s.WithSize(13).WithColor(Muted));
                col.Item().PaddingBottom(10).Text($"{report.Author} · {SampleData.Format(report.Date)}", s => s.WithSize(9).WithColor(Muted));

                var figureIndex = 0;
                foreach (var section in report.Sections)
                {
                    col.Item().PaddingTop(10).Bookmark(section.Title).Text(section.Title, s => s.WithSize(16).SemiBold().WithColor(Primary));
                    foreach (var sub in section.Subsections)
                    {
                        col.Item().PaddingTop(4).Bookmark(sub.Title, level: 1).Text(sub.Title, s => s.WithSize(12).Bold());
                        foreach (var p in sub.Paragraphs)
                            col.Item().Text(p.Text, alignment: TextAlignment.Justify);
                        foreach (var bullet in sub.Bullets)
                        {
                            col.Item().PaddingLeft(10).Row(r =>
                            {
                                r.Constant(12).Text("•", s => s.WithColor(Primary));
                                r.Relative().Text(bullet);
                            });
                        }
                    }

                    figureIndex++;
                    var caption = $"Figure {figureIndex}: {section.Title}";
                    col.Item().Row(r =>
                    {
                        r.Relative().Empty();
                        r.Constant(180).Column(c =>
                        {
                            c.Item().Image(figure);
                            c.Item().PaddingTop(4).AlignCenter().Text(caption, s => s.WithSize(8).Italicized().WithColor(Muted));
                        });
                        r.Relative().Empty();
                    });
                }
            });

            page.Footer.AlignCenter().Text(t =>
            {
                t.Style(s => s.WithSize(8).WithColor(Muted));
                t.PageNumber();
                t.Span(" / ");
                t.TotalPages();
            });
        });
        return doc;
    }
}
