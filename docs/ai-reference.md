# BlitzPdf reference for AI assistants

This file is self-contained: it is enough to write correct BlitzPdf code without reading anything else. The examples
are compiled and run by the tests of the library. Do not use methods that are not listed here; every public member is
in `api.md` next to this file.

- Package: `BlitzPdf` (prerelease; `dotnet add package BlitzPdf --prerelease`). Target frameworks: `net8.0`, `net9.0`, `net10.0`, `net11.0`.
- Purpose: create new PDF files from C# or from XML templates, export their pages as images or SVG, and merge, split,
  overlay and encrypt existing PDF files. No native code, no browser, no other packages.
- Units are points (1/72 inch). A4 is 595 × 842. Colors are `"#RRGGBB"` or `"#RGB"`; with
  transparency `"#AARRGGBB"`, `"#ARGB"` or `color.WithAlpha(0.5)`. `Colors.Blue.Medium` and so on is a ready palette.
  `20.Mm()`, `2.Cm()` and `1.Inch()` convert to points.

## Rules

Follow these rules. Each one prevents a common mistake.

1. **One content per box.** `Text`, `Image`, `Svg`, `Column`, `Row`, `Table`, `Chart`, `Sparkline`, `QrCode`,
   `Code128`, `Ean13`, `LineHorizontal`, `LineVertical`, `PageBreak`, `Component` and `Empty` return `void` and may be
   called once per box. For several elements use `Column` (below each other) or `Row` (side by side).
2. **Styling returns the same box, and its order does not matter.** The layers are fixed, from the outside in:
   visibility → z-index → offset, rotation, scale, flip → size → margin → page flow → shadow, background and border →
   padding → link → alignment → content. For space outside of a background use `Margin`, not another `Padding`. When
   you need a layer twice or in another order, call `Nested()`: it starts a new box inside the box.
3. **A second call of the same property replaces the first.** `Padding(10).PaddingTop(4)` gives 4 at the top and 10
   elsewhere.
4. **Create boxes from the builder**: `column.Item()`, `row.Relative()`, `row.Constant(80)`, `row.Auto()`,
   `table.Cell()`, `table.HeaderCell()`. Never call `new Box()`.
5. **Define table columns first**: `table.Columns("*", "80", "2*")`. A table column cannot be `auto`.
6. **`CellStyle` and `HeaderCellStyle` apply only to `Row(...)` and `Header(...)`**, the text shortcuts. Cells from
   `Cell()` and `HeaderCell()` are styled one by one, usually with a local function.
7. **Fill every table cell.** Use `Cell().Empty()` for a blank one. `Cell(columnSpan, rowSpan)` spans columns and rows.
8. **A `Row` continues on the next page** when its items are long. Use `KeepTogether()` to move it as a whole.
9. **An image in a box with a height needs `ImageFit.Area`.** The default, `ImageFit.Width`, fails when the resulting
   height does not fit.
10. **Do not put `Height()` on content that can be higher than that.** It throws a `LayoutException` when the document
    is saved. Use `MinHeight()` for text. `KeepTogether()` is soft: the block moves to the next page as a whole, and
    is split only if it is higher than a page. `ShowEntire()` is strict and throws in that case.
11. **Format values yourself with an explicit culture**: `value.ToString("N2", culture)`. `Text` takes a `string`.
12. **Style functions only return a style** (`s => s.WithSize(10).Bold()`). They must not have side effects.
13. **Load images, SVG drawings and templates once** and reuse the instances. They are thread-safe.
14. **Fonts are not taken from the system unless you ask for it.** Only Lato (Latin script) is built in. Register
    font files for anything else, also for Arabic, Hebrew and Indic text; `FontLibrary.Default.RegisterSystemFonts()`
    registers the fonts of the machine, but then the output depends on the machine.
15. **In ASP.NET Core return `Results.File(document.ToArray(), "application/pdf")`**; do not write to `Response.Body`.

16. **Put a `Column` into `page.Content`, and everything else into its items.** The direct content of `page.Content` is
    stretched to the full height of the page: a background or a `Row` there reaches down to the footer.
17. **`AlignRight().Width(200)` does not move the box**; it aligns the content inside a box of 200 points at the left
    edge. To push a block to the right, use a row: `row.Relative().Empty(); row.Constant(200)...`.

## Namespaces

| Namespace | Types |
|---|---|
| `BlitzPdf` | `PdfDocument`, `Page`, `Box`, `PageSize`, `Margins`, `Color`, `Colors`, `ImageFit`, `IComponent`, `IDynamicComponent`, `Placeholders`, `PdfTemplate`, `TemplateException`, `ImageExportOptions`, `PdfOperation`, `PdfPreview` |
| `BlitzPdf.Text` | `TextStyle`, `TextAlignment`, `PageNumberFormat` |
| `BlitzPdf.Images` | `Image`, `SvgImage`, `ImageCompressionQuality`, `ImageFormatException` |
| `BlitzPdf.Charts` | `ChartSeriesType`, `ChartLegendPosition`, `ChartStacking`, `SparklinePoints`, `SparklineType` |
| `BlitzPdf.Barcodes` | `QrErrorCorrection` |
| `BlitzPdf.Fonts` | `FontLibrary`, `FontFace`, `FontFormatException`, `MissingGlyphException` |
| `BlitzPdf.Data` | `XlsxReader`, `CsvReader`, `TabularData`, `PdfModelAttribute` |
| `BlitzPdf.Layout` | `LayoutException` |

Most documents need only `using BlitzPdf;`. In a lambda, the type of the style is inferred.

## Complete example

Start from this program. It has everything that a business document usually needs.

<!-- snippet kind=program -->
```csharp
using System.Globalization;
using BlitzPdf;

var culture = CultureInfo.GetCultureInfo("en-GB");
var lines = new[]
{
    (Name: "Office chair", Quantity: 4, Price: 189.00m),
    (Name: "Desk lamp", Quantity: 4, Price: 39.99m),
};
var primary = Color.FromHex("#1F4E79");

var document = new PdfDocument { Info = { Title = "Invoice 2026-0042", Author = "Northwind Supplies Ltd." } };
document.TextStyle = document.TextStyle.WithSize(10);

document.AddPage(PageSize.A4, 40, page =>
{
    page.Header.PaddingBottom(16).Row(row =>
    {
        row.Relative().Text("Northwind Supplies Ltd.", s => s.WithSize(14).Bold());
        row.Auto().Text("Invoice 2026-0042");
    });

    page.Content.Column(column =>
    {
        column.Spacing = 14;
        column.Item().Background("#EEF3F8").Padding(10).Text("Bill to: Contoso Design Studio");

        column.Item().Table(table =>
        {
            table.Columns("*", "50", "80");

            Header().Text("Description");
            Header().AlignRight().Text("Qty");
            Header().AlignRight().Text("Total");

            foreach (var line in lines)
            {
                Cell().Text(line.Name);
                Cell().AlignRight().Text(line.Quantity.ToString(culture));
                Cell().AlignRight().Text((line.Quantity * line.Price).ToString("N2", culture));
            }

            Box Header() => table.HeaderCell().Background(primary).Padding(6).TextStyle(s => s.WithColor(Color.White).Bold());
            Box Cell() => table.Cell().BorderBottom(0.5, Color.FromHex("#D0D7DE")).Padding(6);
        });

        column.Item().KeepTogether().AlignRight().Text(
            $"Total: {lines.Sum(l => l.Quantity * l.Price).ToString("C2", culture)}", s => s.WithSize(14).Bold());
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

document.Save("invoice.pdf");
```

## API

### Document and page

<!-- snippet kind=none -->
```csharp
var document = new PdfDocument();
document.Info.Title = "...";                         // Author, Subject, Keywords, Creator, Language, CreationDate, ModifiedDate
document.TextStyle = document.TextStyle.WithSize(10); // default: Lato 12 pt, black
document.Fonts = fontLibrary;                        // default: FontLibrary.Default
document.Compression = CompressionLevel.Optimal;     // default: Fastest
document.AddPage(PageSize.A4, 40, page => { });      // a section; it uses as many pages as needed
document.AddPage(page => { });                       // A4 portrait, margin 28
document.Save(path); document.WriteTo(stream); byte[] pdf = document.ToArray();
document.SaveImages(i => $"page-{i + 1}.png");       // also ToImages(), ToSvg(), SaveSvg(i => path); options: ImageExportOptions
PdfDocument all = PdfDocument.Merge(first, second);  // one document from several

page.Size = PageSize.A4.Landscape();                 // A0–A10 B0–B10 Letter Legal ..., FromMillimeters(w, h), new PageSize(w, h)
page.ContinuousSize(226);                            // a page as high as its content; also MinSize, MaxSize
page.Margin = 40;                                    // Margins.Symmetric(vertical, horizontal), new Margins(top, right, bottom, left)
page.Background = Color.FromHex("#FFFDF7");
page.TextStyle = s => s.WithSize(9);
page.RestartPageNumbers = true;
page.Backdrop = (layers, info) => layers.Layer().AlignCenter().AlignMiddle().Text("DRAFT"); // info: Number, Count, IsFirst, IsLast
page.Foreground = (layers, info) => layers.Layer().AlignRight().Text("COPY");               // over the content
Box header = page.Header, content = page.Content, footer = page.Footer;
```

### Box

| Group | Methods |
|---|---|
| Spacing | `Padding`, `Margin`: `(all)`, `(vertical, horizontal)`, `(top, right, bottom, left)`; also `...Top`, `...Right`, `...Bottom`, `...Left`, `...Vertical`, `...Horizontal` |
| Paint | `Background("#hex" or Color)`, `BackgroundGradient(angle, Color, Color, ...)`, `Border(width, Color?)`, `BorderTop`, `BorderRight`, `BorderBottom`, `BorderLeft`, `BorderColor(Color)`, `BorderGradient(angle, colors)`, `CornerRadius(all)` or `(topLeft, topRight, bottomRight, bottomLeft)`, `Shadow(offsetX, offsetY, blur, spread, color)` |
| Size | `Width`, `Height`, `MinWidth`, `MaxWidth`, `MinHeight`, `MaxHeight`, `AspectRatio(ratio)`, `Extend()`, `Shrink()`, `Unconstrained()` |
| Alignment | `AlignLeft`, `AlignCenter`, `AlignRight`, `AlignStart`, `AlignEnd`, `AlignTop`, `AlignMiddle`, `AlignBottom` |
| Transformation | `Offset(x, y)`, `Rotate(degrees)`, `RotateLeft()`, `RotateRight()`, `Scale(factor)`, `ScaleToFit()`, `FlipHorizontal()`, `FlipVertical()`, `ZIndex(n)` |
| Page flow | `KeepTogether()` (soft), `ShowEntire()` (strict), `EnsureSpace(points)`, `ShowOnce()`, `SkipOnce()`, `Repeat()`, `StopPaging()`, `ShowIf(bool)`, `ShowIf(page => ...)` |
| Behavior | `Link(uri)`, `Bookmark(title, level = 0)`, `Section(name)`, `SectionLink(name)`, `TextStyle(s => ...)`, `Nested()`, `Apply(box => ...)`, `ApplyIf(condition, box => ...)`, `DebugArea(label?)`, `DebugPointer(name)` |
| Content | `Text(string, style?, alignment?)`, `Text(text => ...)`, `Image(image, fit)`, `Svg(svg, fit)`, `Column`, `Row`, `Table`, `Layers`, `Decoration`, `MultiColumn`, `Inlined`, `Chart`, `Sparkline(values, options?)`, `QrCode(text, errorCorrection, color?)`, `Code128(text, color?, showText)`, `Ean13(digits, color?, showText)`, `LineHorizontal(thickness, Color?)`, `LineVertical(thickness, Color?)`, `PageBreak()`, `Component(component)`, `Dynamic(component)`, `Lazy(box => ...)`, `Placeholder(label?)`, `Empty()` |

Border and line colors are of type `Color`, not text: `BorderBottom(1, Color.FromHex("#CCCCCC"))`. A color
given with one side is only for that side.

<!-- snippet kind=fragment -->
```csharp
container.Column(column =>
{
    column.Spacing = 10;

    // A card: rounded corners, a gradient and a shadow
    column.Item().Shadow(0, 2, 6).CornerRadius(8).BackgroundGradient(0, Color.FromHex("#1F4E79"), Color.FromHex("#2E86C1")).Padding(12)
        .Text("Card", s => s.WithColor(Color.White).Bold());

    // Boxes over each other; the primary layer decides the size
    column.Item().Layers(layers =>
    {
        layers.PrimaryLayer().Image(photo);
        layers.Layer().AlignBottom().Background(Color.Black.WithAlpha(0.5)).Padding(4).Text("Caption", s => s.WithColor(Color.White));
    });

    // A heading that repeats on every page that the content reaches
    column.Item().Decoration(decoration =>
    {
        decoration.Before.BorderBottom(1).Text("Terms", s => s.Bold());
        decoration.Content.Text("Long text ...");
    });

    // Text that flows through columns like in a newspaper
    column.Item().MultiColumn(columns =>
    {
        columns.Columns = 2;
        columns.Spacing = 14;
        columns.Content.Text("Long text ...", alignment: TextAlignment.Justify);
    });

    // Elements next to each other that wrap to the next line
    column.Item().Inlined(inlined =>
    {
        inlined.Spacing = 5;
        foreach (var tag in new[] { "new", "paid", "express" })
            inlined.Item().Background("#DCEAF7").CornerRadius(8).Padding(2, 8).Text(tag);
    });

    // A link inside the document
    column.Item().SectionLink("terms").Text("See the terms", s => s.Underlined());
    column.Item().Section("terms").Text("Terms");

    // A second use of a layer needs Nested(): only the text is rotated, not the border
    column.Item().Height(40).Border(1).Padding(8).Nested().Rotate(-5).Text("Stamp");
});
```

### Text

<!-- snippet kind=fragment -->
```csharp
// `container` is any box, for example column.Item()
container.Column(column =>
{
    column.Item().Text("Plain");
    column.Item().Text("Styled", s => s.WithSize(16).Bold().WithColor("#1F4E79"));
    column.Item().Text("Justified text", alignment: TextAlignment.Justify);
    column.Item().Text(text =>
    {
        text.Alignment = TextAlignment.Center;
        text.Style(s => s.WithSize(9));
        text.Span("Mixed ");
        text.Span("styles", s => s.SemiBold().Italicized());
        text.Span(", page ");
        text.PageNumber();
        text.Span(" of ");
        text.TotalPages();
    });
});
```

Style methods: `WithSize`, `WithColor`, `WithFont`, `WithWeight(100–900)`, `Light`, `Normal`, `SemiBold`, `Bold`,
`Italicized`, `Underlined`, `Overlined`, `StruckThrough`, `WithDecoration(color, thickness, style)`, `Superscript`,
`Subscript`, `WithBackground`, `WithLetterSpacing(em)`, `WithWordSpacing(em)`, `WithLineHeight(factor)`,
`WithParagraphSpacing`, `WithFirstLineIndent`, `ClampLines(lines, ellipsis)`, `WithBreakAnywhere`, `WithDirection`,
`EnableFontFeature("liga")`, `DisableFontFeature`, `WithShadow(x, y, color)`, `WithTabStops(new TabStop(120), TabStop.AtEnd("."))`
for `\t` (without stops a tab is a space). A negative `WithFirstLineIndent` is a hanging indent. `\n` starts a new line, `\u00A0` is a space without a break,
`\u00AD` is a soft hyphen. Text in a box with `AlignRight()` is right-aligned. The default alignment is
`TextAlignment.Start`: left, or right for right-to-left text.

In `Text(text => ...)`: `Span`, `Line`, `Hyperlink(text, url)`, `SectionLink(text, section)`, `Element()` (a box in the
line), `PageNumber(style, PageNumberFormat.Roman)`, `TotalPages`, `BeginPageNumberOfSection(name)`,
`EndPageNumberOfSection(name)`, `PageNumberWithinSection(name)`, `TotalPagesWithinSection(name)`.

### Column, row and table

<!-- snippet kind=fragment -->
```csharp
container.Column(column =>
{
    column.Spacing = 10;
    column.Item().Row(row =>
    {
        row.Spacing = 10;
        row.Constant(80).Text("80 points");
        row.Auto().Text("As wide as the text");
        row.Relative().Text("One share of the rest");
        row.Relative(2).Text("Two shares of the rest");
    });
    column.Item().Table(table =>
    {
        table.Columns("*", "2*", "60");
        table.HeaderCellStyle = cell => cell.BorderBottom(1).Padding(4).TextStyle(s => s.Bold());
        table.CellStyle = cell => cell.Padding(4);
        table.Header("Code", "Name", "Stock");
        table.Row("A-1", "Notebook", "120");
        table.Cell(2).Padding(4).Text("A cell over two columns");
        table.Cell().Padding(4).AlignRight().Text("120");
        table.Cell(1, 2).Padding(4).Text("A cell over two rows");      // Cell(columnSpan, rowSpan)
        table.Cell(2).Padding(4).Text("Next to it, first row");
        table.Cell(2).Padding(4).Text("Next to it, second row");
        table.FooterCell(3).BorderTop(1).Padding(4).Text("A footer repeats on every page, like the header");
    });
});
```

### Images and codes

<!-- snippet kind=program -->
```csharp
using BlitzPdf;
using BlitzPdf.Barcodes;
using BlitzPdf.Images;

var logo = Image.FromFile("logo.png");               // JPEG, PNG, WebP or BMP; also FromBytes, FromStream
var icon = SvgImage.Parse("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 10'><circle cx='5' cy='5' r='5'/></svg>");

var document = new PdfDocument();
document.AddPage(page => page.Content.Row(row =>
{
    row.Spacing = 10;
    row.Constant(60).Image(logo);
    row.Constant(60).Height(40).Image(logo, ImageFit.Area);   // Width (default), Height, Area, Stretch, Cover
    row.Constant(30).Svg(icon);
    row.Constant(80).QrCode("https://example.com", QrErrorCorrection.Medium);
    row.Constant(140).Code128("ORDER-42", showText: true);
    row.Constant(100).Ean13("400638133393", showText: true);
}));
```

### Charts

<!-- snippet kind=fragment -->
```csharp
var sales = new[] { (Month: "Jan", Region: "North", Amount: 18.2), (Month: "Jan", Region: "South", Amount: 14.1), (Month: "Feb", Region: "North", Amount: 16.9), (Month: "Feb", Region: "South", Amount: 13.5) };

container.Column(column =>
{
    column.Spacing = 10;
    column.Item().Height(160).Chart(chart =>
    {
        chart.Title("Sales");
        chart.Column(sales.Where(s => s.Region == "North"), s => s.Month, s => s.Amount).Name("North").Labels("N1");
        chart.Line(sales.Where(s => s.Region == "South"), s => s.Month, s => s.Amount).Name("South").Color("#E15759").Dashed();
        chart.ValueAxis.Title("EUR").Format("N0").Min(0);
        chart.Legend(ChartLegendPosition.Bottom);
        chart.Palette("#1F4E79", "#2E86C1");
    });
    column.Item().Height(160).Chart(chart =>
    {
        chart.SeriesBy(ChartSeriesType.Column, sales, s => s.Region, s => s.Month, s => s.Amount);   // one series per region
        chart.Stacked();                                                                             // or Stacked100()
    });
    column.Item().Height(120).Chart(chart => chart.Pie(sales, s => s.Region, s => s.Amount).Donut().Labels("P0"));
    column.Item().Width(120).Sparkline(new[] { 3, 5, 4, 8 }, s => s.Area().Highlight(SparklinePoints.Last));
});
```

- Series: `Column`, `Bar`, `Line`, `Area`, `Pie`: `(items, category as string, number)`; `Scatter`: `(items, x, y)`.
- Column, line and area series can be combined. Bars combine only with bars, scatter only with scatter; a pie is alone.
- The height is 60 % of the width (pie: 75 %) unless the box has a `Height` or `AspectRatio(x)` is set.
- A missing value is `double.NaN`. Equal categories of a series are added up. Categories keep the order of the data.

### Fonts

<!-- snippet kind=none -->
```csharp
FontLibrary.Default.Register("fonts/Roboto-Regular.ttf");   // once, at startup; one file per weight and style,
                                                            // or one variable .ttf font for all weights
FontLibrary.Default.Register("fonts/Roboto-Bold.ttf");
FontLibrary.Default.RegisterDirectory("fonts");             // or all .ttf, .otf and .ttc files of a folder
FontLibrary.Default.SetFallbackFamilies("Noto Sans");       // for characters missing in the font of the text
document.TextStyle = document.TextStyle.WithFont("Roboto");
document.TextStyle = document.TextStyle.WithFont("Roboto", "Noto Sans Arabic");   // fallbacks for one style
```

After saving, `document.MissingCharacters` lists the characters that no font had. `FontFace.Axes` and
`WithVariation(("wdth", 75))` give the other axes of a variable font.

Right-to-left text (Arabic, Hebrew) and Indic scripts are shaped and ordered automatically when the font has the
letters. Ligatures are off by default; `EnableFontFeature("liga")` turns them on.

### Export and existing PDF files

<!-- snippet kind=none -->
```csharp
IReadOnlyList<byte[]> pngs = document.ToImages(new ImageExportOptions { Format = ImageExportFormat.Jpeg, Dpi = 150 });
document.SaveImages(index => $"page-{index + 1}.png");       // the index starts at 0
IReadOnlyList<string> svgs = document.ToSvg();

PdfOperation.LoadFile("a.pdf")                               // PdfOperation.Load(bytes or stream); password as second argument
    .TakePages("1-3")
    .MergeFile("b.pdf")
    .OverlayFile("stamp.pdf")                                // UnderlayFile for a letterhead
    .Encrypt(new EncryptionOptions { UserPassword = "secret" })
    .Save("result.pdf");                                     // or ToArray(), WriteTo(stream)

// Experimental until 1.0: forms and signatures.
PdfOperation.LoadFile("form.pdf")                            // FormFields lists the fields: Name, Kind, Value, Options, Page
    .FillForm(new Dictionary<string, string?> { ["name"] = "Ana", ["agree"] = "true" })   // or SetField(name, values)
    .FlattenForm()                                           // optional: the fields become part of the page
    .AddBookmark("Form", page: 1)                            // Bookmarks, RemoveBookmarks; AddSection(name, page) for SectionLink(name)
    .Sign(new PdfSignatureOptions                            // PAdES; also TimestampServer, SignData, FieldName, Appearance
    {
        Certificate = certificate,                           // X509Certificate2 with a private key
        Reason = "Approved",
        Place = new PdfSignaturePlace(Page: 1, X: 350, Y: 700, Width: 180, Height: 60),   // from the top left; optional
    })
    .Save("form-signed.pdf");
```

`PdfOperation` works on whole pages. It cannot change or read the text of existing pages. A file that is only signed keeps
its earlier signatures; `Sign` together with other steps is an error when the file is signed already.

### Preview while developing

<!-- snippet kind=none -->
```csharp
PdfPreview.Show(() => CreateDocument());   // opens the browser; with `dotnet watch` the picture follows the code
```

### Data readers

<!-- snippet kind=none -->
```csharp
TabularData rows = XlsxReader.Read("data.xlsx", new XlsxOptions { SheetName = "Sheet1", Trim = true });
TabularData csv = CsvReader.Read("data.csv", new CsvOptions { InferTypes = true });
TabularData sql = TabularData.FromDataReader(reader);
foreach (var row in rows) { object? name = row["Name"]; }    // rows.Where(...), rows.Rename(("Old", "New"))
```

## Page flow

| Content | At the end of a page |
|---|---|
| Text, column, row, table, box with `MinHeight` | Continues on the next page; the table header and footer are repeated. |
| Box with `KeepTogether()` | Moves to the next page as a whole; is split only if it is higher than an empty page. |
| Image, SVG, chart, barcode, line, box with `Height` or `ShowEntire()` | Moves to the next page as a whole; throws a `LayoutException` if it is higher than an empty page. |

Backgrounds and borders of a split box are drawn on each page. `column.Item().PageBreak()` starts a new page. The header
and footer repeat on every page of a section. For another page size or header, call `AddPage` again.

## XML templates

Use a template only when the layout must be changeable without compiling. Otherwise prefer C#.

<!-- snippet kind=template data=order -->
```xml
<document title="Order {order.Number}" culture="en-GB" size="10">
  <styles>
    <color name="primary" value="#1F4E79" />
    <style name="th" background="primary" color="white" bold="true" padding="5" />
    <style name="td" border-bottom="0.5 #D0D7DE" padding="5" />
  </styles>
  <page size="A4" margin="40">
    <header padding-bottom="12"><text size="16" bold="true">Order {order.Number}</text></header>
    <content spacing="10">
      <text>Bill to: {order.Buyer.Name}</text>
      <table columns="24, *, 60, 80">
        <thead>
          <td style="th">#</td><td style="th">Description</td>
          <td style="th" align="right">Qty</td><td style="th" align="right">Total</td>
        </thead>
        <foreach item="line" in="order.Items">
          <tr>
            <td style="td">{$number}</td><td style="td">{line.Description}</td>
            <td style="td" align="right">{line.Quantity}</td><td style="td" align="right">{line.Total:N2}</td>
          </tr>
        </foreach>
      </table>
      <if test="count(order.Items) gt 20"><text>Large order</text></if>
      <else><text bold="true" text-align="right">Total: {sum(order.Items, 'Total'):N2}</text></else>
    </content>
    <footer align="center" size="8">Page <page-number /> of <total-pages /></footer>
  </page>
</document>
```

<!-- snippet kind=none -->
```csharp
var template = PdfTemplate.Load("order.blitzpdf.xml");       // or Parse(xml); once per process
template.CreateDocument(new { order }).Save("order.pdf"); // or template.Render(stream, data, variables)
```

- Structure: `<document>` → `<styles>`, `<let>`, `<component>`, `<page>` → `<backdrop>`, `<header>`, `<content>`,
  `<footer>`, `<foreground>`.
- Elements: `text`, `span`, `br`, `page-number format`, `total-pages format`, `box`, `column`, `stack`, `row` + `col width`,
  `table columns` + `thead`, `tfoot`, `tr`, `td colspan rowspan`, `grid columns`, `layers` + `layer primary`,
  `decoration` + `before`, `content`, `after`, `multi-column columns column-spacing balance`, `inlined spacing`,
  `image src fit`, `svg src fit`, `qr value`, `barcode value type`, `chart` + `series`, `sparkline values`,
  `line dash gradient`, `placeholder label`, `page-break`, `empty`, `use component`.
- Inside `text`: `span`, `br`, `a href` or `a section`, `inline` (a box in the line), `page-number`, `total-pages`,
  `section-page section show`.
- Control: `foreach item in index zebra`, `if test`, `else`, `let name value`, `set name value`.
- Box attributes: `padding`, `margin` (1–4 numbers, `-top` and so on), `width`, `height`, `min-`/`max-` sizes,
  `background`, `border="0.5 #CCC"`, `border-bottom`, `align="right middle"`, `link`, `bookmark`, `keep-together`,
  `show-entire`, `radius`, `background-gradient="0 #1F4E79 #2E86C1"`, `shadow`, `rotate`, `scale`, `scale-to-fit`,
  `aspect-ratio`, `show-once`, `skip-once`, `show-on="first|not-first|odd|even"`, `section`, `section-link`.
- Text attributes (inherited): `size`, `bold`, `weight`, `italic`, `underline`, `overline`, `strike`, `color`,
  `font="Roboto, Noto Sans"`, `letter-spacing`, `word-spacing`, `line-height`, `position="super|sub"`,
  `text-background`, `max-lines`, `font-features="liga"`, `direction`, `style`. `text-align` belongs to `text`.
- The complete lists are in `templates.md`.
- Expressions: `{a.B}`, `{list[0]}`, `{x:N2}`, `+ - * / %`, `eq ne lt le gt ge`, `and or not`, `$number`, `$index`, `$root`, `now`.
- Functions: `count sum min max group first last join empty coalesce upper lower trim string replace format round url`.
- `group(list, 'Field')` gives items with `key`, `items` and `count`.
- In XML write `lt` instead of `<` and `&amp;` instead of `&`.
- For Native AOT, mark the classes that a template reads with `[PdfModel]` (`BlitzPdf.Data`).

## Errors

| Message or exception | Cause and fix |
|---|---|
| `InvalidOperationException`: The box already has content | Two contents in one box. Use `Column` or `Row`. |
| `InvalidOperationException`: The table has no columns | Call `Columns(...)` before the first cell. |
| `LayoutException`: Content does not fit in the fixed height | Content is higher than the `Height` of its box. Use `MinHeight`. See rule 10. |
| `LayoutException`: Content does not fit on an empty page | Something that cannot be split is larger than a page: see rules 9 and 10. Also constant widths that add up to more than the page. The message names the element. |
| `KeyNotFoundException`: Font family is not registered | Register the file, or fix the name in `WithFont`. |
| `ArgumentOutOfRangeException` | A negative or infinite size, or a relative weight of 0. |
| `TemplateException` | See the file, line and column in the message. |
| Synchronous operations are disallowed | ASP.NET Core: use `ToArray()`. |

## Standards

`document.Tagged = true`, `document.PdfUA = PdfUAConformance.PdfUA1` and `document.PdfA = PdfAConformance.PdfA3B`
(also `PdfA2B`, `PdfA2U`, `PdfA2A`, `PdfA3U`, `PdfA3A`) switch on tagged PDF, PDF/UA-1 and PDF/A. Mark the structure
with `box.SemanticHeading1()` … `SemanticHeading6()`, `SemanticParagraph()`, `SemanticList()`, `SemanticTable()`,
`SemanticFigure(alt)`, `SemanticIgnore()`. `document.AddAttachment(fileName, bytes, mimeType)` embeds a file and
`document.AddFacturX(xmlBytes)` makes a Factur-X / ZUGFeRD invoice. PDF/A-1, PDF/A-4 and PDF/UA-2 are not supported.

## Limits, cancellation, untrusted input

- `WriteTo`, `ToArray`, `Save`, `ToImages`, `ToSvg`, `PdfTemplate.Render(..., cancellationToken: token)` and the output
  methods of `PdfOperation` take a `CancellationToken`.
- `ResourceLimits.MaxImagePixels` (100 million), `ResourceLimits.MaxDecodedPdfBytes` and
  `ResourceLimits.MaxDecodedXlsxBytes` (256 MB each), and `ResourceLimits.MaxSvgElements` (1 million, after `<use>` is
  followed) are for the process.
- An image in an SVG file must be in the folder of the SVG or below it. Load an SVG from a user with
  `SvgImage.FromBytes`: it reads no files.
- `Save` replaces an existing file only when the new one is complete.
- In a template, a path from data (`src="{photo}"`) must stay in the template folder, or in one allowed with
  `template.AllowFolder(folder)`. Otherwise it is a `TemplateException`.

## Not supported

HTML conversion; creating form fields; changing or reading the content of existing pages; automatic hyphenation;
automatic table column widths; GIF and TIFF images; shaping of Khmer,
Myanmar, Tibetan and Sinhala; word breaks in Thai text without spaces. Say so when a user asks for one of these,
instead of inventing a method.
