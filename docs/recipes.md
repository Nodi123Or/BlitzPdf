# Recipes

Short, complete answers. `container` stands for an item of a column (`column.Item()`).

- [Label and value](#label-and-value)
- [Text at the left and right edge](#text-at-the-left-and-right-edge)
- [Bulleted list](#bulleted-list)
- [Card with a colored edge](#card-with-a-colored-edge)
- [Key figures](#key-figures)
- [Two columns of text](#two-columns-of-text)
- [Photo grid](#photo-grid)
- [Signature lines](#signature-lines)
- [Progress bar](#progress-bar)
- [Every customer on a new page](#every-customer-on-a-new-page)
- [Different first page](#different-first-page)
- [Landscape appendix](#landscape-appendix)

## Label and value

<!-- snippet kind=fragment image=recipe-label-value.png -->
```csharp
var fields = new[] { ("Customer", "Contoso Design Studio"), ("Order", "2026-0042"), ("Delivery", "28 March 2026") };

container.Column(column =>
{
    column.Spacing = 3;
    foreach (var (label, value) in fields)
    {
        column.Item().Row(row =>
        {
            row.Constant(80).Text(label, s => s.WithColor("#6B7785"));
            row.Relative().Text(value, s => s.SemiBold());
        });
    }
});
```

![Labels and values](images/recipe-label-value.png)

## Text at the left and right edge

<!-- snippet kind=fragment image=recipe-edges.png -->
```csharp
container.Row(row =>
{
    row.Relative().Text("Invoice", s => s.Bold());
    row.Auto().Text("14 March 2026");
});
```

![A title and a date](images/recipe-edges.png)

## Bulleted list

<!-- snippet kind=fragment image=recipe-list.png -->
```csharp
string[] items = ["Short item", "An item with a longer text that needs more than one line and stays aligned to the text", "Last item"];

container.Column(column =>
{
    column.Spacing = 4;
    foreach (var item in items)
    {
        column.Item().Row(row =>
        {
            row.Constant(14).Text("•");
            row.Relative().Text(item);
        });
    }
});
```

![A bulleted list](images/recipe-list.png)

For a numbered list, write the number instead of the bullet.

## Card with a colored edge

<!-- snippet kind=fragment image=recipe-card.png -->
```csharp
container.Row(row =>
{
    row.Constant(4).Background("#F28E2B").Empty();
    row.Relative().Background("#FFF7EC").Padding(10).Column(column =>
    {
        column.Item().Text("Please note", s => s.Bold());
        column.Item().Text("The office is closed on 1 May.");
    });
});
```

![A note with a colored edge](images/recipe-card.png)

## Key figures

<!-- snippet kind=fragment image=recipe-figures.png -->
```csharp
var figures = new[] { ("Revenue", "287,400"), ("Orders", "1,284"), ("Returns", "2.1 %") };

container.Row(row =>
{
    row.Spacing = 10;
    foreach (var (label, value) in figures)
    {
        row.Relative().Background("#EEF3F8").Padding(10).Column(column =>
        {
            column.Item().Text(value, s => s.WithSize(18).Bold().WithColor("#1F4E79"));
            column.Item().Text(label, s => s.WithSize(9).WithColor("#6B7785"));
        });
    }
});
```

![Three key figures](images/recipe-figures.png)

## Two columns of text

A table with one row. Both columns continue on the next page when they are long:

<!-- snippet kind=fragment image=recipe-columns.png -->
```csharp
var left = string.Join(' ', Enumerable.Repeat("The left column has its own text.", 5));
var right = string.Join(' ', Enumerable.Repeat("The right column has another one.", 4));

container.Table(table =>
{
    table.Columns("*", "16", "*");
    table.Cell().Text(left, alignment: TextAlignment.Justify);
    table.Cell().Empty();
    table.Cell().Text(right, alignment: TextAlignment.Justify);
});
```

![Two columns of text](images/recipe-columns.png)

Text does not flow from the first column into the second one. For that, use
[`MultiColumn`](advanced-layout.md#text-in-several-columns).

## Photo grid

<!-- snippet kind=fragment image=recipe-grid.png -->
```csharp
var photos = Enumerable.Repeat(photo, 6).ToArray();

container.Table(table =>
{
    table.Columns("*", "*", "*");
    foreach (var image in photos)
        table.Cell().Padding(3).Height(70).Image(image, ImageFit.Area);
});
```

![Six photos in a grid](images/recipe-grid.png)

## Signature lines

<!-- snippet kind=fragment image=recipe-signature.png -->
```csharp
container.KeepTogether().PaddingTop(40).Row(row =>
{
    row.Spacing = 40;
    foreach (var role in new[] { "Customer", "Contractor" })
        row.Relative().BorderTop(0.5).PaddingTop(4).Text(role, s => s.WithSize(9));
});
```

![Two signature lines](images/recipe-signature.png)

## Progress bar

<!-- snippet kind=fragment image=recipe-progress.png -->
```csharp
const double Done = 0.65;

container.Height(10).Background("#E1E4E8").Row(row =>
{
    row.Relative(Done).Background("#59A14F").Empty();
    row.Relative(1 - Done).Empty();
});
```

![A progress bar](images/recipe-progress.png)

The weight of a relative item must be greater than zero. Leave the item out for 0 % and 100 %.

## Every customer on a new page

Page numbers start again for every customer:

<!-- snippet kind=program image=recipe-letters.png pages=2 scale=1 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
foreach (var customer in new[] { "Contoso Design Studio", "Fabrikam Ltd." })
{
    document.AddPage(PageSize.A5, 40, page =>
    {
        page.RestartPageNumbers = true;
        page.Header.PaddingBottom(20).Text(customer, s => s.WithSize(16).Bold());
        page.Content.Text("Dear customer, ...");
        page.Footer.Text(text =>
        {
            text.Span("Page ");
            text.PageNumber();
            text.Span(" of ");
            text.TotalPages();
        });
    });
}
```

![Two letters](images/recipe-letters.png)

## Different first page

Put what belongs to the first page at the start of the content, where it is drawn only once:

<!-- snippet kind=program image=recipe-first-page.png pages=2 scale=1 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A5, 40, page =>
{
    page.Header.AlignRight().Text("Annual report", s => s.WithSize(8));
    page.Content.Column(column =>
    {
        column.Item().PaddingVertical(60).Text("Annual report 2026", s => s.WithSize(30).Bold());
        for (var i = 1; i <= 30; i++)
            column.Item().Text($"Line {i} of the report");
    });
});
```

![A title on the first page only](images/recipe-first-page.png)

## Landscape appendix

Add another section with `AddPage(PageSize.A4.Landscape(), 30, page => ...)`; see [Sections](pages.md#sections).
