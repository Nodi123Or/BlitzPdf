# Troubleshooting

- [Exceptions](#exceptions)
- [Something does not fit](#something-does-not-fit)
- [Common mistakes](#common-mistakes)
- [Limits](#limits)

## Exceptions

| Exception | Meaning | Thrown |
|---|---|---|
| `ArgumentException`, `ArgumentOutOfRangeException` | An impossible value: a negative padding, a size of 0, letters in an EAN-13. | At the call |
| `InvalidOperationException` | A second content in one box, a document without pages, a table without columns, a font that must not be embedded. | At the call or when saving |
| `LayoutException` (`BlitzPdf.Layout`) | Content is larger than an empty page, larger than a box with a fixed `Height`, or nested hundreds of levels deep. The message has the available space and the element. | When saving |
| `TemplateException` | A mistake in a template, with file, line and column. | When loading or creating |
| `ImageFormatException` (`BlitzPdf.Images`) | A damaged image, an unsupported format, or more pixels or SVG elements than [`ResourceLimits`](integration.md#files-and-data-from-users) allows. | When loading; for damaged PNG pixels, when saving |
| `FontFormatException` (`BlitzPdf.Fonts`) | A damaged font file. | When registering |
| `KeyNotFoundException` | An unknown font family. The message lists the registered families. | When saving |
| `MissingGlyphException` (`BlitzPdf.Fonts`) | A character that no font has, when `ThrowOnMissingGlyphs` is on. | When saving |
| `FormatException` | A color that is not `#RGB`, `#ARGB`, `#RRGGBB` or `#AARRGGBB`, a damaged Excel file, or one larger than [`ResourceLimits`](integration.md#files-and-data-from-users) allows. | At the call |
| `PdfOperationException` | An existing PDF file that is damaged or cannot be processed; see [Existing PDF files](operations.md#errors). | When loading or saving |
| `PdfPasswordException` | A missing or wrong password for an encrypted file. | When loading |

## Something does not fit

A `LayoutException` has one of these reasons:

| Reason | Solution |
|---|---|
| Content in a box with `Height` that needs more | `MinHeight` for "at least this high", or `MaxHeight` to let the content continue on the next page. |
| An image in a box with a fixed height | `Image(image, ImageFit.Area)` |
| `ShowEntire()` around content that is higher than a page | `KeepTogether()`, which splits content that cannot fit on any page. |
| A header or footer that leaves no space | Make it smaller. |
| Constant widths, in a row or a table, that add up to more than the page | Use relative widths. The message has both widths. |
| A `Relative` item or a `"*"` column that gets no width, because the others take it all | Make the others narrower, or relative too. |
| One item that cannot be split, such as an image or a chart, and is higher than a page | Make it smaller, or use `ScaleToFit()`. |

A row, a table and a box with `KeepTogether()` are not among the reasons: they continue on the next page.

The message says what did not fit and where it is:

<!-- snippet kind=none -->
```text
Content does not fit on an empty page (160 × 160 pt), page 1. Element that does not fit: Row (offered
160 × 160 pt). The items of the row need 200 pt, but only 160 pt are available. Make them narrower, or use
Relative items. Path: Column > "totals" > Row.
```

A name in quotes comes from `DebugPointer("totals")`; see
[Tools for designing](advanced-layout.md#tools-for-designing). The page is the first one on which the content did not
fit. The path does not show every box, so give a name to the part you suspect. The other messages name the box as
well:

<!-- snippet kind=none -->
```text
Content does not fit in the fixed height of 30 pt (width 180 pt), page 1. Use MinHeight for "at least this high",
or MaxHeight to let the content continue on the next page. Box: "totals".

The content of a table cell does not fit in the width of its column(s): column 2, 80 pt wide, page 1. Content:
FixedHeight. The box needs a width of 300 pt, but only 80 pt are available. Make the column wider or the
content narrower. Box: "prices".
```

## Common mistakes

**A background or a row reaches down to the end of the page.** The direct content of `page.Content` fills the page. Put a
column into `page.Content` and the parts into its items.

**A box with a width does not move to the right.** `AlignRight()` moves the content inside the box, not the box. Use a
row with an empty relative item; see [Alignment](layout.md#alignment).

**A border or color is missing on table cells.** `CellStyle` applies only to `Row(...)`, and `HeaderCellStyle` only to
`Header(...)`. Style the box that `Cell()` returns.

**The cells of a table are shifted.** A cell was left out. Use `Cell().Empty()`.

**`Bold()` has no effect.** The bold file of your own font is not registered. A
[variable font](text-and-fonts.md#variable-fonts) needs only one file.

**Characters appear as empty boxes.** The font does not have them (`document.MissingCharacters` lists them); see
[fallback fonts](text-and-fonts.md#characters-that-a-font-does-not-have).

**An empty page at the end.** The last item is an empty box with a large height, or there are two `PageBreak()` items.

**The PDF is different every time.** `CreationDate` is the current time. Leave it out or use a fixed value.

**Numbers look different on the server.** They were formatted with the culture of the machine. Pass a culture:
`value.ToString("N2", culture)`, `chart.Culture(culture)`, or `<document culture="en-GB">`.

**ASP.NET Core: "Synchronous operations are disallowed".** Return `Results.File(document.ToArray(), ...)`.

## Limits

BlitzPdf does not

- convert HTML,
- change the content of existing pages, or extract text from them
  ([what it does with existing files](operations.md)),
- create form fields (it [fills in](operations.md#forms) those of an existing file),
- hyphenate words (a [soft hyphen](text-and-fonts.md#line-breaks) in the text works),
- shape every script: see [Right-to-left and complex scripts](text-and-fonts.md#right-to-left-and-complex-scripts),
- read GIF or TIFF images,
- write PDF/A-1, PDF/A-4 or PDF/UA-2 ([what it does write](standards.md)).

The files are PDF 1.7 and open in all common viewers.
