using System.Globalization;
using BlitzPdf.Charts;
using BlitzPdf.Images;
using BlitzPdf.Text;

namespace BlitzPdf.Benchmarks;

/// <summary>What every page of the report shows besides its heading, paragraph and table.</summary>
[Flags]
public enum PageContent
{
    TextAndTable = 0,
    Charts = 1,
    Images = 2,
    ChartsAndImages = Charts | Images,
}

/// <summary>
/// The document of the benchmarks: a sales report with one store per page. Every page has a header and footer, a
/// heading, a justified paragraph and a table with 14 rows, and depending on <see cref="PageContent"/> also a chart
/// (two column series and a line over 12 months) and/or a photo. The content of a page always fits on one page, so
/// the number of stores is the number of pages. All text and numbers differ from page to page.
/// </summary>
public static class BenchmarkReport
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly Color Primary = Color.FromHex("#1F4E79");
    private static readonly Color Line = Color.FromHex("#D0D7DE");
    private static readonly Color Zebra = Color.FromHex("#F6F8FA");
    private static readonly Color Muted = Color.FromHex("#6B7785");

    /// <summary>Describes the report. The photos are loaded from their bytes, as an application would for each document.</summary>
    public static PdfDocument Create(IReadOnlyList<Store> stores, PageContent content, IReadOnlyList<byte[]> photoFiles)
    {
        var photos = content.HasFlag(PageContent.Images) ? photoFiles.Select(Image.FromBytes).ToArray() : [];
        var document = new PdfDocument { Info = { Title = "Store report" } };
        document.TextStyle = document.TextStyle.WithSize(9);

        document.AddPage(PageSize.A4, 36, page =>
        {
            page.Header.PaddingBottom(6).BorderBottom(1, Primary).Row(row =>
            {
                row.Relative().Text("Store report 2026", s => s.SemiBold().WithColor(Primary));
                row.Auto().Text("BlitzPdf benchmark", s => s.WithColor(Muted));
            });

            page.Content.PaddingTop(10).Column(column =>
            {
                for (var i = 0; i < stores.Count; i++)
                {
                    if (i > 0)
                        column.Item().PageBreak();
                    StorePage(column, stores[i], content, photos.Length > 0 ? photos[i % photos.Length] : null);
                }
            });

            page.Footer.AlignCenter().Text(text =>
            {
                text.Style(s => s.WithSize(8).WithColor(Muted));
                text.Span("Page ");
                text.PageNumber();
                text.Span(" of ");
                text.TotalPages();
            });
        });
        return document;
    }

    private static void StorePage(ColumnBuilder column, Store store, PageContent content, Image? photo)
    {
        column.Item().Text(store.Name, s => s.WithSize(16).Bold().WithColor(Primary));
        column.Item().PaddingTop(4).Text(store.Summary, alignment: TextAlignment.Justify);

        column.Item().PaddingTop(8).Table(table =>
        {
            table.Columns("24", "3*", "2*", "50", "70", "80");
            foreach (var title in new[] { "#", "Product", "Category" })
                Header().Text(title);
            foreach (var title in new[] { "Qty", "Price", "Total" })
                Header().AlignRight().Text(title);
            for (var i = 0; i < store.Products.Count; i++)
            {
                var product = store.Products[i];
                var background = i % 2 == 0 ? Color.White : Zebra;
                Cell().Text((i + 1).ToString(Culture));
                Cell().Text(product.Name, s => s.SemiBold());
                Cell().Text(product.Category);
                Cell().AlignRight().Text(product.Quantity.ToString(Culture));
                Cell().AlignRight().Text(product.Price.ToString("N2", Culture));
                Cell().AlignRight().Text((product.Quantity * product.Price).ToString("N2", Culture));

                Box Cell() => table.Cell().Background(background).BorderBottom(0.5, Line).Padding(3, 4);
            }

            Box Header() => table.HeaderCell().Background(Primary).Padding(4).TextStyle(s => s.WithColor(Color.White).SemiBold());
        });

        if (content.HasFlag(PageContent.Charts))
        {
            column.Item().PaddingTop(10).Height(170).Chart(chart =>
            {
                chart.Title("Revenue, costs and target").Culture(Culture);
                chart.Column(store.Months, m => m.Name, m => m.Revenue).Name("Revenue");
                chart.Column(store.Months, m => m.Name, m => m.Costs).Name("Costs");
                chart.Line(store.Months, m => m.Name, m => m.Target).Name("Target");
                chart.ValueAxis.Format("N0");
            });
        }

        if (photo is not null)
            column.Item().PaddingTop(10).Height(170).AlignCenter().Image(photo, ImageFit.Area);
    }
}
