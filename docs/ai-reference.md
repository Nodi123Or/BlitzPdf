# BlitzPdf reference for AI assistants

This file is self-contained: it is enough to write correct BlitzPdf code without reading anything else. The examples
are compiled and run by the tests of the library. Do not use methods that are not listed here; every public member is
in `api.md` next to this file.

- Package: `BlitzPdf` (prerelease; `dotnet add package BlitzPdf --prerelease`). Target framework: `net10.0` or later.
- Purpose: create new PDF files from C# or from XML templates. No native code, no browser, no other packages.
- Units are points (1/72 inch). A4 is 595 × 842. Colors are `"#RRGGBB"` or `"#RGB"`, without transparency.

## Rules

Follow these rules. Each one prevents a common mistake.

1. **One content per box.** `Text`, `Image`, `Svg`, `Column`, `Row`, `Table`, `Chart`, `Sparkline`, `QrCode`,
   `Code128`, `Ean13`, `LineHorizontal`, `LineVertical`, `PageBreak`, `Component` and `Empty` return `void` and may be
   called once per box. For several elements use `Column` (below each other) or `Row` (side by side).
2. **Styling returns the same box, and its order does not matter.** The layers are fixed, from the outside in:
   size → margin → background and border → padding → link → alignment → content. For space outside of a background use
   `Margin`, not another `Padding`.
3. **A second call of the same property replaces the first.** `Padding(10).PaddingTop(4)` gives 4 at the top and 10
   elsewhere.
4. **Create boxes from the builder**: `column.Item()`, `row.Relative()`, `row.Constant(80)`, `row.Auto()`,
   `table.Cell()`, `table.HeaderCell()`. Never call `new Box()`.
5. **Define table columns first**: `table.Columns("*", "80", "2*")`. A table column cannot be `auto`.
6. **`CellStyle` and `HeaderCellStyle` apply only to `Row(...)` and `Header(...)`**, the text shortcuts. Cells from
   `Cell()` and `HeaderCell()` are styled one by one, usually with a local function.
7. **Fill every table cell.** Use `Cell().Empty()` for a blank one. There are no row spans.
8. **A `Row` is never split between pages.** For long content side by side use a table with one row.
9. **An image in a box with a height needs `ImageFit.Area`.** The default, `ImageFit.Width`, fails when the resulting
   height does not fit.
10. **Do not put `KeepTogether()` or `Height()` on content that can be longer than a page.** It throws a
    `LayoutException` when the document is saved. Prefer `MinHeight()` to `Height()` for text.
11. **Format values yourself with an explicit culture**: `value.ToString("N2", culture)`. `Text` takes a `string`.
12. **Style functions only return a style** (`s => s.WithSize(10).Bold()`). They must not have side effects.
13. **Load images, SVG drawings and templates once** and reuse the instances. They are thread-safe.
14. **Fonts are never taken from the system.** Only Lato (Latin script) is built in. Register font files for anything
    else.
15. **In ASP.NET Core return `Results.File(document.ToArray(), "application/pdf")`**; do not write to `Response.Body`.

16. **Put a `Column` into `page.Content`, and everything else into its items.** The direct content of `page.Content` is
    stretched to the full height of the page: a background or a `Row` there reaches down to the footer.
17. **`AlignRight().Width(200)` does not move the box**; it aligns the content inside a box of 200 points at the left
    edge. To push a block to the right, use a row: `row.Relative().Empty(); row.Constant(200)...`.

## Namespaces

| Namespace | Types |
|---|---|
| `BlitzPdf` | `PdfDocument`, `Page`, `Box`, `PageSize`, `Margins`, `Color`, `ImageFit`, `IComponent`, `PdfTemplate`, `TemplateException` |
| `BlitzPdf.Text` | `TextStyle`, `TextAlignment` |
| `BlitzPdf.Images` | `Image`, `SvgImage`, `ImageFormatException` |
| `BlitzPdf.Charts` | `ChartSeriesType`, `ChartLegendPosition`, `ChartStacking`, `SparklinePoints`, `SparklineType` |
| `BlitzPdf.Barcodes` | `QrErrorCorrection` |
| `BlitzPdf.Fonts` | `FontLibrary`, `FontFace`, `FontFormatException` |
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
document.Info.Title = "...";                         // Author, Subject, Keywords, Creator, CreationDate, ModifiedDate
document.TextStyle = document.TextStyle.WithSize(10); // default: Lato 12 pt, black
document.Fonts = fontLibrary;                        // default: FontLibrary.Default
document.Compression = CompressionLevel.Optimal;     // default: Fastest
document.AddPage(PageSize.A4, 40, page => { });      // a section; it uses as many pages as needed
document.AddPage(page => { });                       // A4 portrait, margin 28
document.Save(path); document.WriteTo(stream); byte[] pdf = document.ToArray();

page.Size = PageSize.A4.Landscape();                 // A3 A4 A5 A6 Letter Legal, FromMillimeters(w, h), new PageSize(w, h)
page.Margin = 40;                                    // Margins.Symmetric(vertical, horizontal), new Margins(top, right, bottom, left)
page.Background = Color.FromHex("#FFFDF7");
page.TextStyle = s => s.WithSize(9);
page.RestartPageNumbers = true;
page.Backdrop = (layers, info) => layers.Layer().AlignCenter().AlignMiddle().Text("DRAFT"); // info: Number, Count, IsFirst, IsLast
Box header = page.Header, content = page.Content, footer = page.Footer;
```

### Box

| Group | Methods |
|---|---|
| Spacing | `Padding`, `Margin`: `(all)`, `(vertical, horizontal)`, `(top, right, bottom, left)`; also `...Top`, `...Right`, `...Bottom`, `...Left`, `...Vertical`, `...Horizontal` |
| Paint | `Background("#hex" or Color)`, `Border(width, Color?)`, `BorderTop`, `BorderRight`, `BorderBottom`, `BorderLeft`, `BorderColor(Color)` |
| Size | `Width`, `Height`, `MinWidth`, `MaxWidth`, `MinHeight`, `MaxHeight` |
| Alignment | `AlignLeft`, `AlignCenter`, `AlignRight`, `AlignTop`, `AlignMiddle`, `AlignBottom` |
| Behavior | `KeepTogether()`, `Link(uri)`, `Bookmark(title, level = 0)`, `TextStyle(s => ...)` |
| Content | `Text(string, style?, alignment?)`, `Text(text => ...)`, `Image(image, fit)`, `Svg(svg, fit)`, `Column`, `Row`, `Table`, `Chart`, `Sparkline(values, options?)`, `QrCode(text, errorCorrection, color?)`, `Code128(text, color?, showText)`, `Ean13(digits, color?, showText)`, `LineHorizontal(thickness, Color?)`, `LineVertical(thickness, Color?)`, `PageBreak()`, `Component(component)`, `Empty()` |

Border and line colors are of type `Color`, not text: `BorderBottom(1, Color.FromHex("#CCCCCC"))`. All sides of a box
have one border color.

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
`Italicized`, `Underlined`, `StruckThrough`, `WithLetterSpacing(em)`, `WithLineHeight(factor)`. `\n` starts a new line,
`\u00A0` is a space without a break. Text in a box with `AlignRight()` is right-aligned.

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
    });
});
```

### Images and codes

<!-- snippet kind=program -->
```csharp
using BlitzPdf;
using BlitzPdf.Barcodes;
using BlitzPdf.Images;

var logo = Image.FromFile("logo.png");               // JPEG or PNG; also FromBytes, FromStream
var icon = SvgImage.Parse("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 10'><circle cx='5' cy='5' r='5'/></svg>");

var document = new PdfDocument();
document.AddPage(page => page.Content.Row(row =>
{
    row.Spacing = 10;
    row.Constant(60).Image(logo);
    row.Constant(60).Height(40).Image(logo, ImageFit.Area);   // Width (default), Height, Area, Stretch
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
FontLibrary.Default.Register("fonts/Roboto-Regular.ttf");   // once, at startup; one file per weight and style
FontLibrary.Default.Register("fonts/Roboto-Bold.ttf");
FontLibrary.Default.SetFallbackFamilies("Noto Sans");       // for characters missing in the font of the text
document.TextStyle = document.TextStyle.WithFont("Roboto");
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
| Text, column, table | Continues on the next page; the table header is repeated. |
| `Row`, image, SVG, chart, barcode, line, box with `Height`, `MinHeight` or `KeepTogether()` | Moves to the next page as a whole; throws a `LayoutException` if it is higher than an empty page. |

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

- Structure: `<document>` → `<styles>`, `<let>`, `<component>`, `<page>` → `<header>`, `<content>`, `<footer>`.
- Elements: `text`, `span`, `br`, `page-number`, `total-pages`, `box`, `column`, `stack`, `row` + `col width`, `table columns` +
  `thead`, `tr`, `td colspan`, `grid columns`, `image src fit`, `svg src fit`, `qr value`, `barcode value type`,
  `chart` + `series`, `sparkline values`, `line`, `page-break`, `empty`, `use component`.
- Control: `foreach item in index zebra`, `if test`, `else`, `let name value`, `set name value`.
- Box attributes: `padding`, `margin` (1–4 numbers, `-top` and so on), `width`, `height`, `min-`/`max-` sizes,
  `background`, `border="0.5 #CCC"`, `border-bottom`, `align="right middle"`, `link`, `bookmark`, `keep-together`.
- Text attributes (inherited): `size`, `bold`, `weight`, `italic`, `underline`, `strike`, `color`, `font`,
  `letter-spacing`, `line-height`, `style`. `text-align` belongs to `text`.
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
| `LayoutException` | Something that cannot be split is larger than a page. See rules 8, 9 and 10. Also constant widths that add up to more than the page. |
| `KeyNotFoundException`: Font family is not registered | Register the file, or fix the name in `WithFont`. |
| `ArgumentOutOfRangeException` | A negative or infinite size, or a relative weight of 0. |
| `TemplateException` | See the file, line and column in the message. |
| Synchronous operations are disallowed | ASP.NET Core: use `ToArray()`. |

## Not supported

Editing, merging, signing, encrypting or filling in existing PDF files; HTML conversion; PDF/A and tagged PDF; form
fields; right-to-left text; row spans; automatic table column widths; rotated content; rounded corners and shadows of
boxes (draw them with SVG); transparent colors; GIF and WebP images. Say so when a user asks for one of these, instead
of inventing a method.
