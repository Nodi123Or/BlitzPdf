# Advanced layout

[Layout](layout.md) explains boxes, columns, rows and page flow. This page has the tools that you need less often.

- [The order of the layers](#the-order-of-the-layers)
- [Size that follows the space](#size-that-follows-the-space)
- [Transformations](#transformations)
- [Layers and drawing order](#layers-and-drawing-order)
- [A heading that repeats on every page](#a-heading-that-repeats-on-every-page)
- [Content on some pages only](#content-on-some-pages-only)
- [Text in several columns](#text-in-several-columns)
- [Elements in a line](#elements-in-a-line)
- [Sections and links inside the document](#sections-and-links-inside-the-document)
- [Where content was drawn](#where-content-was-drawn)
- [Dynamic components](#dynamic-components)
- [Lazy content](#lazy-content)
- [Tools for designing](#tools-for-designing)
- [Right-to-left content](#right-to-left-content)

## The order of the layers

The order of the styling calls on a box does not matter. A box always applies them in this order, from the outside in:

| | Layer | Methods |
|---:|---|---|
| 1 | Visibility and paging | `ShowIf`, `ShowOnce`, `SkipOnce`, `Repeat`, `StopPaging` |
| 2 | Drawing order | `ZIndex` |
| 3 | Transformations | `Offset`, then `Rotate`, `RotateLeft` / `RotateRight`, `Scale`, `Flip...`, `ScaleToFit` |
| 4 | Use of the space | `Extend...`, `Shrink...`, `Unconstrained` |
| 5 | Size | `Width`, `Height`, `Min...`, `Max...`, `AspectRatio` |
| 6 | Margin | `Margin...` |
| 7 | Page flow | `ShowEntire`, `KeepTogether`, `EnsureSpace` |
| 8 | Names | `Bookmark`, `Section`, `CapturePosition`, `DebugPointer`, `DebugArea` |
| 9 | Paint | `Shadow`, `Background...`, `Border...`, `CornerRadius` |
| 10 | Padding | `Padding...` |
| 11 | Link | `Link`, `SectionLink` |
| 12 | Alignment | `Align...` |
| 13 | Content | `Text`, `Column`, `Image`, ... |

So `Rotate(10).Padding(8)` and `Padding(8).Rotate(10)` are the same: a rotated box with a padding inside. When you
need another order, `Nested()` starts a new box inside the box and returns it:

<!-- snippet kind=fragment image=nested.png -->
```csharp
container.Row(row =>
{
    row.Spacing = 20;

    // One box: the frame turns with the text.
    row.Relative().Height(50).Border(1).Padding(8).Rotate(-6).Text("One box");

    // Two boxes: the frame stays, the text inside turns.
    row.Relative().Height(50).Border(1).Padding(8).Nested().Rotate(-6).Text("Nested()");
});
```

![A turned frame and a turned text inside a frame](images/nested.png)

`Element(box => ...)` does the same for code that takes a box: `container.Padding(10).Element(ComposeAddress)`.

## Size that follows the space

| Method | |
|---|---|
| `AspectRatio(ratio)` | The box keeps this ratio of width to height. It takes the full width, and the height follows. `AspectRatio(ratio, ImageFit.Height)` takes the full height, `ImageFit.Area` the largest size that fits. |
| `Extend()`, `ExtendHorizontal()`, `ExtendVertical()` | The box takes all the space that it is offered, whatever its content needs. |
| `Shrink()`, `ShrinkHorizontal()`, `ShrinkVertical()` | The box takes only the space that its content needs. |
| `Unconstrained()` | The content is laid out without limits and may stick out. The box itself takes no space. |

<!-- snippet kind=fragment image=aspect-ratio.png -->
```csharp
container.Row(row =>
{
    row.Spacing = 10;
    row.Relative().AspectRatio(1).Background("#DCEAF7").AlignCenter().AlignMiddle().Text("1 : 1");
    row.Relative(2).AspectRatio(2).Background("#D5F0E3").AlignCenter().AlignMiddle().Text("2 : 1");
    row.Relative().Border(1).ShrinkVertical().Background("#FCE8D5").Padding(4).Text("ShrinkVertical()");
});
```

![Two boxes with a fixed ratio and one that shrinks](images/aspect-ratio.png)

The items of a row are as high as the highest one. `ShrinkVertical()` keeps the background of the third item as high
as its text.

## Transformations

<!-- snippet kind=fragment image=transformations.png -->
```csharp
container.Padding(10).Row(row =>
{
    row.Spacing = 18;
    row.Auto().Apply(Tile).Text("plain");
    row.Auto().Offset(6, 10).Apply(Tile).Text("Offset");
    row.Auto().Rotate(12).Apply(Tile).Text("Rotate");
    row.Auto().Scale(0.6).Apply(Tile).Text("Scale");
    row.Auto().FlipHorizontal().Apply(Tile).Text("Flip");
    row.Auto().RotateLeft().Text("RotateLeft", s => s.WithSize(9));

    static void Tile(Box box) => box.Width(52).Height(44).Background("#DCEAF7").AlignCenter().AlignMiddle().TextStyle(s => s.WithSize(9));
});
```

![A box that is moved, rotated, scaled, mirrored and turned](images/transformations.png)

| Method | Layout |
|---|---|
| `Offset(x, y)` | Draws the box moved to the right and down. The layout does not change: the box keeps its place, and other content does not make room. |
| `Rotate(degrees)` | Turns the box clockwise around its top left corner. The layout does not change. |
| `RotateRight()`, `RotateLeft()` | Turns the box by 90° **and** lays it out in the turned space: width and height change places. Text then runs from top to bottom, or from bottom to top. |
| `Scale(factor)`, `Scale(horizontal, vertical)`, `ScaleHorizontal`, `ScaleVertical` | Draws the box larger or smaller. The content is laid out in the space divided by the factor, so the scaled result fits. |
| `ScaleToFit()` | Makes the content smaller until all of it fits into the space. It never makes it larger, and the content is then not split over pages. |
| `FlipHorizontal()`, `FlipVertical()`, `FlipOver()` | Mirrors the box in the space it takes: its own `Width` and `Height` when it has them, otherwise the space it is given. |

## Layers and drawing order

`Layers` draws several boxes over each other in the same space. Exactly one of them is the `PrimaryLayer()`: it
decides the size, and it is the one that continues on the next page. Layers that are added before it are below it,
and layers added after it are above it.

<!-- snippet kind=fragment image=layers.png width=300 -->
```csharp
container.Layers(layers =>
{
    layers.PrimaryLayer().Image(photo);
    layers.Layer().AlignBottom().Background(Color.Black.WithAlpha(0.55)).Padding(6)
        .Text("A caption over the photo", s => s.WithColor(Color.White).WithSize(10));
    layers.Layer().AlignRight().AlignTop().Padding(6)
        .Nested().Background(Colors.Red.Medium).CornerRadius(8).Padding(2, 8).Text("NEW", s => s.WithColor(Color.White).WithSize(9).Bold());
});
```

![A photo with a caption and a badge over it](images/layers.png)

Layers without a primary layer throw an `InvalidOperationException`. For layers over the whole page, see
[backgrounds and watermarks](pages.md#backgrounds-and-watermarks).

Content is normally drawn in the order of the document. `ZIndex(n)` changes that for one box: boxes with a higher
number are painted over those with a lower one, wherever they are on the page. The default is 0, and negative numbers
go below everything else.

## A heading that repeats on every page

`Decoration` has three parts. `Content` flows over pages; `Before` and `After` are drawn above and below it on every
page that it reaches:

<!-- snippet kind=program image=decoration.png pages=2 scale=1.3 -->
```csharp
using BlitzPdf;

var terms = string.Join("\n", Enumerable.Range(1, 40).Select(i => $"{i}. A condition of delivery and payment."));

var document = new PdfDocument();
document.AddPage(PageSize.A6, 24, page => page.Content.Column(column =>
{
    column.Spacing = 8;
    column.Item().Text("Order 2026-0042", s => s.WithSize(16).Bold());
    column.Item().Decoration(decoration =>
    {
        decoration.Before.Background("#1F4E79").Padding(5).Row(row =>
        {
            row.Relative().Text("Terms", s => s.WithColor(Color.White).Bold());
            row.Constant(70).SkipOnce().AlignRight().Text("continued", s => s.WithColor(Color.White).Italicized());
        });
        decoration.Content.Padding(5).Text(terms, s => s.WithSize(9));
        decoration.After.BorderTop(0.5).PaddingTop(2).Text("Version 3 of the terms", s => s.WithSize(7));
    });
}));
```

![A block whose heading repeats on the second page](images/decoration.png)

A table already repeats its [header and footer](tables.md#header-and-footer), and a page its
[header and footer](pages.md#header-and-footer). `Decoration` gives the same to any other content.

## Content on some pages only

These methods matter in content that is drawn on more than one page: page headers and footers, the parts of a
`Decoration`, and boxes that are split.

| Method | |
|---|---|
| `ShowOnce()` | Shown only on the first page where it appears. |
| `SkipOnce()` | Left out on the first page and shown on the following ones, like "continued" in the example above. |
| `Repeat()` | Drawn again on every page that its container reaches, for example a label next to a long text in a row. |
| `StopPaging()` | Shows what fits on the current page and drops the rest. |
| `ShowIf(condition)` | With `false`, the box and everything in it does not exist. |
| `ShowIf(page => ...)` | Shown on the pages for which the function returns `true`. |

The function of `ShowIf` gets a `PagePosition`: `PageNumber` (the printed number), `TotalPages` and `DocumentPage`
(counted through the whole document, from 1). `TotalPages` is known in headers and footers. In the content of a page
it is 0, because the content is laid out before the number of pages is known.

<!-- snippet kind=program image=show-if.png pages=2 scale=1.3 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A6, 24, page =>
{
    page.Header.PaddingBottom(8).Row(row =>
    {
        row.Relative().Text("Annual report", s => s.Bold());
        row.Constant(70).ShowIf(p => p.PageNumber % 2 == 0).AlignRight().Text("even page");
    });

    page.Content.Column(column =>
    {
        column.Item().Text("First page");
        column.Item().PageBreak();
        column.Item().Text("Second page");
    });

    page.Footer.ShowIf(p => p.PageNumber < p.TotalPages).AlignRight().Text("continued on the next page", s => s.WithSize(8));
});
```

![A header part and a footer that depend on the page](images/show-if.png)

## Text in several columns

`MultiColumn` lets content flow through columns side by side, like in a newspaper:

<!-- snippet kind=fragment image=multi-column.png -->
```csharp
var article = string.Join(" ", Enumerable.Repeat("Content flows down the first column and continues at the top of the next one.", 9));

container.MultiColumn(columns =>
{
    columns.Columns = 3;
    columns.Spacing = 16;
    columns.BalanceHeight = true;
    columns.Spacer.AlignCenter().LineVertical(0.5, Colors.Grey.Lighten1);
    columns.Content.Text(article, s => s.WithSize(9), TextAlignment.Justify);
});
```

![Text in three columns](images/multi-column.png)

| Property | Default | |
|---|---|---|
| `Columns` | 2 | Number of columns. |
| `Spacing` | 0 | Gap between the columns. |
| `BalanceHeight` | `false` | `false`: a column is filled down to the end of the space before the next one starts. `true`: on the last page, the columns are equally high. |
| `Content` | | The box whose content flows through the columns. It can hold anything that can be split: text, a column, a table. |
| `Spacer` | | A box that is drawn in every gap, for example a vertical line. |

When all columns of a page are full, the content continues in the first column of the next page.

## Elements in a line

`Inlined` places boxes one after the other, like words, and starts a new line when the width is used up. Every item
has its natural size:

<!-- snippet kind=fragment image=inlined.png width=320 -->
```csharp
string[] tags = ["invoice", "paid", "office furniture", "2026", "priority", "export", "net 14 days", "Bristol"];

container.Inlined(inlined =>
{
    inlined.Spacing = 6;
    foreach (var tag in tags)
        inlined.Item().Background("#DCEAF7").CornerRadius(9).Padding(3, 9).Text(tag, s => s.WithSize(10));
});
```

![Tags that wrap to two lines](images/inlined.png)

| Property | |
|---|---|
| `Spacing`, `HorizontalSpacing`, `VerticalSpacing` | The gap between items of a line, and between lines. |
| `Alignment` | `InlinedAlignment.Left` (default), `Center`, `Right`, `Justify` (the free space goes between the items) or `SpaceAround` (equal space around every item). |
| `LineAlignment` | Where items of different heights sit in their line: `VAlign.Top` (default), `Middle` or `Bottom`. |

## Sections and links inside the document

`Section("name")` names a part of the document. `SectionLink("name")` makes a box that jumps there when it is clicked,
and a rich text can print the pages of a section. Together they make a table of contents:

<!-- snippet kind=program image=sections-toc.png pages=2 scale=1.3 -->
```csharp
using BlitzPdf;

string[] chapters = ["Summary", "Results", "Outlook"];

var document = new PdfDocument();
document.AddPage(PageSize.A6, 24, page =>
{
    page.Content.Column(column =>
    {
        column.Spacing = 6;
        column.Item().Text("Contents", s => s.WithSize(16).Bold());
        foreach (var chapter in chapters)
        {
            column.Item().SectionLink(chapter).Row(row =>
            {
                row.Relative().Text(chapter, s => s.WithColor("#1A73E8"));
                row.Auto().Text(text => text.BeginPageNumberOfSection(chapter));
            });
        }

        foreach (var chapter in chapters)
        {
            column.Item().PageBreak();
            column.Item().Section(chapter).Column(part =>
            {
                part.Item().Text(chapter, s => s.WithSize(16).Bold());
                part.Item().Text($"The text of the chapter \"{chapter}\".");
            });
        }
    });

    page.Footer.AlignCenter().Text(text => text.PageNumber());
});
```

![A table of contents and the first chapter](images/sections-toc.png)

| Method of a rich text | Prints |
|---|---|
| `BeginPageNumberOfSection(name)` | The page on which the section starts. |
| `EndPageNumberOfSection(name)` | The page on which it ends. |
| `PageNumberWithinSection(name)` | The current page, counted from the first page of the section. |
| `TotalPagesWithinSection(name)` | The number of pages of the section. |
| `SectionLink(text, name)` | Text that jumps to the section, also to one in a file that is [merged later](operations.md#bookmarks-and-links); see [links inside a text](text-and-fonts.md#links-and-elements-inside-a-text). |

All of them take a style and a [number format](pages.md#page-numbers) like `PageNumber`. The section may come later
in the document than the text that prints its page. A document that uses these numbers is laid out twice, so it takes
about twice as long to create.

A section is not the same as a bookmark: `Bookmark` adds an entry to the outline of the viewer, `Section` is a target
inside the pages. A heading can have both.

## Where content was drawn

`CapturePosition("name")` records where a box ends up. After the document was saved, `CapturedPositions` has the page
and the rectangle, in points from the top left corner of the page. This is how you find the place for a signature
field or a stamp that another program adds later:

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A5, 40, page => page.Content.Column(column =>
{
    column.Spacing = 20;
    column.Item().Text("Please sign below.");
    column.Item().CapturePosition("signature").Width(180).Height(50).Border(0.5).Empty();
}));

var pdf = document.ToArray();

ContentPosition place = document.CapturedPositions["signature"][0];
Console.WriteLine($"Page {place.PageNumber}: {place.X:0}, {place.Y:0}, {place.Width:0} × {place.Height:0}");   // Page 1: 40, 74, 180 × 50
```

A box that is split over pages has one entry for each page. The positions are those of the last time the document was
written; before that the dictionary is empty.

## Dynamic components

A dynamic component is composed again for every page, by code that knows the page number and how much space is left.
This is the tool for a subtotal at the end of every page, or for anything else that depends on where a page ends.

<!-- snippet kind=program image=dynamic.png pages=2 scale=1.3 -->
```csharp
using BlitzPdf;

var lines = Enumerable.Range(1, 40).Select(i => (Name: $"Position {i}", Amount: 10m * i)).ToList();

var document = new PdfDocument();
document.TextStyle = document.TextStyle.WithSize(9);
document.AddPage(PageSize.A6, 24, page => page.Content.Dynamic(new LinesWithSubtotal(lines)));

sealed class LinesWithSubtotal(IReadOnlyList<(string Name, decimal Amount)> lines) : IDynamicComponent<int>
{
    public int State { get; set; }      // the index of the first line of the page

    public DynamicContent Compose(DynamicContext context)
    {
        // Add lines for as long as the result fits on this page.
        var first = State;
        var count = 1;
        var block = Compose(context, first, count);
        while (first + count < lines.Count && Compose(context, first, count + 1) is var larger && larger.Height <= context.AvailableHeight)
            (block, count) = (larger, count + 1);

        State = first + count;
        return new DynamicContent { Content = block, HasMoreContent = State < lines.Count };
    }

    private DynamicBlock Compose(DynamicContext context, int first, int count) => context.CreateElement(box => box.Column(column =>
    {
        var shown = lines.Skip(first).Take(count).ToList();
        foreach (var line in shown)
        {
            column.Item().Row(row =>
            {
                row.Relative().Text(line.Name);
                row.Auto().Text($"{line.Amount:N2}");
            });
        }
        column.Item().BorderTop(1).AlignRight().Text($"Subtotal of page {context.PageNumber}: {shown.Sum(l => l.Amount):N2}", s => s.Bold());
    }));
}
```

![Two pages, each with its own subtotal](images/dynamic.png)

- `State` is everything that the component remembers between pages. It must be a value type (a number, a `struct`),
  because the layout tries a page before it draws it and then sets the state back.
- `Compose` is called more than once for a page, each time with the state that the page started with. It must return
  the same content for the same state.
- `context.CreateElement` builds content and measures it at `AvailableWidth`. The result has a `Width` and a `Height`
  to compare with `AvailableHeight`.
- `context.PageNumber` is the printed page number. `context.TotalPages` is 0 in the content of a page, where the
  number of pages is not known yet.
- Return `HasMoreContent = true` to be called again for the next page.

## Lazy content

`Lazy` composes its content only when the layout reaches it, and releases it as soon as it is drawn. A very long
document made of many such parts needs memory for one part at a time:

<!-- snippet kind=fragment -->
```csharp
container.Column(column =>
{
    foreach (var customer in Enumerable.Range(1, 500))
        column.Item().Lazy(box => box.Text($"Statement for customer {customer}"));
});
```

`LazyWithCache` keeps the composed content. Use it for content that is drawn more than once, for example in a header.
Tables and columns with many items already work this way on their own; see [Performance](performance.md).

## Tools for designing

<!-- snippet kind=fragment image=debug-placeholder.png -->
```csharp
Placeholders.Seed(7);       // the same made-up values on every run

container.Column(column =>
{
    column.Spacing = 8;
    column.Item().Row(row =>
    {
        row.Spacing = 8;
        row.Constant(90).Height(60).Placeholder("logo");
        row.Relative().DebugArea("address").Padding(12, 4).Column(address =>
        {
            address.Item().Text(Placeholders.Name(), s => s.Bold());
            address.Item().Text(Placeholders.Email());
            address.Item().Text(Placeholders.PhoneNumber());
        });
    });
    column.Item().Text(Placeholders.Sentence());
});
```

![A placeholder, a marked area and made-up text](images/debug-placeholder.png)

| | |
|---|---|
| `Placeholder(label?)` | Content: a gray area that stands for something that is not there yet. It fills the box. |
| `DebugArea(label?, color?)` | Marks the space of a box with a color and a label. The default color is red. |
| `DebugPointer("name")` | Gives a box a name that appears in the message of a `LayoutException`; see [Troubleshooting](troubleshooting.md#something-does-not-fit). |
| `Placeholders` | Made-up values: `LoremIpsum()`, `Label()`, `Sentence()`, `Question()`, `Paragraph()`, `Paragraphs()`, `Name()`, `Email()`, `PhoneNumber()`, `WebpageUrl()`, `Integer()`, `Decimal()`, `Percent()`, `Price()`, `ShortDate()`, `Time()`, `DateTime()`, `Color()`, `BackgroundColor()`. |

The values of `Placeholders` are random. `Placeholders.Seed(n)` restarts the generator, so the values that follow are
the same on every run. The [live preview](preview.md) shows every box of a page with its size, without any change to
the code.

## Right-to-left content

`ContentFromRightToLeft()` turns the direction of everything inside a box: the first item of a row and the first
column of a table are on the right, `AlignStart()` means right, and text is aligned to the right unless it has its own
alignment.

<!-- snippet kind=fragment image=rtl-content.png -->
```csharp
container.ContentFromRightToLeft().Column(column =>
{
    column.Spacing = 8;
    column.Item().Row(row =>
    {
        row.Spacing = 8;
        row.Constant(70).Background("#FCE8D5").Padding(6).Text("first");
        row.Relative().Background("#DCEAF7").Padding(6).Text("second");
    });
    column.Item().Table(table =>
    {
        table.Columns("60", "*", "60");
        table.CellStyle = cell => cell.Border(0.5).Padding(4);
        table.Row("1", "2", "3");
    });
    column.Item().AlignStart().Text("AlignStart()");
    column.Item().AlignEnd().Text("AlignEnd()");
    column.Item().ContentFromLeftToRight().Text("ContentFromLeftToRight()");
});
```

![A row, a table and texts from right to left](images/rtl-content.png)

This is about the layout. The direction of the letters inside a text is found from the text itself; see
[right-to-left text](text-and-fonts.md#right-to-left-and-complex-scripts). For a document in Arabic or Hebrew, put
`ContentFromRightToLeft()` on `page.Header`, `page.Content` and `page.Footer`.
