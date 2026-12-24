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
| `LayoutException` (`BlitzPdf.Layout`) | Content is larger than an empty page. The message has the page and the available space. | When saving |
| `TemplateException` | A mistake in a template, with file, line and column. | When loading or creating |
| `ImageFormatException` (`BlitzPdf.Images`) | A damaged image or an unsupported format. | When loading; for damaged PNG pixels, when saving |
| `FontFormatException` (`BlitzPdf.Fonts`) | A damaged font file. | When registering |
| `KeyNotFoundException` | An unknown font family. | When saving |
| `FormatException` | A color that is not `#RRGGBB` or `#RGB`, or a damaged Excel file. | At the call |

## Something does not fit

A `LayoutException` always has one of these reasons:

| Reason | Solution |
|---|---|
| An image in a box with a fixed height | `Image(image, ImageFit.Area)` |
| A `Row` that is higher than a page | Use a [table with one row](recipes.md#two-columns-of-text) or a column. |
| `KeepTogether()` around long content | Put it only on small blocks. |
| Text in a box with `Height` | `MinHeight` |
| A header or footer that leaves no space | Make it smaller. |
| Constant widths that add up to more than the page | Use relative widths. |

To find the place, remove halves of the content until the error disappears.

## Common mistakes

**A background or a row reaches down to the end of the page.** The direct content of `page.Content` fills the page. Put a
column into `page.Content` and the parts into its items.

**A box with a width does not move to the right.** `AlignRight()` moves the content inside the box, not the box. Use a
row with an empty relative item; see [Alignment](layout.md#alignment).

**A border or color is missing on table cells.** `CellStyle` applies only to `Row(...)`, and `HeaderCellStyle` only to
`Header(...)`. Style the box that `Cell()` returns.

**The cells of a table are shifted.** A cell was left out. Use `Cell().Empty()`.

**`Bold()` has no effect.** The bold file of your own font is not registered.

**Characters appear as empty boxes.** The font does not have them; see
[fallback fonts](text-and-fonts.md#characters-that-a-font-does-not-have).

**An empty page at the end.** The last item is a `PageBreak()`, or an empty box with a large height.

**The PDF is different every time.** `CreationDate` is the current time. Leave it out or use a fixed value.

**Numbers look different on the server.** They were formatted with the culture of the machine. Pass a culture:
`value.ToString("N2", culture)`, `chart.Culture(culture)`, or `<document culture="en-GB">`.

**ASP.NET Core: "Synchronous operations are disallowed".** Return `Results.File(document.ToArray(), ...)`.

## Limits

BlitzPdf creates new documents. It does not

- read, change, merge, sign, encrypt or fill in existing PDF files,
- convert HTML,
- write PDF/A, PDF/UA or tagged PDF, form fields or attachments,
- shape right-to-left or complex scripts, or hyphenate words,
- draw transparent colors (use a lighter color; PNG and SVG transparency works).

The files are PDF 1.7 and open in all common viewers.
