# API reference

Every public type and member of BlitzPdf, generated from the library by `tools/BlitzPdf.DocsGen`. Do not edit
this file by hand. For explanations and examples see the [documentation](../README.md#documentation).

## BlitzPdf

### AttachmentOptions

A file for `AddAttachment`: either `FilePath` or `Data`.

<!-- snippet kind=none -->
```csharp
sealed class AttachmentOptions
{
    AttachmentOptions();
    string? Key { get; set; }  // The name of the attachment in the document (the key of the name tree); null = FileName.
    string? FilePath { get; set; }  // The file to embed. Its name and dates are the defaults for FileName and the dates.
    byte[]? Data { get; set; }  // The content to embed, instead of FilePath.
    string? FileName { get; set; }  // The file name shown by viewers and used when the attachment is saved.
    string? Description { get; set; }  // A description shown by viewers.
    string? MimeType { get; set; }  // The media type, for example text/xml.
    DateTimeOffset? CreationDate { get; set; }  // When the file was created.
    DateTimeOffset? ModificationDate { get; set; }  // When the file was last changed.
    AttachmentRelationship Relationship { get; set; }  // The relationship of the file to the document.
    bool Replace { get; set; }  // Replace an existing attachment with the same key (default); false = that is an error.
}
```

### AttachmentRelationship

How an attached file relates to the document (/AFRelationship, PDF 2.0 and PDF/A-3).

<!-- snippet kind=none -->
```csharp
enum AttachmentRelationship
{
    Unspecified,  // The relationship is not known or fits no other value.
    Data,  // The data the document presents (for example the XML of an e-invoice, a CSV of a table).
    Source,  // The source the document was made from.
    Alternative,  // Another representation of the same content.
    Supplement,  // Additional material.
}
```

### BackdropBuilder

Collects the layers of `Backdrop`.

<!-- snippet kind=none -->
```csharp
sealed class BackdropBuilder
{
    Box Layer();  // Adds a layer as large as the page, on top of the layers added before. Place its content with margins.
    BackdropBuilder();
}
```

### BlitzPdfInfo

Library information (version, producer string in PDF metadata).

<!-- snippet kind=none -->
```csharp
static class BlitzPdfInfo
{
    static string Version { get; }  // Library version from the assembly metadata.
    static string Producer { get; }  // Value for /Producer in the PDF /Info dictionary.
}
```

### BorderAlignment

Where a border is drawn relative to the edge of its box.

<!-- snippet kind=none -->
```csharp
enum BorderAlignment
{
    Middle,  // Centered on the edge (default): half inside, half outside.
    Inside,  // Entirely inside the box.
    Outside,  // Entirely outside the box.
}
```

### Box

A rectangular slot for ONE piece of content (text, image, column, row, table…) with a CSS-like box model, from the outside in: `size → margin → background + border → padding → link → alignment → content`. Styling methods return the same box, so they can be chained: The border takes up no space (it is drawn centered on the edge). The order of the calls does not matter; the full order, from the outside in, is: `ShowIf / ShowOnce / SkipOnce / Repeat / StopPaging → ZIndex → Offset → Rotate → Scale → Flip → ScaleToFit → Extend / Shrink / Unconstrained → size and AspectRatio → margin → KeepTogether / ShowEntire / EnsureSpace → Bookmark / Semantic… / Section / CapturePosition / DebugArea → shadow + background + border → padding → link → alignment → content`. When another order is needed, nest a box: `box.Padding(10).Nested().Rotate(15).Padding(4).Text("…")`.

<!-- snippet kind=none -->
```csharp
sealed class Box
{
    Box();  // Creates an empty box.
    Box Margin(double all);  // Margin (space outside the background and border) on all four sides, in pt.
    Box Margin(double vertical, double horizontal);  // Margin in pt: vertical for top and bottom, horizontal for left and right.
    Box Margin(double top, double right, double bottom, double left);  // Margin in pt for each side (the CSS order: top, right, bottom, left). Replaces all four margins.
    Box MarginTop(double value);  // Top margin in pt; the other sides are unchanged.
    Box MarginRight(double value);  // Right margin in pt; the other sides are unchanged.
    Box MarginBottom(double value);  // Bottom margin in pt; the other sides are unchanged.
    Box MarginLeft(double value);  // Left margin in pt; the other sides are unchanged.
    Box MarginVertical(double value);  // Top and bottom margin in pt.
    Box MarginHorizontal(double value);  // Left and right margin in pt.
    Box Padding(double all);  // Padding (space inside the background and border) on all four sides, in pt.
    Box Padding(double vertical, double horizontal);  // Padding in pt: vertical for top and bottom, horizontal for left and right.
    Box Padding(double top, double right, double bottom, double left);  // Padding in pt for each side (the CSS order: top, right, bottom, left). Replaces all four paddings.
    Box PaddingTop(double value);  // Top padding in pt; the other sides are unchanged.
    Box PaddingRight(double value);  // Right padding in pt; the other sides are unchanged.
    Box PaddingBottom(double value);  // Bottom padding in pt; the other sides are unchanged.
    Box PaddingLeft(double value);  // Left padding in pt; the other sides are unchanged.
    Box PaddingVertical(double value);  // Top and bottom padding in pt.
    Box PaddingHorizontal(double value);  // Left and right padding in pt.
    Box Background(Color color);  // Background color, painted inside the margin (under the padding and content).
    Box Background(string hex);  // Background color from hex notation (see FromHex).
    Box Border(double width, Color? color = null);  // Border of the given width in pt on all four sides. The color is black unless set here or with BorderColor; null keeps the current color.
    Box BorderTop(double width, Color? color = null);  // Top border of the given width in pt. A color given here is for this side, and for the sides that have none of their own.
    Box BorderRight(double width, Color? color = null);  // Right border of the given width in pt. A color given here is for this side, and for the sides that have none of their own.
    Box BorderBottom(double width, Color? color = null);  // Bottom border of the given width in pt. A color given here is for this side, and for the sides that have none of their own.
    Box BorderLeft(double width, Color? color = null);  // Left border of the given width in pt. A color given here is for this side, and for the sides that have none of their own.
    Box BorderColor(Color color);  // Color of the borders of all sides (default black).
    Box BackgroundGradient(double angle, params Color[] colors);  // Background that changes color along a line at angle (0° = left to right, 90° = top to bottom).
    Box BorderGradient(double angle, params Color[] colors);  // Border painted with a gradient instead of one color (see BackgroundGradient).
    Box CornerRadius(double all);  // Rounded corners of the background and border (radius in pt).
    Box CornerRadius(double topLeft, double topRight, double bottomRight, double bottomLeft);  // Rounded corners: top left, top right, bottom right, bottom left.
    Box CornerRadiusTopLeft(double value);  // Radius in pt of the top left corner; the other corners are unchanged.
    Box CornerRadiusTopRight(double value);  // Radius in pt of the top right corner; the other corners are unchanged.
    Box CornerRadiusBottomRight(double value);  // Radius in pt of the bottom right corner; the other corners are unchanged.
    Box CornerRadiusBottomLeft(double value);  // Radius in pt of the bottom left corner; the other corners are unchanged.
    Box BorderAlign(BorderAlignment alignment);  // Where the border is drawn relative to the edge of the box (default: centered on it).
    Box Shadow(BoxShadow shadow);  // Shadow behind the box. A blurred shadow is approximated by layers of transparent color.
    Box Shadow(double offsetX = 0, double offsetY = 2, double blur = 6, double spread = 0, Color? color = null);
    Box Align(HAlign? horizontal = null, VAlign? vertical = null);  // Content takes its natural size and is aligned within the box. Text inherits the same alignment.
    Box AlignLeft();  // Aligns the content to the left (Align with Left).
    Box AlignCenter();  // Centers the content horizontally (Align with Center).
    Box AlignRight();  // Aligns the content to the right (Align with Right).
    Box AlignStart();  // Aligns to the side where reading starts: left, or right inside ContentFromRightToLeft.
    Box AlignEnd();  // Aligns to the side where reading ends: right, or left inside ContentFromRightToLeft.
    Box ContentFromRightToLeft();  // The content of this box reads from right to left: the first item of a row and the first column of a table are on the right, AlignStart means right and text is aligned right unless told otherwise.
    Box ContentFromLeftToRight();  // Back to left to right inside ContentFromRightToLeft.
    Box AlignTop();  // Aligns the content to the top (Align with Top).
    Box AlignMiddle();  // Centers the content vertically (Align with Middle).
    Box AlignBottom();  // Aligns the content to the bottom (Align with Bottom).
    Box Width(double value);  // Fixed box width (includes margin).
    Box MinWidth(double value);  // Smallest box width in pt (includes margin).
    Box MaxWidth(double value);  // Largest box width in pt (includes margin).
    Box Height(double value);  // Fixed box height (includes margin). Content that does not fit in it is an error (LayoutException); use MinHeight for "at least this high" or MaxHeight to continue on the next page.
    Box MinHeight(double value);  // Smallest box height in pt (includes margin); the box grows when the content needs more.
    Box MaxHeight(double value);  // Largest box height in pt (includes margin) on one page; content that needs more continues on the next page.
    Box AspectRatio(double ratio, ImageFit fit = Width);  // The box keeps the given width-to-height ratio. By default it takes the full width; Height takes the full height and Area the largest size that fits.
    Box Extend();  // The box takes all the space it is offered (both directions).
    Box ExtendHorizontal();  // The box takes all the width it is offered.
    Box ExtendVertical();  // The box takes all the height it is offered.
    Box Shrink();  // The box takes only the space its content needs (both directions).
    Box ShrinkHorizontal();  // The box takes only the width its content needs.
    Box ShrinkVertical();  // The box takes only the height its content needs.
    Box Unconstrained();  // Content is laid out without size limits and may stick out of the space of the box (which takes none).
    Box Offset(double x, double y);  // Draws the box moved by the given distance; the layout is not affected.
    Box Rotate(double degrees);  // Draws the box rotated clockwise by the given angle (degrees) around its top left corner. The layout is not affected: the box takes the space it would take unrotated. For 90° turns that swap width and height see RotateRight.
    Box RotateRight();  // Turns the box 90° clockwise; it is laid out in the turned space (text runs top to bottom).
    Box RotateLeft();  // Turns the box 90° counterclockwise; it is laid out in the turned space (text runs bottom to top).
    Box Scale(double factor);  // Scales the box; it is laid out in the space divided by the factor, so the scaled result fits.
    Box Scale(double horizontal, double vertical);
    Box ScaleHorizontal(double factor);  // Scales the box horizontally only (see Scale); the vertical factor is kept.
    Box ScaleVertical(double factor);  // Scales the box vertically only (see Scale); the horizontal factor is kept.
    Box ScaleToFit();  // Scales the box down until all of its content fits in the space (never up). Content is then never split across pages.
    Box FlipHorizontal();  // Mirrors the box left to right.
    Box FlipVertical();  // Mirrors the box top to bottom.
    Box FlipOver();  // Mirrors the box in both directions (the same as a 180° turn).
    Box ZIndex(int value);  // Drawing order among overlapping content of the page: higher values are painted over lower ones, whatever the order in the document (default 0).
    Box Link(string uri);  // Clickable URI link over the content (inside the padding).
    Box SectionLink(string sectionName);  // Link to a Section of this document, over the content.
    Box Section(string name);  // Names this part of the document: the target of SectionLink and of the section page numbers (BeginPageNumberOfSection …).
    Box KeepTogether();  // Content stays on one page when it can: it moves to the next page instead of being split. Content that does not fit on an empty page either is split as usual (for an error instead, see ShowEntire).
    Box ShowEntire();  // Content is never split across pages: it fits whole or moves to the next page; if it cannot fit on an empty page, layout fails.
    Box EnsureSpace(double minHeight = 150);  // Content starts on the next page unless at least minHeight pt of it fits on this one (no lonely first line at the bottom of a page).
    Box ShowOnce();  // Content is shown only on the first page it appears on (matters in repeated content: headers, footers, Decoration).
    Box SkipOnce();  // Content is skipped on the first page it would appear on and shown on the following ones (e.g. "continued").
    Box Repeat();  // Content is drawn again on every page its container spans (e.g. a side label next to a long table in a row).
    Box StopPaging();  // Only what fits on the current page is shown; the rest of the content is dropped instead of continuing on the next page.
    Box ShowIf(bool condition);  // The box (with everything in it) exists only when the condition holds.
    Box ShowIf(Func<PagePosition, bool> condition);  // The box is shown only on pages for which the condition holds (see PagePosition).
    Box CapturePosition(string id);  // Records where the box is drawn, under the given name (CapturedPositions).
    Box DebugArea(string? label = null, Color? color = null);  // Draws a colored frame with a label over the box, to see what space it takes while designing.
    Box DebugPointer(string name);  // Gives the box a name that appears in layout error messages.
    Box Apply(Action<Box> style);  // Applies shared styling: box.Apply(Card).Text("…") with static void Card(Box b) => b.Padding(8).Border(1);.
    Box ApplyIf(bool condition, Action<Box> style);  // Applies the styling only when the condition holds.
    Box Bookmark(string title, int level = 0);  // Entry in the PDF outline (bookmarks), at the place where the box first appears.
    Box TextStyle(Func<TextStyle, TextStyle> modify);  // Modifies the default text style for all content of this box.
    void Text(string? text, Func<TextStyle, TextStyle>? style = null, TextAlignment? alignment = null);  // Text in the inherited style, optionally modified (s => s.Bold().WithSize(10)). A missing value (null) is empty text; it takes the height of one line.
    void Text(Action<RichText> compose);  // Paragraph made of several differently styled parts, with page number and total page count.
    void Image(Image image, ImageFit fit = Width);  // Raster image as the content of the box. fit says how it uses the space (default: full width, height from the aspect ratio).
    void Image(Func<ImageSize, Image?> source);  // Image chosen or made for the size of the space it gets (e.g. a chart rendered by another library at exactly that size). It fills the space of the box, so give the box a size. Null = nothing is drawn.
    void Svg(Func<ImageSize, string?> source);  // SVG markup made for the size of the space it gets; it fills the space of the box.
    void Svg(SvgImage svg, ImageFit fit = Width);  // SVG vector image, sized like Image (full width by default). Text in the SVG uses registered fonts: the first registered family of its font-family, otherwise the inherited font.
    void Svg(string svgMarkup, ImageFit fit = Width);  // SVG from markup (the text of an .svg file, not a path: use FromFile for files).
    void Column(Action<ColumnBuilder> compose);  // Elements stacked vertically; splits across pages.
    void Row(Action<RowBuilder> compose);  // Elements side by side (constant, relative and auto widths).
    void Table(Action<TableBuilder> compose);  // Table with a repeated header; rows split across pages.
    void LineHorizontal(double thickness, Color? color = null, double[]? dash = null);
    void LineVertical(double thickness, Color? color = null, double[]? dash = null);
    void LineHorizontal(double thickness, Color[] gradient, double[]? dash = null);  // Horizontal line whose color changes along its length.
    void LineVertical(double thickness, Color[] gradient, double[]? dash = null);  // Vertical line whose color changes along its length.
    void QrCode(string text, QrErrorCorrection errorCorrection = Medium, Color? color = null);  // QR code (vector, with quiet zone): the largest square that fits in the box. Set the size with Width/Height, e.g. box.Width(90).QrCode(url).
    void Code128(string text, Color? color = null, bool showText = false);  // Code 128 barcode across the full width (height 20 % of width, or Height).
    void Ean13(string digits, Color? color = null, bool showText = false);  // EAN-13 barcode (12 digits + computed check digit, or 13 with validation).
    void Chart(Action<ChartBuilder> describe);  // Chart (column, bar, line, area, pie/donut or scatter), drawn as vector graphics in the inherited text style. Without a box height it takes the full width and width × aspect ratio in height (see AspectRatio); with Height or MaxHeight it fills that height. A chart is never split across pages.
    void Sparkline<TValue>(IEnumerable<TValue> values, Action<SparklineBuilder>? describe = null);  // Sparkline: a small chart without axes or labels, e.g. a trend in a table cell. It takes the full width; its height is Height when set, otherwise one line of the inherited text (1.2 × the font size). NaN values leave a gap.
    void PageBreak();  // The rest of the page stays empty; content continues on the next one.
    void Component(IComponent component);  // Content described by a reusable component: Compose is called once, now, with a new box that becomes the content of this one.
    void Empty();  // Empty content (the box still draws its background/border and takes its specified size).
    Box Nested();  // The content is another box, returned for further styling: a way to apply styling in a chosen order (box.Border(1).Nested().Rotate(10).Text("…")).
    void Element(Action<Box> compose);  // Content described by a function (the same as Nested, for code that composes into a box).
    void Layers(Action<LayersBuilder> compose);  // Layers drawn over each other in the same space: a watermark over content, text over an image… The primary layer decides the size; the others get the same space.
    void Decoration(Action<DecorationBuilder> compose);  // Content with a part before and a part after it that repeat on every page the content spans (a heading, a "continued on the next page" line…).
    void MultiColumn(Action<MultiColumnBuilder> compose);  // Content flowing through several columns side by side, like a newspaper.
    void Inlined(Action<InlinedBuilder> compose);  // Elements placed one after another like words in a paragraph, wrapping to new lines (tags, badges, thumbnails).
    void Dynamic<TState>(IDynamicComponent<TState> component);  // Content composed anew for every page by the component (see IDynamicComponent).
    void Lazy(Action<Box> compose);  // Content that is composed only when the layout reaches it and released as soon as it is drawn: a very long document made of many such parts needs memory for one part at a time.
    void LazyWithCache(Action<Box> compose);  // Like Lazy, but the composed content is kept (for content that is drawn more than once, e.g. in a header).
    void Placeholder(string? label = null);  // A gray area that stands for content that is not there yet, with an optional label; it fills the box.
    Box SemanticTag(string type, string? alternativeText = null, string? language = null);  // Gives the box a structure element of the given standard type (ISO 32000-1, 14.8.4: "P", "H1", "Sect", "Figure"…) in the logical structure of a tagged PDF. The typed methods (SemanticParagraph, SemanticHeading1…) are shortcuts for it. Semantic tags take effect in a tagged document only (Tagged, PDF/UA, PDF/A level a); otherwise they change nothing. In a tagged document text without a tag of its own becomes a paragraph (P), a table gets its table structure and a hyperlink a Link element by themselves; everything else that is not inside a figure (backgrounds, borders, lines, images without alternative text, page headers and footers) is marked as an artifact. The tag sits around the background and border of the box (next to Bookmark in the order of the box model); the decoration itself is an artifact. A box has one tag: nest a box (Nested) for another. Content that continues on the next page stays one structure element.
    Box SemanticDocument();  // The whole document (Document). Without it the document element is added automatically.
    Box SemanticPart();  // A large division of a document (Part).
    Box SemanticArticle();  // A self-contained body of text (Art).
    Box SemanticSection();  // A section: content that belongs together, usually with a heading (Sect).
    Box SemanticDivision();  // A generic block-level group (Div).
    Box SemanticBlockQuote();  // One or more paragraphs quoted from elsewhere (BlockQuote).
    Box SemanticCaption();  // A caption of a table, figure or list (Caption).
    Box SemanticIndex();  // An index (Index).
    Box SemanticTableOfContents();  // A table of contents (TOC); its entries are SemanticTableOfContentsItem.
    Box SemanticTableOfContentsItem();  // An entry of a table of contents (TOCI).
    Box SemanticParagraph();  // A paragraph (P). Text without a tag becomes a paragraph by itself.
    Box SemanticHeading1();  // A heading of level 1 (H1). Headings also become outline entries (bookmarks) unless the box has a Bookmark of its own or OutlineFromHeadings is off.
    Box SemanticHeading2();  // A heading of level 2 (H2); see SemanticHeading1.
    Box SemanticHeading3();  // A heading of level 3 (H3); see SemanticHeading1.
    Box SemanticHeading4();  // A heading of level 4 (H4); see SemanticHeading1.
    Box SemanticHeading5();  // A heading of level 5 (H5); see SemanticHeading1.
    Box SemanticHeading6();  // A heading of level 6 (H6); see SemanticHeading1.
    Box SemanticHeading(int level);  // A heading of the given level, 1 to 20; see SemanticHeading1. PDF has the levels 1 to 6: deeper ones are written as H7 and so on and marked as a kind of H6; in the outline every level is a level of its own.
    Box SemanticList();  // A list (L) of SemanticListItem.
    Box SemanticListItem();  // An item of a list (LI): a SemanticListLabel and a SemanticListItemBody. Text directly in it is its body.
    Box SemanticListLabel();  // The bullet or number of a list item (Lbl).
    Box SemanticListItemBody();  // The content of a list item (LBody).
    Box SemanticTable();  // A table (Table). A Table gets its structure (Table, THead, TBody, TFoot, TR, TH, TD) by itself in a tagged document; this tag is for tables laid out by other means (rows and columns), together with the row and cell tags, or around a table together with its SemanticCaption.
    Box SemanticTableHeader();  // The header rows of a table (THead).
    Box SemanticTableBody();  // The body rows of a table (TBody).
    Box SemanticTableFooter();  // The footer rows of a table (TFoot).
    Box SemanticTableRow();  // A row of a table (TR).
    Box SemanticTableCell();  // A data cell of a table (TD). On a cell of a Table it replaces the cell's automatic tag.
    Box SemanticTableHeaderCell(TableHeaderScope scope = Column);  // A header cell of a table (TH) with its scope. On a cell of a Table it turns the cell into a header cell, e.g. the first cell of every row: table.Cell().SemanticTableHeaderCell(TableHeaderScope.Row).Text(name). Cells of the table header are column header cells by themselves.
    Box SemanticHorizontalHeader();  // A header cell for the cells beside it, i.e. the header of a row (TH, scope: row).
    Box SemanticVerticalHeader();  // A header cell for the cells below it, i.e. the header of a column (TH, scope: column).
    Box SemanticSpan();  // A part of a line of text without a meaning of its own (Span), e.g. to give it a language.
    Box SemanticQuote();  // A quotation within a line of text (Quote).
    Box SemanticCode();  // Computer code (Code).
    Box SemanticLink(string alternativeText);  // A link (Link). A box with Link or SectionLink gets the element by itself; this tag adds a description of the link, which is also the Contents of its annotation.
    Box SemanticImage(string alternativeText);  // An image with the text that stands for it (Figure). An image without it is an artifact.
    Box SemanticFigure(string alternativeText);  // A figure (Figure): everything the box draws (an image, a chart, a drawing with its labels) is one illustration, described by the alternative text.
    Box SemanticFormula(string alternativeText);  // A mathematical formula (Formula) with the text that stands for it.
    Box SemanticLanguage(string language);  // The language of the content of the box as a BCP 47 tag ("de-DE"), when it differs from Language. It applies to the semantic tag of this box, or without one to the structure elements inside it.
    Box SemanticIgnore();  // The content of the box is decoration that is not part of the logical structure (an artifact): it is skipped by screen readers. Semantic tags inside it have no effect.
}
```

### BoxShadow

Shadow behind a box (`Shadow`). Lengths are in pt.

<!-- snippet kind=none -->
```csharp
sealed record BoxShadow
{
    BoxShadow();
    double OffsetX { get; init; }  // Shift to the right.
    double OffsetY { get; init; }  // Shift down.
    double Blur { get; init; }  // How far the edge of the shadow fades out (0 = a sharp edge).
    double Spread { get; init; }  // How much larger than the box the shadow is.
    Color Color { get; init; }  // Color of the shadow at its darkest, usually partly transparent.
}
```

### Color

RGB color (8 bits per channel) with an optional opacity. A color is opaque unless made transparent with `WithAlpha`, `FromArgb` or an 8-digit hex notation.

<!-- snippet kind=none -->
```csharp
readonly struct Color
{
    static readonly Color Black;  // Opaque black, #000000; also default(Color).
    static readonly Color White;  // Opaque white, #FFFFFF.
    static readonly Color Transparent;  // Fully transparent (paints nothing).
    Color(byte R, byte G, byte B);
    Color WithAlpha(byte alpha);  // The same color with the given opacity (0–255).
    Color WithAlpha(double opacity);  // The same color with the given opacity as a fraction (0 = transparent, 1 = opaque).
    static Color FromRgb(byte red, byte green, byte blue);  // Opaque color from its red, green and blue components (0–255).
    static Color FromArgb(byte alpha, byte red, byte green, byte blue);  // Color from its opacity (255 = opaque, 0 = fully transparent) and red, green and blue components.
    static Color FromArgb(uint argb);  // From a number 0xAARRGGBB (as in QuestPDF); 0xRRGGBB without alpha is NOT accepted here, use FromRgb.
    static Color FromRgb(uint rgb);  // From a number 0xRRGGBB (opaque).
    static Color FromHex(string hex);  // From #RRGGBB, RRGGBB or short #RGB notation; with opacity: #AARRGGBB or short #ARGB (alpha first).
    byte R { get; init; }
    byte G { get; init; }
    byte B { get; init; }
    byte A { get; }  // Opacity: 255 = opaque (default), 0 = fully transparent.
    bool IsOpaque { get; }  // Whether the color is fully opaque.
}
```

### Colors

Named colors: black, white, transparent and the Material Design palette (`Colors.Blue.Medium`, `Colors.Grey.Lighten3`, `Colors.Red.Accent2`).

<!-- snippet kind=none -->
```csharp
static class Colors
{
    static readonly Color Black;  // Black, #000000.
    static readonly Color White;  // White, #FFFFFF.
    static readonly Color Transparent;  // Fully transparent (paints nothing); the same as Transparent.
}
```

### ColumnBuilder

Column: elements stacked vertically.

<!-- snippet kind=none -->
```csharp
sealed class ColumnBuilder
{
    Box Item();  // New column element.
    ColumnBuilder();
    double Spacing { get; set; }  // Spacing between elements in pt.
}
```

### ContentPosition

Where recorded content was drawn (`CapturePosition`): page (1-based) and area in pt from the top-left corner of the page.

<!-- snippet kind=none -->
```csharp
readonly struct ContentPosition
{
    ContentPosition(int PageNumber, double X, double Y, double Width, double Height);
    int PageNumber { get; init; }
    double X { get; init; }
    double Y { get; init; }
    double Width { get; init; }
    double Height { get; init; }
}
```

### DecorationBuilder

Parts of `Decoration`.

<!-- snippet kind=none -->
```csharp
sealed class DecorationBuilder
{
    DecorationBuilder();
    Box Before { get; }  // Repeated above the content on every page the content spans.
    Box Content { get; }  // The content (splits across pages).
    Box After { get; }  // Repeated below the content on every page.
}
```

### DocumentInfo

Document metadata (Document Information dictionary).

<!-- snippet kind=none -->
```csharp
sealed class DocumentInfo
{
    DocumentInfo();
    string? Title { get; set; }  // Document title (null = not written).
    string? Author { get; set; }  // Name of the author (null = not written).
    string? Subject { get; set; }  // Subject of the document (null = not written).
    string? Keywords { get; set; }  // Keywords, as one string (null = not written).
    string? Creator { get; set; }  // Application that created the content.
    string Producer { get; set; }  // Defaults to "BlitzPdf x.y.z".
    DateTimeOffset? CreationDate { get; set; }  // When the document was created; null = no creation date is written (it is not set to the current time).
    DateTimeOffset? ModifiedDate { get; set; }  // When the document was last modified; null = no modification date is written.
    string? Language { get; set; }  // Language of the text as a BCP 47 tag ("en-US", "bs"): used by screen readers and text search.
}
```

### DynamicBlock

Content made by `CreateElement`, with the size it takes.

<!-- snippet kind=none -->
```csharp
sealed class DynamicBlock
{
    double Width { get; }  // Width the content takes, in pt.
    double Height { get; }  // Height the content takes, in pt (may be more than AvailableHeight: then it does not fit).
}
```

### DynamicContent

What a dynamic component shows on the current page.

<!-- snippet kind=none -->
```csharp
sealed class DynamicContent
{
    DynamicContent();
    DynamicBlock? Content { get; init; }  // Content of this page (null = nothing on this page).
    bool HasMoreContent { get; init; }  // The component has more to show: it is asked again on the next page.
}
```

### DynamicContext

The page and space a dynamic component composes for.

<!-- snippet kind=none -->
```csharp
sealed class DynamicContext
{
    DynamicBlock CreateElement(Action<Box> compose);  // Makes content and measures it at AvailableWidth and unlimited height, so the component can decide how much of its data fits on this page.
    int PageNumber { get; }  // Printed page number.
    int TotalPages { get; }  // Total page count, or 0 when it is not known yet (in page content).
    double AvailableWidth { get; }  // Width of the space, in pt.
    double AvailableHeight { get; }  // Height of the space that is left on this page, in pt.
}
```

### EncryptionAlgorithm

The encryption written by `Encrypt`.

<!-- snippet kind=none -->
```csharp
enum EncryptionAlgorithm
{
    Rc4_40,  // RC4 with a 40-bit key (PDF 1.1). Broken; only for tools that know nothing else.
    Rc4_128,  // RC4 with a 128-bit key (PDF 1.4). Weak by today's standards.
    Aes128,  // AES with a 128-bit key (PDF 1.6).
    Aes256,  // AES with a 256-bit key (PDF 2.0, also read by viewers for PDF 1.7). The default.
}
```

### EncryptionOptions

Passwords, algorithm and permissions for `Encrypt`.

<!-- snippet kind=none -->
```csharp
sealed class EncryptionOptions
{
    EncryptionOptions();
    string? UserPassword { get; set; }  // The password needed to open the file; null or empty = the file opens without a password.
    string? OwnerPassword { get; set; }  // The password that gives full access (and may change the permissions); null or empty = the user password. Set it when permissions are restricted, otherwise everyone who can open the file is its owner.
    EncryptionAlgorithm Algorithm { get; set; }  // The algorithm; AES-256 by default.
    bool EncryptMetadata { get; set; }  // Also encrypt the XMP metadata stream (default). false leaves it readable for search tools; this needs Aes128 or Aes256 (RC4 always encrypts it).
    bool AllowPrinting { get; set; }  // Printing is allowed.
    bool AllowHighQualityPrinting { get; set; }  // Printing in full quality is allowed (otherwise only a degraded print). Not known to Rc4_40.
    bool AllowModification { get; set; }  // Changing the content is allowed.
    bool AllowContentExtraction { get; set; }  // Copying and extracting text and graphics is allowed.
    bool AllowAnnotation { get; set; }  // Adding and changing annotations (comments) and filling forms is allowed.
    bool AllowFillingForms { get; set; }  // Filling form fields is allowed, even when AllowAnnotation is not. Not known to Rc4_40.
    bool AllowAssembly { get; set; }  // Inserting, rotating and deleting pages is allowed. Not known to Rc4_40.
    bool AllowAccessibilityExtraction { get; set; }  // Extracting text for accessibility (screen readers) is allowed. Not known to Rc4_40.
}
```

### FacturXProfile

The profile of a Factur-X / ZUGFeRD invoice: how much of the invoice its XML carries.

<!-- snippet kind=none -->
```csharp
enum FacturXProfile
{
    Minimum,  // MINIMUM: the totals only.
    BasicWL,  // BASIC WL: the document level without lines.
    Basic,  // BASIC.
    EN16931,  // EN 16931 (formerly COMFORT): the European standard for e-invoices.
    Extended,  // EXTENDED.
    XRechnung,  // XRECHNUNG: the German CIUS; the attached file is named xrechnung.xml.
}
```

### FontFeatures

The registered OpenType feature tags, for enabling or disabling typographic features of a font (for example `StandardLigatures`, `SmallCapitals` or `TabularFigures`).

<!-- snippet kind=none -->
```csharp
static class FontFeatures
{
    const string AccessAllAlternates;  // OpenType feature "aalt": access all alternates.
    const string AboveBaseForms;  // OpenType feature "abvf": above base forms.
    const string AboveBaseMarkPositioning;  // OpenType feature "abvm": above base mark positioning.
    const string AboveBaseSubstitutions;  // OpenType feature "abvs": above base substitutions.
    const string AlternativeFractions;  // OpenType feature "afrc": alternative fractions.
    const string Akhand;  // OpenType feature "akhn": akhand.
    const string BelowBaseForms;  // OpenType feature "blwf": below base forms.
    const string BelowBaseMarkPositioning;  // OpenType feature "blwm": below base mark positioning.
    const string BelowBaseSubstitutions;  // OpenType feature "blws": below base substitutions.
    const string ContextualAlternates;  // OpenType feature "calt": contextual alternates.
    const string CaseSensitiveForms;  // OpenType feature "case": case sensitive forms.
    const string GlyphCompositionDecomposition;  // OpenType feature "ccmp": glyph composition decomposition.
    const string ConjunctFormAfterRo;  // OpenType feature "cfar": conjunct form after ro.
    const string ContextualHalfWidthSpacing;  // OpenType feature "chws": contextual half width spacing.
    const string ConjunctForms;  // OpenType feature "cjct": conjunct forms.
    const string ContextualLigatures;  // OpenType feature "clig": contextual ligatures.
    const string CenteredCjkPunctuation;  // OpenType feature "cpct": centered cjk punctuation.
    const string CapitalSpacing;  // OpenType feature "cpsp": capital spacing.
    const string ContextualSwash;  // OpenType feature "cswh": contextual swash.
    const string CursivePositioning;  // OpenType feature "curs": cursive positioning.
    const string PetiteCapitalsFromCapitals;  // OpenType feature "c2pc": petite capitals from capitals.
    const string SmallCapitalsFromCapitals;  // OpenType feature "c2sc": small capitals from capitals.
    const string Distances;  // OpenType feature "dist": distances.
    const string DiscretionaryLigatures;  // OpenType feature "dlig": discretionary ligatures.
    const string Denominators;  // OpenType feature "dnom": denominators.
    const string DotlessForms;  // OpenType feature "dtls": dotless forms.
    const string ExpertForms;  // OpenType feature "expt": expert forms.
    const string FinalGlyphOnLineAlternates;  // OpenType feature "falt": final glyph on line alternates.
    const string TerminalForms2;  // OpenType feature "fin2": terminal forms 2.
    const string TerminalForms3;  // OpenType feature "fin3": terminal forms 3.
    const string TerminalForms;  // OpenType feature "fina": terminal forms.
    const string FlattenedAccentForms;  // OpenType feature "flac": flattened accent forms.
    const string Fractions;  // OpenType feature "frac": fractions.
    const string FullWidths;  // OpenType feature "fwid": full widths.
    const string HalfForms;  // OpenType feature "half": half forms.
    const string HalantForms;  // OpenType feature "haln": halant forms.
    const string AlternateHalfWidths;  // OpenType feature "halt": alternate half widths.
    const string HistoricalForms;  // OpenType feature "hist": historical forms.
    const string HorizontalKanaAlternates;  // OpenType feature "hkna": horizontal kana alternates.
    const string HistoricalLigatures;  // OpenType feature "hlig": historical ligatures.
    const string Hangul;  // OpenType feature "hngl": hangul.
    const string HojoKanjiForms;  // OpenType feature "hojo": hojo kanji forms.
    const string HalfWidths;  // OpenType feature "hwid": half widths.
    const string InitialForms;  // OpenType feature "init": initial forms.
    const string IsolatedForms;  // OpenType feature "isol": isolated forms.
    const string Italics;  // OpenType feature "ital": italics.
    const string JustificationAlternates;  // OpenType feature "jalt": justification alternates.
    const string Jis78Forms;  // OpenType feature "jp78": jis 78 forms.
    const string Jis83Forms;  // OpenType feature "jp83": jis 83 forms.
    const string Jis90Forms;  // OpenType feature "jp90": jis 90 forms.
    const string Jis2004Forms;  // OpenType feature "jp04": jis 2004 forms.
    const string Kerning;  // OpenType feature "kern": kerning.
    const string LeftBounds;  // OpenType feature "lfbd": left bounds.
    const string StandardLigatures;  // OpenType feature "liga": standard ligatures.
    const string LeadingJamoForms;  // OpenType feature "ljmo": leading jamo forms.
    const string LiningFigures;  // OpenType feature "lnum": lining figures.
    const string LocalizedForms;  // OpenType feature "locl": localized forms.
    const string LeftToRightAlternates;  // OpenType feature "ltra": left to right alternates.
    const string LeftToRightMirroredForms;  // OpenType feature "ltrm": left to right mirrored forms.
    const string MarkPositioning;  // OpenType feature "mark": mark positioning.
    const string MedialForms2;  // OpenType feature "med2": medial forms 2.
    const string MedialForms;  // OpenType feature "medi": medial forms.
    const string MathematicalGreek;  // OpenType feature "mgrk": mathematical greek.
    const string MarkToMarkPositioning;  // OpenType feature "mkmk": mark to mark positioning.
    const string MarkPositioningViaSubstitution;  // OpenType feature "mset": mark positioning via substitution.
    const string AlternateAnnotationForms;  // OpenType feature "nalt": alternate annotation forms.
    const string NlcKanjiForms;  // OpenType feature "nlck": nlc kanji forms.
    const string NuktaForms;  // OpenType feature "nukt": nukta forms.
    const string Numerators;  // OpenType feature "numr": numerators.
    const string OldstyleFigures;  // OpenType feature "onum": oldstyle figures.
    const string OpticalBounds;  // OpenType feature "opbd": optical bounds.
    const string Ordinals;  // OpenType feature "ordn": ordinals.
    const string Ornaments;  // OpenType feature "ornm": ornaments.
    const string ProportionalAlternateWidths;  // OpenType feature "palt": proportional alternate widths.
    const string PetiteCapitals;  // OpenType feature "pcap": petite capitals.
    const string ProportionalKana;  // OpenType feature "pkna": proportional kana.
    const string ProportionalFigures;  // OpenType feature "pnum": proportional figures.
    const string PreBaseForms;  // OpenType feature "pref": pre base forms.
    const string PreBaseSubstitutions;  // OpenType feature "pres": pre base substitutions.
    const string PostBaseForms;  // OpenType feature "pstf": post base forms.
    const string PostBaseSubstitutions;  // OpenType feature "psts": post base substitutions.
    const string ProportionalWidths;  // OpenType feature "pwid": proportional widths.
    const string QuarterWidths;  // OpenType feature "qwid": quarter widths.
    const string Randomize;  // OpenType feature "rand": randomize.
    const string RequiredContextualAlternates;  // OpenType feature "rclt": required contextual alternates.
    const string RakarForms;  // OpenType feature "rkrf": rakar forms.
    const string RequiredLigatures;  // OpenType feature "rlig": required ligatures.
    const string RephForms;  // OpenType feature "rphf": reph forms.
    const string RightBounds;  // OpenType feature "rtbd": right bounds.
    const string RightToLeftAlternates;  // OpenType feature "rtla": right to left alternates.
    const string RightToLeftMirroredForms;  // OpenType feature "rtlm": right to left mirrored forms.
    const string RubyNotationForms;  // OpenType feature "ruby": ruby notation forms.
    const string RequiredVariationAlternates;  // OpenType feature "rvrn": required variation alternates.
    const string StylisticAlternates;  // OpenType feature "salt": stylistic alternates.
    const string ScientificInferiors;  // OpenType feature "sinf": scientific inferiors.
    const string OpticalSize;  // OpenType feature "size": optical size.
    const string SmallCapitals;  // OpenType feature "smcp": small capitals.
    const string SimplifiedForms;  // OpenType feature "smpl": simplified forms.
    const string MathScriptStyleAlternates;  // OpenType feature "ssty": math script style alternates.
    const string StretchingGlyphDecomposition;  // OpenType feature "stch": stretching glyph decomposition.
    const string Subscript;  // OpenType feature "subs": subscript.
    const string Superscript;  // OpenType feature "sups": superscript.
    const string Swash;  // OpenType feature "swsh": swash.
    const string Titling;  // OpenType feature "titl": titling.
    const string TrailingJamoForms;  // OpenType feature "tjmo": trailing jamo forms.
    const string TraditionalNameForms;  // OpenType feature "tnam": traditional name forms.
    const string TabularFigures;  // OpenType feature "tnum": tabular figures.
    const string TraditionalForms;  // OpenType feature "trad": traditional forms.
    const string ThirdWidths;  // OpenType feature "twid": third widths.
    const string Unicase;  // OpenType feature "unic": unicase.
    const string AlternateVerticalMetrics;  // OpenType feature "valt": alternate vertical metrics.
    const string VattuVariants;  // OpenType feature "vatu": vattu variants.
    const string VerticalContextualHalfWidthSpacing;  // OpenType feature "vchw": vertical contextual half width spacing.
    const string VerticalAlternates;  // OpenType feature "vert": vertical alternates.
    const string AlternateVerticalHalfMetrics;  // OpenType feature "vhal": alternate vertical half metrics.
    const string VowelJamoForms;  // OpenType feature "vjmo": vowel jamo forms.
    const string VerticalKanaAlternates;  // OpenType feature "vkna": vertical kana alternates.
    const string VerticalKerning;  // OpenType feature "vkrn": vertical kerning.
    const string ProportionalAlternateVerticalMetrics;  // OpenType feature "vpal": proportional alternate vertical metrics.
    const string VerticalAlternatesAndRotation;  // OpenType feature "vrt2": vertical alternates and rotation.
    const string VerticalAlternatesForRotation;  // OpenType feature "vrtr": vertical alternates for rotation.
    const string SlashedZero;  // OpenType feature "zero": slashed zero.
    const string StylisticSet1;  // OpenType feature "ss01": stylistic set 1.
    const string StylisticSet2;  // OpenType feature "ss02": stylistic set 2.
    const string StylisticSet3;  // OpenType feature "ss03": stylistic set 3.
    const string StylisticSet4;  // OpenType feature "ss04": stylistic set 4.
    const string StylisticSet5;  // OpenType feature "ss05": stylistic set 5.
    const string StylisticSet6;  // OpenType feature "ss06": stylistic set 6.
    const string StylisticSet7;  // OpenType feature "ss07": stylistic set 7.
    const string StylisticSet8;  // OpenType feature "ss08": stylistic set 8.
    const string StylisticSet9;  // OpenType feature "ss09": stylistic set 9.
    const string StylisticSet10;  // OpenType feature "ss10": stylistic set 10.
    const string StylisticSet11;  // OpenType feature "ss11": stylistic set 11.
    const string StylisticSet12;  // OpenType feature "ss12": stylistic set 12.
    const string StylisticSet13;  // OpenType feature "ss13": stylistic set 13.
    const string StylisticSet14;  // OpenType feature "ss14": stylistic set 14.
    const string StylisticSet15;  // OpenType feature "ss15": stylistic set 15.
    const string StylisticSet16;  // OpenType feature "ss16": stylistic set 16.
    const string StylisticSet17;  // OpenType feature "ss17": stylistic set 17.
    const string StylisticSet18;  // OpenType feature "ss18": stylistic set 18.
    const string StylisticSet19;  // OpenType feature "ss19": stylistic set 19.
    const string StylisticSet20;  // OpenType feature "ss20": stylistic set 20.
    static string CharacterVariant(int number);  // The tag of a character variant feature: "cv01" to "cv99".
}
```

### FormFillOptions

Settings for `FillForm`.

<!-- snippet kind=none -->
```csharp
sealed class FormFillOptions
{
    FormFillOptions();
    string? FontFamily { get; set; }  // The font family of the filled-in texts; null = the family the form asks for if it is registered, otherwise the built-in one. The font is embedded, so every character it has (and its fallback families have) can be used.
    FontLibrary? Fonts { get; set; }  // Where the fonts come from; null = Default.
    bool IgnoreUnknownFields { get; set; }  // Values for fields that the form does not have are left out; by default they are an error.
}
```

### HAlign

Horizontal alignment of content inside a box.

<!-- snippet kind=none -->
```csharp
enum HAlign
{
    Left,  // Left edge.
    Center,  // Horizontally centered.
    Right,  // Right edge.
    Start,  // The side where reading starts: left, or right in right-to-left content.
    End,  // The side where reading ends.
}
```

### IComponent

Reusable part of a document (address block, line-item table…).

<!-- snippet kind=none -->
```csharp
interface IComponent
{
    void Compose(Box box);  // Describes the component's content in the given box.
}
```

### IDynamicComponent\<TState>

Content composed anew for every page, by code that sees the page number and the space that is left (`Dynamic`): e.g. a table that prints a subtotal at the bottom of every page. `State` is everything the component remembers between pages (e.g. the index of the next row); it must be a value, because the layout tries a page before it draws it and then returns to the state before the trial.

<!-- snippet kind=none -->
```csharp
interface IDynamicComponent<TState>
{
    DynamicContent Compose(DynamicContext context);  // Composes the content of the current page. Called more than once per page (measuring, then drawing), each time with State as it was when the page started, so it must return the same content for the same state.
    TState State { get; set; }  // State between pages. The layout reads and restores it; the component changes it in Compose.
}
```

### ImageExportFormat

File format of exported page images.

<!-- snippet kind=none -->
```csharp
enum ImageExportFormat
{
    Png,  // PNG: lossless, the default.
    Jpeg,  // JPEG: lossy, no transparency. See Quality.
    Webp,  // WebP, always lossless (Quality only sets how hard the encoder works).
}
```

### ImageExportOptions

Settings for `ToImages` and the other image exports.

<!-- snippet kind=none -->
```csharp
sealed class ImageExportOptions
{
    ImageExportOptions();
    ImageExportFormat Format { get; set; }  // The image file format; PNG by default.
    double Dpi { get; set; }  // Resolution in pixels per inch; 288 by default (4 pixels per point: an A4 page is 2381 × 3368 pixels). 72 gives one pixel per point, 144 suits screens.
    int Quality { get; set; }  // Quality of JPEG images, 1 (smallest) to 100 (best); 90 by default. PNG ignores it; WebP is always lossless, and a higher value only gives a slightly smaller file.
    bool TransparentBackground { get; set; }  // Leaves the page transparent where nothing is drawn, instead of white (PNG and WebP; a JPEG is always opaque).
    CompressionLevel PngCompression { get; set; }  // zlib compression level of PNG images; Fastest by default.
}
```

### ImageFit

How an image fits into the available space.

<!-- snippet kind=none -->
```csharp
enum ImageFit
{
    Width,  // Full width, height from the aspect ratio (default).
    Height,  // Full height, width from the aspect ratio.
    Area,  // Largest size that fits, preserving the aspect ratio.
    Stretch,  // Stretch to fill the whole space.
    Cover,  // Fills the whole space preserving the aspect ratio; what sticks out is cut off (CSS object-fit: cover).
}
```

### ImageSize

Size in pt of the space an image is asked for (`Image`).

<!-- snippet kind=none -->
```csharp
readonly struct ImageSize
{
    ImageSize(double Width, double Height);
    double Width { get; init; }
    double Height { get; init; }
}
```

### InlineAlignment

Where an element placed in a line of text sits relative to the text (`Element`).

<!-- snippet kind=none -->
```csharp
enum InlineAlignment
{
    AboveBaseline,  // The bottom of the element on the baseline (default).
    Bottom,  // The bottom of the element at the bottom of the text (the descenders).
    Middle,  // The middle of the element at the middle of the text.
    Top,  // The top of the element at the top of the text (the ascenders).
}
```

### InlinedAlignment

How the elements of a line of `Inlined` are spread over the width.

<!-- snippet kind=none -->
```csharp
enum InlinedAlignment
{
    Left,  // Elements start at the left edge.
    Center,  // Elements are centered; the free space is split between both edges.
    Right,  // Elements end at the right edge.
    Justify,  // The first and last element touch the edges; the free space goes between elements.
    SpaceAround,  // Equal free space around every element.
}
```

### InlinedBuilder

Elements of `Inlined` and how they are arranged.

<!-- snippet kind=none -->
```csharp
sealed class InlinedBuilder
{
    Box Item();  // Next element (it takes its natural size).
    InlinedBuilder();
    double HorizontalSpacing { get; set; }  // Space between elements of a line, in pt.
    double VerticalSpacing { get; set; }  // Space between lines, in pt.
    double Spacing { set; }  // Sets HorizontalSpacing and VerticalSpacing.
    InlinedAlignment Alignment { get; set; }  // How the elements of a line are spread over the width (default: left).
    VAlign LineAlignment { get; set; }  // Where elements of different heights sit in their line (default: top).
}
```

### LayersBuilder

Layers of `Layers`, drawn in the order they are added.

<!-- snippet kind=none -->
```csharp
sealed class LayersBuilder
{
    Box Layer();  // A layer that gets the space of the primary layer; added before the primary layer it is under it, after it over it.
    Box PrimaryLayer();  // The layer that decides the size and the paging of the whole (exactly one).
    LayersBuilder();
}
```

### Margins

Page margins in pt. A number converts implicitly to equal margins on all four sides.

<!-- snippet kind=none -->
```csharp
readonly struct Margins
{
    Margins(double Top, double Right, double Bottom, double Left);
    static implicit operator Margins(double all);  // Equal margins of all pt on all four sides.
    static Margins Symmetric(double vertical, double horizontal);  // Vertical (top/bottom) and horizontal (left/right) margins.
    double Top { get; init; }  // Top margin in pt (finite, not negative).
    double Right { get; init; }  // Right margin in pt (finite, not negative).
    double Bottom { get; init; }  // Bottom margin in pt (finite, not negative).
    double Left { get; init; }  // Left margin in pt (finite, not negative).
}
```

### MissingCharacter

A character that no font of the document has, neither the font of the text nor a fallback font: it is drawn as an empty box (see `MissingCharacters`).

<!-- snippet kind=none -->
```csharp
sealed record MissingCharacter
{
    MissingCharacter(int CodePoint, string FontFamily);
    int CodePoint { get; init; }  // Unicode code point.
    string FontFamily { get; init; }  // Family of the font that the text asked for.
    string Text { get; }  // The character as text.
}
```

### MultiColumnBuilder

Settings and content of `MultiColumn`.

<!-- snippet kind=none -->
```csharp
sealed class MultiColumnBuilder
{
    MultiColumnBuilder();
    int Columns { get; set; }  // Number of columns (default 2).
    double Spacing { get; set; }  // Space between columns in pt.
    bool BalanceHeight { get; set; }  // On the last page the columns are made equally high instead of filling one after another.
    Box Content { get; }  // The content that flows through the columns.
    Box Spacer { get; }  // Drawn in the space between columns (e.g. a vertical line), repeated for every gap.
}
```

### OverlayOptions

Which pages `OverlayFile` and `UnderlayFile` draw on which pages.

<!-- snippet kind=none -->
```csharp
sealed class OverlayOptions
{
    OverlayOptions();
    string? TargetPages { get; set; }  // The pages of the document that get a layer, in the notation of TakePages; null = all pages.
    string? SourcePages { get; set; }  // The pages of the other file that are drawn, one per target page in order; null = all its pages, an empty string = none (use only RepeatSourcePages). Target pages beyond the last source page get nothing unless RepeatSourcePages is set.
    string? RepeatSourcePages { get; set; }  // The pages of the other file that are repeated on the target pages left after SourcePages are used up. A one-page watermark on every page: SourcePages = "", RepeatSourcePages = "1".
    string? Password { get; set; }  // The password of the other file, when it is encrypted.
}
```

### Page

A page section: size, margins, header (top of every page), content (flows across pages) and footer (bottom of every page).

<!-- snippet kind=none -->
```csharp
sealed class Page
{
    void ContinuousSize(double width, double minHeight = 1);  // A page of the given width that is as long as its content (a receipt, a label roll): up to MaxDimension, after which the content continues on another page.
    Page();
    PageSize Size { get; set; }  // Page size; defaults to A4 portrait.
    Margins Margin { get; set; }  // Page margins in pt; defaults to 28 pt (about 1 cm) on all sides.
    Color? Background { get; set; }  // Background color of the whole page (null = no background).
    Action<BackdropBuilder, PageInfo>? Backdrop { get; set; }  // Layers over the whole page (without margins), painted above Background and under the header, content and footer. They are composed for each page, so pages can differ: An image used on several pages is stored once, when the same Image instance is used.
    Action<BackdropBuilder, PageInfo>? Foreground { get; set; }  // Layers over the whole page, painted above everything else (a "DRAFT" stamp, a frame…). Composed for each page, like Backdrop.
    PageSize? MinSize { get; set; }  // The page shrinks to its content, but not below this size (null = pages are exactly Size, or MaxSize when that is set).
    PageSize? MaxSize { get; set; }  // The page grows with its content up to this size (null = up to Size). Used together with MinSize.
    bool RestartPageNumbers { get; set; }  // Page numbers start at 1 again with this section. The total page count then covers the pages up to the next section that restarts the numbers.
    Func<TextStyle, TextStyle>? TextStyle { get; set; }  // Text style modification for this section (e.g. s => s.WithSize(9)).
    Box Header { get; }  // Content repeated at the top of every page of the section.
    Box Content { get; }  // Main content; it flows across as many pages as it needs.
    Box Footer { get; }  // Content repeated at the bottom of every page of the section.
}
```

### PageInfo

A page within its section: its number (1-based) and the number of pages of the section.

<!-- snippet kind=none -->
```csharp
readonly struct PageInfo
{
    PageInfo(int Number, int Count);
    int Number { get; init; }
    int Count { get; init; }
    bool IsFirst { get; }  // Whether this is the first page of its section.
    bool IsLast { get; }  // Whether this is the last page of its section.
}
```

### PageNumberFormat

Ready-made formats for page numbers: `text.PageNumber(format: PageNumberFormat.RomanLower)`.

<!-- snippet kind=none -->
```csharp
static class PageNumberFormat
{
    static string Roman(int number);  // I, II, III, IV… (numbers below 1 or above 3999 are written in digits).
    static string RomanLower(int number);  // i, ii, iii, iv…
    static string Letters(int number);  // A, B, … Z, AA, AB…
    static string LettersLower(int number);  // a, b, … z, aa, ab…
    static Func<int, string> Padded(int digits);  // Digits padded with zeros to the given length: 007.
}
```

### PagePosition

The page content is being placed on (`ShowIf`). `TotalPages` is 0 in page content, where the page count is not known yet; in headers and footers it is known.

<!-- snippet kind=none -->
```csharp
readonly struct PagePosition
{
    PagePosition(int PageNumber, int TotalPages, int DocumentPage);
    int PageNumber { get; init; }  // Printed page number (restarts with RestartPageNumbers).
    int TotalPages { get; init; }  // Pages numbered together with this one, or 0 when not known yet.
    int DocumentPage { get; init; }  // Number of the page in the whole document (1-based, never restarts).
}
```

### PageSize

Page size in PDF points (1 pt = 1/72 inch).

<!-- snippet kind=none -->
```csharp
readonly struct PageSize
{
    const double MaxDimension;  // The largest page dimension PDF readers support (200 inches).
    static readonly PageSize A0;  // 841 × 1189 mm (2383.94 × 3370.39 pt).
    static readonly PageSize A1;  // 594 × 841 mm (1683.78 × 2383.94 pt).
    static readonly PageSize A2;  // 420 × 594 mm (1190.55 × 1683.78 pt).
    static readonly PageSize A3;  // 297 × 420 mm (841.89 × 1190.55 pt).
    static readonly PageSize A4;  // 210 × 297 mm (595.28 × 841.89 pt).
    static readonly PageSize A5;  // 148 × 210 mm (419.53 × 595.28 pt).
    static readonly PageSize A6;  // 105 × 148 mm (297.64 × 419.53 pt).
    static readonly PageSize A7;  // 74 × 105 mm (209.76 × 297.64 pt).
    static readonly PageSize A8;  // 52 × 74 mm (147.4 × 209.76 pt).
    static readonly PageSize A9;  // 37 × 52 mm (104.88 × 147.4 pt).
    static readonly PageSize A10;  // 26 × 37 mm (73.7 × 104.88 pt).
    static readonly PageSize B0;  // 1000 × 1414 mm (2834.65 × 4008.19 pt).
    static readonly PageSize B1;  // 707 × 1000 mm (2004.09 × 2834.65 pt).
    static readonly PageSize B2;  // 500 × 707 mm (1417.32 × 2004.09 pt).
    static readonly PageSize B3;  // 353 × 500 mm (1000.63 × 1417.32 pt).
    static readonly PageSize B4;  // 250 × 353 mm (708.66 × 1000.63 pt).
    static readonly PageSize B5;  // 176 × 250 mm (498.9 × 708.66 pt).
    static readonly PageSize B6;  // 125 × 176 mm (354.33 × 498.9 pt).
    static readonly PageSize B7;  // 88 × 125 mm (249.45 × 354.33 pt).
    static readonly PageSize B8;  // 62 × 88 mm (175.75 × 249.45 pt).
    static readonly PageSize B9;  // 44 × 62 mm (124.72 × 175.75 pt).
    static readonly PageSize B10;  // 31 × 44 mm (87.87 × 124.72 pt).
    static readonly PageSize C0;  // 917 × 1297 mm (2599.37 × 3676.54 pt).
    static readonly PageSize C1;  // 648 × 917 mm (1836.85 × 2599.37 pt).
    static readonly PageSize C2;  // 458 × 648 mm (1298.27 × 1836.85 pt).
    static readonly PageSize C3;  // 324 × 458 mm (918.43 × 1298.27 pt).
    static readonly PageSize C4;  // 229 × 324 mm (649.13 × 918.43 pt).
    static readonly PageSize C5;  // 162 × 229 mm (459.21 × 649.13 pt).
    static readonly PageSize C6;  // 114 × 162 mm (323.15 × 459.21 pt).
    static readonly PageSize C7;  // 81 × 114 mm (229.61 × 323.15 pt).
    static readonly PageSize C8;  // 57 × 81 mm (161.57 × 229.61 pt).
    static readonly PageSize C9;  // 40 × 57 mm (113.39 × 161.57 pt).
    static readonly PageSize C10;  // 28 × 40 mm (79.37 × 113.39 pt).
    static readonly PageSize Letter;  // 8.5 × 11 in (612 × 792 pt).
    static readonly PageSize Legal;  // 8.5 × 14 in (612 × 1008 pt).
    static readonly PageSize Tabloid;  // 11 × 17 in (792 × 1224 pt).
    static readonly PageSize Ledger;  // 17 × 11 in (1224 × 792 pt).
    static readonly PageSize Executive;  // 7.25 × 10.5 in (522 × 756 pt).
    static readonly PageSize Statement;  // 5.5 × 8.5 in (396 × 612 pt).
    static readonly PageSize Folio;  // 8.5 × 13 in (612 × 936 pt).
    static readonly PageSize Postcard;  // 100 × 148 mm (283.46 × 419.53 pt).
    static readonly PageSize ArchA;  // 9 × 12 in (648 × 864 pt).
    static readonly PageSize ArchB;  // 12 × 18 in (864 × 1296 pt).
    static readonly PageSize ArchC;  // 18 × 24 in (1296 × 1728 pt).
    static readonly PageSize ArchD;  // 24 × 36 in (1728 × 2592 pt).
    static readonly PageSize ArchE;  // 36 × 48 in (2592 × 3456 pt).
    static readonly PageSize EnvelopeDL;  // 110 × 220 mm (311.81 × 623.62 pt).
    static readonly PageSize EnvelopeC5;  // 162 × 229 mm (459.21 × 649.13 pt).
    static readonly PageSize Envelope10;  // 4.12 × 9.5 in (297 × 684 pt).
    PageSize(double Width, double Height);
    static PageSize FromMillimeters(double width, double height);  // Size given in millimeters (1 mm = 72/25.4 pt).
    PageSize Landscape();  // The same size turned so that the width is the longer side; unchanged when it already is.
    PageSize Portrait();  // The same size turned so that the height is the longer side; unchanged when it already is.
    static PageSize FromInches(double width, double height);  // Size given in inches (1 inch = 72 pt).
    static PageSize FromCentimeters(double width, double height);  // Size given in centimeters (1 cm = 720/25.4 pt).
    double Width { get; init; }  // Width in pt; must be finite and greater than 0.
    double Height { get; init; }  // Height in pt; must be finite and greater than 0.
}
```

### PdfAConformance

PDF/A (ISO 19005) conformance of a document: a file made for long-term archiving.

<!-- snippet kind=none -->
```csharp
enum PdfAConformance
{
    None,  // The document is not a PDF/A file (default).
    PdfA2B,  // PDF/A-2b: the visual appearance is preserved.
    PdfA2U,  // PDF/A-2u: like 2b, and all text can be extracted as Unicode.
    PdfA2A,  // PDF/A-2a: like 2u, and the document is tagged (see Tagged).
    PdfA3B,  // PDF/A-3b: like 2b, and any file may be attached (e.g. the XML of an e-invoice).
    PdfA3U,  // PDF/A-3u: like 3b, and all text can be extracted as Unicode.
    PdfA3A,  // PDF/A-3a: like 3u, and the document is tagged.
}
```

### PdfBookmark

A bookmark (outline entry) of a loaded PDF; see `Bookmarks`.

<!-- snippet kind=none -->
```csharp
sealed record PdfBookmark
{
    PdfBookmark(string Title, int Level, int? Page);
    string Title { get; init; }  // The text of the entry.
    int Level { get; init; }  // 0 = top level, 1 = under the last entry of level 0, and so on.
    int? Page { get; init; }  // The page it leads to, starting at 1; null when it leads to no page of the document (a heading, a web address).
}
```

### PdfDocument

A PDF document described in code. Data can come from any source (plain C#): The description can be rendered multiple times (`WriteTo`); it is laid out anew each time.

<!-- snippet kind=none -->
```csharp
sealed class PdfDocument
{
    PdfDocument AddPage(Action<Page> compose);  // Adds a page section: content flows across as many pages as needed, and the header and footer repeat on each one.
    static PdfDocument Merge(IEnumerable<PdfDocument> documents, bool continuousPageNumbers = false);  // One document made of the pages of several, in the given order. Every part keeps its own text style, fonts and section names (a link leads to the section of its own part, or to another part if its own has none with that name); metadata and settings are those of the first document.
    static PdfDocument Merge(params PdfDocument[] documents);
    PdfDocument AddPage(PageSize size, Margins margin, Action<Page> compose);
    void WriteTo(Stream output, CancellationToken cancellationToken = default(CancellationToken));  // Writes the PDF to a stream (the stream is left open).
    byte[] ToArray(CancellationToken cancellationToken = default(CancellationToken));  // The PDF as a byte array.
    void Save(string path, CancellationToken cancellationToken = default(CancellationToken));  // Saves the PDF to a file. An existing file is replaced only after the new one was written completely: after an error or a cancellation it still has its old content, and no unfinished file stays behind.
    string SaveAndOpen(string? path = null);  // Saves the PDF and opens it in the default PDF viewer: handy while designing a document. Without a path the file goes to the temporary folder.
    IReadOnlyList<byte[]> ToImages(ImageExportOptions? options = null, CancellationToken cancellationToken = default(CancellationToken));  // Renders every page to an image (PNG by default, at 288 DPI) and returns the encoded files in page order. The layout pass is the one used for PDF, so the pages are identical to the PDF's. Pages, and the parts of a large page, are rasterized and encoded on several threads.
    IEnumerable<byte[]> EnumerateImages(ImageExportOptions? options = null, CancellationToken cancellationToken = default(CancellationToken));  // Renders the pages to images one at a time, as they are asked for: only one page's pixels are in memory at once (a page is still rasterized and encoded on several threads). The document is laid out when the enumeration starts.
    void SaveImages(Func<int, string> pathForPageIndex, ImageExportOptions? options = null, CancellationToken cancellationToken = default(CancellationToken));  // Renders every page to an image file. pathForPageIndex gives the file path for a page index (0-based); existing files are overwritten.
    IReadOnlyList<string> ToSvg(CancellationToken cancellationToken = default(CancellationToken));  // Every page as a standalone SVG document, in page order. Text is written as glyph outlines (no fonts are needed to show it, and it looks exactly as in the PDF); images are embedded.
    IEnumerable<string> EnumerateSvg(CancellationToken cancellationToken = default(CancellationToken));  // The pages as SVG documents one at a time, as they are asked for. The document is laid out when the enumeration starts.
    void SaveSvg(Func<int, string> pathForPageIndex, CancellationToken cancellationToken = default(CancellationToken));  // Saves every page as an SVG file (UTF-8). pathForPageIndex gives the file path for a page index (0-based); existing files are overwritten.
    PdfDocument AddAttachment(AttachmentOptions options);  // Embeds a file in the document (the paper clip of PDF viewers), with its relationship to the document (/AFRelationship). PDF/A-3 allows any file, PDF/A-2 only PDF/A files (set MimeType to application/pdf). A file read from FilePath is read now.
    PdfDocument AddAttachment(string fileName, byte[] data, string? mimeType = null, string? description = null, AttachmentRelationship relationship = Unspecified);  // Embeds a file given as bytes; see AddAttachment.
    PdfDocument ExtendMetadata(string xmpRdfFragment);  // Extends the XMP metadata of the document: the given rdf:Description element(s) are added to the packet, after the description made from Info. A document with a fragment gets an XMP metadata stream even without PDF/A. Under PDF/A, properties of a namespace the standard does not know need a description of their schema (pdfaExtension:schemas) in the fragment.
    PdfDocument AddFacturX(byte[] invoiceXml, FacturXProfile profile = EN16931, string? version = null, AttachmentRelationship? relationship = null);  // Makes the document a Factur-X / ZUGFeRD invoice: attaches the invoice XML (as factur-x.xml, or xrechnung.xml for XRechnung) with the relationship the specification asks for (Data for MINIMUM and BASIC WL, otherwise Alternative), adds the Factur-X XMP properties with the description of their schema, and sets PdfA to PDF/A-3b unless a PDF/A-3 level is already set. The XML itself (UN/CEFACT Cross Industry Invoice) is made by the caller and is not checked.
    PdfDocument();
    DocumentInfo Info { get; }  // Metadata (title, author, dates…).
    TextStyle TextStyle { get; set; }  // Default text style for the whole document (Lato 12 pt, black).
    FontLibrary Fonts { get; set; }  // Fonts available to the document (by default the embedded Lato + registered fonts).
    CompressionLevel Compression { get; set; }  // Flate compression level for content streams and fonts.
    bool ObjectStreams { get; set; }  // Objects without streams (pages, links, fonts, metadata) are packed into compressed object streams, and the xref table becomes an xref stream (PDF 1.5, supported by every modern reader). The file is smaller, by up to ~30 % for documents with many links. false = classic xref table, for very old tools.
    int ImageRasterDpi { get; set; }  // Images drawn smaller than their pixels allow are embedded downscaled to this resolution (pixels per inch), which can make a document with large photos many times smaller. 0 (default) = images are embedded as they are. WithRasterDpi on an image wins.
    ImageCompressionQuality ImageCompressionQuality { get; set; }  // How images that are not JPEG files already are compressed: Best (default) is lossless, the other levels store them as JPEG. WithCompressionQuality on an image wins.
    IReadOnlyList<Page> Pages { get; }  // Page definitions (sections) in the order they were added.
    IReadOnlyDictionary<string, IReadOnlyList<ContentPosition>> CapturedPositions { get; }  // Where the boxes marked with CapturePosition were drawn in the last rendering of this document, by name (a box split across pages has one entry per page). Empty before the first rendering.
    IReadOnlyList<MissingCharacter> MissingCharacters { get; }  // The characters that no font had when the document was last written or turned into images: they are drawn as empty boxes. Empty before that, and when nothing is missing. To stop with an error at the first one instead, use ThrowOnMissingGlyphs.
    PdfAConformance PdfA { get; set; }  // PDF/A conformance. The document then gets XMP metadata with the conformance claim and an sRGB output intent, and what the standard forbids is an error when the document is written (a font that is not embedded, a file attached to PDF/A-2 that is not a PDF). Levels 2a and 3a also make the document tagged. Can be combined with PdfUA. The library writes colours as DeviceRGB/DeviceGray, which the sRGB output intent covers; a CMYK JPEG image is embedded as it is and is not valid in such a file.
    PdfUAConformance PdfUA { get; set; }  // PDF/UA conformance: the document is tagged (see Tagged), and Title and Language are required. Every figure needs alternative text (SemanticImage); an image without it is treated as decoration. The meaning of the tags (a real reading order, headings that are headings) is up to the author. Can be combined with PdfA.
    bool Tagged { get; set; }  // The PDF is tagged: it carries its logical structure (headings, paragraphs, lists, tables, figures) for screen readers, reflow and text export, as described by the Semantic… methods of Box. PDF/UA and PDF/A levels 2a and 3a tag the document whatever this says. A document that is not tagged is written exactly as before, and semantic tags in it have no effect.
    bool OutlineFromHeadings { get; set; }  // In a tagged document semantic headings (SemanticHeading1…) become outline entries (bookmarks) by themselves, unless the heading has a Bookmark of its own. Default: true.
}
```

### PdfFormField

A field of a PDF form; see `FormFields`.

<!-- snippet kind=none -->
```csharp
sealed class PdfFormField
{
    string Name { get; }  // The full name, with the names of the groups it is in: address.city.
    PdfFormFieldKind Kind { get; }  // What the field is.
    string? Value { get; }  // The value: the text, or the selected option. Null for an empty field, a box that is not ticked and a group without a selection. For a list with several selected entries the first one; see Values.
    IReadOnlyList<string> Values { get; }  // All selected entries of a list; otherwise Value alone, or nothing.
    IReadOnlyList<string> Options { get; }  // The values that a check box, a radio button or a list can have.
    string? Description { get; }  // The description that viewers show for the field; null if it has none.
    int? Page { get; }  // The first page with the field, starting at 1; null if no page shows it.
    int? MaxLength { get; }  // The largest number of characters of a text; null = no limit.
    bool IsMultiline { get; }  // A text box with several lines.
    bool IsReadOnly { get; }  // Viewers do not let the user change the field (FillForm still can).
    bool IsRequired { get; }  // The form asks for a value.
}
```

### PdfFormFieldKind

What a form field is; see `PdfFormField`.

<!-- snippet kind=none -->
```csharp
enum PdfFormFieldKind
{
    Text,  // A text box.
    CheckBox,  // A box that is ticked or not.
    RadioButton,  // A group of buttons of which one is selected.
    ComboBox,  // A drop-down list, possibly with a text of one's own.
    ListBox,  // A list that is always open, possibly with several selected entries.
    PushButton,  // A button that does something; it has no value.
    Signature,  // A place for a digital signature.
}
```

### PdfOperation

Operations on existing PDF files: select, reorder and merge pages, place pages of another file under or over pages, encrypt and decrypt, attach files, extend the XMP metadata and linearize. Fully managed. Every step returns the same object. Nothing is written until `Save`, `ToArray` or `WriteTo`; those can be called more than once. An encrypted file keeps its encryption unless `Encrypt` or `Decrypt` is called. An instance is not thread-safe.

<!-- snippet kind=none -->
```csharp
sealed class PdfOperation
{
    static PdfOperation LoadFile(string path, string? password = null);  // Loads a PDF file.
    static PdfOperation Load(byte[] pdf, string? password = null);  // Loads a PDF from memory. The array must not be changed while the operation is in use.
    static PdfOperation Load(Stream pdf, string? password = null);  // Loads a PDF from a stream (read to its end; the stream is left open).
    static PdfOperation Load(PdfDocument document);  // Renders a document and loads the result, so every operation also works on a new document.
    PdfOperation TakePages(string selector);  // Keeps the selected pages, in the order of the selection: selects, removes, reorders and repeats pages. The selection uses the notation of qpdf: pages and ranges separated by commas ("1-3,5"), z for the last page, r2 for the second page from the end, descending ranges ("z-1" reverses the document) and a final :even or :odd that keeps every second page of the selection ("1-z:odd"). Page numbers refer to the pages at this point, starting at 1. Outline items, named destinations and links that lead to removed pages are removed.
    PdfOperation MergeFile(string path, string? pageSelector = null, string? password = null);  // Appends pages of another PDF file. Its links keep working, its form fields join the form of the result, and the bookmarks that lead to the appended pages are added after the ones that are there.
    PdfOperation MergeFile(byte[] pdf, string? pageSelector = null, string? password = null);  // Appends pages of another PDF held in memory.
    PdfOperation Merge(PdfDocument document, string? pageSelector = null);  // Renders a document and appends its pages.
    PdfOperation OverlayFile(string path, OverlayOptions? options = null);  // Draws pages of another PDF file over the content of the pages (a stamp, a letterhead with transparency). The source page is scaled to fit the target page and centered.
    PdfOperation OverlayFile(byte[] pdf, OverlayOptions? options = null);  // Draws pages of another PDF held in memory over the content of the pages.
    PdfOperation UnderlayFile(string path, OverlayOptions? options = null);  // Draws pages of another PDF file under the content of the pages (a background, stationery). The source page is scaled to fit the target page and centered.
    PdfOperation UnderlayFile(byte[] pdf, OverlayOptions? options = null);  // Draws pages of another PDF held in memory under the content of the pages.
    PdfOperation Encrypt(EncryptionOptions options);  // Encrypts the result with the standard security handler. With an empty user password everyone can open the file, and the permissions say what viewers allow without the owner password.
    PdfOperation Decrypt();  // Writes the result without encryption. The password of an encrypted file is given when it is loaded; for a file that is not encrypted this changes nothing.
    PdfOperation RemoveRestrictions();  // Removes the restrictions (printing, copying, editing…) of an encrypted file by writing it without encryption. A file with a user password must still be loaded with its password.
    PdfOperation AddAttachment(AttachmentOptions options);  // Embeds a file in the document (an attachment), also listed as an associated file (/AF) of the document.
    PdfOperation ExtendMetadata(string xmpRdfFragment);  // Extends the XMP metadata of the document: the given rdf:Description element(s) are inserted before </rdf:RDF>. A document without XMP metadata first gets a packet built from its information dictionary (title, author, dates…). The metadata stream is written uncompressed, as archiving standards and e-invoice formats (ZUGFeRD / Factur-X) require.
    PdfOperation Linearize(bool linearize = true);  // Writes a linearized file ("fast web view"): a viewer that loads the file over a network can show the first page before the rest has arrived. A linearized file uses classic cross-reference tables, so it is somewhat larger than the default output.
    PdfOperation UseObjectStreams(bool objectStreams);  // true (default): objects without stream data are packed into compressed object streams and the cross-reference data is a stream (PDF 1.5), which gives the smallest file. false: a classic cross-reference table, for very old tools.
    void Save(string path, CancellationToken cancellationToken = default(CancellationToken));  // Saves the result to a file (an existing file is overwritten, also the file that was loaded). The file is replaced only after the result was written completely.
    byte[] ToArray(CancellationToken cancellationToken = default(CancellationToken));  // The result as a byte array.
    void WriteTo(Stream output, CancellationToken cancellationToken = default(CancellationToken));  // Writes the result to a stream (the stream is left open).
    PdfOperation FillForm(IReadOnlyDictionary<string, string?> values, FormFillOptions? options = null);  // Fills in form fields. A text field takes the text, a check box "true" or "false" (or the name of its ticked state), a radio button or a list one of its Options. Null empties a field. Scripts of the form (calculated totals, number formats) do not run: fill in those fields too.
    PdfOperation SetField(string name, params string?[]? values);  // Fills in one form field; several values select several entries of a list. See FillForm.
    PdfOperation FlattenForm();  // Turns the form into ordinary page content: the fields look as they do now and can no longer be changed. This also applies to signature fields, whose signature is lost.
    PdfOperation AddBookmark(string title, int page, int level = 0, double top = 0);  // Adds a bookmark at the end of the outline. A level above 0 puts it under the last entry of the level before; levels that are skipped do not count.
    PdfOperation RemoveBookmarks();  // Removes every bookmark, for example to write new ones with AddBookmark.
    PdfOperation AddSection(string name, int page, double top = 0);  // Gives a section name a place in the document. Links to a name that the files do not have themselves lead there: a new table of contents can link to the pages of a file that is merged behind it. The name is also a named destination of the file: offer.pdf#nameddest=terms opens it there in a browser.
    PdfOperation Sign(PdfSignatureOptions options);  // Signs the document (PAdES, ISO 32000: viewers show that it was not changed, and by whom it was signed). The signature is made when the result is written, after all other operations, whatever the order of the calls. Several calls give several signatures. A document that is only signed is extended and not written anew, so earlier signatures stay valid. Together with other operations that is not possible: signing then fails if the document has a signature already. It also fails (PdfOperationException, when the result is written) if an earlier signature forbids all later changes.
    int PageCount { get; }  // The number of pages the result has at this point.
    bool IsEncrypted { get; }  // The loaded file is encrypted.
    IReadOnlyList<PdfFormField> FormFields { get; }  // The fields of the form (AcroForm), in the order of the file; empty for a document without a form.
    IReadOnlyList<PdfBookmark> Bookmarks { get; }  // The bookmarks of the document at this point, in reading order. Pages are counted as they are now, after TakePages and MergeFile.
    string? XmpMetadata { get; }  // The XMP metadata of the document as XML text; null when it has none. It can be read with XDocument, for example to find the profile of an e-invoice.
}
```

### PdfOperationException

An operation on an existing PDF failed: the file is not a PDF, is damaged, or a request does not fit the document.

<!-- snippet kind=none -->
```csharp
class PdfOperationException : Exception
{
    PdfOperationException(string message);  // Creates the exception.
    PdfOperationException(string message, Exception innerException);  // Creates the exception with the error that caused it.
}
```

### PdfPasswordException

An encrypted PDF could not be opened: the password is missing or wrong.

<!-- snippet kind=none -->
```csharp
sealed class PdfPasswordException
{
    PdfPasswordException(string message);  // Creates the exception.
}
```

### PdfPreview

Live preview while designing a document: a local page in the browser that shows the pages, redraws them when the code changes (.NET Hot Reload, `dotnet watch`) or a watched file is saved, lists the boxes of a page with their place and size, highlights them, measures distances and shows the code that created a box. For development only: the server answers requests from this computer, without any protection, and is not meant for production.

<!-- snippet kind=none -->
```csharp
static class PdfPreview
{
    static PdfPreviewSession Show(Func<PdfDocument> create, PdfPreviewOptions? options = null);  // Starts a preview of the document create builds; it is called again on every refresh.
    static PdfPreviewSession ShowInPreview(PdfDocument document, PdfPreviewOptions? options = null);  // Starts a preview of one document (it is drawn again only by Refresh).
}
```

### PdfPreviewOptions

Settings of `Show`.

<!-- snippet kind=none -->
```csharp
sealed class PdfPreviewOptions
{
    PdfPreviewOptions();
    int Port { get; set; }  // Port of the local preview server (http://localhost:port/). Default 12500; 0 picks a free one.
    bool OpenBrowser { get; set; }  // Opens the preview in the default browser. Default true.
    bool CaptureSource { get; set; }  // Remembers which line of code created every box, so the preview can show it and jump to it in the editor (needs debug symbols). Default true.
    IList<string> WatchPaths { get; }  // Files or folders whose change regenerates the document (XML templates, data files, images).
}
```

### PdfPreviewSession

A running live preview. Dispose it to stop the server.

<!-- snippet kind=none -->
```csharp
sealed class PdfPreviewSession
{
    void Refresh();  // Builds and draws the document again; open preview pages update themselves.
    void WaitForExit();  // Blocks until the preview is disposed (or the process is stopped).
    void Dispose();  // Stops the server.
    string Url { get; }  // Address of the preview page.
    int PageCount { get; }  // Number of pages of the last successful drawing.
    string? LastError { get; }  // The message of the last drawing, when it failed (the preview keeps showing the last good pages).
}
```

### PdfSignatureOptions

A digital signature for `Sign`.

<!-- snippet kind=none -->
```csharp
sealed class PdfSignatureOptions
{
    PdfSignatureOptions();
    X509Certificate2? Certificate { get; set; }  // The certificate of the signer with its private key (RSA or ECDSA).
    IReadOnlyList<X509Certificate2> AdditionalCertificates { get; set; }  // The certificates between the signer's and the root, stored in the file so that the signature can be checked without looking for them.
    Func<byte[], HashAlgorithmName, byte[]>? SignData { get; set; }  // Signs with a key that Certificate does not contain (a smart card, a cloud service): gets the data and the hash algorithm, and returns the RSA signature (PKCS #1) or the ECDSA signature (DER).
    HashAlgorithmName? HashAlgorithm { get; set; }  // SHA-256, SHA-384 or SHA-512; null = SHA-256, or the one that fits the curve of an ECDSA key.
    Uri? TimestampServer { get; set; }  // A time stamp server (RFC 3161), which confirms when the document was signed. It gets a hash of the signature, not the document. Null = the signature only has the time of this computer.
    Func<byte[], byte[]>? TimestampRequest { get; set; }  // Instead of TimestampServer, for a server with a login: sends the request (application/timestamp-query) and returns the answer (application/timestamp-reply).
    DateTimeOffset? SigningTime { get; set; }  // The time of signing; null = now. The certificate must be valid at this time, and also now.
    string? Name { get; set; }  // The name of the signer; null = the name in the certificate.
    string? Reason { get; set; }  // Why the document is signed.
    string? Location { get; set; }  // Where the document is signed.
    string? ContactInfo { get; set; }  // How to reach the signer.
    string? FieldName { get; set; }  // The signature field. An empty field with this name is used where the form has it; otherwise a new one is added. Null = a new field.
    PdfSignaturePlace? Place { get; set; }  // Draws the signature on a page: the page (starting at 1) and the place in points from the top left corner. Null = the signature is only listed by the viewer. An existing field has its own place.
    Action<Box>? Appearance { get; set; }  // What is drawn at the place; null = name, reason, location and time as text.
}
```

### PdfSignaturePlace

Where a signature is drawn; see `Place`.

<!-- snippet kind=none -->
```csharp
sealed record PdfSignaturePlace
{
    PdfSignaturePlace(int Page, double X, double Y, double Width, double Height);
    int Page { get; init; }  // The page, starting at 1.
    double X { get; init; }  // Distance from the left edge of the page in points.
    double Y { get; init; }  // Distance from the top edge of the page in points.
    double Width { get; init; }  // Width in points.
    double Height { get; init; }  // Height in points.
}
```

### PdfTemplate

XML document template (`*.blitzpdf.xml`). Parsed and compiled once; then rendered with any data: C# objects, JSON, dictionaries, `TabularData` (CSV, XLSX, SQL)… The instance is thread-safe: the same template can be rendered in parallel.

<!-- snippet kind=none -->
```csharp
sealed class PdfTemplate
{
    static PdfTemplate Load(string path);  // Loads a template from a file; relative paths (fonts, images) are resolved against the template folder.
    static PdfTemplate Load(Stream stream, string? baseDirectory = null, string? name = null);  // Loads a template from a stream.
    static PdfTemplate Parse(string xml, string? baseDirectory = null, string? name = null);  // Template from XML text.
    PdfTemplate RegisterComponent(string name, Action<Box, IReadOnlyDictionary<string, DataItem>> compose);  // Registers a C# component for <use component="name" … />. Attributes that are not box/text attributes are passed as arguments (expression values, e.g. party="{invoice.Seller}").
    PdfTemplate AllowFolder(string folder);  // Allows paths that come from data (src="{product.Photo}") to lead into this folder too. Without it such a path must stay in the folder of the template, because the data may come from a user: a path to any other file, or to another computer, is a TemplateException. Paths written in the template itself are not limited. A symbolic link inside an allowed folder is followed.
    PdfDocument CreateDocument(object? data = null, IReadOnlyDictionary<string, object?>? variables = null);  // Creates a document from data. Fields of the root data are directly available in expressions ({shops}), and variables take precedence (e.g. source, now, images).
    void Render(Stream output, object? data = null, IReadOnlyDictionary<string, object?>? variables = null, CancellationToken cancellationToken = default(CancellationToken));  // Renders the PDF directly into a stream.
    CultureInfo Culture { get; }  // Culture for formatting numbers and dates (the document's culture attribute, otherwise invariant).
}
```

### PdfUAConformance

PDF/UA (ISO 14289) conformance of a document: a file that is accessible to assistive technology.

<!-- snippet kind=none -->
```csharp
enum PdfUAConformance
{
    None,  // The document does not claim PDF/UA conformance (default).
    PdfUA1,  // PDF/UA-1.
}
```

### Placeholders

Made-up content for designing a document before the real data exists: texts, names, numbers, colors. Values are random; call `Seed` for the same values on every run (e.g. in tests).

<!-- snippet kind=none -->
```csharp
static class Placeholders
{
    static void Seed(int seed);  // Restarts the generator, so the values that follow are the same for the same seed.
    static string LoremIpsum();  // The classic "Lorem ipsum" paragraph.
    static string Label();  // One to three words, capitalized: a title, a column heading, a product name.
    static string Sentence();  // A sentence of 6 to 14 words.
    static string Question();  // A question of 4 to 8 words.
    static string Paragraph();  // A paragraph of 3 to 6 sentences.
    static string Paragraphs();  // Two to four paragraphs, separated by line breaks.
    static string Name();  // First and last name.
    static string Email();  // An e-mail address at a reserved example domain.
    static string PhoneNumber();  // A made-up phone number in international form, e.g. "+12 34 567 890".
    static string WebpageUrl();  // A web address at a reserved example domain.
    static string Integer();  // A whole number as text (0–9999).
    static string Decimal();  // A number with two decimals as text (0.00–999.99).
    static string Percent();  // A whole percentage as text (0%–100%).
    static string Price();  // An amount with two decimals and a currency sign.
    static string ShortDate();  // A date within the last ten years, as yyyy-MM-dd.
    static string Time();  // A time of day, as HH:mm.
    static DateTime DateTime();  // A date and time within the ten years before 2026.
    static Color Color();  // A saturated color of the Material palette.
    static Color BackgroundColor();  // A light color of the Material palette, suitable behind dark text.
}
```

### ResourceLimits

Limits for files that come from somebody else. A small compressed file can describe a huge amount of data; a file that needs more than these limits is refused with an exception before the memory is used. The limits apply to the whole process: set them once, at the start of the program.

<!-- snippet kind=none -->
```csharp
static class ResourceLimits
{
    static long MaxImagePixels { get; set; }  // The largest image that is decoded, in pixels (width × height); 100 million by default. A decoded pixel takes 4 bytes, and while an image is taken apart several copies of it are in memory: with the default, a PNG with transparency can take up to 2 GB. A larger image is an ImageFormatException. JPEG images, and PNG images without transparency, go into a PDF without being decoded, so the limit applies to them only when they are resampled or a page is exported as an image.
    static long MaxDecodedPdfBytes { get; set; }  // The most data, in bytes, that one compressed stream of a loaded PDF may unpack to, and also the most that the structure of one file (its object and cross-reference streams) may take in total; 256 MB by default. More is a PdfOperationException. Images, fonts and page content that are only copied are not unpacked and do not count.
    static long MaxDecodedXlsxBytes { get; set; }  // The most data, in bytes, that the parts of one Excel file (.xlsx) that are read may unpack to in total, and also the most that the table made from a sheet may take, at the size of a reference (8 bytes) for every cell between the first and the last column, also an empty one; 256 MB by default. More is a FormatException. The memory in use while a sheet is read can be several times higher.
    static long MaxSvgElements { get; set; }  // The most elements one SVG image may have when its references are followed; 1 million by default. An element counts again for every <use>, marker, pattern and clip path that repeats it, and more than once when it has a lot of data (about 250 characters of a path count as one element). More is an ImageFormatException.
}
```

### RichText

Paragraph made of parts (spans) with their own styles.

<!-- snippet kind=none -->
```csharp
sealed class RichText
{
    RichText Style(Func<TextStyle, TextStyle> modify);  // Modifies the style of all parts of this paragraph.
    RichText Span(string? text, Func<TextStyle, TextStyle>? style = null);  // Adds a part of text. style modifies the style of the paragraph for this part only (null = the paragraph style).
    RichText Line(string? text = "", Func<TextStyle, TextStyle>? style = null);  // Text followed by a line break.
    RichText Hyperlink(string? text, string uri, Func<TextStyle, TextStyle>? style = null);  // Text that opens a URI when clicked. Style it as you like (it is not underlined by itself).
    RichText SectionLink(string? text, string sectionName, Func<TextStyle, TextStyle>? style = null);  // Text that jumps to a Section of this document when clicked.
    RichText Element(Action<Box> compose, InlineAlignment alignment = AboveBaseline);  // Any content placed in the line like a word (an icon, a small image, a badge). It takes its natural size, so give content that would otherwise fill the space (an image, a chart) a width or height.
    RichText PageNumber(Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null);  // Current page number.
    RichText TotalPages(Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null);  // Total number of pages in the document.
    RichText BeginPageNumberOfSection(string sectionName, Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null);  // The page a Section starts on (e.g. in a table of contents).
    RichText EndPageNumberOfSection(string sectionName, Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null);  // The page a Section ends on.
    RichText PageNumberWithinSection(string sectionName, Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null);  // The number of the current page counted from the first page of the section.
    RichText TotalPagesWithinSection(string sectionName, Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null);  // The number of pages the section spans.
    RichText();
    TextAlignment? Alignment { get; set; }  // Line alignment (if unset: inherited from Align or left).
}
```

### RowBuilder

Row: elements side by side.

<!-- snippet kind=none -->
```csharp
sealed class RowBuilder
{
    Box Constant(double width);  // Constant width in pt.
    Box Relative(double weight = 1);  // Share of the remaining width proportional to the weight.
    Box Auto();  // Width of the content.
    Box Col(string spec);  // Width from a spec string: "120" (pt), "*" / "2.5*" (relative), "auto".
    Box Col(double width);
    RowBuilder();
    double Spacing { get; set; }  // Spacing between elements in pt.
}
```

### TableBuilder

Table: columns, header and footer (repeated on every page) and cells row by row.

<!-- snippet kind=none -->
```csharp
sealed class TableBuilder
{
    TableBuilder SplitColumns(int repeatedColumns = 1, double spacing = 12);  // Lets a table be wider than the page: the columns that do not fit continue in further tables below the first (on the following pages when there is no room), each starting with the first repeatedColumns columns, usually the names of the rows. Header and footer cells go with their columns; a cell that spans columns of two parts is drawn in both. A relative column moves on when it would get less than 40 pt × its weight.
    TableBuilder Columns(params string[] specs);  // Columns from spec strings: "24" (pt) or "*" / "2.2*" (relative).
    TableBuilder ConstantColumn(double width);  // Adds a column of a fixed width in pt.
    TableBuilder RelativeColumn(double weight = 1);  // Adds a column that shares the width left over by the constant columns with the other relative columns, in proportion to weight (must be greater than 0).
    Box HeaderCell(int columnSpan = 1, int rowSpan = 1);  // Header cell (the header is drawn at the top of the table on every page).
    TableBuilder Header(params string?[] titles);  // Header made of texts, one per column (styling from HeaderCellStyle).
    Box FooterCell(int columnSpan = 1, int rowSpan = 1);  // Footer cell (the footer is drawn at the bottom of the table on every page).
    TableBuilder Footer(params string?[] texts);  // Footer made of texts, one per column (styling from FooterCellStyle).
    Box Cell(int columnSpan = 1, int rowSpan = 1);  // Next cell: placed row by row, left to right, in the first free place (places taken by cells that span rows are skipped). A cell spanning rows that does not fit on the page continues on the next one.
    Box CellAt(int row, int column, int columnSpan = 1, int rowSpan = 1);  // Cell at an exact place (row and column are 1-based), whatever the order of the calls. Cells placed this way may overlap other cells; the ones added later are drawn over the earlier ones.
    TableBuilder Row(params string?[] texts);  // Row made of texts (styling from CellStyle); null is an empty cell.
    TableBuilder();
    Action<Box>? HeaderCellStyle { get; set; }  // Styling of cells created by Header (e.g. background, padding, bold).
    Action<Box>? FooterCellStyle { get; set; }  // Styling of cells created by Footer.
    Action<Box>? CellStyle { get; set; }  // Styling of cells created by Row.
    bool ExtendLastCellsToBottom { get; set; }  // When the table gets more height than its rows need, the cells of the last row are extended down to the bottom of that space (their backgrounds and borders reach the bottom).
}
```

### TableHeaderScope

What the cells a table header cell describes are (the `Scope` attribute of a `TH` element).

<!-- snippet kind=none -->
```csharp
enum TableHeaderScope
{
    Column,  // The cells below it: the header of a column.
    Row,  // The cells beside it: the header of a row.
    Both,  // Both the cells of its row and of its column.
}
```

### TemplateException

Template error: syntax, unknown element/attribute, invalid expression or value during rendering.

<!-- snippet kind=none -->
```csharp
sealed class TemplateException : Exception
{
    string? FileName { get; }  // Template file name (if known).
    int Line { get; }  // Line (1-based); 0 if unknown.
    int Column { get; }  // Column (1-based); 0 if unknown.
}
```

### Units

Lengths in other units as PDF points (every length in the API is in pt, 1 pt = 1/72 inch): `box.Width(40.Mm()).Padding(0.5.Cm())`.

<!-- snippet kind=none -->
```csharp
static class Units
{
    static double Mm(double value);  // Millimeters to points.
    static double Mm(int value);
    static double Cm(double value);  // Centimeters to points.
    static double Cm(int value);
    static double Inch(double value);  // Inches to points.
    static double Inch(int value);
    static double Feet(double value);  // Feet to points.
    static double Feet(int value);
    static double Mil(double value);  // Thousandths of an inch to points.
    static double Mil(int value);
}
```

### VAlign

Vertical alignment of content inside a box.

<!-- snippet kind=none -->
```csharp
enum VAlign
{
    Top,  // Top edge.
    Middle,  // Vertically centered.
    Bottom,  // Bottom edge.
}
```

## BlitzPdf.Barcodes

### Code128

Code 128 (ISO/IEC 15417): ASCII 0–127; long digit runs are encoded two at a time (set C).

<!-- snippet kind=none -->
```csharp
static class Code128
{
    static LinearBarcode Encode(string text);
}
```

### Ean13

EAN-13 (GTIN-13): 12 digits (the check digit is computed) or 13 digits (the check digit is verified).

<!-- snippet kind=none -->
```csharp
static class Ean13
{
    static int CheckDigit(ReadOnlySpan<char> twelveDigits);  // Check digit for the first 12 digits.
    static LinearBarcode Encode(string digits);
}
```

### LinearBarcode

A linear barcode as an array of modules (true = dark bar) with the quiet zones required by the standard.

<!-- snippet kind=none -->
```csharp
sealed class LinearBarcode
{
    IReadOnlyList<bool> Modules { get; }  // Symbol modules without quiet zones.
    int QuietZoneLeft { get; }  // Light modules to the left of the symbol.
    int QuietZoneRight { get; }  // Light modules to the right of the symbol.
    string Text { get; }  // Human-readable text below the barcode (for EAN-13 including the check digit).
    int TotalModules { get; }  // Total width in modules (including quiet zones).
}
```

### QrCode

QR code (ISO/IEC 18004), own encoder: numeric, alphanumeric and byte (UTF-8, with ECI) modes, versions 1–40, Reed–Solomon error correction, mask selection by the standard's penalty scores.

<!-- snippet kind=none -->
```csharp
sealed class QrCode
{
    static QrCode Encode(string text, QrErrorCorrection errorCorrection = Medium);  // Encodes text into the smallest version that fits it at the given correction level.
    int Version { get; }  // Version (1–40); the size is 4 · version + 17 modules.
    int Size { get; }  // Number of modules per side (without the quiet zone).
    QrErrorCorrection ErrorCorrection { get; }  // Error correction level of the symbol.
    int Mask { get; }  // The selected mask (0–7).
    bool this[int x, int y] { get; }  // Whether the module (column x, row y) is dark.
}
```

### QrErrorCorrection

QR code error correction level (how much of the symbol may be damaged).

<!-- snippet kind=none -->
```csharp
enum QrErrorCorrection
{
    Low,  // ~7 %.
    Medium,  // ~15 % (default).
    Quartile,  // ~25 %.
    High,  // ~30 %.
}
```

## BlitzPdf.Charts

### ChartAxis

Options of one chart axis; the methods return the axis, so they can be chained.

<!-- snippet kind=none -->
```csharp
sealed class ChartAxis
{
    ChartAxis Title(string? title);  // Axis title (drawn rotated next to a vertical axis).
    ChartAxis Format(string? format);  // .NET numeric format of the axis labels (e.g. N0, C0, 0.0); also the default for data labels.
    ChartAxis Min(double value);  // Fixed lower end (numeric axes). By default it comes from the data (column, bar and area charts include 0).
    ChartAxis Max(double value);  // Fixed upper end (numeric axes).
    ChartAxis GridLines(bool show = true);  // Light lines across the plot at the axis ticks (on by default for the value axis).
}
```

### ChartBuilder

Describes a chart: its series and options. Used by `Chart`: The data is read when `Chart` runs; later changes to the source collections have no effect.

<!-- snippet kind=none -->
```csharp
sealed class ChartBuilder
{
    ChartBuilder Title(string? title);  // Title above the chart (bold, 1.2 × the inherited font size).
    ChartBuilder Legend(ChartLegendPosition position);  // Where the legend is drawn (default Auto).
    ChartBuilder Stacking(ChartStacking stacking);  // How column, bar and area series share a category (default None).
    ChartBuilder Stacked();  // Stacks column, bar and area series on top of each other.
    ChartBuilder Stacked100();  // Stacks column, bar and area series so that every category adds up to 100 %.
    ChartBuilder Palette(params Color[] colors);  // Series colors (and pie slice colors), used in order and repeated: the n-th series gets the n-th color unless it has its own.
    ChartBuilder Palette(params string[] colors);  // Palette from hex colors (#RRGGBB).
    ChartBuilder AspectRatio(double heightToWidth);  // Height as a fraction of the width (default 0.6; 0.75 for pies) when the box has no height of its own. With Height the chart fills that height instead.
    ChartBuilder Culture(CultureInfo culture);  // Culture for numbers on the axes and in labels (default: the current culture when the chart is described).
    ChartSeries Column<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value);  // Adds a series of vertical columns: one per item, argument gives its category and value its height.
    ChartSeries Bar<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value);  // Adds a series of horizontal bars: one per item, argument gives its category and value its length.
    ChartSeries Line<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value);  // Adds a line series: one point per item, argument gives its category and value its height.
    ChartSeries Area<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value);  // Adds an area series (a line with the area below it filled): one point per item, argument gives its category and value its height.
    ChartSeries Pie<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value);  // Pie (or donut) chart: one slice per category. A pie is the only series of its chart.
    ChartSeries Scatter<T, TX, TY>(IEnumerable<T> items, Func<T, TX> x, Func<T, TY> y);  // Points at numeric positions. Scatter series can only be combined with other scatter series.
    IReadOnlyList<ChartSeries> SeriesBy<T, TValue>(ChartSeriesType type, IEnumerable<T> items, Func<T, string> seriesName, Func<T, string> argument, Func<T, TValue> value);  // One series per distinct seriesName (in order of first appearance), each named after it: e.g. revenue per region with one column per region in every month.
    static IReadOnlyList<Color> DefaultPalette { get; }  // Default series colors, used in order.
    ChartAxis ValueAxis { get; }  // The value axis (vertical; horizontal for bar charts; the y axis of a scatter chart).
    ChartAxis ArgumentAxis { get; }  // The category axis (horizontal; vertical for bar charts; the x axis of a scatter chart).
}
```

### ChartLegendPosition

Where the legend is drawn.

<!-- snippet kind=none -->
```csharp
enum ChartLegendPosition
{
    Auto,  // At the bottom when the chart has several series or is a pie; otherwise no legend.
    Top,  // Above the plot.
    Bottom,  // Below the plot.
    Right,  // To the right of the plot.
    None,  // No legend.
}
```

### ChartSeries

One series of a chart; the methods return the series, so they can be chained.

<!-- snippet kind=none -->
```csharp
sealed class ChartSeries
{
    ChartSeries Name(string? name);  // Name in the legend.
    ChartSeries Color(Color color);  // Series color (default: the palette color at the series' position). Pie slices always use the chart palette.
    ChartSeries Color(string hex);  // Series color from hex notation (see FromHex).
    ChartSeries Dashed(bool dashed = true);  // Dashed line (line and area series).
    ChartSeries Markers(bool show = true);  // Dots at the data points (line, area). By default, lines with at most 20 points have them.
    ChartSeries LineWidth(double width);  // Line thickness in points (line, area, scatter outline; default 1.5).
    ChartSeries Labels(string? format = null);  // Shows the values next to the points, bars or slices, formatted with format (a .NET numeric format such as N0 or C). For a pie, a percent format (P0, P1) shows each slice's share of the total.
    ChartSeries Donut(double hole = 0.55);  // Turns a pie into a ring; hole is the inner radius as a fraction of the outer one.
    ChartSeriesType Type { get; }  // Kind of the series; set by the ChartBuilder method that created it.
}
```

### ChartSeriesType

Kind of a chart series.

<!-- snippet kind=none -->
```csharp
enum ChartSeriesType
{
    Column,  // Vertical bars, one per category.
    Bar,  // Horizontal bars, one per category (categories run top to bottom).
    Line,  // Points joined by straight lines.
    Area,  // A line with the space below it filled.
    Pie,  // Slices of a circle (or a ring, see Donut).
    Scatter,  // Points at numeric (x, y) positions.
}
```

### ChartStacking

How column, bar and area series share a category.

<!-- snippet kind=none -->
```csharp
enum ChartStacking
{
    None,  // Side by side (columns, bars) or overlapping (areas).
    Stacked,  // On top of each other: the total is the sum of the values.
    Percent,  // On top of each other, scaled so every category adds up to 100 %.
}
```

### SparklineBuilder

A word-sized chart without axes, for table cells and running text (`Sparkline`): The values are read when `Sparkline` runs. `NaN` leaves a gap.

<!-- snippet kind=none -->
```csharp
sealed class SparklineBuilder
{
    SparklineBuilder Type(SparklineType type);  // How the values are drawn (default Line).
    SparklineBuilder Line();  // Draws a line through the values (Line, the default).
    SparklineBuilder Area();  // Draws a line with the area below it filled (Area).
    SparklineBuilder Column();  // Draws one column per value (Column).
    SparklineBuilder WinLoss();  // Draws equal bars up for positive and down for negative values (WinLoss).
    SparklineBuilder Color(Color color);  // Color of the line, area or (positive) columns.
    SparklineBuilder Color(string hex);  // Color of the line, area or (positive) columns from hex notation (see FromHex).
    SparklineBuilder NegativeColor(Color color);  // Color of negative columns and win/loss bars (and of Negative markers).
    SparklineBuilder NegativeColor(string hex);  // Color of negative columns and win/loss bars from hex notation (see FromHex).
    SparklineBuilder Highlight(SparklinePoints points, Color? color = null);  // Marks points: a dot on a line or area, a different color for a column or win/loss bar. Negative points use NegativeColor; the others color (default orange).
    SparklineBuilder LineWidth(double width);  // Line width in pt (default 1; 0.1 to 10).
    SparklineBuilder Range(double? min, double? max);  // Fixed value range instead of the range of the data, e.g. the same scale in every row of a table. Either end may be null (taken from the data). Values outside the range are cut off.
    SparklineBuilder ReferenceLine(double value);  // A thin horizontal line at value (a target or an average).
    static Color DefaultColor { get; }  // Default color of the line, area or columns.
    static Color DefaultNegativeColor { get; }  // Default color of negative columns and win/loss bars.
    static Color DefaultHighlightColor { get; }  // Default color of highlighted points.
}
```

### SparklinePoints

Points of a sparkline that are marked (line, area) or colored (column, win/loss).

<!-- snippet kind=none -->
```csharp
enum SparklinePoints
{
    None,  // No points are marked (default).
    High,  // The highest value.
    Low,  // The lowest value.
    First,  // The first value.
    Last,  // The last value.
    Negative,  // Values below zero.
    All,  // Every value: a marker on every point of a line or area (columns and win/loss bars ignore it).
}
```

### SparklineType

How a sparkline draws its values.

<!-- snippet kind=none -->
```csharp
enum SparklineType
{
    Line,  // A line through the values (default).
    Area,  // A line with the area below it filled.
    Column,  // One column per value, up from zero (down for negative values); zero draws nothing.
    WinLoss,  // Equal bars up for positive values and down for negative ones; zero draws nothing.
}
```

## BlitzPdf.Data

### CsvOptions

CSV reading options.

<!-- snippet kind=none -->
```csharp
sealed class CsvOptions
{
    CsvOptions();
    char? Delimiter { get; init; }  // Delimiter; null = automatic (',' ';' or tab, based on the first line).
    bool HasHeader { get; init; }  // The first row contains column names (otherwise Column1, Column2…).
    bool InferTypes { get; init; }  // Converts values to numbers, bool and ISO dates (invariant culture). Without it all values are text (safe for codes with leading zeros, phone numbers…).
    bool Trim { get; init; }  // Trim whitespace around values.
    bool SkipEmptyRows { get; init; }  // Skip completely empty rows.
}
```

### CsvReader

CSV per RFC 4180: quotes, "" inside quotes, newlines inside fields, BOM, CRLF/LF.

<!-- snippet kind=none -->
```csharp
static class CsvReader
{
    static TabularData Read(string path, CsvOptions? options = null);  // Reads a CSV file. The text is UTF-8 unless the file starts with a byte order mark of another Unicode encoding.
    static TabularData Read(Stream stream, CsvOptions? options = null);  // Reads CSV from a stream (UTF-8 unless it starts with a byte order mark), to its end. The stream is left open.
    static TabularData ReadText(string csv, CsvOptions? options = null);  // Reads CSV from a string that holds the text itself (not a path).
    static TabularData Read(TextReader reader, CsvOptions? options = null);  // Reads CSV from a reader, to its end. The reader is not disposed. Null options = the defaults of CsvOptions.
}
```

### DataAccessors

Registry of accessors by type (generated accessors register themselves via a module initializer).

<!-- snippet kind=none -->
```csharp
static class DataAccessors
{
    static void Register(Type type, IDataAccessor accessor);  // Registers an accessor for a type (used by the source generator for [PdfModel] types).
    static void Register<T>(IDataAccessor accessor);
    static bool IsRegistered(Type type);  // Whether a (generated) accessor is registered for the type.
    static IDataAccessor For<T>();  // Accessor for values of static type T. For object and interfaces it returns a dynamic accessor that decides by the value's actual type.
    static IDataAccessor ForValue(object? value);  // Accessor for a concrete value (by its actual type).
}
```

### DataItem

A value from any source together with its accessor. Navigation: `root["shops"].Items`, `row["Name"].ToString()`.

<!-- snippet kind=none -->
```csharp
readonly struct DataItem
{
    DataItem(object? value, IDataAccessor accessor);  // Wraps a value with the accessor that knows how to read it.
    string ToString(string? format, IFormatProvider? provider);  // Formatted scalar value (N2, dd.MM.yyyy.…); null → empty string.
    static DataItem From(object? value);  // A value from a C# object: POCO/record (generated accessor from [PdfModel] or reflection), dictionary, JSON (JsonElement), TabularData, list or scalar.
    object? Value { get; }  // The wrapped value as it came from the source (a POCO, a JSON element, a table row…); null for Null.
    IDataAccessor Accessor { get; }  // The accessor that reads Value. Never null: default(DataItem) has an accessor that treats everything as Null.
    static DataItem Null { get; }  // The item without a value (the same as default(DataItem)): no fields, no items, null scalar.
    DataKind Kind { get; }  // Kind of the value, as its accessor sees it.
    bool IsNull { get; }  // Whether the item has no value (Kind is Null).
    DataItem this[string name] { get; }  // Object field (Null if it does not exist).
    IEnumerable<DataItem> Items { get; }  // List items.
    int Count { get; }  // Number of list items (without enumeration when the source knows the count).
    object? Scalar { get; }  // Scalar value as a CLR object.
}
```

### DataKind

Value kind: scalar (text, number, date…), object with fields, or list.

<!-- snippet kind=none -->
```csharp
enum DataKind
{
    Null,  // No value.
    Scalar,  // A single value: text, number, bool, date…
    Object,  // An object with named fields.
    List,  // A list of items.
}
```

### IDataAccessor

Describes one kind of data (POCO type, JSON, table row…). The core (templates, expressions) works only through this abstraction, so it does not know where the data comes from. The accessor is cached per type, and a field is resolved by name ONCE (`GetMember`); for each value the ready-made accessor is then simply invoked.

<!-- snippet kind=none -->
```csharp
interface IDataAccessor
{
    DataKind GetKind(object? value);  // Kind of a concrete value (dynamic sources such as JSON decide per value).
    IMemberAccessor? GetMember(string name);  // Field by name, or null if this kind of data definitely does not have it.
    IEnumerable<DataItem> GetItems(object? value);  // List items (empty for a value that is not a list).
    object? GetScalar(object? value);  // Scalar as a CLR value (string, long, double, decimal, bool, DateTime…), otherwise null.
}
```

### IMemberAccessor

Resolved field: reads the value from an instance without looking it up by name again.

<!-- snippet kind=none -->
```csharp
interface IMemberAccessor
{
    DataItem GetValue(object? instance);  // Value of the field in instance, together with the accessor for that value.
    string Name { get; }  // Name of the field.
}
```

### ModelAccessor\<T>

Base for generated (and hand-written) accessors of POCO types: fields are ready-made delegates, no reflection. The source generator for `[PdfModel]` creates a derived class and registers it.

<!-- snippet kind=none -->
```csharp
abstract class ModelAccessor<T>
{
    ModelAccessor(IEnumerable<IMemberAccessor> members);  // Creates the accessor from the fields of T. Field names must be unique (ordinal comparison).
    DataKind GetKind(object? value);  // Object, or Null for null.
    IMemberAccessor? GetMember(string name);  // Field by name: an exact match first, then the first one that differs only in case; null if there is none.
    IEnumerable<DataItem> GetItems(object? value);  // Always empty: a model is an object, not a list.
    object? GetScalar(object? value);  // Always null: a model is an object, not a scalar.
    static IMemberAccessor Member<TValue>(string name, Func<T, TValue> getter);  // Field whose kind is determined from the static type TValue.
}
```

### PdfModelAttribute

Marks a type for which the source generator creates a reflection-free accessor (AOT/trimming).

<!-- snippet kind=none -->
```csharp
sealed class PdfModelAttribute
{
    PdfModelAttribute();
}
```

### TabularData

Tabular data (CSV, XLSX, `IDataReader`, `DataTable`): column names and rows of values. In a template it is a list of objects: `row.Name` is resolved to a column index once.

<!-- snippet kind=none -->
```csharp
sealed class TabularData
{
    TabularData(IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows);  // Creates a table from column names and rows. The names are copied, the rows are used as given (not copied). When a name repeats (ignoring case), lookups by name find the first column.
    int IndexOf(string column);  // Column index by name (case-insensitive), -1 if it does not exist.
    TabularData Rename(params (string From, string To)[] map);  // A new table with renamed columns, e.g. ("Shop", "Name"), ("Web page", "Website"). Columns not listed keep their names.
    TabularData Where(Func<TabularRow, bool> predicate);  // Only rows that satisfy the condition (e.g. without an empty name).
    static TabularData FromDataReader(IDataReader reader);  // Loads all rows from an IDataReader (SQL query, CSV reader…).
    static TabularData FromDataTable(DataTable table);  // Reads all rows of a DataTable; DBNull becomes null.
    IEnumerator<TabularRow> GetEnumerator();  // Enumerates the rows in order.
    IReadOnlyList<string> Columns { get; }  // Column names (from the header row).
    IReadOnlyList<object?[]> Rows { get; }  // Values per row (null for empty cells).
    int Count { get; }  // Number of rows.
    TabularRow this[int index] { get; }  // The row at the given zero-based index.
}
```

### TabularRow

A single row of tabular data.

<!-- snippet kind=none -->
```csharp
readonly struct TabularRow
{
    TabularRow(TabularData Table, int Index);
    TabularData Table { get; init; }
    int Index { get; init; }
    object? this[string column] { get; }  // Column value by name (null if the cell is empty or the column does not exist).
    object? this[int column] { get; }  // Column value by zero-based index (null if the cell is empty); throws if the index is out of range.
}
```

### XlsxOptions

XLSX sheet reading options.

<!-- snippet kind=none -->
```csharp
sealed class XlsxOptions
{
    XlsxOptions();
    string? SheetName { get; init; }  // Sheet by name; if not set, SheetIndex is used.
    int SheetIndex { get; init; }  // Sheet number (1-based).
    bool HasHeader { get; init; }  // The first non-empty row contains column names.
    bool Trim { get; init; }  // Trim whitespace around text values.
}
```

### XlsxReader

Built-in .xlsx (Office Open XML) reader using only the BCL: `ZipArchive` + `XmlReader`. Reads cell values: shared/inline strings, numbers, bool, errors, ISO dates and numbers formatted as dates (→ `DateTime`). Formulas are not evaluated — the cached value from the file is used.

<!-- snippet kind=none -->
```csharp
static class XlsxReader
{
    static TabularData Read(string path, XlsxOptions? options = null);  // Reads one sheet of an .xlsx file (the first one unless options say otherwise).
    static TabularData Read(Stream stream, XlsxOptions? options = null);  // Reads one sheet of an .xlsx workbook from a stream, which is left open. Throws FormatException when the content is not a valid workbook.
    static IReadOnlyList<string> SheetNames(string path);  // Names of the sheets of an .xlsx file, in the order of the workbook.
}
```

## BlitzPdf.Fonts

### FontAxis

An axis of a variable font, e.g. the weight (`wght`) from 100 to 900.

<!-- snippet kind=none -->
```csharp
sealed record FontAxis
{
    FontAxis(string Tag, double Minimum, double Default, double Maximum);
    string Tag { get; init; }  // Four characters: wght (weight), wdth (width in percent), slnt (slant in degrees), ital, opsz (optical size) or a tag of the font.
    double Minimum { get; init; }  // The lowest value.
    double Default { get; init; }  // The value of the outlines as they are stored in the file.
    double Maximum { get; init; }  // The highest value.
}
```

### FontBoundingBox

Bounding box of all glyphs (head table), in font units.

<!-- snippet kind=none -->
```csharp
readonly struct FontBoundingBox
{
    FontBoundingBox(short XMin, short YMin, short XMax, short YMax);
    short XMin { get; init; }
    short YMin { get; init; }
    short XMax { get; init; }
    short YMax { get; init; }
}
```

### FontFace

A parsed TrueType/OpenType font (a single "face": e.g. Lato Bold). Immutable and thread-safe: parsed once per process and shared between all documents.

<!-- snippet kind=none -->
```csharp
sealed class FontFace
{
    static FontFace Load(byte[] data, int collectionIndex = 0);  // Parses a font from bytes (.ttf, .otf or a single font from a .ttc collection).
    static FontFace Load(string path, int collectionIndex = 0);  // Parses a font file (.ttf, .otf or one font of a .ttc collection, chosen by collectionIndex).
    static FontFace Load(Stream stream, int collectionIndex = 0);  // Parses a font from a stream, read to its end and left open (see Load).
    FontFace WithVariation(params (string Axis, double Value)[] values);  // The variable font at another place on its axes. The other axes stay as they are, and values outside an axis are brought to its end. Outlines and widths are exact; kerning is that of the default place.
    ushort GetGlyphId(int codePoint);  // Glyph ID for a Unicode code point; 0 (.notdef) if the font does not have it or its cmap points outside the font.
    bool HasGlyph(int codePoint);  // Whether the font has a glyph for the Unicode code point.
    int GetAdvance(ushort glyphId);  // Glyph width in font units.
    int GetKerning(ushort left, ushort right);  // Kerning between two adjacent glyphs, in font units (negative = closer).
    double MeasureText(ReadOnlySpan<char> text, double fontSize);  // Text width in pt for the given font size (without kerning).
    int Id { get; }  // Unique ID within the process (key for caches).
    string FamilyName { get; }  // Family name from the name table, e.g. "Lato".
    string StyleName { get; }  // Style (subfamily) name from the name table, e.g. "Bold Italic".
    string PostScriptName { get; }  // PostScript name, reduced to the characters a PDF name allows; made of the family and style names when the font has none.
    int Weight { get; }  // 100 (Thin) – 900 (Black); 400 = Regular, 700 = Bold.
    bool IsItalic { get; }  // Whether the font is italic (OS/2 fsSelection or head macStyle).
    bool IsFixedPitch { get; }  // Whether all glyphs have the same width (post table); false when the font has no post table.
    bool IsCff { get; }  // True for OpenType with CFF outlines (embedded whole, without subsetting).
    int UnitsPerEm { get; }  // Font units per em (16–16384; usually 1000 or 2048). Metrics in font units are divided by it and multiplied by the font size.
    int NumGlyphs { get; }  // Number of glyphs in the font.
    short Ascender { get; }  // hhea ascender: distance from the baseline to the highest point (used for the line height).
    short Descender { get; }  // hhea descender: distance from the baseline to the lowest point, normally negative.
    short LineGap { get; }  // hhea line gap: extra space between lines.
    short TypoAscender { get; }  // OS/2 typographic ascender; the hhea value when the font has no OS/2 table.
    short TypoDescender { get; }  // OS/2 typographic descender, normally negative; the hhea value when the font has no OS/2 table.
    short TypoLineGap { get; }  // OS/2 typographic line gap; the hhea value when the font has no OS/2 table.
    int WinAscent { get; }  // OS/2 usWinAscent; the hhea ascender when the font has no OS/2 table.
    int WinDescent { get; }  // OS/2 usWinDescent, a positive distance below the baseline; the negated hhea descender when the font has no OS/2 table.
    short CapHeight { get; }  // Height of capital letters; 70 % of the ascender when the font does not say.
    short XHeight { get; }  // Height of lowercase letters such as "x"; 50 % of the ascender when the font does not say.
    double ItalicAngle { get; }  // Slant in degrees counterclockwise from the vertical (post table): 0 for upright fonts, negative for fonts that lean to the right.
    short UnderlinePosition { get; }  // Position of the underline relative to the baseline (post table), normally negative.
    short UnderlineThickness { get; }  // Thickness of the underline; 1/20 em when the font does not say.
    short StrikeoutPosition { get; }  // Position of the strikeout line above the baseline; half of XHeight when the font does not say.
    short StrikeoutSize { get; }  // Thickness of the strikeout line; UnderlineThickness when the font does not say.
    FontBoundingBox BoundingBox { get; }  // Bounding box of all glyphs (head table).
    int EmbeddingFlags { get; }  // OS/2 fsType: embedding permissions (0 = unrestricted).
    IReadOnlyList<FontAxis> Axes { get; }  // The axes of a variable font (weight, width…); empty for other fonts. In a FontLibrary the weight, and italic when the font has a slant axis, follow the text style by themselves; the other axes keep their default, or the value of WithVariation.
    bool HasKerning { get; }  // Whether the font has kerning (GPOS 'kern' or the legacy 'kern' table).
}
```

### FontFormatException

The font file is invalid, corrupted or unsupported.

<!-- snippet kind=none -->
```csharp
sealed class FontFormatException : Exception
{
    FontFormatException(string message);  // Creates the exception with a message.
    FontFormatException(string message, Exception inner);  // Creates the exception with a message and the exception that caused it.
}
```

### FontLibrary

Font registry by family, weight and style. `Default` already contains Lato (Regular, Italic, Semibold, Semibold Italic, Bold, Bold Italic), embedded in the library under the OFL license. Fonts are parsed lazily (on first use) and cached for the whole process.

<!-- snippet kind=none -->
```csharp
sealed class FontLibrary
{
    const string DefaultFamily;  // The family used when a style does not specify a font.
    FontLibrary();  // Empty library (without built-in fonts).
    void SetFallbackFamilies(params string[] families);  // Sets FallbackFamilies. The families may be registered later, but a family that is still not registered when a document needs a fallback is an error (KeyNotFoundException).
    FontLibrary Clone();  // A copy of the library (shares already loaded fonts): adding fonts to the copy does not change the original, e.g. FontLibrary.Default.Clone() + your own fonts.
    FontFace Register(FontFace face, string family);  // Registers a font under the given family name (instead of the name from the file).
    FontFace Register(FontFace face);  // Registers an already parsed font under its family name, weight and style.
    FontFace Register(string path, int collectionIndex = 0);  // Registers a font from a file (.ttf, .otf; for .ttc specify the index).
    FontFace Register(byte[] data, int collectionIndex = 0);  // Registers a font from the bytes of a file (.ttf, .otf; for .ttc specify the index). The array must not be modified after the call.
    FontFace Register(Stream stream, int collectionIndex = 0);  // Registers a font from a stream, read to its end and left open (.ttf, .otf; for .ttc specify the index).
    int RegisterDirectory(string path, bool recursive = true);  // Registers every font file (.ttf, .otf, and all fonts of .ttc collections) of a folder. Files that are not usable fonts are skipped.
    int RegisterSystemFonts();  // Registers the fonts installed on this computer (Windows, macOS and Linux font folders). Opt-in: documents that use system fonts look different on computers that have other fonts, and reading hundreds of files takes a moment, so call it once at startup.
    static IReadOnlyList<string> SystemFontFolders();  // The folders operating systems keep fonts in (those that exist on this computer).
    FontFace RegisterEmbeddedResource(Assembly assembly, string resourceName, int collectionIndex = 0);  // Registers a font embedded in an assembly as a resource. The name may be the full resource name or its end ("Inter-Regular.ttf" finds "MyApp.Fonts.Inter-Regular.ttf").
    FontFace? Find(string family, int weight = 400, bool italic = false);  // The best font for the requested family, weight and style, or null if the family does not exist. The weight is chosen by CSS rules (e.g. 500 → 400 if there is no 500; 600 → 700 if there is no 600). A variable font gives every weight of its weight axis, and italic when it has a slant axis.
    FontFace Get(string family, int weight = 400, bool italic = false);  // Like Find, but throws an exception listing the available families.
    static FontLibrary Default { get; }  // Global library with the built-in Lato fonts.
    IReadOnlyList<string> Families { get; }  // Names of the registered families.
    IReadOnlyList<string> FallbackFamilies { get; }  // Families that are tried, in order, for a character missing from the style's font (e.g. emoji, CJK, Cyrillic in a font without Cyrillic). Empty = the character is rendered as .notdef.
    bool ThrowOnMissingGlyphs { get; set; }  // A character that no font has (neither the style's font nor a fallback) fails with a MissingGlyphException instead of being drawn as an empty box.
}
```

### MissingGlyphException

A character is missing from the font and from all fallback fonts (see `ThrowOnMissingGlyphs`).

<!-- snippet kind=none -->
```csharp
sealed class MissingGlyphException : Exception
{
    MissingGlyphException(int codePoint, string family);
    int CodePoint { get; }  // Unicode code point of the character that no font has.
    string FontFamily { get; }  // Family of the font the text asked for.
}
```

## BlitzPdf.Images

### Image

An image for PDF (JPEG, PNG, BMP or WebP). The header is read immediately (dimensions), while preparation for PDF (decoding when needed) is done once and shared between all documents and pages: the same instance is embedded only once in a single PDF.

<!-- snippet kind=none -->
```csharp
sealed class Image
{
    static Image FromBytes(byte[] data);  // Creates an image from the bytes of a JPEG, PNG, BMP or WebP file (the array is not copied).
    static Image FromFile(string path);  // Loads a JPEG, PNG, BMP or WebP file.
    static Image FromStream(Stream stream);  // Reads a JPEG, PNG, BMP or WebP image from the stream (to its end).
    Image WithRasterDpi(int dpi);  // The same image, limited to dpi pixels per inch: where it is drawn smaller than its pixels allow, a downscaled copy is embedded instead of the original (area-averaged, so it stays sharp). A copy is made only when it saves at least a fifth of the pixels and only when the result is smaller than the original data. The size is known when the image is drawn, so an image drawn at several sizes is embedded once per size. 0 turns the limit off, also against a default of the document.
    Image WithCompressionQuality(ImageCompressionQuality quality);  // The same image, embedded with the given compression: any level except Best stores the color as JPEG (photographs in PNG, BMP or WebP become much smaller); transparency is kept losslessly beside it. A JPEG file is never encoded again just for this, and the original is kept when recompression would not make it smaller.
    Image WithCompressionQuality(int quality);  // The same image, with its color stored as JPEG of the given quality (1–100, the usual JPEG scale; chroma is subsampled below 90). See WithCompressionQuality.
    int Width { get; }  // Width in pixels, as displayed (a JPEG that its EXIF orientation turns by a quarter has width and height exchanged).
    int Height { get; }  // Height in pixels, as displayed.
    ImageFormat Format { get; }  // Format of the source file.
    double DpiX { get; }  // DPI from the file (JFIF / pHYs / BMP header), 0 if not recorded.
    double DpiY { get; }  // DPI from the file (JFIF / pHYs / BMP header), 0 if not recorded.
    double AspectRatio { get; }  // Ratio of width to height.
}
```

### ImageCompressionQuality

How strongly an image is compressed when it is embedded (see `WithCompressionQuality`).

<!-- snippet kind=none -->
```csharp
enum ImageCompressionQuality
{
    Best,  // Lossless: the image is embedded as it is (the default).
    VeryHigh,  // JPEG quality 90.
    High,  // JPEG quality 75.
    Medium,  // JPEG quality 50.
    Low,  // JPEG quality 25.
    VeryLow,  // JPEG quality 10.
}
```

### ImageFormat

Format of the source image.

<!-- snippet kind=none -->
```csharp
enum ImageFormat
{
    Jpeg,  // JPEG (baseline or progressive); embedded unchanged.
    Png,  // PNG; embedded without recompression when it has no transparency.
    Bmp,  // Windows bitmap; decoded and embedded losslessly.
    Webp,  // WebP (lossy or lossless, the first frame of an animation); decoded and embedded losslessly.
}
```

### ImageFormatException

Invalid or unsupported image file.

<!-- snippet kind=none -->
```csharp
sealed class ImageFormatException : Exception
{
    ImageFormatException(string message);  // Creates the exception with a message.
    ImageFormatException(string message, Exception inner);  // Creates the exception with a message and the exception that caused it.
}
```

### SvgImage

A vector image in SVG format, drawn as PDF vector graphics (sharp at any zoom, text stays text). Parse it once and reuse the instance: in a document it is written once, and every further use costs a few bytes. Supported are shapes, paths, transforms, styles (attributes, the style attribute and simple <style> rules), opacity, linear and radial gradients, clip paths, <use>/<symbol>, text (in registered fonts) and embedded PNG/JPEG images. Filters, masks, patterns and markers are skipped. See the documentation for details.

<!-- snippet kind=none -->
```csharp
sealed class SvgImage
{
    static SvgImage Parse(string svg);  // Parses SVG markup (the text of an .svg file).
    static SvgImage FromFile(string path);  // Loads an .svg file. Images referenced by a relative path (<image href="logo.png">) are read from the file's folder and the ones below it; remote URLs are never fetched.
    static SvgImage FromBytes(byte[] data);  // Loads an SVG document from the bytes of an .svg file. Images referenced by a relative path are not loaded (there is no folder to look in).
    static SvgImage FromStream(Stream stream);  // Loads an SVG document from a stream, which is left open (UTF-8 unless it starts with a byte order mark). Images referenced by a relative path are not loaded.
    double Width { get; }  // Width in pt (from the SVG's width, or its viewBox; 1 px = 0.75 pt).
    double Height { get; }  // Height in pt.
    double AspectRatio { get; }  // Width divided by height.
}
```

## BlitzPdf.Layout

### LayoutException

Content does not fit even on an empty page.

<!-- snippet kind=none -->
```csharp
sealed class LayoutException : Exception
{
    LayoutException(string message);
}
```

## BlitzPdf.Text

### TabAlignment

How the text after a tab is placed at its `TabStop`.

<!-- snippet kind=none -->
```csharp
enum TabAlignment
{
    Left,  // The text starts at the stop.
    Center,  // The text is centered on the stop.
    Right,  // The text ends at the stop, for example the page number in a table of contents.
}
```

### TabStop

A place that a tab character (`\t`) moves to; set with `WithTabStops`. Every tab goes to the next stop after the text before it. Behind the last stop, a tab is a space.

<!-- snippet kind=none -->
```csharp
sealed record TabStop
{
    TabStop(double Position, TabAlignment Alignment = Left, string? Leader = null);
    static TabStop AtEnd(string? leader = null);  // The right edge of the text: what follows the tab ends there.
    TabAlignment Alignment { get; init; }  // How the text after the tab is placed.
    string? Leader { get; init; }  // Characters that fill the gap, for example "." or " ."; null = empty.
    double Position { get; init; }  // Distance in pt from the left edge of the text; positive infinity = the right edge.
}
```

### TextAlignment

Horizontal alignment of paragraph lines.

<!-- snippet kind=none -->
```csharp
enum TextAlignment
{
    Left,  // Lines start at the left edge.
    Center,  // Lines are centered.
    Right,  // Lines end at the right edge.
    Justify,  // Both sides: spaces are stretched so the line fills the width (except the last line of the paragraph).
    Start,  // The side where reading starts: left, or right in right-to-left text.
    End,  // The side where reading ends: right, or left in right-to-left text.
}
```

### TextDecorationStyle

How a text decoration line (underline, strikethrough, overline) is drawn.

<!-- snippet kind=none -->
```csharp
enum TextDecorationStyle
{
    Solid,  // One continuous line.
    Double,  // Two parallel lines.
    Wavy,  // A wavy line.
    Dotted,  // A line of dots.
    Dashed,  // A line of dashes.
}
```

### TextDirection

Reading direction of a paragraph.

<!-- snippet kind=none -->
```csharp
enum TextDirection
{
    Auto,  // From the first strongly directional character (Latin = left to right, Arabic/Hebrew = right to left).
    LeftToRight,  // Left to right, whatever the text contains.
    RightToLeft,  // Right to left, whatever the text contains.
}
```

### TextPosition

Vertical position of text relative to the line.

<!-- snippet kind=none -->
```csharp
enum TextPosition
{
    Normal,  // On the baseline, at full size (default).
    Superscript,  // Smaller and raised (footnote marks, exponents).
    Subscript,  // Smaller and lowered (chemical formulas, indexes).
}
```

### TextShadow

A sharp copy of the text behind it; set with `WithShadow`.

<!-- snippet kind=none -->
```csharp
sealed record TextShadow
{
    TextShadow(double OffsetX, double OffsetY, Color Color);
    Color Color { get; init; }  // Color of the shadow; it may be transparent.
    double OffsetX { get; init; }  // Distance to the right in pt (negative = left).
    double OffsetY { get; init; }  // Distance down in pt (negative = up).
}
```

### TextSpan

A part of a paragraph with a single style.

<!-- snippet kind=none -->
```csharp
readonly struct TextSpan
{
    TextSpan(string Text, TextStyle Style);
    string Text { get; init; }
    TextStyle Style { get; init; }
    string? Link { get; init; }  // Link target of this part: a URI, or the name of a section when IsSectionLink is set.
    bool IsSectionLink { get; init; }  // Link is the name of a section of this document (Section).
}
```

### TextStyle

Text appearance. Immutable (record), so styles can be freely shared and used as cache keys. Derived style: `style with { FontWeight = 700 }`.

<!-- snippet kind=none -->
```csharp
sealed record TextStyle
{
    TextStyle Bold();  // The same style with weight 700 (bold).
    TextStyle SemiBold();  // The same style with weight 600 (semibold).
    TextStyle WithSize(double size);  // The same style with the given font size in pt (must be greater than 0).
    TextStyle WithColor(Color color);  // The same style with the given text color.
    TextStyle WithColor(string hex);  // Color from hex notation (#RRGGBB or #RGB).
    TextStyle WithBackground(Color? color);  // The same style with the given color behind the text; null removes it.
    TextStyle WithFont(string family);  // The same style with the given font family; FontFallbacks are kept.
    TextStyle WithFont(string family, params string[] fallbacks);  // Font family with fallbacks for characters it does not have, e.g. WithFont("Lato", "Noto Sans", "Noto Emoji").
    TextStyle WithWeight(int weight);  // The same style with the given font weight (1–1000; 400 = normal, 700 = bold).
    TextStyle Light();  // The same style with weight 300 (light).
    TextStyle Normal();  // The same style with weight 400 and not italic.
    TextStyle Italicized(bool italic = true);  // The same style with italic switched on (or off).
    TextStyle Underlined(bool underline = true);  // The same style with the underline switched on (or off).
    TextStyle StruckThrough(bool strikethrough = true);  // The same style with the strikethrough line switched on (or off).
    TextStyle Overlined(bool overline = true);  // The same style with the line above the text switched on (or off).
    TextStyle WithDecoration(Color? color = null, double? thickness = null, TextDecorationStyle? style = null);  // Appearance of underline, strikethrough and overline (null = unchanged).
    TextStyle Superscript();  // The same style, smaller and raised (Superscript).
    TextStyle Subscript();  // The same style, smaller and lowered (Subscript).
    TextStyle NormalPosition();  // The same style back on the baseline at full size (undoes Superscript and Subscript).
    TextStyle WithLetterSpacing(double em);  // The same style with extra spacing after each character, in em (may be negative).
    TextStyle WithWordSpacing(double em);  // The same style with extra width of every space, in em (may be negative).
    TextStyle WithLineHeight(double? multiplier);  // The same style with the line height as a multiple of the font size; null = the natural height of the font.
    TextStyle WithParagraphSpacing(double points);  // The same style with extra space in pt after every paragraph.
    TextStyle WithFirstLineIndent(double points);  // The same style with the first line of every paragraph indented by the given distance in pt; a negative distance indents all other lines instead (a hanging indent).
    TextStyle WithTabStops(params TabStop[] stops);  // The same style with these tab stops; without any, a tab is a space.
    TextStyle WithShadow(double offsetX, double offsetY, Color color);  // The same style with a sharp shadow behind the text; the distances are in pt, to the right and down.
    TextStyle WithShadow(TextShadow? shadow);  // The same style with the given shadow; null removes it.
    TextStyle ClampLines(int maxLines, string ellipsis = "…");  // Shows at most maxLines lines and ends a cut text with ellipsis.
    TextStyle WithBreakAnywhere(bool anywhere = true);  // The same style where a line may break after any character (or, with false, only between words).
    TextStyle WithDirection(TextDirection direction);  // The same style with the given reading direction.
    TextStyle EnableFontFeature(string tag);  // Switches an OpenType feature on, e.g. EnableFontFeature(FontFeatures.SmallCapitals).
    TextStyle DisableFontFeature(string tag);  // Switches an OpenType feature off, e.g. DisableFontFeature(FontFeatures.StandardLigatures).
    TextStyle();
    static TextStyle Default { get; }  // Lato 12 pt, black.
    string FontFamily { get; init; }  // Font family name as registered in the FontLibrary; defaults to DefaultFamily.
    IReadOnlyList<string>? FontFallbacks { get; init; }  // Families tried, in order, for characters missing from FontFamily, before the library-wide FallbackFamilies.
    double FontSize { get; init; }  // Font size in pt.
    int FontWeight { get; init; }  // 100–900; 400 = normal, 600 = semibold, 700 = bold.
    bool Italic { get; init; }  // Italic text (default false).
    Color Color { get; init; }  // Text color; defaults to black.
    Color? BackgroundColor { get; init; }  // Color painted behind the text (the full line height); null = none.
    bool Underline { get; init; }  // A line under the text.
    bool Strikethrough { get; init; }  // A line through the middle of the text.
    bool Overline { get; init; }  // A line above the text.
    Color? DecorationColor { get; init; }  // Color of underline, strikethrough and overline; null = the text color.
    double DecorationThickness { get; init; }  // Thickness of decoration lines as a multiple of the font's own line thickness.
    TextDecorationStyle DecorationStyle { get; init; }  // How underline, strikethrough and overline are drawn; defaults to Solid.
    TextPosition Position { get; init; }  // Superscript or subscript.
    double LetterSpacing { get; init; }  // Extra spacing after each character, in em (0.05 = 5 % of the font size).
    double WordSpacing { get; init; }  // Extra width of every space, in em (0.25 = a quarter of the font size).
    double? LineHeight { get; init; }  // Line height as a multiple of the font size (1.5 = 150 %). null = the natural font height (ascender − descender + lineGap; 1.2 for Lato).
    double ParagraphSpacing { get; init; }  // Extra space in pt after every paragraph of a text (paragraphs are separated by line breaks). Paragraph-level: taken from the first part of a text.
    double FirstLineIndent { get; init; }  // Indentation in pt of the first line of every paragraph. A negative value is a hanging indent: the first line starts at the edge and all others are indented by that distance, which is also the first tab stop ("1.\tText"). Paragraph-level: taken from the first part of a text.
    IReadOnlyList<TabStop>? TabStops { get; init; }  // The places that tab characters (\t) move to, from left to right; null = a tab is a space. Paragraph-level: taken from the first part of a text.
    TextShadow? Shadow { get; init; }  // A sharp shadow behind the text; null = none.
    int? MaxLines { get; init; }  // At most this many lines are shown; the rest is cut and Ellipsis is appended. Paragraph-level.
    string Ellipsis { get; init; }  // Text appended to the last line when MaxLines cuts the text.
    bool BreakAnywhere { get; init; }  // A line may break after any character, not only between words (long identifiers, URLs, CJK-like text).
    TextDirection Direction { get; init; }  // Reading direction. Paragraph-level: taken from the first part of a text.
    IReadOnlyList<(string Tag, bool Enabled)>? FontFeatures { get; init; }  // OpenType features switched on or off for this text, e.g. ("liga", false) or ("smcp", true) (see the FontFeatures class for the tags). Null = the font's defaults.
}
```
