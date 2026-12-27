# Pages and documents

- [Sections](#sections)
- [Page size and margins](#page-size-and-margins)
- [Units](#units)
- [Pages that follow their content](#pages-that-follow-their-content)
- [Header and footer](#header-and-footer)
- [Page numbers](#page-numbers)
- [Backgrounds and watermarks](#backgrounds-and-watermarks)
- [Metadata](#metadata)
- [Saving](#saving)
- [Merging documents](#merging-documents)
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

| Size | |
|---|---|
| `PageSize.A0` to `A10` | ISO A: A3 is 842 × 1191 points, A4 595 × 842, A5 420 × 595, A6 298 × 420 (rounded). |
| `PageSize.B0` to `B10`, `C0` to `C10` | ISO B and C (envelopes). |
| `PageSize.Letter`, `Legal`, `Tabloid`, `Ledger`, `Executive`, `Statement`, `Folio` | 612 × 792, 612 × 1008, 792 × 1224, 1224 × 792, 522 × 756, 396 × 612, 612 × 936. |
| `PageSize.ArchA` to `ArchE` | 9 × 12 inches to 36 × 48 inches. |
| `PageSize.EnvelopeDL`, `EnvelopeC5`, `Envelope10`, `Postcard` | 110 × 220 mm, 162 × 229 mm, 4.125 × 9.5 inches, 100 × 148 mm. |
| `PageSize.FromMillimeters(100, 150)`, `FromCentimeters(10, 15)`, `FromInches(4, 6)` | Any size in these units. |
| `new PageSize(300, 500)` | Any size in points. |

`Landscape()` and `Portrait()` turn a size. A margin is a number for all sides, `Margins.Symmetric(vertical,
horizontal)` or `new Margins(top, right, bottom, left)`. The largest side that viewers accept is 14,400 points
(200 inches, `PageSize.MaxDimension`).

## Units

Every length in the API is in points (1/72 inch). Extension methods on numbers convert other units to points:

<!-- snippet kind=fragment -->
```csharp
container.Width(60.Mm()).Padding(0.5.Cm()).Border(1).Text("60 mm wide, with a padding of half a centimeter");
```

| Method | Unit | Points |
|---|---|---:|
| `Mm()` | Millimeters | 2.835 |
| `Cm()` | Centimeters | 28.35 |
| `Inch()` | Inches | 72 |
| `Feet()` | Feet | 864 |
| `Mil()` | Thousandths of an inch | 0.072 |

They work on `int` and `double` values and return a `double`, so they fit everywhere: `page.Margin = 20.Mm();`.

## Pages that follow their content

A receipt or a label from a roll has a fixed width and is as long as its content. `ContinuousSize(width)` makes such a
page:

<!-- snippet kind=program image=continuous-page.png scale=1.4 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.TextStyle = document.TextStyle.WithSize(9);
document.AddPage(page =>
{
    page.ContinuousSize(58.Mm());
    page.Margin = 4.Mm();
    page.Content.Column(column =>
    {
        column.Spacing = 3;
        column.Item().AlignCenter().Text("CORNER CAFÉ", s => s.WithSize(12).Bold());
        column.Item().LineHorizontal(0.5, dash: [2, 2]);
        foreach (var (name, price) in new[] { ("Flat white", 3.40m), ("Croissant", 2.10m), ("Orange juice", 3.90m) })
        {
            column.Item().Row(row =>
            {
                row.Relative().Text(name);
                row.Auto().Text($"{price:N2}");
            });
        }
        column.Item().LineHorizontal(0.5, dash: [2, 2]);
        column.Item().AlignRight().Text("Total 9.40", s => s.Bold());
    });
});
```

![A receipt that is as long as its content](images/continuous-page.png)

A continuous page grows up to 14,400 points; content beyond that continues on another page. The header and footer are
part of the page as usual.

For other limits, set the smallest and the largest size yourself. The page is as large as its content needs, between
the two, and content that does not fit into the largest size continues on the next page:

| Set | The page is |
|---|---|
| `page.MinSize` | between `MinSize` and `Size`. |
| `page.MaxSize` | between `Size` and `MaxSize`. |
| `page.MinSize` and `page.MaxSize` | between `MinSize` and `MaxSize`. |

A `MinSize` that is larger than the maximum throws an `InvalidOperationException` when the document is saved.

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

`PageNumber` and `TotalPages` take a format as their second argument: a function from the number to a text.
`PageNumberFormat` has the common ones:

<!-- snippet kind=fragment image=page-number-formats.png -->
```csharp
container.Text(text =>
{
    text.PageNumber(format: PageNumberFormat.RomanLower);
    text.Span("   ");
    text.PageNumber(format: PageNumberFormat.Roman);
    text.Span("   ");
    text.PageNumber(format: PageNumberFormat.Letters);
    text.Span("   ");
    text.PageNumber(format: PageNumberFormat.Padded(3));
    text.Span("   ");
    text.PageNumber(format: n => $"- {n} -");
});
```

![Page 1 as i, I, A, 001 and - 1 -](images/page-number-formats.png)

| `PageNumberFormat` | Result |
|---|---|
| `Roman`, `RomanLower` | I, II, III, IV and i, ii, iii, iv. Numbers above 3999 are written in digits. |
| `Letters`, `LettersLower` | A, B, ... Z, AA, AB and a, b, ... |
| `Padded(digits)` | Digits with leading zeros: 007. |

The front matter of a book with Roman numbers is a section of its own with `RestartPageNumbers` on the section that
follows it.

A text can also print the pages of a named part of the document: the page where a chapter starts, the page inside the
chapter and the number of pages of the chapter. See
[Sections and links inside the document](advanced-layout.md#sections-and-links-inside-the-document).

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

`page.Foreground` works in the same way, but its layers are drawn **over** the header, content and footer. Use it for
a stamp or a frame that must not be covered. A [transparent color](layout.md#colors) keeps the content readable:

<!-- snippet kind=program image=foreground.png scale=1 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A6, 30, page =>
{
    page.Foreground = (layers, info) => layers.Layer().AlignCenter().AlignMiddle().Nested().Rotate(-20)
        .Text("COPY", s => s.WithSize(70).Bold().WithColor(Colors.Red.Medium.WithAlpha(0.25)));

    page.Content.Background("#EEF3F8").Padding(10)
        .Text(string.Join(" ", Enumerable.Repeat("The stamp is drawn over this text and its background.", 8)));
});
```

![A transparent stamp over the content](images/foreground.png)

For layers over a part of the page, see [Layers](advanced-layout.md#layers-and-drawing-order).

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
document.Info.Language = "en-GB";
document.AddPage(page => page.Content.Text("See the document properties."));
```

Dates are optional. Without them, or with fixed ones, the same document always has the same bytes. `Language` is the
language of the text as a BCP 47 tag (`"en-GB"`, `"de"`); screen readers and search tools use it. `Creator`,
`Producer` and `ModifiedDate` can be set in the same way.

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

While you design a document, `document.SaveAndOpen()` saves it to the temporary folder and opens it in the PDF viewer
of the computer. It returns the path; `SaveAndOpen("draft.pdf")` uses your own. The [live preview](preview.md) shows
the pages in the browser and updates them while you type.

A document can also be saved as pictures or SVG ([Export](export.md)), and a finished PDF can be encrypted, merged
with other files or stamped ([Existing PDF files](operations.md)).

## Merging documents

`PdfDocument.Merge` makes one document from the pages of several, in the given order:

<!-- snippet kind=program image=merge.png pages=2 scale=0.9 -->
```csharp
using BlitzPdf;

var letter = Part("Cover letter");
var invoice = Part("Invoice");

var document = PdfDocument.Merge([letter, invoice], continuousPageNumbers: true);

static PdfDocument Part(string title)
{
    var part = new PdfDocument();
    part.AddPage(PageSize.A6, 30, page =>
    {
        page.Content.Text(title, s => s.WithSize(18).Bold());
        page.Footer.AlignCenter().Text(text =>
        {
            text.Span("Page ");
            text.PageNumber();
            text.Span(" of ");
            text.TotalPages();
        });
    });
    return part;
}
```

![Two merged documents with continuous page numbers](images/merge.png)

- With `continuousPageNumbers: true`, the pages are numbered through the whole result. Without it (the default, also
  for `Merge(a, b, c)`), every part keeps its own numbers and its own total.
- Every part keeps its text style and fonts. The metadata and settings are those of the first document.
- Every part keeps its [sections](advanced-layout.md#sections-and-links-inside-the-document), also when several parts use the same names: a link or a section
  page number leads to the section of its own part. A name that the own part does not have is looked for in the others,
  so a table of contents can link to the parts that follow.
- The parts are not changed and can still be saved on their own.

To merge PDF **files**, see [Existing PDF files](operations.md).

## Settings

| Property of `PdfDocument` | Default | |
|---|---|---|
| `TextStyle` | Lato 12 pt, black | The style that all text starts with. `page.TextStyle` changes it for a section. |
| `Fonts` | `FontLibrary.Default` | The fonts that can be used; see [fonts](text-and-fonts.md#your-own-fonts). |
| `Compression` | `Fastest` | `Optimal` and `SmallestSize` give slightly smaller files and take longer. `NoCompression` is for looking into the file. |
| `ObjectStreams` | `true` | Packs small objects together (PDF 1.5). Set it to `false` only for very old software. |
| `ImageRasterDpi` | 0 (off) | Images that are shown smaller than their pixels allow are stored with this resolution; see [smaller files](images-and-graphics.md#smaller-files-with-large-images). |
| `ImageCompressionQuality` | `Best` (lossless) | How images that are not JPEG files are compressed. |
