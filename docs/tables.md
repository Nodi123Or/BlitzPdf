# Tables

- [Simple tables](#simple-tables)
- [Columns](#columns)
- [Cells with any content](#cells-with-any-content)
- [Column and row spans](#column-and-row-spans)
- [Cells at a fixed place](#cells-at-a-fixed-place)
- [Stripes, groups and totals](#stripes-groups-and-totals)
- [Header and footer](#header-and-footer)
- [Long tables](#long-tables)
- [Wide tables](#wide-tables)

## Simple tables

For cells of plain text, `Header` and `Row` are enough. `HeaderCellStyle` and `CellStyle` style them:

<!-- snippet kind=fragment image=table-simple.png -->
```csharp
container.Table(table =>
{
    table.Columns("*", "*", "70");
    table.HeaderCellStyle = cell => cell.Background("#1F4E79").Padding(5).TextStyle(s => s.WithColor(Color.White).Bold());
    table.CellStyle = cell => cell.BorderBottom(0.5, Color.FromHex("#D0D7DE")).Padding(5);

    table.Header("Product", "Category", "Price");
    table.Row("Notebook A5", "Stationery", "4.90");
    table.Row("Fountain pen", "Writing", "24.00");
    table.Row("Desk lamp", "Office", "39.50");
});
```

![A simple table](images/table-simple.png)

Set the styles before the rows. They apply **only** to `Header` and `Row`, not to `HeaderCell` and `Cell`.

## Columns

`Columns` defines all columns at once: `"70"` is 70 points, `"*"` a share of the remaining width and `"2.5*"` two and a
half shares. `ConstantColumn(70)` and `RelativeColumn(2.5)` add a single column.

Constant columns that are together wider than the available space are an error (`LayoutException`), and so is text in a
`"*"` column for which no width is left. Use relative columns, or put the table in `ScaleToFit()`.

There are no automatic columns. The width of a column would depend on rows that may come hundreds of pages later.

## Cells with any content

`HeaderCell()` and `Cell()` return a box for anything: styled text, images, nested columns, charts or tables. Cells
fill the table from left to right, row by row. A local function keeps the style in one place:

<!-- snippet kind=fragment image=table-cells.png -->
```csharp
var products = new[]
{
    (Name: "Wireless keyboard", Sku: "KB-2041", Stock: 18, Price: 49.90m),
    (Name: "USB-C dock", Sku: "DK-1180", Stock: 0, Price: 129.00m),
    (Name: "27-inch monitor", Sku: "MN-2701", Stock: 4, Price: 289.00m),
};

container.Table(table =>
{
    table.Columns("*", "70", "70");

    table.HeaderCell().BorderBottom(1).Padding(5).Text("Product", s => s.SemiBold());
    table.HeaderCell().BorderBottom(1).Padding(5).Text("Stock", s => s.SemiBold());
    table.HeaderCell().BorderBottom(1).Padding(5).AlignRight().Text("Price", s => s.SemiBold());

    foreach (var product in products)
    {
        Cell().Column(column =>
        {
            column.Item().Text(product.Name, s => s.SemiBold());
            column.Item().Text(product.Sku, s => s.WithSize(8).WithColor("#6B7785"));
        });
        Cell().AlignMiddle().Text(product.Stock > 0 ? $"{product.Stock} pcs" : "Sold out",
            s => s.WithColor(product.Stock > 0 ? "#1E8449" : "#C0392B"));
        Cell().AlignMiddle().AlignRight().Text($"{product.Price:N2}");
    }

    Box Cell() => table.Cell().BorderBottom(0.5, Color.FromHex("#D0D7DE")).Padding(5);
});
```

![Cells with nested content](images/table-cells.png)

All cells of a row are as high as the highest one, so backgrounds and borders line up. An empty cell is
`Cell().Empty()`; do not leave cells out, or the following ones move to the left.

## Column and row spans

`Cell(3)` covers three columns, and `HeaderCell(3)` does the same in the header. A cell that does not fit into the rest
of a row starts a new row. `Cell(rowSpan: 2)` covers two rows; the cells that follow skip the places that it takes:

<!-- snippet kind=fragment image=table-spans.png -->
```csharp
container.Table(table =>
{
    table.Columns("90", "*", "70");

    Cell(rowSpan: 3).Background("#EEF3F8").AlignMiddle().Text("North", s => s.Bold());
    Cell().Text("Oslo");
    Cell().AlignRight().Text("1,840.00");
    Cell().Text("Tallinn");
    Cell().AlignRight().Text("960.00");
    Cell(columnSpan: 2).AlignRight().Text("2,800.00", s => s.Bold());

    Box Cell(int columnSpan = 1, int rowSpan = 1) => table.Cell(columnSpan, rowSpan).Border(0.5, Color.FromHex("#D0D7DE")).Padding(5);
});
```

![A cell over three rows and a cell over two columns](images/table-spans.png)

A cell that spans rows is as high as its rows together. If its own content is higher, the last of its rows is
stretched. When the rows are split over pages, the cell continues on the next page. Its text is then only on the first of
these pages; `Cell(rowSpan: 3).Repeat().Text("North")` shows it again on each page.

## Cells at a fixed place

`CellAt(row, column)` puts a cell at an exact place, whatever the order of the calls. Rows and columns count from 1,
and the optional arguments are the spans: `CellAt(row, column, columnSpan, rowSpan)`.

<!-- snippet kind=fragment image=table-cell-at.png -->
```csharp
string[] days = ["Mon", "Tue", "Wed", "Thu", "Fri"];
var bookings = new[] { (Day: 2, Hour: 1, Text: "Review"), (Day: 4, Hour: 3, Text: "Demo"), (Day: 5, Hour: 2, Text: "Planning") };

container.Table(table =>
{
    table.Columns("40", "*", "*", "*", "*", "*");

    for (var day = 0; day < days.Length; day++)
        table.CellAt(1, day + 2).Padding(4).Text(days[day], s => s.Bold());
    for (var hour = 1; hour <= 3; hour++)
        table.CellAt(hour + 1, 1).BorderTop(0.5).Padding(4).Text($"{hour + 8}:00");
    foreach (var booking in bookings)
        table.CellAt(booking.Hour + 1, booking.Day + 1).Background("#DCEAF7").Padding(4).Text(booking.Text);
});
```

![A timetable with three bookings](images/table-cell-at.png)

Places without a cell stay empty. Cells that are placed this way may overlap; the one that was added later is drawn
over the earlier one.

## Stripes, groups and totals

<!-- snippet kind=fragment image=table-groups.png -->
```csharp
var sales = new[]
{
    (Region: "North", City: "Oslo", Amount: 1840m), (Region: "North", City: "Tallinn", Amount: 960m),
    (Region: "South", City: "Lisbon", Amount: 2210m), (Region: "South", City: "Valencia", Amount: 1375m),
};

container.Table(table =>
{
    table.Columns("*", "90");
    foreach (var region in sales.GroupBy(s => s.Region))
    {
        table.Cell(2).BorderBottom(1, Color.FromHex("#1F4E79")).PaddingTop(10).PaddingBottom(3).Text(region.Key, s => s.Bold());
        var odd = false;
        foreach (var sale in region)
        {
            var background = Color.FromHex((odd = !odd) ? "#FFFFFF" : "#F2F5F8");
            table.Cell().Background(background).Padding(4).Text(sale.City);
            table.Cell().Background(background).Padding(4).AlignRight().Text($"{sale.Amount:N2}");
        }
    }
    table.Cell().BorderTop(1).Padding(4).Text("Total", s => s.Bold());
    table.Cell().BorderTop(1).Padding(4).AlignRight().Text($"{sales.Sum(s => s.Amount):N2}", s => s.Bold());
});
```

![Groups, stripes and a total](images/table-groups.png)

## Header and footer

`HeaderCell` and `Header` make the header, which is drawn at the top of the table on every page. `FooterCell` and
`Footer` make a footer, which is drawn at the bottom of the table on every page. `FooterCellStyle` styles the cells of
`Footer(...)`, like `HeaderCellStyle` those of `Header(...)`. Both can have several rows and spans.

<!-- snippet kind=fragment image=table-footer.png -->
```csharp
container.Table(table =>
{
    table.Columns("*", "80");
    table.HeaderCellStyle = cell => cell.BorderBottom(1).Padding(4).TextStyle(s => s.Bold());
    table.FooterCellStyle = cell => cell.BorderTop(1).Padding(4).TextStyle(s => s.WithSize(9).Italicized());
    table.CellStyle = cell => cell.Padding(4);

    table.Header("Product", "Price");
    table.Footer("Prices in euros, VAT included", "");
    table.Row("Notebook A5", "4.90");
    table.Row("Fountain pen", "24.00");
});
```

![A table with a header and a footer](images/table-footer.png)

The footer is the same on every page. For a subtotal of each page, see
[Dynamic components](advanced-layout.md#dynamic-components).

A table is as high as its rows. When it gets more height than that, for example in a box with a fixed
`Height`, `table.ExtendLastCellsToBottom = true` makes the cells of the last row reach down to the bottom, with their
backgrounds and borders.

## Long tables

- The header and the footer are repeated on every page.
- A row that does not fit on the page is split: each cell continues on the next page. A row whose cells cannot be split
  moves to the next page as a whole.
- Tables with thousands of rows need no special code. Rows are prepared on several threads while earlier pages are
  written, and are released when their page is done. See [Performance](performance.md).

<!-- snippet kind=program image=table-pages.png pages=2 scale=1.3 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A6, 20, page => page.Content.Table(table =>
{
    table.Columns("30", "*");
    table.HeaderCellStyle = cell => cell.Background("#1F4E79").Padding(4).TextStyle(s => s.WithColor(Color.White).Bold());
    table.CellStyle = cell => cell.BorderBottom(0.5, Color.FromHex("#D0D7DE")).Padding(4);
    table.Header("#", "Item");
    for (var i = 1; i <= 24; i++)
        table.Row($"{i}", $"Row {i} of a long table");
}));
```

![A table on two pages](images/table-pages.png)

## Wide tables

A table with more columns than fit side by side can continue below itself. `SplitColumns(1)` starts every part with the
first column again:

<!-- snippet kind=program image=table-split-columns.png -->
```csharp
using BlitzPdf;

string[] months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug"];

var document = new PdfDocument();
document.AddPage(PageSize.A6, 20, page => page.Content.Table(table =>
{
    table.Columns(["60", .. months.Select(_ => "45")]);
    table.SplitColumns(repeatedColumns: 1);
    table.HeaderCellStyle = cell => cell.Background("#1F4E79").Padding(4).TextStyle(s => s.WithColor(Color.White).Bold());
    table.CellStyle = cell => cell.BorderBottom(0.5, Color.FromHex("#D0D7DE")).Padding(4);
    table.Header(["Region", .. months]);
    foreach (var region in new[] { "North", "South", "West" })
        table.Row([region, .. months.Select((_, i) => $"{region.Length * 7 + i * 3}")]);
}));
```

![A table whose months continue in a second part](images/table-split-columns.png)

- The parts stand below each other, and on the next page when there is no room. The second argument is the space
  between them.
- Header and footer cells go with their columns. A cell that spans columns of two parts is drawn in both.
- A relative column (`*`) moves to the next part when it would get less than 40 points for each unit of its weight.
