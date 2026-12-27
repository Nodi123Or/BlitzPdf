# Standards and accessibility

BlitzPdf can write tagged PDF, PDF/UA-1, PDF/A-2 and PDF/A-3, embed files, and make Factur-X / ZUGFeRD invoices.
All of it is switched on per document. A document that uses none of it is written exactly as before, at the same
speed.

| Need | Setting |
|---|---|
| Screen readers, reflow, text export | `document.Tagged = true` |
| Accessibility standard (PDF/UA-1) | `document.PdfUA = PdfUAConformance.PdfUA1` |
| Long-term archiving (PDF/A) | `document.PdfA = PdfAConformance.PdfA2B` (or another level) |
| A file inside the PDF | `document.AddAttachment(…)` |
| Electronic invoice | `document.AddFacturX(xml, profile)` |

## Tagged PDF

A tagged PDF carries its logical structure: which text is a heading, a paragraph, a list item or a table cell, and
in which order it is read. Describe the structure with the `Semantic…` methods of a box, and switch tagging on with
`Tagged`. The `Semantic…` methods alone do not switch it on; in a document that is not tagged they do nothing.

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument { Tagged = true };
document.Info.Title = "Quarterly report";
document.Info.Language = "en-US";

document.AddPage(page =>
{
    page.Content.Column(column =>
    {
        column.Spacing = 8;
        column.Item().SemanticHeading1().Text("Quarterly report", s => s.WithSize(22).Bold());
        column.Item().Text("Text without a tag of its own is a paragraph.");

        column.Item().SemanticHeading2().Text("Open points", s => s.WithSize(16).SemiBold());
        column.Item().SemanticList().Column(list =>
        {
            foreach (var point in new[] { "Prices for the next year", "The new warehouse" })
            {
                list.Item().SemanticListItem().Row(row =>
                {
                    row.Constant(14).SemanticListLabel().Text("•");
                    row.Relative().SemanticListItemBody().Text(point);
                });
            }
        });

        column.Item().SemanticBlockQuote().PaddingLeft(12).Text("A quotation in a block of its own.");
        column.Item().SemanticLanguage("de-DE").Text("Dieser Absatz ist deutsch.");
    });
});
```

What is tagged without asking:

- text is a paragraph (`P`), unless it sits in a box with a tag that takes text (a heading, a list body, a cell…);
- a table is a `Table` with `THead`, `TBody`, `TFoot`, rows and cells; header cells are `TH`;
- links are `Link` elements;
- the page header, footer, background, foreground and decoration (lines, backgrounds, borders) are artifacts,
  which a screen reader skips;
- an image without alternative text is decoration.

### Semantic methods

| Method | Structure type |
|---|---|
| `SemanticHeading1()` … `SemanticHeading6()`, `SemanticHeading(level)` | `H1` … `H6`; `SemanticHeading` takes levels up to 20. PDF 1.7 has no name for those after 6, so the file says that they are read like `H6`. |
| `SemanticParagraph()` | `P` |
| `SemanticList()`, `SemanticListItem()`, `SemanticListLabel()`, `SemanticListItemBody()` | `L`, `LI`, `Lbl`, `LBody` |
| `SemanticTable()`, `SemanticTableHeader()`, `SemanticTableBody()`, `SemanticTableFooter()`, `SemanticTableRow()`, `SemanticTableCell()` | `Table`, `THead`, `TBody`, `TFoot`, `TR`, `TD` |
| `SemanticTableHeaderCell(scope)`, `SemanticHorizontalHeader()`, `SemanticVerticalHeader()` | `TH` with a scope |
| `SemanticTableOfContents()`, `SemanticTableOfContentsItem()`, `SemanticIndex()` | `TOC`, `TOCI`, `Index` |
| `SemanticDocument()`, `SemanticPart()`, `SemanticArticle()`, `SemanticSection()`, `SemanticDivision()` | `Document`, `Part`, `Art`, `Sect`, `Div` |
| `SemanticBlockQuote()`, `SemanticQuote()`, `SemanticCode()`, `SemanticCaption()`, `SemanticSpan()` | `BlockQuote`, `Quote`, `Code`, `Caption`, `Span` |
| `SemanticImage(alt)`, `SemanticFigure(alt)`, `SemanticFormula(alt)` | `Figure`, `Formula` with alternative text |
| `SemanticLink(alt)` | alternative text of the link of the box |
| `SemanticLanguage(language)` | the language of the content, when it differs from the document |
| `SemanticIgnore()` | an artifact: the content is not part of the structure |
| `SemanticTag(type, alt, language)` | any standard structure type, e.g. `Note` |

A table made with `Table` needs the semantic table methods only when its structure is built by hand (from rows
and columns instead of a table).

### Tables

Cells of `Header(…)` are column headers. Mark the cell that names a row with `SemanticHorizontalHeader()`:

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument { Tagged = true };
document.Info.Title = "Sales";
document.Info.Language = "en";

document.AddPage(page => page.Content.Table(table =>
{
    table.Columns("2*", "*", "*");
    table.Header("Region", "2025", "2026");
    foreach (var (region, before, now) in new[] { ("North", 120, 135), ("South", 98, 110) })
    {
        table.Cell().SemanticHorizontalHeader().Text(region);
        table.Cell().AlignRight().Text(before.ToString());
        table.Cell().AlignRight().Text(now.ToString());
    }
}));
```

### Figures

An image, chart or drawing that carries meaning needs alternative text:

<!-- snippet kind=none -->
```csharp
column.Item().SemanticImage("The company logo").Image(logo);
column.Item().SemanticFigure("Sales rose from 98 to 135 in two years").Height(120).Chart(chart => { /* … */ });
column.Item().SemanticFormula("E equals m times c squared").Text("E = mc²");
```

### Outline from headings

In a tagged document semantic headings become the outline (the bookmarks panel) by themselves, nested by their
level. A heading with a `Bookmark` of its own keeps that one. Switch it off with
`document.OutlineFromHeadings = false`.

## PDF/UA

`PdfUA` makes the document tagged and adds what PDF/UA-1 asks for (the identification in the metadata, the title
shown in the window, the tab order of pages).

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument { PdfUA = PdfUAConformance.PdfUA1 };
document.Info.Title = "Annual report 2026";   // required
document.Info.Language = "en-US";             // required

document.AddPage(page =>
{
    page.Content.Column(column =>
    {
        column.Item().SemanticHeading1().Text("Annual report 2026", s => s.WithSize(22).Bold());
        column.Item().Text("The year in short.");
    });
});
```

Saving throws an `InvalidOperationException` when the title or the language is missing, or when a figure has no
alternative text.

The library guarantees the technical part of the standard; the files it writes pass
[veraPDF](https://verapdf.org/). What the tags mean is up to you: headings that really are headings and follow
each other without skipping a level, alternative texts that say what the picture shows, enough colour contrast.
A validator cannot check these.

## PDF/A

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument { PdfA = PdfAConformance.PdfA2B };
document.Info.Title = "Contract 2026-17";
document.AddPage(page => page.Content.Text("A document for the archive."));
```

| Level | |
|---|---|
| `PdfA2B`, `PdfA3B` | The appearance is preserved. |
| `PdfA2U`, `PdfA3U` | And the text can be extracted as Unicode. |
| `PdfA2A`, `PdfA3A` | And the document is tagged (as with `Tagged`). |

PDF/A-3 allows files of any kind as attachments, PDF/A-2 only PDF/A files.

The document gets XMP metadata with the conformance claim and an sRGB output intent. `PdfA` and `PdfUA` can be
set together, for example `PdfA3A` with `PdfUA1`.

Limits:

- PDF/A-1 and PDF/A-4 are not supported.
- A CMYK JPEG image is embedded as it is, which is not valid under the sRGB output intent. Use RGB or grey images.
- Fonts are always embedded; a font that cannot be embedded is an error when the document is saved.

## Attachments

<!-- snippet kind=program -->
```csharp
using BlitzPdf;
using System.Text;

var document = new PdfDocument();
document.AddPage(page => page.Content.Text("The data is attached."));

document.AddAttachment("data.csv", Encoding.UTF8.GetBytes("id;amount\n1;25.00\n"), "text/csv", "The rows of the report");

document.AddAttachment(new AttachmentOptions
{
    FileName = "notes.txt",
    Data = Encoding.UTF8.GetBytes("Internal notes"),
    MimeType = "text/plain",
    Relationship = AttachmentRelationship.Supplement,
});
```

`AttachmentOptions.FilePath` attaches a file from the disk. To attach a file to a PDF that already exists, see
`PdfOperation.AddAttachment`.

`ExtendMetadata` adds your own `rdf:Description` elements to the XMP metadata of the document. Under PDF/A,
properties of a namespace that the standard does not know also need the description of their schema
(`pdfaExtension:schemas`) in the fragment.

## Factur-X and ZUGFeRD

A Factur-X (ZUGFeRD 2) invoice is a PDF/A-3 file with the invoice as XML inside. `AddFacturX` attaches the XML
under the name and relationship the specification asks for, adds the Factur-X metadata, and sets PDF/A-3b unless a
PDF/A-3 level is already set.

<!-- snippet kind=none -->
```csharp
var document = new PdfDocument();
document.Info.Title = "Invoice 2026-0042";
document.AddPage(page => { /* the readable invoice */ });

byte[] xml = File.ReadAllBytes("invoice-2026-0042.xml");   // UN/CEFACT Cross Industry Invoice
document.AddFacturX(xml, FacturXProfile.EN16931);
document.Save("invoice-2026-0042.pdf");
```

Profiles: `Minimum`, `BasicWL`, `Basic`, `EN16931`, `Extended`, `XRechnung`.

The XML is yours: BlitzPdf does not create it and does not check it against the profile. Validate the finished
file with a Factur-X validator before you send invoices to customers; the `XRechnung` profile in particular was
not checked with such a validator.

## In templates

<!-- snippet kind=template data=order -->
```xml
<document title="Order" language="en" conformance="pdfa-2a pdfua-1">
  <page size="A5" margin="30">
    <content spacing="6">
      <text semantic="h1" size="18" bold="true">Order</text>
      <text>Text without a tag is a paragraph.</text>
      <column semantic="list">
        <foreach item="item" in="order.Items">
          <row semantic="list-item">
            <col width="14"><text semantic="list-label">•</text></col>
            <col width="*"><text semantic="list-body">{item.Description}</text></col>
          </row>
        </foreach>
      </column>
      <text lang="de-DE">Vielen Dank.</text>
      <line artifact="true" />
    </content>
  </page>
</document>
```

| Attribute | On | Values |
|---|---|---|
| `conformance` | `<document>` | `pdfa-2b`, `pdfa-2u`, `pdfa-2a`, `pdfa-3b`, `pdfa-3u`, `pdfa-3a`, `pdfua-1`; one PDF/A level and `pdfua-1` can be combined |
| `tagged` | `<document>` | `true`, `false` |
| `outline-from-headings` | `<document>` | `true` (default), `false` |
| `semantic` | any box | `h1` … `h20`, `p`, `list`, `list-item`, `list-label`, `list-body`, `table`, `thead`, `tbody`, `tfoot`, `tr`, `th`, `td`, `toc`, `toc-item`, `blockquote`, `quote`, `code`, `figure`, `formula`…, or a standard structure type as it is (`Note`) |
| `alt` | any box | alternative text (for `figure`, `formula`, a link) |
| `lang` | any box | the language of the content |
| `artifact` | any box | `true`: not part of the structure |
| `header-scope` | a table cell | `column`, `row`, `both` |

Files are attached with `<attachment>` in `<document>`; `src` is a path relative to the template, or a value with
the bytes:

<!-- snippet kind=none -->
```xml
<document title="Invoice" conformance="pdfa-3b">
  <attachment src="{csv}" name="data.csv" mime="text/csv" relationship="data" description="The rows" />
  <attachment src="{invoiceXml}" factur-x="en16931" />
  …
</document>
```
