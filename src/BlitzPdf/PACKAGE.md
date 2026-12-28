# BlitzPdf

Fast PDF generation for .NET, written entirely in C#. Describe documents with a fluent API or XML templates. No native
libraries, no browser, no NuGet dependencies.

- Text with kerning, justification, OpenType features, right-to-left and complex scripts, and your own fonts (Lato is
  included)
- Columns, rows and tables that flow over pages, with repeated headers and footers; multi-column text
- Rounded corners, gradients, shadows, rotation, scaling and layers
- Charts and sparklines, JPEG, PNG, WebP, BMP and SVG images, QR codes, Code 128 and EAN-13 barcodes
- Links, bookmarks, page numbers, watermarks
- Export of pages as PNG, JPEG, WebP or SVG
- Existing PDF files: merge, select pages, overlay, encrypt, decrypt, attach files; experimental: fill in forms, digital
  signatures
- A live preview in the browser while you write a document
- XML templates with data from objects, JSON, Excel, CSV or a database
- The same output on Windows, Linux and macOS, in containers and with Native AOT

## Quick start

```csharp
using BlitzPdf;

var document = new PdfDocument();

document.AddPage(PageSize.A4, 40, page =>
{
    page.Header.Text("Hello, BlitzPdf!", s => s.WithSize(20).Bold());

    page.Content.PaddingVertical(12).Column(column =>
    {
        column.Spacing = 8;
        column.Item().Text("A box holds one content. A column combines several.");
        column.Item().Table(table =>
        {
            table.Columns("*", "80");
            table.CellStyle = cell => cell.BorderBottom(0.5).Padding(5);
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

document.Save("hello.pdf");
```

In ASP.NET Core:

```csharp
app.MapGet("/hello.pdf", () => Results.File(document.ToArray(), "application/pdf"));
```

## Documentation in the package

| File | |
|---|---|
| `docs/getting-started.md` | A tutorial that builds a complete invoice. The other guides are next to it. |
| `CHANGELOG.md` | The changes of every version, with the changes in behaviour. |
| `docs/ai-reference.md` | The whole library in one file: rules, API and examples. Give it to your coding assistant. |
| `docs/api.md` | Every public type and member. |
| `schemas/blitzpdf.xsd` | Schema of the XML templates, for autocomplete in editors. |

You find them in the folder of the package, for example `~/.nuget/packages/blitzpdf/<version>/docs`.

## Requirements and license

.NET 8, 9, 10 or 11. MIT license; the built-in Lato font is under the SIL Open Font License 1.1.
