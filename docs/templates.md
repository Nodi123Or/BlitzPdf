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

## Structure

<!-- snippet kind=none -->
```xml
<document title="Report" author="Analytics" culture="en-GB" size="10">
  <styles> colors, styles and fonts </styles>
  <let name="total" value="sum(items, 'Amount')" />
  <component name="card" params="title"> ... </component>
  <page size="A4" orientation="landscape" margin="40 30">
    <header> ... </header>
    <content spacing="6"> ... </content>
    <footer> ... </footer>
  </page>
</document>
```

| Element | Attributes |
|---|---|
| `<document>` | `title`, `author`, `subject`, `keywords`, `creator`, `producer`, `creation-date`, `modified-date`, `culture`, and text attributes. Without `culture`, numbers and dates are formatted in the invariant culture. |
| `<page>` | `size` (`A3`–`A6`, `Letter`, `Legal`, or `"595 842"`), `orientation`, `margin`, `background`, and text attributes. A page can be inside a `<foreach>` or `<if>`. |
| `<header>`, `<content>`, `<footer>` | `spacing`, and all box and text attributes. Several children form a column. |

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
| `<text>` | A paragraph with text, `<span>`, `<br/>`, `<page-number/>`, `<total-pages/>`. `text-align`: `left`, `center`, `right`, `justify`. |
| `<column spacing>`, `<stack spacing>` | One below the other. |
| `<row spacing>` with `<col width>` | Side by side; the width is a number, `auto`, `*` or `2*`. |
| `<table columns="24, *, 2*">` | With `<thead>`, `<tr>` and `<td colspan>`. The head repeats on every page. |
| `<grid columns="3" spacing>` | Fills equal columns row by row. |
| `<box>` | One child with box attributes. |
| `<image src fit>` | `src` is an expression for an `Image` or bytes, or a path. `fit`: `width`, `height`, `area`, `stretch`. |
| `<svg src fit>` | The same for SVG: an `SvgImage`, markup, bytes or a path. |
| `<qr value error-correction color>` | `L`, `M`, `Q` or `H`. |
| `<barcode value type show-text color>` | `code128` or `ean13`. |
| `<chart>`, `<sparkline>` | See [Charts](#charts). |
| `<line direction thickness color>` | |
| `<page-break/>`, `<empty/>` | |
| `<use component="name">` | See [Components](#components). |

## Attributes

These work on every element that draws something. The box model is the [same as in C#](layout.md#the-box).

| Box attribute | Value |
|---|---|
| `padding`, `margin`; `-top`, `-right`, `-bottom`, `-left`, `-vertical`, `-horizontal` | One to four numbers, as in CSS. |
| `width`, `height`; `min-width`, `max-width`, `min-height`, `max-height` | Points. |
| `background`, `border`, `border-top` and so on, `border-color` | A color; `"0.5 #D0D7DE"` for a border. |
| `align` | `left`, `center`, `right`, `top`, `middle`, `bottom`, or two of them: `"right middle"`. |
| `link`, `bookmark`, `bookmark-level`, `keep-together` | |

Text attributes are inherited: `font`, `size`, `weight`, `bold`, `italic`, `underline`, `strike`, `color`,
`letter-spacing`, `line-height`. `style` applies a named style.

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
