# Data sources

In C#, a document is ordinary code: loop over your objects, query results or API responses. This page is about the
readers that come with BlitzPdf, and about data for [templates](templates.md).

- [Excel](#excel)
- [CSV](#csv)
- [Databases](#databases)
- [Working with rows](#working-with-rows)
- [Data for templates](#data-for-templates)
- [Trimming and Native AOT](#trimming-and-native-aot)

## Excel

<!-- snippet kind=none -->
```csharp
using BlitzPdf.Data;

var customers = XlsxReader.Read("customers.xlsx", new XlsxOptions { SheetName = "2026", Trim = true });
foreach (var row in customers)
    Console.WriteLine($"{row["Name"]}: {row["Revenue"]}");
```

`XlsxReader` reads `.xlsx` files without Excel. Text is `string`, numbers are `long` or `double`, and cells with a date
format are `DateTime`. An empty cell is `null`. Formulas are not calculated; you get the value that Excel saved.

| `XlsxOptions` | Default | |
|---|---|---|
| `SheetName`, `SheetIndex` | the first sheet | The index starts at 1. |
| `HasHeader` | `true` | The first row with content has the names of the columns. |
| `Trim` | `false` | Removes spaces around text. |

## CSV

<!-- snippet kind=fragment image=data-csv.png -->
```csharp
var products = CsvReader.ReadText("""
    Product;Price;Stock
    Notebook;4.90;120
    "Pen; blue";1.20;0
    """, new CsvOptions { InferTypes = true });

container.Table(table =>
{
    table.Columns("*", "70", "70");
    table.CellStyle = table.HeaderCellStyle = cell => cell.BorderBottom(0.5).Padding(4);
    table.Header([.. products.Columns]);
    foreach (var row in products)
        table.Row($"{row["Product"]}", $"{row["Price"]:N2}", $"{row["Stock"]}");
});
```

![A table from CSV data](images/data-csv.png)

`CsvReader.Read` takes a path, a stream or a `TextReader`. The separator (`,`, `;` or tab) is recognized from the first
line. Values are text unless `InferTypes` is set, so codes such as `00123` keep their zeros.

## Databases

With an object mapper, use its objects directly. For a plain query, read the rows into a `TabularData`:

<!-- snippet kind=none -->
```csharp
await using var reader = await command.ExecuteReaderAsync();
var orders = TabularData.FromDataReader(reader);            // or TabularData.FromDataTable(table)
```

## Working with rows

All readers return a `TabularData`, a list of rows with named columns:

| | |
|---|---|
| `row["Name"]`, `row[0]` | A value. Names ignore case; an unknown column gives `null`. |
| `Columns`, `Count`, `data[0]` | |
| `Where(row => row["Name"] is not null)` | Only some of the rows. |
| `Rename(("Web page", "Website"))` | Other names for columns. |

## Data for templates

`template.CreateDocument(data)` accepts anything that has fields or items:

| | |
|---|---|
| Objects | Classes, records, structs and anonymous types; public properties and fields. |
| Dictionaries | `Dictionary<string, object?>` |
| JSON | `JsonDocument`, `JsonElement`, `JsonNode` |
| Tables | `TabularData`, `DataTable` |
| Lists | Arrays and every `IEnumerable` as a field of one of the above. |

The fields of the data are the names in the template. To pass a list, give it a name:
`template.CreateDocument(new { orders })`, and then `<foreach item="order" in="orders">`. Field names ignore case,
except in dictionaries and JSON that distinguish them.

## Trimming and Native AOT

A template reads plain objects with reflection. In a trimmed or Native AOT application, mark the types that templates
read, and a source generator in the package replaces the reflection:

<!-- snippet kind=none -->
```csharp
using BlitzPdf.Data;

[PdfModel]
public sealed record OrderLine(string Description, int Quantity, decimal Price);
```

Dictionaries, JSON and tables need nothing, and neither does the C# API.
