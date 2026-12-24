using System.Globalization;

namespace BlitzPdf.Samples;

/// <summary>The "Invoice" scenario written with the BlitzPdf API.</summary>
internal static class InvoiceDocument
{
    private static readonly Color Primary = Color.FromHex("#1F4E79");
    private static readonly Color Light = Color.FromHex("#EEF3F8");
    private static readonly Color Zebra = Color.FromHex("#F7F9FB");
    private static readonly Color Line = Color.FromHex("#D5DEE8");
    private static readonly Color Muted = Color.FromHex("#6B7785");

    /// <summary>A4 rounded to whole points (595 × 842).</summary>
    public static readonly PageSize A4 = new(595, 842);

    public static PdfDocument Create(Invoice invoice, Images.Image logo)
    {
        var doc = new PdfDocument
        {
            Info =
            {
                Title = $"Invoice {invoice.Number}",
                Creator = "BlitzPdf.Samples",
                CreationDate = new DateTimeOffset(SampleData.FixedDate, TimeSpan.Zero),
                ModifiedDate = new DateTimeOffset(SampleData.FixedDate, TimeSpan.Zero),
            },
        };
        doc.TextStyle = doc.TextStyle.WithSize(9.5).WithColor("#222222");

        doc.AddPage(A4, 40, page =>
        {
            page.Header.PaddingBottom(18).Row(row =>
            {
                row.Constant(48).Image(logo);
                row.Constant(12).Empty();
                row.Relative().Column(c =>
                {
                    c.Item().Text(invoice.Seller.Name, s => s.WithSize(14).Bold().WithColor(Primary));
                    c.Item().Text(string.Join(", ", invoice.Seller.AddressLines), s => s.WithSize(8).WithColor(Muted));
                    c.Item().Text($"ID: {invoice.Seller.TaxId}", s => s.WithSize(8).WithColor(Muted));
                });
                row.Constant(170).AlignRight().Column(c =>
                {
                    c.Item().AlignRight().Text("INVOICE", s => s.WithSize(20).Bold().WithColor(Primary));
                    c.Item().AlignRight().Text($"No.: {invoice.Number}", s => s.SemiBold());
                    c.Item().AlignRight().Text($"Date: {SampleData.Format(invoice.IssueDate)}", s => s.WithColor(Muted));
                    c.Item().AlignRight().Text($"Due: {SampleData.Format(invoice.DueDate)}", s => s.WithColor(Muted));
                });
            });

            page.Content.Column(col =>
            {
                col.Spacing = 16;
                col.Item().Row(row =>
                {
                    row.Spacing = 20;
                    row.Relative().Component(new AddressBlock("SELLER", invoice.Seller));
                    row.Relative().Component(new AddressBlock("BUYER", invoice.Buyer));
                });
                Items(col.Item(), invoice);
                col.Item().Row(row =>
                {
                    row.Relative().Empty();
                    Totals(row.Constant(220), invoice);
                });
                col.Item().Background(Light).Padding(10).Text(invoice.Note, s => s.WithSize(8.5).WithColor(Muted));
            });

            page.Footer.BorderTop(0.5, Line).PaddingTop(6).Row(row =>
            {
                row.Relative().Text("Thank you for your business!", s => s.WithSize(8).WithColor(Muted));
                row.Relative().AlignRight().Text(t =>
                {
                    t.Style(s => s.WithSize(8).WithColor(Muted));
                    t.Span("Page ");
                    t.PageNumber();
                    t.Span(" / ");
                    t.TotalPages();
                });
            });
        });
        return doc;
    }

    /// <summary>Address block as a component (a reusable part of the document).</summary>
    private sealed class AddressBlock(string title, Party party) : IComponent
    {
        public void Compose(Box box) => box.Background(Light).Padding(10).Column(c =>
        {
            c.Spacing = 2;
            c.Item().Text(title, s => s.WithSize(7.5).SemiBold().WithColor(Muted).WithLetterSpacing(0.08));
            c.Item().Text(party.Name, s => s.WithSize(10.5).SemiBold());
            foreach (var line in party.AddressLines)
                c.Item().Text(line);
            c.Item().Text($"Tax ID: {party.TaxId}", s => s.WithColor(Muted));
        });
    }

    private static void Items(Box box, Invoice invoice) => box.Table(table =>
    {
        table.Columns("24", "5*", "1.2*", "*", "1.5*", "1.5*");
        foreach (var (title, right) in new[] { ("#", false), ("Description", false), ("Qty", true), ("Unit", false), ("Price", true), ("Amount", true) })
        {
            var cell = table.HeaderCell().Background(Primary).Padding(6, 4);
            if (right)
                cell.AlignRight();
            cell.Text(title, s => s.WithColor(Color.White).SemiBold());
        }

        var i = 0;
        foreach (var item in invoice.Items)
        {
            i++;
            var background = i % 2 == 0 ? Zebra : Color.White;
            Cell().Text(i.ToString(CultureInfo.InvariantCulture), s => s.WithColor(Muted));
            Cell().Text(item.Description);
            Cell().AlignRight().Text(item.Quantity.ToString("0.##", CultureInfo.InvariantCulture));
            Cell().Text(item.Unit, s => s.WithColor(Muted));
            Cell().AlignRight().Text(SampleData.Format(item.UnitPrice));
            Cell().AlignRight().Text(SampleData.Format(item.Total), s => s.SemiBold());

            Box Cell() => table.Cell().Background(background).BorderBottom(0.5, Line).Padding(5, 4);
        }
    });

    private static void Totals(Box box, Invoice invoice) => box.Column(c =>
    {
        Line(c, "Subtotal", SampleData.Format(invoice.Subtotal));
        Line(c, $"VAT {(invoice.VatRate * 100).ToString("0", CultureInfo.InvariantCulture)}%", SampleData.Format(invoice.Vat));
        c.Item().MarginTop(4).BorderTop(1, Primary).PaddingTop(4).Row(r =>
        {
            r.Relative().Text("TOTAL (KM)", s => s.Bold().WithColor(Primary).WithSize(11));
            r.Auto().Text(SampleData.Format(invoice.Total), s => s.Bold().WithColor(Primary).WithSize(11));
        });

        static void Line(ColumnBuilder c, string label, string value) => c.Item().PaddingVertical(2).Row(r =>
        {
            r.Relative().Text(label, s => s.WithColor(Muted));
            r.Auto().Text(value);
        });
    });
}
