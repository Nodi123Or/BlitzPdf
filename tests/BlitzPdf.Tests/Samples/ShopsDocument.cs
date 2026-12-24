using System.Globalization;
using BlitzPdf.Text;

namespace BlitzPdf.Samples;

/// <summary>Input for the Shops document (independent of the source: Excel, JSON...).</summary>
internal sealed record SampleShop(string Name, string Website, string Category, string Products, string Note);

/// <summary>
/// A table of shops grouped by category, written with the public BlitzPdf API. The template samples/shops
/// describes the same document.
/// </summary>
internal static class ShopsDocument
{
    private static readonly Color Primary = Color.FromHex("#9C2A5C");
    private static readonly Color PrimaryLight = Color.FromHex("#F7E6EE");
    private static readonly Color Zebra = Color.FromHex("#FAF7F8");
    private static readonly Color BorderColor = Color.FromHex("#E4D5DC");
    private static readonly Color Muted = Color.FromHex("#757575");       // Grey.Darken1
    private static readonly Color NoteColor = Color.FromHex("#616161");   // Grey.Darken2
    private static readonly Color Link = Color.FromHex("#1976D2");        // Blue.Darken2

    /// <summary>A4 landscape rounded to whole points.</summary>
    public static readonly PageSize PageSize = new(842, 595);

    public static PdfDocument Create(IReadOnlyList<SampleShop> shops, string sourceFileName, DateTime generatedAt, string generator = "BlitzPdf")
    {
        var groups = shops.GroupBy(s => s.Category).ToList();
        // Fixed sample dates have no kind and are written as UTC; DateTime.Now keeps its local offset.
        var timestamp = generatedAt.Kind == DateTimeKind.Unspecified ? new DateTimeOffset(generatedAt, TimeSpan.Zero) : new DateTimeOffset(generatedAt);
        var doc = new PdfDocument
        {
            Info =
            {
                Title = "Shop directory",
                Subject = $"Generated from {sourceFileName}",
                Creator = "BlitzPdf.Samples",
                CreationDate = timestamp,
                ModifiedDate = timestamp,
            },
        };
        doc.TextStyle = doc.TextStyle.WithSize(9).WithColor("#212121");

        doc.AddPage(PageSize, 28, page =>
        {
            page.Header.PaddingBottom(10).Column(col =>
            {
                col.Item().Row(row =>
                {
                    row.Relative().Column(c =>
                    {
                        c.Item().Text("Shop directory", s => s.WithSize(20).Bold().WithColor(Primary));
                        c.Item().Text($"Source: {sourceFileName}", s => s.WithSize(8).WithColor(Muted));
                    });
                    row.Constant(170).AlignRight().AlignMiddle().Column(c =>
                    {
                        c.Item().AlignRight().Text(t =>
                        {
                            t.Span(shops.Count.ToString(CultureInfo.InvariantCulture), s => s.WithSize(16).Bold().WithColor(Primary));
                            t.Span(" shops", s => s.WithColor(Muted));
                        });
                        c.Item().AlignRight().Text($"{groups.Count} categories", s => s.WithColor(Muted));
                    });
                });
                col.Item().PaddingTop(6).LineHorizontal(1.5, Primary);
            });

            page.Content.Column(col =>
            {
                col.Spacing = 12;
                CategorySummary(col.Item(), groups);
                ShopsTable(col.Item(), groups);
            });

            page.Footer.Row(row =>
            {
                row.Relative().Text($"Generated {generatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} · {generator}",
                    s => s.WithSize(7.5).WithColor(Muted));
                row.Relative().AlignRight().Text(t =>
                {
                    t.Style(s => s.WithSize(7.5).WithColor(Muted));
                    t.Span("Page ");
                    t.PageNumber();
                    t.Span(" / ");
                    t.TotalPages();
                });
            });
        });
        return doc;
    }

    /// <summary>
    /// Excel → models with <see cref="Data.XlsxReader"/> and <see cref="Data.DataItem"/>.
    /// </summary>
    public static List<SampleShop> LoadXlsx(string path) =>
        [.. Data.DataItem.From(Data.XlsxReader.Read(path, new Data.XlsxOptions { Trim = true })
                .Rename(("Shop", "Name"), ("Web page", "Website"), ("What they sell", "Products"), ("Remark", "Note"))
                .Where(r => r["Name"] is not null))
            .Items
            .Select(r => new SampleShop(r["Name"].ToString(), r["Website"].ToString(), r["Category"].ToString(),
                r["Products"].ToString(), r["Note"].ToString()))];

    public static void Generate(Stream output, IReadOnlyList<SampleShop> shops, string sourceFileName, DateTime generatedAt,
        string generator = "BlitzPdf", List<TextTrace>? trace = null) =>
        Create(shops, sourceFileName, generatedAt, generator).WriteTo(output, trace);

    private static void CategorySummary(Box box, List<IGrouping<string, SampleShop>> groups) => box.Column(col =>
    {
        col.Item().PaddingBottom(4).Text("Overview by category", s => s.WithSize(11).SemiBold());
        col.Item().Table(table =>
        {
            table.Columns("*", "*", "*", "*");
            foreach (var group in groups)
            {
                table.Cell().Margin(2).Background(PrimaryLight).Padding(4, 6).Row(r =>
                {
                    r.Relative().Text(group.Key, s => s.WithSize(8.5));
                    r.Auto().Text(group.Count().ToString(CultureInfo.InvariantCulture), s => s.WithSize(8.5).Bold().WithColor(Primary));
                });
            }
        });
    });

    private static void ShopsTable(Box box, List<IGrouping<string, SampleShop>> groups) => box.Table(table =>
    {
        table.Columns("24", "2.2*", "2.4*", "4*", "3*");
        table.HeaderCellStyle = cell => cell.Background(Primary).Padding(5, 4).TextStyle(s => s.WithColor(Color.White).SemiBold());
        table.Header("#", "Shop", "Website", "Products", "Note");

        var index = 0;
        foreach (var group in groups)
        {
            // Category name row spanning the full table width.
            table.Cell(columnSpan: 5).MarginTop(6).BorderBottom(1, Primary).Padding(3, 4).Text(t =>
            {
                t.Span(group.Key, s => s.Bold().WithColor(Primary).WithSize(10));
                t.Span($"  ({group.Count()})", s => s.WithColor(Muted));
            });

            var zebra = false;
            foreach (var shop in group)
            {
                index++;
                var background = zebra ? Zebra : Color.White;
                zebra = !zebra;

                Cell().AlignRight().Text(index.ToString(CultureInfo.InvariantCulture), s => s.WithColor(Muted));
                Cell().Text(shop.Name, s => s.SemiBold());
                Cell().Link(ToUrl(shop.Website)).Text(shop.Website, s => s.WithColor(Link).Underlined());
                Cell().Text(shop.Products);
                Cell().Text(shop.Note, s => s.Italicized().WithColor(NoteColor));

                Box Cell() => table.Cell().Background(background).BorderBottom(0.5, BorderColor).Padding(4);
            }
        }
    });

    private static string ToUrl(string website) =>
        website.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? website : "https://" + website;
}
