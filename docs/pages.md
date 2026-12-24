# Pages and documents

- [Sections](#sections)
- [Page size and margins](#page-size-and-margins)
- [Header and footer](#header-and-footer)
- [Page numbers](#page-numbers)
- [Backgrounds and watermarks](#backgrounds-and-watermarks)
- [Metadata](#metadata)
- [Saving](#saving)
- [Settings](#settings)

## Sections

Every call of `AddPage` adds a section with its own size, margins, header, content and footer. A section starts on a
new page and uses as many pages as its content needs. Most documents have one; use more when the layout changes:

<!-- snippet kind=program image=sections.png pages=2 scale=0.8 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();

document.AddPage(page =>
{
    page.Background = Color.FromHex("#1F4E79");
    page.Content.AlignCenter().AlignMiddle().Text("Annual report", s => s.WithSize(36).Bold().WithColor(Color.White));
});

document.AddPage(PageSize.A4.Landscape(), 40, page =>
{
    page.Header.Text("Results", s => s.WithSize(20).Bold());
    page.Content.PaddingTop(10).Text("This section is in landscape format.");
});
```

![A cover page and a landscape page](images/sections.png)

`AddPage(size, margin, compose)` is short for setting `page.Size` and `page.Margin` in the function.

## Page size and margins

The default is A4 portrait with margins of 28 points.

| Size | Points |
|---|---|
| `PageSize.A3`, `A4`, `A5`, `A6` | 842 × 1191, 595 × 842, 420 × 595, 298 × 420 (rounded) |
| `PageSize.Letter`, `PageSize.Legal` | 612 × 792, 612 × 1008 |
| `PageSize.FromMillimeters(100, 150)` | Any size in millimeters. |
| `new PageSize(300, 500)` | Any size in points. |

`Landscape()` and `Portrait()` turn a size. A margin is a number for all sides, `Margins.Symmetric(vertical,
horizontal)` or `new Margins(top, right, bottom, left)`.

## Header and footer

`page.Header` and `page.Footer` are boxes like any other. They are drawn on every page of the section with their
natural height, and the content gets the space between them. They are never split, so keep them small. The space
between the header and the content is a padding: `page.Header.PaddingBottom(10)`.

A different header on the first page is a different section, or a [backdrop](#backgrounds-and-watermarks) that looks at
`info.IsFirst`.

## Page numbers

Page numbers are parts of a [rich text](text-and-fonts.md#rich-text), and work in the header, footer and content:

<!-- snippet kind=fragment image=page-numbers.png -->
```csharp
container.AlignRight().Text(text =>
{
    text.Span("Page ");
    text.PageNumber(s => s.Bold());
    text.Span(" of ");
    text.TotalPages(s => s.Bold());
});
```

![Page 1 of 1](images/page-numbers.png)

Numbers count all pages of the document. With `page.RestartPageNumbers = true`, a section starts at 1 again and the
total covers the pages up to the next section that restarts.

## Backgrounds and watermarks

`page.Background` colors the whole page. `page.Backdrop` draws layers over the whole page, below the header, content
and footer. It runs once per page and knows which page it draws:

<!-- snippet kind=program image=backdrop.png pages=2 scale=1 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A5, 40, page =>
{
    page.Backdrop = (layers, info) =>
    {
        layers.Layer().AlignCenter().AlignMiddle().Text("DRAFT", s => s.WithSize(90).Bold().WithColor("#EEF1F4"));
        if (info.IsFirst)
            layers.Layer().Height(12).Background("#1F4E79").Empty();
    };
    page.Content.Column(column =>
    {
        column.Item().Text("The first page has a colored bar at the top.");
        column.Item().PageBreak();
        column.Item().Text("The watermark is on every page.");
    });
});
```

![Two pages with a watermark](images/backdrop.png)

A layer is a box as large as the page. For letterhead, use a full-page image:
`layers.Layer().Image(paper, ImageFit.Stretch)`. The image is stored once in the file, however many pages show it.

## Metadata

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.Info.Title = "Invoice 2026-0042";
document.Info.Author = "Northwind Supplies Ltd.";
document.Info.Subject = "Office furniture";
document.Info.Keywords = "invoice, 2026";
document.Info.CreationDate = new DateTimeOffset(2026, 3, 14, 10, 30, 0, TimeSpan.Zero);
document.AddPage(page => page.Content.Text("See the document properties."));
```

Dates are optional. Without them, or with fixed ones, the same document always has the same bytes.

## Saving

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(page => page.Content.Text("Three ways to save"));

document.Save("report.pdf");               // a file; an existing one is overwritten
byte[] bytes = document.ToArray();         // memory
using var stream = new MemoryStream();
document.WriteTo(stream);                  // any stream; it stays open
```

The work happens in these methods. Until then, a document is only a description, and errors in the layout (a
`LayoutException`) appear here. The same document can be saved more than once. For web applications, see
[Integration](integration.md#aspnet-core).

## Settings

| Property of `PdfDocument` | Default | |
|---|---|---|
| `TextStyle` | Lato 12 pt, black | The style that all text starts with. `page.TextStyle` changes it for a section. |
| `Fonts` | `FontLibrary.Default` | The fonts that can be used; see [fonts](text-and-fonts.md#your-own-fonts). |
| `Compression` | `Fastest` | `Optimal` and `SmallestSize` give slightly smaller files and take longer. `NoCompression` is for looking into the file. |
| `ObjectStreams` | `true` | Packs small objects together (PDF 1.5). Set it to `false` only for very old software. |
