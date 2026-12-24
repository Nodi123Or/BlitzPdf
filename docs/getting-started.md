# Getting started

This tutorial creates an invoice with a logo, addresses, a table, totals and page numbers. It takes about ten minutes
and shows the parts of BlitzPdf that you will use in almost every document.

- [1. Create a project](#1-create-a-project)
- [2. The first PDF](#2-the-first-pdf)
- [3. Data](#3-data)
- [4. Header and footer](#4-header-and-footer)
- [5. The complete invoice](#5-the-complete-invoice)
- [What to read next](#what-to-read-next)

## 1. Create a project

<!-- snippet kind=none -->
```text
dotnet new console -n InvoiceDemo
cd InvoiceDemo
dotnet add package BlitzPdf --prerelease
```

There is nothing else to install or configure. A font (Lato) is part of the package.

## 2. The first PDF

Replace `Program.cs` with this and run `dotnet run`:

<!-- snippet kind=program image=first-pdf.png crop=content scale=1.3 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A5, 30, page =>
{
    page.Content.Column(column =>
    {
        column.Spacing = 6;
        column.Item().Text("Invoice", s => s.WithSize(24).Bold());
        column.Item().Text("Thank you for your order.");
    });
});
document.Save("invoice.pdf");
```

![A title and a line of text](images/first-pdf.png)

Three things happen here, and they are the core of the library:

1. `AddPage` adds a **section**: a page size, margins, and a `Header`, `Content` and `Footer`. The content may be
   longer than one page. BlitzPdf adds pages as needed.
2. `page.Content` is a **box**. A box holds exactly one thing: a text, an image, a column, a row, a table...
3. To put several things into a box, give it a **column** (one below the other) or a **row** (side by side). Each
   `Item()` is a new box, so everything can be nested.

Sizes are in points: 72 points are one inch, and an A4 page is 595 × 842 points.

Most code needs only `using BlitzPdf;`. Images are in `BlitzPdf.Images`, `TextAlignment` in `BlitzPdf.Text`, chart
options in `BlitzPdf.Charts`, fonts in `BlitzPdf.Fonts` and data readers in `BlitzPdf.Data`. The short examples in this
documentation leave out these lines.

## 3. Data

BlitzPdf does not need special model classes. Use the types that you already have:

<!-- snippet kind=none -->
```csharp
record Line(string Description, int Quantity, decimal Price)
{
    public decimal Total => Quantity * Price;
}

record Invoice(string Number, DateOnly Date, string Customer, string Address, List<Line> Lines);
```

## 4. Header and footer

The header and the footer are repeated on every page. Styling methods such as `PaddingBottom` return the same box, so
they can be chained, and the chain ends with the content:

<!-- snippet kind=program image=header-footer.png scale=1.5 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A5.Landscape(), 30, page =>
{
    page.Header.PaddingBottom(8).BorderBottom(1, Color.FromHex("#1F4E79")).Row(row =>
    {
        row.Relative().Text("Northwind Supplies Ltd.", s => s.Bold());
        row.Auto().Text("Invoice 2026-0042");
    });

    page.Content.PaddingTop(12).Text("The content goes here.");

    page.Footer.AlignRight().Text(text =>
    {
        text.Style(s => s.WithSize(9).WithColor("#6B7785"));
        text.Span("Page ");
        text.PageNumber();
        text.Span(" of ");
        text.TotalPages();
    });
});
```

![A page with a header and a footer](images/header-footer.png)

`Relative()` takes the free width of the row and `Auto()` the width of its content, so the second text sits at the
right edge.

## 5. The complete invoice

A document is easiest to maintain as a class with a `Create` method, and with small methods for its parts:

<!-- snippet kind=program image=invoice.png crop=content scale=1.6 -->
```csharp
using System.Globalization;
using BlitzPdf;
using BlitzPdf.Images;

var invoice = new Invoice("2026-0042", new DateOnly(2026, 3, 14), "Contoso Design Studio", "221 Market Avenue\nLeeds LS1 6AB",
[
    new("Ergonomic office chair", 4, 189.00m),
    new("Standing desk, 160 × 80 cm", 2, 459.90m),
    new("Monitor arm, dual", 4, 74.50m),
    new("Desk lamp, LED", 4, 39.99m),
    new("Installation and assembly", 1, 120.00m),
]);

var document = InvoiceDocument.Create(invoice, Image.FromFile("logo.png"));
document.Save("invoice.pdf");

record Line(string Description, int Quantity, decimal Price)
{
    public decimal Total => Quantity * Price;
}

record Invoice(string Number, DateOnly Date, string Customer, string Address, List<Line> Lines);

static class InvoiceDocument
{
    static readonly Color Primary = Color.FromHex("#1F4E79");
    static readonly Color LineColor = Color.FromHex("#D0D7DE");
    static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-GB");

    public static PdfDocument Create(Invoice invoice, Image logo)
    {
        var document = new PdfDocument { Info = { Title = $"Invoice {invoice.Number}", Author = "Northwind Supplies Ltd." } };
        document.TextStyle = document.TextStyle.WithSize(10);

        document.AddPage(PageSize.A4, 45, page =>
        {
            Header(page.Header, invoice, logo);
            page.Content.PaddingVertical(20).Column(column =>
            {
                column.Spacing = 18;
                Addresses(column.Item(), invoice);
                Lines(column.Item(), invoice);
                Totals(column.Item(), invoice);
            });
            page.Footer.AlignCenter().Text(text =>
            {
                text.Style(s => s.WithSize(8).WithColor("#6B7785"));
                text.Span("Page ");
                text.PageNumber();
                text.Span(" of ");
                text.TotalPages();
            });
        });
        return document;
    }

    static void Header(Box box, Invoice invoice, Image logo) => box.Row(row =>
    {
        row.Spacing = 12;
        row.Constant(48).Image(logo);
        row.Relative().AlignMiddle().Text("Northwind Supplies Ltd.", s => s.WithSize(14).SemiBold());
        row.Auto().Column(column =>
        {
            column.Item().AlignRight().Text("INVOICE", s => s.WithSize(20).Bold().WithColor(Primary));
            column.Item().AlignRight().Text($"No. {invoice.Number}");
            column.Item().AlignRight().Text(invoice.Date.ToString("d MMMM yyyy", Culture));
        });
    });

    static void Addresses(Box box, Invoice invoice) => box.Row(row =>
    {
        row.Spacing = 12;
        Address(row.Relative(), "FROM", "Northwind Supplies Ltd.", "14 Harbour Street\nBristol BS1 4QA");
        Address(row.Relative(), "BILL TO", invoice.Customer, invoice.Address);
    });

    static void Address(Box box, string title, string name, string lines) =>
        box.Background("#EEF3F8").Padding(10).Column(column =>
        {
            column.Spacing = 2;
            column.Item().Text(title, s => s.WithSize(8).SemiBold().WithColor("#6B7785"));
            column.Item().Text(name, s => s.Bold());
            column.Item().Text(lines);
        });

    static void Lines(Box box, Invoice invoice) => box.Table(table =>
    {
        table.Columns("*", "45", "80", "80");

        Header().Text("Description");
        Header().AlignRight().Text("Qty");
        Header().AlignRight().Text("Price");
        Header().AlignRight().Text("Total");

        foreach (var line in invoice.Lines)
        {
            Cell().Text(line.Description);
            Cell().AlignRight().Text(line.Quantity.ToString(Culture));
            Cell().AlignRight().Text(line.Price.ToString("N2", Culture));
            Cell().AlignRight().Text(line.Total.ToString("N2", Culture));
        }

        Box Header() => table.HeaderCell().Background(Primary).Padding(6).TextStyle(s => s.WithColor(Color.White).SemiBold());
        Box Cell() => table.Cell().BorderBottom(0.5, LineColor).Padding(6);
    });

    static void Totals(Box box, Invoice invoice)
    {
        var net = invoice.Lines.Sum(l => l.Total);
        var vat = Math.Round(net * 0.2m, 2);
        box.KeepTogether().Row(row =>
        {
            row.Relative().Empty();
            row.Constant(200).Column(column =>
            {
                column.Spacing = 4;
                Amount(column.Item(), "Net", net);
                Amount(column.Item(), "VAT 20 %", vat);
                Amount(column.Item().BorderTop(1, Primary).PaddingTop(4).TextStyle(s => s.WithSize(13).Bold()), "Total", net + vat);
            });
        });
    }

    static void Amount(Box box, string label, decimal value) => box.Row(row =>
    {
        row.Relative().Text(label);
        row.Auto().Text("£" + value.ToString("N2", Culture));
    });
}
```

![The complete invoice](images/invoice.png)

A few details are worth a closer look:

- **`Header()` and `Cell()` are local functions** that return a styled cell. This is the usual way to give all cells
  the same look and still be able to change each one.
- **The totals are a row** with an empty relative item, which pushes the block of 200 points to the right edge.
  `KeepTogether()` moves the whole block to the next page when only a part of it fits at the end of a page.
- **The culture is explicit.** Numbers and dates are formatted by your code, so pass the culture you want and do not
  depend on the settings of the server.
- **A long invoice needs no extra code.** With 200 lines the table continues on the next pages, with its header.

## What to read next

- [Layout](layout.md) explains boxes, sizes and page flow in full. If you read only one page, read this one.
- [Recipes](recipes.md) has short solutions for watermarks, cover pages, totals, signatures and more.
- [Integration](integration.md) shows how to return a PDF from ASP.NET Core.
- [Templates](templates.md) moves the layout from C# into an XML file.
