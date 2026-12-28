# BlitzPdf

**Fast PDF generation for .NET, written entirely in C#.** Describe a document with a fluent API or an XML template,
fill it with data from any source, and get a PDF in under a millisecond per page. No native libraries, no browser, no
NuGet dependencies.

![An invoice generated with BlitzPdf](docs/images/invoice.png)

## Why BlitzPdf

- **Fast.** A page takes about 0.3 ms. A report with 1,000 pages is ready in about 0.2 seconds, or 0.3 seconds with a chart
  and a photo on every page ([measurements](#performance)).
- **Easy to reason about.** Everything is a box with padding, borders and one piece of content. Columns, rows and
  tables flow over pages on their own, and headers repeat.
- **Complete.** Rich text, right-to-left and complex scripts, OpenType features, tables, multi-column text, charts,
  sparklines, JPEG, PNG, WebP, BMP and SVG images, QR codes, barcodes, links, bookmarks, page numbers, gradients,
  rounded corners, shadows and transformations are part of the package.
- **More than new documents.** Export pages as PNG, JPEG, WebP or SVG. Merge, split, overlay, encrypt and decrypt
  existing PDF files, and add attachments to them. Watch a document in the browser while you write it.
- **Standards built in.** Tagged PDF, PDF/UA-1, PDF/A-2 and PDF/A-3, attachments and Factur-X / ZUGFeRD invoices
  ([Standards and accessibility](docs/standards.md)).
- **Deterministic.** The same input gives the same bytes on Windows, Linux and macOS, so you can test your PDFs.
- **Runs anywhere .NET runs.** Containers without fonts, ARM, serverless, trimming and Native AOT.
- **Two ways to write a document.** C# for developers, XML templates for layouts that change without a deployment.
- **Made for coding assistants, too.** A [single-file reference](docs/ai-reference.md) teaches an AI assistant the
  whole library, and every example in the documentation is compiled and run by the tests.
- **MIT licensed.**

## Install

<!-- snippet kind=none -->
```text
dotnet add package BlitzPdf --prerelease
```

BlitzPdf needs .NET 8, 9, 10 or 11.

## Quick start

<!-- snippet kind=program image=quick-start.png crop=content scale=1.5 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();

document.AddPage(PageSize.A5.Landscape(), 30, page =>
{
    page.Header.Text("Hello, BlitzPdf!", s => s.WithSize(20).Bold().WithColor("#1F4E79"));

    page.Content.PaddingVertical(12).Column(column =>
    {
        column.Spacing = 8;
        column.Item().Text("A document is made of boxes. This column holds a text and a table.");
        column.Item().Table(table =>
        {
            table.Columns("*", "80");
            table.HeaderCellStyle = cell => cell.Background("#1F4E79").Padding(5).TextStyle(s => s.WithColor(Color.White).Bold());
            table.CellStyle = cell => cell.BorderBottom(0.5, Color.FromHex("#D0D7DE")).Padding(5);
            table.Header("Product", "Price");
            table.Row("Notebook", "4.90");
            table.Row("Fountain pen", "24.00");
        });
    });

    page.Footer.AlignCenter().Text(text =>
    {
        text.Span("Page ");
        text.PageNumber();
        text.Span(" of ");
        text.TotalPages();
    });
});

document.Save("hello.pdf");          // or ToArray(), or WriteTo(stream)
```

![The document of the quick start](docs/images/quick-start.png)

The [getting started tutorial](docs/getting-started.md) builds the invoice from the top of this page step by step.

## What you can build

| | |
|---|---|
| ![Table with nested content](docs/images/table-cells.png) **[Tables](docs/tables.md)** that split over pages and repeat their header | ![Column and line chart](docs/images/chart-combined.png) **[Charts](docs/charts.md)** as sharp vector graphics |
| ![Shipping label with codes](docs/images/label.png) **[Labels and codes](docs/images-and-graphics.md)**: QR, Code 128, EAN-13 | ![Dashboard with charts and a table](docs/images/chart-dashboard.png) **[Dashboards](docs/templates.md)** from an XML template and an Excel file |

## The same idea as a template

<!-- snippet kind=template image=readme-template.png data=order crop=content scale=1.6 -->
```xml
<document title="Order {order.Number}" size="10">
  <page size="A5" margin="30">
    <content spacing="8">
      <text size="18" bold="true" color="#1F4E79">Order {order.Number}</text>
      <table columns="*, 40, 70">
        <thead background="#1F4E79" color="white" padding="5">
          <td>Item</td><td align="right">Qty</td><td align="right">Total</td>
        </thead>
        <foreach item="item" in="order.Items" zebra="white #F2F5F8">
          <tr padding="5">
            <td>{item.Description}</td>
            <td align="right">{item.Quantity}</td>
            <td align="right">{item.Total:N2}</td>
          </tr>
        </foreach>
      </table>
    </content>
  </page>
</document>
```

<!-- snippet kind=none -->
```csharp
var template = PdfTemplate.Load("order.blitzpdf.xml");                 // load once, use from any thread
template.CreateDocument(new { order }).Save("order.pdf");
```

![The rendered template](docs/images/readme-template.png)

## Performance

A report with a heading, a justified paragraph and a 14-row table on every page; the other columns add a chart, a
photo or both to **every page**. The time covers everything from the data to the finished PDF.

| Pages | Text and table | + chart | + photo | + chart and photo |
|---:|---:|---:|---:|---:|
| 1 | 0.26 ms | 0.38 ms | 0.30 ms | 0.37 ms |
| 50 | 8.3 ms | 11 ms | 12 ms | 15 ms |
| 100 | 16 ms | 23 ms | 20 ms | 26 ms |
| 200 | 36 ms | 48 ms | 39 ms | 61 ms |
| 500 | 105 ms | 154 ms | 107 ms | 142 ms |
| 1,000 | 209 ms | 305 ms | 228 ms | 280 ms |

Median of 30 runs on a laptop with an Intel Core i5-1235U, Windows 11 and .NET 10.

How it was measured, memory and file sizes: [Performance](docs/performance.md).

## Documentation

| Start here | |
|---|---|
| [Getting started](docs/getting-started.md) | From an empty project to a finished invoice. |
| [Layout](docs/layout.md) | Boxes, columns, rows, sizes, alignment and how content flows over pages. |
| [Recipes](docs/recipes.md) | Ready-to-copy answers to common tasks. |
| [Live preview](docs/preview.md) | See the document in the browser while you write it. |

| Topics | |
|---|---|
| [Advanced layout](docs/advanced-layout.md) | Transformations, layers, repeated headings, multi-column text, sections, dynamic and lazy content. |
| [Pages and documents](docs/pages.md) | Page sizes, units, headers and footers, page numbers, backgrounds, metadata, merging, output. |
| [Text and fonts](docs/text-and-fonts.md) | Styles, rich text, links, paragraphs, your own fonts, right-to-left and complex scripts, OpenType features. |
| [Tables](docs/tables.md) | Columns, headers and footers, column and row spans, cell styles, long tables. |
| [Images and graphics](docs/images-and-graphics.md) | JPEG, PNG, WebP, BMP, SVG, lines, QR codes and barcodes. |
| [Charts](docs/charts.md) | Column, bar, line, area, pie and scatter charts, and sparklines. |
| [Templates](docs/templates.md) | The XML template language. |
| [Data sources](docs/data.md) | Objects, JSON, Excel, CSV and databases. |
| [Export to images and SVG](docs/export.md) | Pages as PNG, JPEG, WebP or SVG. |
| [Existing PDF files](docs/operations.md) | Merge, select pages, overlay, encrypt, decrypt, attach files, linearize. Experimental: fill in forms, sign. |
| [Standards and accessibility](docs/standards.md) | Tagged PDF, PDF/UA, PDF/A, attachments, Factur-X and ZUGFeRD. |
| [Integration](docs/integration.md) | ASP.NET Core, background jobs, containers, Native AOT, tests. |
| [Performance](docs/performance.md) | Benchmarks and advice for large documents. |
| [Troubleshooting](docs/troubleshooting.md) | Exceptions, common mistakes and limits. |

| Reference | |
|---|---|
| [API reference](docs/api.md) | Every public type and member. |
| [AI reference](docs/ai-reference.md) | The whole library in one file, for coding assistants. |

## Working with a coding assistant

Give your assistant [`docs/ai-reference.md`](docs/ai-reference.md). It is one self-contained file with the rules, the
complete API and tested recipes. The same file is inside the NuGet package. [Using BlitzPdf with AI](docs/ai.md) has a
ready-made text for your `AGENTS.md`, `CLAUDE.md` or Copilot instructions, and prompts that work well.

## What BlitzPdf does not do

It does not convert HTML, create form fields, or change or extract the content of existing pages.
[Existing files](docs/operations.md) can be merged, split, overlaid, encrypted and signed, and their forms can be filled
in; forms and signatures are still experimental. Words are not hyphenated automatically. Arabic, Hebrew and the common Indic scripts are shaped;
[the limits for other scripts](docs/text-and-fonts.md#right-to-left-and-complex-scripts) are listed in the text guide.

## Building the repository

| Folder | Contents |
|---|---|
| [`src/BlitzPdf`](src/BlitzPdf) | The library. |
| [`src/BlitzPdf.SourceGenerator`](src/BlitzPdf.SourceGenerator) | Generates data accessors for `[PdfModel]` types; part of the same package. |
| [`tests/BlitzPdf.Tests`](tests/BlitzPdf.Tests) | Tests, including every example of the documentation. |
| [`benchmarks/BlitzPdf.Benchmarks`](benchmarks/BlitzPdf.Benchmarks) | The benchmarks shown above. |
| [`samples`](samples) | Complete templates: invoice, report, directory, dashboard and shipping label. |
| [`schemas/blitzpdf.xsd`](schemas/blitzpdf.xsd) | Schema of the templates, for autocomplete in editors. |
| [`tools/BlitzPdf.DocsGen`](tools/BlitzPdf.DocsGen) | Generates the pictures and the API reference of the documentation. |

<!-- snippet kind=none -->
```text
dotnet test --project tests/BlitzPdf.Tests -c Release
dotnet run --project tools/BlitzPdf.DocsGen
dotnet run -c Release --project benchmarks/BlitzPdf.Benchmarks
dotnet pack src/BlitzPdf -c Release
```

## License

BlitzPdf is available under the [MIT license](LICENSE). The built-in Lato font is under the
[SIL Open Font License 1.1](fonts/OFL.txt).
# BlitzPdf
