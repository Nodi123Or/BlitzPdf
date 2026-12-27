# Layout

Everything on a page is a **box** (`Box`). A box has a style (size, margins, background, border, padding, alignment)
and holds **one** piece of content. Columns, rows and tables are content that creates more boxes.

- [The box](#the-box)
- [Spacing, background and border](#spacing-background-and-border)
- [Rounded corners, gradients and shadows](#rounded-corners-gradients-and-shadows)
- [Column](#column)
- [Row](#row)
- [Size](#size)
- [Alignment](#alignment)
- [How content flows over pages](#how-content-flows-over-pages)
- [Page breaks and keeping content together](#page-breaks-and-keeping-content-together)
- [Links and bookmarks](#links-and-bookmarks)
- [Reusable parts](#reusable-parts)
- [Colors](#colors)
- [More layout tools](#more-layout-tools)

## The box

<!-- snippet kind=fragment image=box.png -->
```csharp
container.Margin(12).Background("#EEF3F8").Border(2, Color.FromHex("#1F4E79")).Padding(16)
    .Text("size → margin → background and border → padding → alignment → content");
```

![A box with a margin, background, border and padding](images/box.png)

- Styling methods return the same box and can be chained.
- A content method (`Text`, `Image`, `Column`, `Row`, `Table`, `Chart`, ...) returns nothing and ends the chain.
- **The order of the styling calls does not matter.** The layers are always the same, from the outside in: size,
  margin, background and border, padding, link, alignment, content. `Padding(5).Background("#EEE")` and
  `Background("#EEE").Padding(5)` are the same box. To put a padding outside of a background, use `Margin`.
- When you need another order, or the same layer twice, call `Nested()`. It puts a new box into the box and returns
  it: `Border(1).Padding(4).Nested().Border(1).Padding(4).Text("...")` draws two frames. The
  [full order of all layers](advanced-layout.md#the-order-of-the-layers) is on the page about advanced layout.
- A second content on the same box throws an `InvalidOperationException`. Use a column or a row.
- A box is as wide as the space it gets. In a column it is as high as its content.
- **`page.Content` itself, and a row or table cell, are as high as their place allows**: a background on `page.Content`
  fills the page down to the footer, and so does a `Row` that is its direct content. Put a column into `page.Content`
  and the parts into its items, and every part gets its natural height.

## Spacing, background and border

`Padding` and `Margin` take one value (all sides), two (vertical, horizontal) or four (top, right, bottom, left):

<!-- snippet kind=fragment image=box-spacing.png -->
```csharp
container.Column(column =>
{
    column.Spacing = 8;
    column.Item().Background("#DCEAF7").Padding(6).Text("Padding(6)");
    column.Item().Background("#DCEAF7").Padding(6, 30).Text("Padding(6, 30)");
    column.Item().Background("#DCEAF7").PaddingLeft(60).Text("PaddingLeft(60)");
    column.Item().MarginHorizontal(60).Background("#FCE8D5").Padding(6).Text("MarginHorizontal(60)");
    column.Item().BorderBottom(2, Color.FromHex("#C0392B")).Padding(6).Text("BorderBottom(2, red)");
});
```

![Paddings, a margin and a border](images/box-spacing.png)

A border takes no space: the line is centered on the edge of the box. A color given with one side, as in
`BorderLeft(4, color)`, is only for that side; `Border(width, color)` and `BorderColor(color)` color all of them.
Negative values are not allowed.

## Rounded corners, gradients and shadows

<!-- snippet kind=fragment image=box-look.png -->
```csharp
container.Padding(6).Row(row =>
{
    row.Spacing = 14;
    row.Relative().Background("#DCEAF7").CornerRadius(10).Padding(10).Text("Rounded");
    row.Relative().BackgroundGradient(90, Color.FromHex("#2E86C1"), Color.FromHex("#1F4E79")).CornerRadius(12, 0, 12, 0)
        .Padding(10).Text("Gradient", s => s.WithColor(Color.White));
    row.Relative().Border(2).BorderGradient(0, Colors.Orange.Medium, Colors.Pink.Medium).CornerRadius(6)
        .Padding(10).Text("Border gradient");
    row.Relative().Background(Color.White).CornerRadius(6).Shadow().Padding(10).Text("Shadow()");
});
```

![Rounded corners, two gradients and a shadow](images/box-look.png)

| Method | |
|---|---|
| `CornerRadius(r)`, `CornerRadius(topLeft, topRight, bottomRight, bottomLeft)` | Rounds the background and the border. Also `CornerRadiusTopLeft(r)` and so on for one corner. |
| `BackgroundGradient(angle, colors...)` | A background that changes color along a line: 0 is from left to right, 90 from top to bottom. It needs at least two colors. |
| `BorderGradient(angle, colors...)` | The same for the border. Set the width with `Border(width)`. |
| `BorderAlign(BorderAlignment.Inside)` | Draws the border inside the edge. `Outside` draws it outside, `Middle` (the default) half and half. |
| `Shadow(offsetX, offsetY, blur, spread, color)` | A shadow behind the box. The defaults are 0, 2, 6, 0 and black with 25 % opacity. `Shadow(new BoxShadow { ... })` takes the same values as an object. |

A shadow and an outside border are drawn outside of the box and take no space, so leave room for them with a margin
or a padding of the parent. A blurred shadow is built from layers of transparent color.

## Column

A column places its items one below the other. `Spacing` is the gap between them:

<!-- snippet kind=fragment image=column.png -->
```csharp
string[] steps = ["Install the package", "Describe the document", "Save it"];

container.Column(column =>
{
    column.Spacing = 5;
    column.Item().Text("Three steps", s => s.WithSize(14).Bold());
    foreach (var step in steps)
        column.Item().Background("#F2F5F8").Padding(6).Text(step);
});
```

![A column of items](images/column.png)

## Row

A row places its items side by side. Each item says how wide it is:

<!-- snippet kind=fragment image=row.png -->
```csharp
container.Row(row =>
{
    row.Spacing = 8;
    row.Constant(90).Background("#FCE8D5").Padding(8).Text("Constant(90)");
    row.Auto().Background("#D5F0E3").Padding(8).Text("Auto()");
    row.Relative().Background("#DCEAF7").Padding(8).Text("Relative()");
    row.Relative(2).Background("#DCEAF7").Padding(8).Text("Relative(2)");
});
```

![A row with four kinds of widths](images/row.png)

| Item | Width |
|---|---|
| `Constant(points)` | Exactly this width. |
| `Auto()` | The natural width of the content. |
| `Relative(weight = 1)` | A share of the width that the other items leave. |
| `Col("90")`, `Col("auto")`, `Col("2*")` | The same, as text. |

All items of a row are as high as the highest one.

## Size

| Method | Meaning |
|---|---|
| `Width(w)`, `Height(h)` | Exactly this size, margin included. |
| `MinWidth`, `MaxWidth`, `MinHeight`, `MaxHeight` | Limits for a size that follows the content. |

A box never cuts off its content. Content that is higher than a fixed `Height` does not fit, and the document fails
with a `LayoutException` that says so:

<!-- snippet kind=none -->
```text
Content does not fit in the fixed height of 30 pt (width 180 pt), page 1. Use MinHeight for "at least this high",
or MaxHeight to let the content continue on the next page.
```

- `MinHeight(h)` is "at least this high". The box grows with its content, and long content continues on the next page.
- `MaxHeight(h)` is "at most this high on one page". What does not fit continues on the next page.

Lengths are points. `40.Mm()`, `1.5.Cm()` and `2.Inch()` [convert other units](pages.md#units).
[Advanced layout](advanced-layout.md#size-that-follows-the-space) has `AspectRatio`, `Extend`, `Shrink` and
`Unconstrained`.

## Alignment

With an alignment, the content keeps its natural size and is placed inside the box. Without one, it fills the width.

<!-- snippet kind=fragment image=alignment.png -->
```csharp
container.Row(row =>
{
    row.Spacing = 8;
    row.Relative().Height(60).Background("#EEF3F8").AlignLeft().AlignTop().Text("Left, top");
    row.Relative().Height(60).Background("#EEF3F8").AlignCenter().AlignMiddle().Text("Center, middle");
    row.Relative().Height(60).Background("#EEF3F8").AlignRight().AlignBottom().Text("Right, bottom");
});
```

![Three alignments](images/alignment.png)

`Width` sets the size of the box itself, so `AlignRight().Width(200)` is a box of 200 points at the *left* edge with its
content on the right. To move a block with a fixed width to the right, put it into a row behind an empty item:

<!-- snippet kind=fragment image=align-block.png crop=page height=80 scale=2 -->
```csharp
container.Row(row =>
{
    row.Relative().Empty();
    row.Constant(200).Background("#EEF3F8").Padding(10).Text("200 points at the right edge");
});
```

![A block at the right edge](images/align-block.png)

The lines of a text inside the box follow the same horizontal alignment, unless the text has its own.

`AlignStart()` and `AlignEnd()` mean left and right, and the opposite in
[right-to-left content](advanced-layout.md#right-to-left-content).

## How content flows over pages

You describe content without thinking about pages. The content of a section fills one page after the other:

| Content | When it reaches the end of the page |
|---|---|
| Text | Continues with the next line on the next page. |
| Column | Continues with the next item. An item that can be split is split. |
| Table | Continues with the next row, repeats the header, and splits a row with long cells. |
| Row | Every item continues on the next page. Items that are finished stay empty there. |
| Image, SVG, chart, barcode, line | Moves to the next page as a whole. |
| Box with `Height` or `ShowEntire()` | Moves to the next page as a whole. |
| Box with `MinHeight` | Moves to the next page when the minimum height does not fit. Its content flows as usual. |
| Box with `KeepTogether()` | Moves to the next page as a whole when it fits there; otherwise it is split as usual. |

The background and border of a split box are drawn on every page around the part that is there.

Something that must stay whole has to fit on one page. An image, a box with a `Height` or a `ShowEntire()` block that
is higher than the content area of an empty page throws a `LayoutException`.

## Page breaks and keeping content together

<!-- snippet kind=program image=page-flow.png pages=2 scale=1.3 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A6, 24, page => page.Content.Column(column =>
{
    column.Spacing = 8;
    column.Item().Text("Chapter 1", s => s.WithSize(18).Bold());
    column.Item().Text("A short chapter.");
    column.Item().PageBreak();
    column.Item().Text("Chapter 2", s => s.WithSize(18).Bold());
    column.Item().KeepTogether().Border(1).Padding(8).Column(block =>
    {
        block.Item().Text("Signature", s => s.Bold());
        block.Item().Height(40).Empty();
        block.Item().LineHorizontal(0.5);
    });
}));
```

![Two pages with a page break](images/page-flow.png)

- `PageBreak()` is the content of its own item. What follows starts on a new page. When nothing follows, it does nothing,
  so a loop can end every item with a page break.
- `Empty()` is a box without content, for spacers and blank cells.

Three methods decide what happens to a block at the end of a page:

| Method | |
|---|---|
| `KeepTogether()` | The block moves to the next page instead of being split. A block that is higher than a whole page is split as usual. Use it for totals, signatures, a heading with its first paragraph. |
| `ShowEntire()` | The block is never split. If it is higher than a whole page, the document fails with a `LayoutException`. |
| `EnsureSpace(minHeight = 150)` | The block starts on the next page unless at least `minHeight` points of it fit on this one. After that it is split as usual. Use it for long content that should not start with one lonely line at the bottom of a page. |

## Links and bookmarks

<!-- snippet kind=fragment image=links.png -->
```csharp
container.Column(column =>
{
    column.Spacing = 6;
    column.Item().Bookmark("Contact").Text("Contact", s => s.WithSize(16).Bold());
    column.Item().Bookmark("Web", level: 1).Link("https://example.com")
        .Text("example.com", s => s.Underlined().WithColor("#1A73E8"));
});
```

![A heading with a bookmark and a link](images/links.png)

`Link` makes the box clickable; `https:`, `mailto:` and `tel:` all work. `Bookmark` adds an entry to the outline that
viewers show next to the pages. Level 1 is nested under the last entry of level 0.

A link can also lead to another place in the same document: name the target with `Section("name")` and link to it
with `SectionLink("name")`. See [Sections and links inside the document](advanced-layout.md#sections-and-links-inside-the-document).
For a link on a few words of a sentence, see [Links inside a text](text-and-fonts.md#links-and-elements-inside-a-text).

## Reusable parts

A method that takes a `Box` is all you need most of the time. For a part with its own data, implement `IComponent`.
For a style that you use everywhere, write an extension method:

<!-- snippet kind=program image=components.png crop=content scale=1.5 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A5.Landscape(), 30, page => page.Content.Column(column =>
{
    column.Item().Row(row =>
    {
        row.Spacing = 12;
        row.Relative().Component(new ContactCard("Ada Lovelace", "ada@example.com"));
        row.Relative().Component(new ContactCard("Grace Hopper", "grace@example.com"));
    });
}));

sealed class ContactCard(string name, string email) : IComponent
{
    public void Compose(Box box) => box.Card().Column(column =>
    {
        column.Item().Text(name, s => s.Bold());
        column.Item().Link($"mailto:{email}").Text(email, s => s.WithColor("#1A73E8"));
    });
}

static class BoxStyles
{
    public static Box Card(this Box box) =>
        box.Background("#F6F8FA").Border(0.5, Color.FromHex("#D0D7DE")).Padding(10);
}
```

![Two cards from one component](images/components.png)

`Apply` runs such a style in the middle of a chain without an extension method, and `ApplyIf` only when a condition
holds:

<!-- snippet kind=fragment -->
```csharp
var overdue = true;

container.Apply(Card).ApplyIf(overdue, box => box.BorderColor(Colors.Red.Medium)).Text("Invoice 2026-0042");

static void Card(Box box) => box.Background("#F6F8FA").Border(0.5, Color.FromHex("#D0D7DE")).Padding(10);
```

For a part that is composed again for every page (a subtotal at the end of each page), see
[Dynamic components](advanced-layout.md#dynamic-components).

## Colors

`Color.FromHex("#1F4E79")`, `Color.FromHex("#18A")`, `new Color(31, 78, 121)`, `Color.Black` and `Color.White`.
`Background` and the `WithColor` method of a text style also take the hex text directly. Border and line methods take
a `Color`.

A color is opaque unless you say otherwise. `color.WithAlpha(0.5)` makes it half transparent,
`Color.FromHex("#801F4E79")` and `"#8FA0"` have the opacity in front (`#AARRGGBB`, `#ARGB`), and `Color.Transparent`
paints nothing. Also: `Color.FromRgb(31, 78, 121)`, `Color.FromArgb(128, 31, 78, 121)`, `Color.FromRgb(0x1F4E79)`
and `Color.FromArgb(0x801F4E79)`.

<!-- snippet kind=fragment image=colors.png -->
```csharp
container.Row(row =>
{
    row.Spacing = 6;
    row.Relative().Height(30).Background(Colors.Blue.Lighten4).Empty();
    row.Relative().Height(30).Background(Colors.Blue.Lighten2).Empty();
    row.Relative().Height(30).Background(Colors.Blue.Medium).Empty();
    row.Relative().Height(30).Background(Colors.Blue.Darken2).Empty();
    row.Relative().Height(30).Background(Colors.Blue.Darken4).Empty();
    row.Relative().Height(30).Background(Colors.Blue.Accent2).Empty();
    row.Relative().Height(30).Background(Colors.Blue.Medium.WithAlpha(0.3)).Empty();
});
```

![Shades of blue and a transparent one](images/colors.png)

`Colors` has the Material Design palette: `Red`, `Pink`, `Purple`, `DeepPurple`, `Indigo`, `Blue`, `LightBlue`, `Cyan`,
`Teal`, `Green`, `LightGreen`, `Lime`, `Yellow`, `Amber`, `Orange`, `DeepOrange`, `Brown`, `Grey` and `BlueGrey`, each
with the shades `Lighten5` to `Lighten1`, `Medium` and `Darken1` to `Darken4`. All except `Brown`, `Grey` and
`BlueGrey` also have `Accent1` to `Accent4`. `Colors.Black`, `Colors.White` and `Colors.Transparent` complete it.

## More layout tools

[Advanced layout](advanced-layout.md) describes what most documents do not need every day:

| | |
|---|---|
| [Transformations](advanced-layout.md#transformations) | `Offset`, `Rotate`, `RotateLeft`, `RotateRight`, `Scale`, `ScaleToFit`, `Flip...` |
| [Layers](advanced-layout.md#layers-and-drawing-order) | Content over other content, `ZIndex`. |
| [Repeated parts](advanced-layout.md#a-heading-that-repeats-on-every-page) | `Decoration`, `ShowOnce`, `SkipOnce`, `Repeat`, `StopPaging`, `ShowIf`. |
| [Columns of text](advanced-layout.md#text-in-several-columns) | `MultiColumn`, like a newspaper. |
| [Tags and badges](advanced-layout.md#elements-in-a-line) | `Inlined`: elements one after the other that wrap to new lines. |
| [Navigation](advanced-layout.md#sections-and-links-inside-the-document) | `Section`, `SectionLink`, a table of contents with page numbers. |
| [Code that runs for every page](advanced-layout.md#dynamic-components) | `Dynamic`, `Lazy`, `CapturePosition`. |
| [Tools for designing](advanced-layout.md#tools-for-designing) | `DebugArea`, `DebugPointer`, `Placeholder`, `Placeholders`. |
| [Right-to-left content](advanced-layout.md#right-to-left-content) | `ContentFromRightToLeft`, `AlignStart`, `AlignEnd`. |
