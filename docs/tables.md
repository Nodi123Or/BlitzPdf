# Tables

- [Simple tables](#simple-tables)
- [Columns](#columns)
- [Cells with any content](#cells-with-any-content)
- [Column spans](#column-spans)
- [Stripes, groups and totals](#stripes-groups-and-totals)
- [Long tables](#long-tables)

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

## Column spans

`Cell(3)` covers three columns, and `HeaderCell(3)` does the same in the header. A cell that does not fit into the rest
of a row starts a new row. There are no row spans; put a column into the cell instead.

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

## Long tables

- The header is repeated on every page.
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
