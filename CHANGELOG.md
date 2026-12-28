# Changelog

## 0.1.1

The first release that is not a preview: `dotnet add package BlitzPdf` finds it without `--prerelease`. Filling in forms and
digital signatures are still experimental, as described under 0.1.0-beta.

This version makes BlitzPdf safer with files from other people. **Update if your application loads SVG images, PDF
files, fonts, JPEG images or templates that it did not make itself.** Documents made with 0.1.0-beta look the same.

### Security

- A small SVG, PDF, JPEG or font file made for that purpose could keep the processor busy for minutes or fill the
  memory. Such a file is now refused, or drawn, within seconds.
- Content or a template expression that was nested hundreds of levels deep ended the whole process with a stack
  overflow. Now it is a `LayoutException` or a `TemplateException`.
- The live preview answers only requests from the same computer. On Windows, others in the network could open the
  document.
- On Linux and macOS, only the owner can read the temporary file while `Save` replaces an existing file.

### Changes in behaviour

- **An SVG may have at most 1 million elements** after its references (`<use>`, markers, patterns, clip paths) are
  followed. More is an `ImageFormatException`. Change the limit with the new `ResourceLimits.MaxSvgElements`.
- **An image in an SVG file must be in the folder of the SVG or below it.** `SvgImage.FromFile` no longer reads
  `<image href="../photo.png">`; such an image is left out, like one that does not exist.
- **A line with more than 2 million dashes on a page is drawn solid** when a page is exported as an image.

### Fixes

- SVG images with thousands of CSS classes, or with a gradient, pattern or clip path used by many shapes, load several
  times faster.
- Control characters in the title, author and other properties no longer make the XMP metadata of a PDF/A document
  invalid.

## 0.1.0-beta

**Experimental:** filling in forms and digital signatures. They work and are tested, but details may still change until
version 1.0, also in a way that needs changes in your code.

### Changes in behaviour

- **`KeepTogether()` is soft.** A block that fits on one page still moves to the next page as a whole. A block that is
  higher than a page is now split instead of failing with a `LayoutException`. The new `ShowEntire()` is strict: the
  content is never split, and content that is higher than a page is an error.
- **A row continues on the next page.** Until now a `Row` moved as a whole and failed when it was higher than a page.
  Wrap a row in `KeepTogether()` if its items must stay on one page.
- **A box with `MinHeight` continues on the next page** when its content is long. Only a fixed `Height` keeps a box
  whole.
- **Content that is higher than a fixed `Height`** still throws a `LayoutException`, now with its own message that
  has the height and the width of the box and proposes `MinHeight` or `MaxHeight`.
- **The default text alignment is `Start`**, not `Left`. Left-to-right text looks the same; right-to-left text starts
  at the right edge. In templates, `text-align` and `align` accept `start` and `end`.
- **The package targets .NET 8, 9, 10 and 11.** Before, it needed .NET 10.
- **A fallback font family that is not registered is an error** (`KeyNotFoundException`) when a document needs a
  fallback. Before, it was skipped silently.
- **A font that has its width in the style name gets it in the family name**: `ARIALN.TTF` is "Arial Narrow", not
  "Arial", so `RegisterSystemFonts()` no longer replaces Arial with its narrow face.
- **Layout errors name the box** when it has a `DebugPointer`, and report the first page on which the content did not
  fit. The error of a table cell that is too narrow has the column and its width.
- **XMP fragments are checked**: `ExtendMetadata` refuses text that is not made of well-formed `rdf:Description`
  elements.

- **A path from data in a template must stay in the template folder** (`src="{product.Photo}"` of an image, SVG or
  attachment). Allow other folders with `PdfTemplate.AllowFolder`. Paths written in the template are not limited.
- **Images with more than 100 million pixels are not decoded**, and a loaded PDF may not unpack to more than 256 MB
  (`ResourceLimits`). Before, the limit for an image was 268 million pixels, and there was none for a PDF.
- **An Excel file may not unpack to more than 256 MB**, and the table made from a sheet may not take more than that
  (`ResourceLimits.MaxDecodedXlsxBytes`). Before, there was no limit.
- **A table whose constant columns are wider than the space is an error** (`LayoutException` with both widths). Before,
  the columns on the right were cut off at the edge of the page. The same holds for text in a relative column, or in a
  `Relative` item of a row, that gets almost no width because the others take it all.
- **Merged documents keep their own sections.** When several documents of `PdfDocument.Merge` use the same section name,
  a link and a section page number lead to the section of their own document. Before, they led to the first one.
- **A `PageBreak()` at the very end adds no empty page.** Two of them still do.
- **`Text(null)` is empty text**, also for `Span`, `Line`, links and the simple table rows. Before, it was an
  `ArgumentNullException`.
- **Merged PDF files keep their bookmarks.** `PdfOperation.MergeFile` adds those of the appended pages after the existing
  ones. Before, they were lost.
- **Chinese and Japanese text breaks at the right places**, so its lines can be different: never before `，` or `」`, never
  after `（`, and Latin words inside it stay whole.
- **Invisible characters** (zero width space, joiners without a glyph, control characters) are not drawn and not part of
  copied text. Before, some of them were empty boxes.

### Fixes

- Text in a font with one glyph for two letters, such as a font of capitals, is copied with the right letters. Before, `Aa`
  could become `AA`.
- `EnsureSpace` inside a table could add pages forever when its content used less than the requested space.
  In addition, a layout that adds pages without showing anything new now ends with a `LayoutException`.
- Long text without spaces (Base64, logs) no longer takes quadratic time.
- An SVG graphic that is much larger inside than on the page (a `viewBox` of thousands of units, common for icons) had a
  wrong size or was empty, because its scale was rounded to three decimals.
- `U+2028`, `U+2029`, `U+0085`, a vertical tab, a form feed and a single carriage return start a new line. Before, they
  were drawn as a missing character or joined the two lines.
- Layout errors say when the width is the reason, with the width that is needed and the one that is available, also for
  rows, boxes with `Width`, padding, margins and the content of table cells. Errors of the header or footer say which of
  the two it is, and on which page. The path starts at the content of the page.
- `RegisterSystemFonts` and `RegisterDirectory` skip fonts without outlines, such as Noto Color Emoji on Linux. Before,
  one such file ended the registration with a `FontFormatException`.
- `PdfDocument.Save`, `SaveImages` and `SaveSvg` replace an existing file only after the new one is complete. Before, an
  error left a damaged file in its place, and a cancellation deleted it.
- `PdfOperation.Save` keeps symbolic links and, on Linux and macOS, the permissions of the file that it replaces.
- An Excel cell with very many pieces of formatted text no longer takes quadratic time.

### Fonts and images

- Variable fonts: every weight between the lowest and the highest one, italic from the slant axis, and `FontFace.Axes` and
  `WithVariation` for the others. Before, `Bold()` had no effect with such a font.
- `PdfDocument.MissingCharacters` lists the characters that no font had.
- Colour profiles (ICC) of JPEG, PNG and WebP images are kept.
- The error for an image that is higher than the page proposes `ImageFit.Area`.

- Emoji in color, from TrueType fonts with `COLR` tables. Skin tones, families, flags and keycaps are one picture, and a line
  can break between two emoji. Before, they were black and white and in separate parts.
- SVG patterns (`<pattern>`) and markers (`<marker>`).

### Forms, signatures and navigation in existing files

- `PdfOperation.FormFields`, `FillForm`, `SetField` and `FlattenForm`: read and fill in forms, and make them part of the page.
- `PdfOperation.Sign`: digital signatures (PAdES) with RSA or ECDSA, a visible appearance, time stamps, and keys in other
  places. Earlier signatures of the file stay valid when it is only signed. A certificate that has expired or is not valid
  yet is refused, and so is a document whose signature forbids all later changes (DocMDP) or locks the field (FieldMDP).
- `PdfOperation.Bookmarks`, `AddBookmark` and `RemoveBookmarks`; `XmpMetadata` reads the XMP packet.
- `SectionLink` can lead to a page of a file that is merged later: `PdfOperation.AddSection(name, page)`.

### Safety and control

- A `CancellationToken` for everything that writes a document, an image or an existing PDF file.
- `ResourceLimits` for files from other people. A small PNG that only claims to be huge costs no memory.
- The tests run on Linux and Windows, on .NET 8, 9, 10 and 11, for every change, and veraPDF checks the PDF/A and PDF/UA samples.

### Layout

- Rounded corners (`CornerRadius`), linear gradients for backgrounds and borders, shadows, and the alignment of a
  border (`BorderAlign`).
- `Nested()` starts a new box inside a box, so that every layer can be used more than once.
- `AspectRatio`, `Extend`, `Shrink` and `Unconstrained`.
- `Offset`, `Rotate`, `RotateLeft`, `RotateRight`, `Scale`, `ScaleToFit`, `FlipHorizontal`, `FlipVertical` and `ZIndex`.
- `Layers`, `Decoration` (a part before and after content that repeats on every page), `MultiColumn` and `Inlined`.
- `ShowEntire`, `EnsureSpace`, `ShowOnce`, `SkipOnce`, `Repeat`, `StopPaging` and `ShowIf`.
- `Section` and `SectionLink`, `CapturePosition`, `Dynamic` components, `Lazy` and `LazyWithCache`.
- Dashed lines and lines with a gradient.
- A border color for each side: `BorderLeft(4, color)`. **Before, the last color was for all sides.**
- `table.SplitColumns(1)`: a table that is wider than the page continues below itself, with its first column repeated.
- `Apply` and `ApplyIf`, `DebugArea`, `DebugPointer`, `Placeholder` and the sample data of `Placeholders`.
- `ContentFromRightToLeft` for rows, tables and inlined elements that run from right to left.
- Layout errors name the element that does not fit and the space that it was offered.

### Text and fonts

- Right-to-left and mixed text, and shaping of Arabic, Hebrew and Indic scripts.
- OpenType layout: ligatures and other features with `EnableFontFeature` and `DisableFontFeature`.
- Overline, the color, thickness and style of decorations, superscript and subscript, a background behind text.
- Tab stops with alignment and leader characters (`WithTabStops`), a hanging indent, and a text shadow (`WithShadow`).
- Word spacing, paragraph spacing, first-line indent, `ClampLines` with an ellipsis, `WithBreakAnywhere`, soft hyphens.
- Hyperlinks, links to sections and elements inside a text.
- Fallback families for one style: `WithFont("Roboto", "Noto Sans")`.
- `FontLibrary`: `RegisterDirectory`, `RegisterSystemFonts`, `RegisterEmbeddedResource`, and `ThrowOnMissingGlyphs`
  with the `MissingGlyphException`.

### Pages and documents

- More page sizes (A0 to A10, B0 to B10, C0 to C10, ANSI and ARCH sizes, envelopes), `PageSize.FromInches` and
  `FromCentimeters`, and the units `Mm()`, `Cm()`, `Inch()`, `Feet()` and `Mil()`.
- Pages that follow their content: `MinSize`, `MaxSize` and `ContinuousSize`.
- `page.Foreground`, a layer over the content.
- Page numbers as Roman numerals, letters or with leading zeros; page numbers of and inside a section.
- `PdfDocument.Merge`, the `Language` of a document and `SaveAndOpen`.
- Colors with transparency (`#AARRGGBB`, `WithAlpha`) and the `Colors` palette.

### Tables

- Row spans, `CellAt` for cells at a fixed place, a footer that repeats on every page, and
  `ExtendLastCellsToBottom`.

### Images

- WebP and BMP images.
- `ImageFit.Cover`.
- `WithRasterDpi` and `WithCompressionQuality` for an image, `ImageRasterDpi` and `ImageCompressionQuality` for a
  document.
- Images and SVG graphics that are created for the size of their box.

### Export, existing files and preview

- Pages as PNG, JPEG or WebP images and as SVG: `ToImages`, `SaveImages`, `ToSvg`, `SaveSvg` and their `Enumerate`
  forms.
- `PdfOperation` for existing PDF files: select pages, merge, overlay and underlay, encrypt and decrypt, attachments,
  XMP metadata, linearization and object streams.
- `PdfPreview`: a live preview in the browser that works with `dotnet watch`.

### Standards and accessibility

- Tagged PDF with `Tagged` and the `Semantic…` methods of a box (headings, paragraphs, lists, tables, figures, links,
  artifacts), and an outline that is built from the headings, with levels up to 20.
- `PdfUA = PdfUAConformance.PdfUA1` and `PdfA` with PDF/A-2b, 2u, 2a, 3b, 3u and 3a.
- `AddAttachment`, `ExtendMetadata` and `AddFacturX` for Factur-X / ZUGFeRD invoices.
- In templates: `conformance`, `tagged`, `semantic`, `alt`, `lang`, `artifact`, `header-scope` and `<attachment>`.
- See [Standards and accessibility](docs/standards.md).

### Templates

- Elements `<layers>`, `<decoration>`, `<multi-column>`, `<inlined>`, `<placeholder>`, `<tfoot>`, `<foreground>` and
  `<backdrop>`, and inside a text `<a>`, `<inline>` and `<section-page>`.
- Attributes for everything above: corners, gradients, shadows, transformations, page flow, sections, text
  decorations and paragraphs, row spans, page number formats, page sizes that follow the content.

## 0.1.0-alpha

The first public version.

- Fluent C# API: pages, boxes, columns, rows, tables, rich text, links, bookmarks and page numbers.
- XML templates with expressions, loops, conditions, styles and components.
- Column, bar, line, area, pie, donut and scatter charts, and sparklines.
- JPEG, PNG and SVG images, QR codes, Code 128 and EAN-13 barcodes.
- Own font engine with kerning, justification, subsetting and fallback fonts; the Lato font is included.
- Readers for Excel and CSV files and for database queries.
- Compatible with trimming and Native AOT.
