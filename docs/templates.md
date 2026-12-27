# Templates

A template is an XML file that describes a document. Use one when the layout should change without compiling and
deploying: keep it next to the application, in a database, or let someone else edit it. A template is compiled to the
C# API when it is loaded, so it is just as fast and gives the same PDF.

- [A first template](#a-first-template)
- [Loading and rendering](#loading-and-rendering)
- [Structure](#structure)
- [Expressions](#expressions)
- [Loops, conditions and variables](#loops-conditions-and-variables)
- [Elements](#elements)
- [Attributes](#attributes)
- [Layers, repeated parts and columns](#layers-repeated-parts-and-columns)
- [Links, page numbers and elements in a text](#links-page-numbers-and-elements-in-a-text)
- [Styles and fonts](#styles-and-fonts)
- [Components](#components)
- [Charts](#charts)
- [Errors](#errors)
- [Samples](#samples)

## A first template

<!-- snippet kind=template image=template-first.png data=people crop=content scale=1.4 -->
```xml
<document size="11">
  <page size="A5" orientation="landscape" margin="30">
    <header padding-bottom="10">
      <text size="18" bold="true" color="#1F4E79">Computing pioneers</text>
    </header>
    <content spacing="4">
      <foreach item="person" in="people">
        <text>{$number}. <span bold="true">{person.Name}</span>, born {person.Born}</text>
      </foreach>
    </content>
    <footer align="right" size="8">Page <page-number /> of <total-pages /></footer>
  </page>
</document>
```

![The first template](images/template-first.png)

For autocomplete and validation in your editor, copy [`blitzpdf.xsd`](../schemas/blitzpdf.xsd) (it is also in the NuGet
package) next to the template and reference it:

<!-- snippet kind=none -->
```xml
<document xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:noNamespaceSchemaLocation="blitzpdf.xsd">
```

## Loading and rendering

<!-- snippet kind=program image=template-code.png crop=content scale=1.4 -->
```csharp
using BlitzPdf;

var template = PdfTemplate.Parse("""
    <document size="11">
      <page size="A6" margin="24">
        <content spacing="4">
          <text bold="true">{title}</text>
          <foreach item="city" in="cities"><text>{city.Name}: {city.People:N0}</text></foreach>
        </content>
      </page>
    </document>
    """);

var data = new { cities = new[] { new { Name = "Oslo", People = 717_710 }, new { Name = "Porto", People = 231_800 } } };
var variables = new Dictionary<string, object?> { ["title"] = "Cities" };

var document = template.CreateDocument(data, variables);
document.Save("cities.pdf");
```

![A list of cities](images/template-code.png)

- `PdfTemplate.Load(path)` reads a file. Images and fonts in the template are found relative to it.
- Load a template once and keep it. It can be used by any number of threads.
- The data can be an object, a dictionary, JSON, or rows from Excel, CSV or a database; see [Data sources](data.md).
- Variables are extra values next to the data, for example an `Image` or the name of the user.

### Paths from data

`<image>`, `<svg>` and `<attachment>` can take their path from the data: `src="{product.Photo}"`. Such a path must stay
in the folder of the template, because the data may come from a user. `../secret.pdf`, `C:\Windows\win.ini` or
`\\server\share\a.png` is a `TemplateException`. Allow other folders by name:

<!-- snippet kind=none -->
```csharp
var template = PdfTemplate.Load("templates/catalog.xml").AllowFolder("/data/product-photos");
```

A path written in the template itself, such as `src="../shared/logo.png"`, is not limited. A template from a string or
a stream uses its `baseDirectory`, which is the current directory when it is not given.

## Structure

<!-- snippet kind=none -->
```xml
<document title="Report" author="Analytics" culture="en-GB" size="10">
  <styles> colors, styles and fonts </styles>
  <let name="total" value="sum(items, 'Amount')" />
  <component name="card" params="title"> ... </component>
  <page size="A4" orientation="landscape" margin="40 30">
    <backdrop> ... </backdrop>
    <header> ... </header>
    <content spacing="6"> ... </content>
    <footer> ... </footer>
    <foreground> ... </foreground>
  </page>
</document>
```

| Element | Attributes |
|---|---|
| `<document>` | `title`, `author`, `subject`, `keywords`, `creator`, `producer`, `creation-date`, `modified-date`, `language`, `culture`, `image-dpi`, `image-quality`, and text attributes. Without `culture`, numbers and dates are formatted in the invariant culture. |
| `<page>` | `size`, `orientation`, `margin`, `background`, `min-size`, `max-size`, `continuous-width`, `restart-page-numbers`, and text attributes. A page can be inside a `<foreach>` or `<if>`. |
| `<header>`, `<content>`, `<footer>` | `spacing`, and all box and text attributes. Several children form a column. |
| `<backdrop>`, `<foreground>` | A layer as large as the page, [under or over](pages.md#backgrounds-and-watermarks) the header, content and footer. The same attributes and children as `<content>`. |

- `size` is the name of a [page size](pages.md#page-size-and-margins) (`A0`–`A10`, `B0`–`B10`, `C0`–`C10`, `Letter`,
  `Legal`, `Tabloid`, `Ledger`, `Executive`, `Statement`, `Folio`, `Postcard`, `ArchA`–`ArchE`, `EnvelopeDL`,
  `EnvelopeC5`, `Envelope10`) or two numbers in points: `"595 842"`.
- `min-size` and `max-size` take the same values and make a [page that follows its content](pages.md#pages-that-follow-their-content).
  `continuous-width="164"` is a page of this width that is as long as its content.
- `language` is the language of the text, for example `en-GB`.
- `image-dpi` and `image-quality` (`best`, `very-high`, `high`, `medium`, `low`, `very-low`) make
  [files with large images smaller](images-and-graphics.md#smaller-files-with-large-images).

## Expressions

An expression stands in braces, alone or inside a text: `{order.Number}`, `Total: {total:N2} EUR`.

| | |
|---|---|
| Fields | `order.Buyer.Name`, `items[0]`, `row['Web page']` |
| Values | `'text'`, `12`, `3.5`, `true`, `false`, `null` |
| Operators | `+ - * / %`, `== != < <= > >=`, `and`, `or`, `not` |
| Operators as words | `eq ne lt le gt ge`, because `<` must be escaped in XML |
| Format | `{date:yyyy-MM-dd}`, `{amount:N2}`, `{share:P0}` |
| Special | `now`, `$root` (all data); in a loop `$index` (from 0) and `$number` (from 1) |

| Function | |
|---|---|
| `count(list)`, `sum(list, 'Field')`, `min(...)`, `max(...)` | Numbers over a list. |
| `group(list, 'Field')` | Groups with `key`, `items` and `count`. |
| `first(list)`, `last(list)`, `join(list, ', ')` | |
| `empty(x)`, `coalesce(a, b)` | Test for, or replace, a missing value. |
| `upper`, `lower`, `trim`, `replace(text, old, new)`, `string(x)` | |
| `format(value, 'N2')`, `round(number, 2)` | |
| `url(text)` | Adds `https://` when it is missing. |

A missing field gives an empty text, not an error. In a condition, `null`, `false`, `0`, an empty text and an empty list
count as false.

## Loops, conditions and variables

<!-- snippet kind=template image=template-flow.png data=order crop=content scale=1.4 -->
```xml
<document size="10">
  <let name="total" value="sum(order.Items, 'Total')" />
  <page size="A5" margin="30">
    <content spacing="3">
      <foreach item="item" in="order.Items" zebra="white #F2F5F8">
        <row padding="4">
          <col width="20"><text>{$number}.</text></col>
          <col width="*"><text>{item.Description}</text></col>
          <col width="70"><text text-align="right">{item.Total:N2}</text></col>
        </row>
      </foreach>
      <if test="total gt 1000">
        <text bold="true" color="#C0392B" padding-top="6">Large order: {total:N2}</text>
      </if>
      <else>
        <text padding-top="6">Total: {total:N2}</text>
      </else>
    </content>
  </page>
</document>
```

![A striped list and a condition](images/template-flow.png)

- `<foreach item="x" in="list">` repeats its content. `index="i"` names the counter, and `zebra` alternates colors.
- `<else>` must follow its `<if>` directly.
- `<let>` declares a variable; `<set>` changes one, for example a number that runs through several groups.
- Loops and conditions work at every level: pages, content, columns of a row, rows and cells of a table, spans.

## Elements

| Element | |
|---|---|
| `<text>` | A paragraph with text, `<span>`, `<br/>`, `<a>`, `<inline>`, `<page-number/>`, `<total-pages/>`, `<section-page/>`; see [below](#links-page-numbers-and-elements-in-a-text). `text-align`: `left`, `center`, `right`, `justify`, `start`, `end`. |
| `<column spacing>`, `<stack spacing>` | One below the other. |
| `<row spacing>` with `<col width>` | Side by side; the width is a number, `auto`, `*` or `2*`. |
| `<table columns="24, *, 2*" extend-last-cells split-columns>` | With `<thead>`, `<tfoot>`, `<tr>` and `<td colspan rowspan row column>`. The head and the foot repeat on every page. `row` and `column` (from 1, always together) put a cell at a [fixed place](tables.md#cells-at-a-fixed-place). `split-columns="1"` lets a [wide table](tables.md#wide-tables) continue below itself, and repeats one column. |
| `<grid columns="3" spacing>` | Fills equal columns row by row. |
| `<box>` | One child with box attributes. |
| `<layers>` with `<layer primary>` | Boxes over each other; see [below](#layers-repeated-parts-and-columns). |
| `<decoration>` with `<before>`, `<content>`, `<after>` | Content with parts that repeat on every page. |
| `<multi-column columns column-spacing balance>` | Content that flows through columns. |
| `<inlined spacing horizontal-spacing vertical-spacing distribute line-align>` | Children one after the other, wrapping to new lines. `distribute`: `left`, `center`, `right`, `justify`, `space-around`. `line-align`: `top`, `middle`, `bottom`. |
| `<image src fit>` | `src` is an expression for an `Image` or bytes, or a path. `fit`: `width`, `height`, `area`, `stretch`, `cover`. |
| `<svg src fit>` | The same for SVG: an `SvgImage`, markup, bytes or a path. No `cover`. |
| `<qr value error-correction color>` | `L`, `M`, `Q` or `H`. |
| `<barcode value type show-text color>` | `code128` or `ean13`. |
| `<chart>`, `<sparkline>` | See [Charts](#charts). |
| `<line direction thickness color dash gradient>` | `dash="4 2"` is 4 points of line and 2 of gap. `gradient="#1F4E79 #2E86C1"` changes the color along the line. |
| `<placeholder label>` | A gray area for content that is not there yet. |
| `<page-break/>`, `<empty/>` | |
| `<use component="name">` | See [Components](#components). |

## Attributes

These work on every element that draws something. The box model is the [same as in C#](layout.md#the-box).

| Box attribute | Value |
|---|---|
| `padding`, `margin`; `-top`, `-right`, `-bottom`, `-left`, `-vertical`, `-horizontal` | One to four numbers, as in CSS. |
| `width`, `height`; `min-width`, `max-width`, `min-height`, `max-height` | Points. |
| `background`, `border`, `border-top` and so on, `border-color` | A color; `"0.5 #D0D7DE"` for a border. A color of one side is only for that side. |
| `align` | `left`, `center`, `right`, `start`, `end`, `top`, `middle`, `bottom`, or two of them: `"right middle"`. |
| `link`, `bookmark`, `bookmark-level` | |

A color is `#RRGGBB`, `#RGB`, with opacity `#AARRGGBB` or `#ARGB`, `black`, `white` or a name from `<styles>`.

The same attributes as in C#, in the groups of [Layout](layout.md) and [Advanced layout](advanced-layout.md):

| Box attribute | Value | C# |
|---|---|---|
| `radius`; `radius-top-left`, `-top-right`, `-bottom-right`, `-bottom-left` | One to four numbers (top left, top right, bottom right, bottom left). | `CornerRadius` |
| `background-gradient`, `border-gradient` | `"90 #1F4E79 #2E86C1"`: an optional angle, then two or more colors. | `BackgroundGradient`, `BorderGradient` |
| `border-align` | `middle`, `inside`, `outside` | `BorderAlign` |
| `shadow` | `"offset-x offset-y blur spread color"`, as in CSS; blur, spread and color are optional: `"0 2 6 #40000000"`. | `Shadow` |
| `aspect-ratio` | A number, optionally followed by `width`, `height` or `area`: `"1.5 area"`. | `AspectRatio` |
| `extend`, `shrink` | `true`, `horizontal`, `vertical` | `Extend...`, `Shrink...` |
| `unconstrained` | `true` | `Unconstrained` |
| `offset` | One or two numbers: `"4 8"`. | `Offset` |
| `rotate` | Degrees, clockwise. | `Rotate` |
| `turn` | `right`, `left`, `around` | `RotateRight`, `RotateLeft`, a turn by 180° |
| `scale` | One or two factors. | `Scale` |
| `scale-to-fit` | `true` | `ScaleToFit` |
| `flip` | `horizontal`, `vertical`, `both` | `Flip...` |
| `z-index` | A whole number. | `ZIndex` |
| `content-direction` | `rtl`, `ltr` | `ContentFromRightToLeft`, `ContentFromLeftToRight` |
| `keep-together`, `show-entire` | `true` | `KeepTogether`, `ShowEntire` |
| `ensure-space` | Points. | `EnsureSpace` |
| `show-once`, `skip-once`, `repeat`, `stop-paging` | `true` | `ShowOnce`, `SkipOnce`, `Repeat`, `StopPaging` |
| `show-on` | `all`, `first`, `not-first`, `last`, `not-last`, `odd`, `even`: the pages on which the element is shown. `last` and `not-last` work in headers and footers, where the number of pages is known. | `ShowIf(page => ...)` |
| `section`, `section-link` | The name of a section; the element is the target, or a link to it. | `Section`, `SectionLink` |
| `capture` | A name for `CapturedPositions`. | `CapturePosition` |
| `debug`, `debug-name` | `debug="true"` or `debug="a label"` marks the area; `debug-name` is the name in layout errors. | `DebugArea`, `DebugPointer` |

To show an element only when a condition of the data holds, use `<if>`.

Text attributes are inherited: `font`, `size`, `weight`, `bold`, `italic`, `underline`, `strike`, `color`,
`letter-spacing`, `line-height`, and those of the next table. `style` applies a named style.

| Text attribute | Value | C# |
|---|---|---|
| `font` | A family, or a list with fallback families: `"Roboto, Noto Sans"`. | `WithFont` |
| `overline` | `true` | `Overlined` |
| `decoration-color`, `decoration-thickness`, `decoration-style` | A color; a factor; `solid`, `double`, `wavy`, `dotted`, `dashed`. | `WithDecoration` |
| `position` | `super`, `sub`, `normal` | `Superscript`, `Subscript` |
| `text-background` | A color. | `WithBackground` |
| `word-spacing` | A fraction of the font size. | `WithWordSpacing` |
| `paragraph-spacing`, `first-line-indent` | Points; a negative `first-line-indent` is a hanging indent. | `WithParagraphSpacing`, `WithFirstLineIndent` |
| `tab-stops` | A list of stops: a position in points or `end`, before it optionally `left`, `center` or `right`, after it optionally the characters that fill the gap: `"120, right 200, end ."`. | `WithTabStops` |
| `text-shadow` | `"offset-x offset-y color"`: `"1.5 1.5 #999999"`. | `WithShadow` |
| `max-lines`, `ellipsis` | A number of lines; the text that ends a cut text. | `ClampLines` |
| `break-anywhere` | `true` | `WithBreakAnywhere` |
| `direction` | `auto`, `ltr`, `rtl` | `WithDirection` |
| `font-features` | OpenType tags; a minus turns a feature off: `"liga tnum -kern"`. | `EnableFontFeature`, `DisableFontFeature` |

## Layers, repeated parts and columns

<!-- snippet kind=template image=template-layout.png data=order crop=content scale=1.4 -->
```xml
<document size="10">
  <page size="A5" margin="30">
    <foreground>
      <text align="center middle" rotate="-25" size="60" bold="true" color="#22C0392B">COPY</text>
    </foreground>
    <content spacing="10">
      <layers>
        <layer background-gradient="0 #1F4E79 #2E86C1" radius="8" />
        <layer primary="true" padding="12">
          <text color="white" size="14" bold="true">Order {order.Number}</text>
        </layer>
        <layer align="right middle" padding-right="12">
          <text color="white" size="8">{order.IssueDate:yyyy-MM-dd}</text>
        </layer>
      </layers>
      <inlined spacing="5">
        <foreach item="item" in="order.Items">
          <text padding="2 8" radius="8" background="#DCEAF7" size="8">{item.Description}</text>
        </foreach>
      </inlined>
      <decoration>
        <before>
          <row border-bottom="1" padding-bottom="2">
            <col><text bold="true">Terms</text></col>
            <col width="70"><text skip-once="true" text-align="right">continued</text></col>
          </row>
        </before>
        <content>
          <multi-column columns="2" column-spacing="14" balance="true">
            <text size="8" text-align="justify">{order.Note} Goods remain our property until they are paid in full.
              Complaints are accepted within eight days after delivery. The place of jurisdiction is Bristol.</text>
          </multi-column>
        </content>
      </decoration>
      <table columns="70, *, 60">
        <thead bold="true" border-bottom="1" padding="4"><td>Group</td><td>Item</td><td align="right">Total</td></thead>
        <tfoot bold="true" border-top="1" padding="4"><td colspan="2">Subtotal</td><td align="right">{order.Subtotal:N2}</td></tfoot>
        <tr padding="4">
          <td rowspan="2" background="#EEF3F8" align="middle">Furniture</td>
          <td>{order.Items[0].Description}</td><td align="right">{order.Items[0].Total:N2}</td>
        </tr>
        <tr padding="4">
          <td>{order.Items[1].Description}</td><td align="right">{order.Items[1].Total:N2}</td>
        </tr>
      </table>
      <line thickness="1" dash="3 2" color="#6B7785" />
    </content>
  </page>
</document>
```

![Layers, tags, a decoration with two columns and a table with a foot](images/template-layout.png)

- `<layers>` needs exactly one `<layer primary="true">`, which decides the size. Layers before it are below it,
  layers after it above it.
- `<decoration>` has `<before>`, `<content>` and `<after>`; `<before>` and `<after>` repeat on every page that the
  content reaches.
- `<multi-column>` has `columns` (default 2), `column-spacing` and `balance`.
- `<tfoot>` is written like `<thead>` and may stand before the rows.

## Links, page numbers and elements in a text

<!-- snippet kind=template image=template-text.png data=order crop=content scale=1.4 -->
```xml
<document size="10">
  <page size="A5" margin="30">
    <content spacing="8">
      <text>Sold by <a href="https://example.com" underline="true" color="#1A73E8">{order.Seller.Name}</a>.
        The <a section="terms" underline="true">terms</a> are on page <section-page section="terms" />.</text>
      <text>Status: <inline width="8" height="8" radius="4" background="#2E7D32" /> paid,
        12 m<span position="super">2</span>, <span text-background="#FFF59D">net 14 days</span>,
        <span underline="true" decoration-style="wavy" decoration-color="#C0392B">checked</span>.</text>
      <text section="terms" bold="true">Terms</text>
      <text max-lines="2" size="9">{order.Note} Goods remain our property until they are paid in full. Complaints are
        accepted within eight days after delivery. The place of jurisdiction is Bristol. All prices are in pounds.</text>
    </content>
    <footer text-align="center" size="8">
      Page <page-number format="roman" /> of <total-pages format="roman" />
    </footer>
  </page>
</document>
```

![A text with links, an inline element and Roman page numbers](images/template-text.png)

| Element in `<text>` | |
|---|---|
| `<a href="...">` | A link to a web address. It may contain only text, and has text attributes. |
| `<a section="name">` | A link to the element with `section="name"`. |
| `<inline inline-align>` | A box in the line, with box attributes and any children. `inline-align`: `baseline` (default), `bottom`, `middle`, `top`. |
| `<page-number format>`, `<total-pages format>` | `format`: `decimal` (default), `roman`, `ROMAN`, `letters`, `LETTERS`, or zeros for a fixed number of digits: `000`. |
| `<section-page section show format>` | A page of a section. `show`: `begin` (default), `end`, `number` (the current page inside the section) or `total` (the pages of the section). |

## Styles and fonts

<!-- snippet kind=template image=template-styles.png data=order crop=content scale=1.4 -->
```xml
<document size="9">
  <styles>
    <color name="primary" value="#1F4E79" />
    <style name="th" background="primary" color="white" weight="semibold" padding="5" />
    <style name="td" border-bottom="0.5 #D0D7DE" padding="5" />
  </styles>
  <page size="A5" margin="30">
    <content>
      <table columns="*, 40, 70">
        <thead>
          <td style="th">Description</td>
          <td style="th" align="right">Qty</td>
          <td style="th" align="right">Total</td>
        </thead>
        <foreach item="item" in="order.Items">
          <tr>
            <td style="td">{item.Description}</td>
            <td style="td" align="right">{item.Quantity}</td>
            <td style="td" align="right">{item.Total:N2}</td>
          </tr>
        </foreach>
        <tr>
          <td colspan="2" padding="5" bold="true">Total</td>
          <td padding="5" align="right" bold="true">{order.Subtotal:N2}</td>
        </tr>
      </table>
    </content>
  </page>
</document>
```

![A table with named styles](images/template-styles.png)

Attributes on the element win over those of its style. `<font src="fonts/Roboto-*.ttf" />` in `<styles>` registers
fonts for this template; `family` gives them another name.

## Components

<!-- snippet kind=template image=template-component.png data=order crop=content scale=1.4 -->
```xml
<document size="10">
  <component name="address" params="title party">
    <column background="#EEF3F8" padding="10" spacing="2">
      <text size="8" weight="semibold" color="#6B7785">{title}</text>
      <text bold="true">{party.Name}</text>
      <foreach item="line" in="party.AddressLines"><text>{line}</text></foreach>
    </column>
  </component>
  <page size="A5" margin="30">
    <content spacing="10">
      <text size="16" bold="true">Order {order.Number}</text>
      <row spacing="12">
        <col width="*"><use component="address" title="FROM" party="{order.Seller}" /></col>
        <col width="*"><use component="address" title="BILL TO" party="{order.Buyer}" /></col>
      </row>
    </content>
  </page>
</document>
```

![One component used twice](images/template-component.png)

A component can also be written in C#, for things that a template cannot do:

<!-- snippet kind=none -->
```csharp
template.RegisterComponent("stamp", (box, parameters) =>
    box.Border(2, Color.FromHex("#C0392B")).Padding(6).Text(parameters["text"].ToString(), s => s.Bold()));
```

<!-- snippet kind=none -->
```xml
<use component="stamp" text="PAID" />
```

## Charts

<!-- snippet kind=template image=template-charts.png data=sales crop=content scale=1.4 -->
```xml
<document size="9" culture="en-US">
  <page size="A5" margin="30">
    <content spacing="14">
      <chart title="Revenue against target" data="{months}" argument="Month" value-format="C0">
        <series type="column" value="Revenue" name="Revenue" />
        <series type="line" value="Target" name="Target" color="#E15759" />
      </chart>
      <chart title="Costs" type="pie" data="{expenses}" argument="Category" value="Amount"
             donut="true" label-format="P0" legend="right" aspect-ratio="0.4" />
      <sparkline values="3, 5, 4, 8, 7, 9" highlight="high, last" width="120" height="20" />
    </content>
  </page>
</document>
```

![Charts from a template](images/template-charts.png)

| Element | Attributes |
|---|---|
| `<chart>` | `title`, `legend`, `stacking` (`none`, `stacked`, `percent`), `aspect-ratio`, `palette`, `value-title`, `value-format`, `value-min`, `value-max`, `value-gridlines`, `argument-title`, `argument-min`, `argument-max`, `argument-gridlines`. With one series, also its attributes. |
| `<series>` | `type` (`column`, `bar`, `line`, `area`, `pie`, `scatter`), `data`, `argument`, `value`, `argument-format`, `series-by`, `name`, `color`, `labels`, `label-format`, `dash`, `markers`, `line-width`, `donut`. |
| `<sparkline>` | `values`, `value`, `type` (`line`, `area`, `column`, `winloss`), `color`, `negative-color`, `line-width`, `highlight`, `highlight-color`, `min`, `max`, `reference`. |

`argument`, `value` and `series-by` are names of fields, not expressions. [Charts](charts.md) explains the options.

## Errors

A `TemplateException` has the file, line and column, and often the solution:

<!-- snippet kind=none -->
```text
invoice.blitzpdf.xml(12,8): Unknown attribute 'paddin' on <text>. Did you mean: padding?
```

Names, syntax and fixed values are checked when the template is loaded; the data is checked when a document is
created. Load all templates in a test to find mistakes before they are deployed.

## Samples

| | |
|---|---|
| [invoice](../samples/invoice/invoice.blitzpdf.xml) | Components, a table with totals, page numbers. |
| [report](../samples/report/report.blitzpdf.xml) | Chapters from data, bookmarks, justified text. |
| [shops](../samples/shops/shops.blitzpdf.xml) | A long table with groups. |
| [dashboard](../samples/dashboard/dashboard.blitzpdf.xml) | Key figures, charts and a table. |
| [label](../samples/label/label.blitzpdf.xml) | QR code and barcodes, with [JSON data](../samples/label/label.json). |

![The dashboard sample](images/chart-dashboard.png)
