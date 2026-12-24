# API reference

Every public type and member of BlitzPdf, generated from the library by `tools/BlitzPdf.DocsGen`. Do not edit
this file by hand. For explanations and examples see the [documentation](../README.md#documentation).

## BlitzPdf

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

### Box

A rectangular slot for ONE piece of content (text, image, column, row, table…) with a CSS-like box model, from the outside in: `size → margin → background + border → padding → link → alignment → content`. Styling methods return the same box, so they can be chained: The border takes up no space (it is drawn centered on the edge).

<!-- snippet kind=none -->
```csharp
sealed class Box
{
    Box Margin(double all);
    Box Margin(double vertical, double horizontal);
    Box Margin(double top, double right, double bottom, double left);
    Box MarginTop(double value);
    Box MarginRight(double value);
    Box MarginBottom(double value);
    Box MarginLeft(double value);
    Box MarginVertical(double value);
    Box MarginHorizontal(double value);
    Box Padding(double all);
    Box Padding(double vertical, double horizontal);
    Box Padding(double top, double right, double bottom, double left);
    Box PaddingTop(double value);
    Box PaddingRight(double value);
    Box PaddingBottom(double value);
    Box PaddingLeft(double value);
    Box PaddingVertical(double value);
    Box PaddingHorizontal(double value);
    Box Background(Color color);
    Box Background(string hex);
    Box Border(double width, Color? color = null);
    Box BorderTop(double width, Color? color = null);
    Box BorderRight(double width, Color? color = null);
    Box BorderBottom(double width, Color? color = null);
    Box BorderLeft(double width, Color? color = null);
    Box BorderColor(Color color);
    Box Align(HAlign? horizontal = null, VAlign? vertical = null);  // Content takes its natural size and is aligned within the box. Text inherits the same alignment.
    Box AlignLeft();
    Box AlignCenter();
    Box AlignRight();
    Box AlignTop();
    Box AlignMiddle();
    Box AlignBottom();
    Box Width(double value);  // Fixed box width (includes margin).
    Box MinWidth(double value);
    Box MaxWidth(double value);
    Box Height(double value);  // Fixed box height (includes margin).
    Box MinHeight(double value);
    Box MaxHeight(double value);
    Box Link(string uri);  // Clickable URI link over the content (inside the padding).
    Box KeepTogether();  // Content is not split across pages: it fits whole or moves to the next page.
    Box Bookmark(string title, int level = 0);  // Entry in the PDF outline (bookmarks), at the place where the box first appears.
    Box TextStyle(Func<TextStyle, TextStyle> modify);  // Modifies the default text style for all content of this box.
    void Text(string text, Func<TextStyle, TextStyle>? style = null, TextAlignment? alignment = null);  // Text in the inherited style, optionally modified (s => s.Bold().WithSize(10)).
    void Text(Action<RichText> compose);  // Paragraph made of several differently styled parts, with page number and total page count.
    void Image(Image image, ImageFit fit = Width);
    void Svg(SvgImage svg, ImageFit fit = Width);  // SVG vector image, sized like Image (full width by default). Text in the SVG uses registered fonts: the first registered family of its font-family, otherwise the inherited font.
    void Svg(string svgMarkup, ImageFit fit = Width);  // SVG from markup (the text of an .svg file, not a path: use FromFile for files).
    void Column(Action<ColumnBuilder> compose);  // Elements stacked vertically; splits across pages.
    void Row(Action<RowBuilder> compose);  // Elements side by side (constant, relative and auto widths).
    void Table(Action<TableBuilder> compose);  // Table with a repeated header; rows split across pages.
    void LineHorizontal(double thickness, Color? color = null);
    void LineVertical(double thickness, Color? color = null);
    void QrCode(string text, QrErrorCorrection errorCorrection = Medium, Color? color = null);  // QR code (vector, with quiet zone): the largest square that fits in the box. Set the size with Width/Height, e.g. box.Width(90).QrCode(url).
    void Code128(string text, Color? color = null, bool showText = false);  // Code 128 barcode across the full width (height 20 % of width, or Height).
    void Ean13(string digits, Color? color = null, bool showText = false);  // EAN-13 barcode (12 digits + computed check digit, or 13 with validation).
    void Chart(Action<ChartBuilder> describe);  // Chart (column, bar, line, area, pie/donut or scatter), drawn as vector graphics in the inherited text style. Without a box height it takes the full width and width × aspect ratio in height (see AspectRatio); with Height or MaxHeight it fills that height. A chart is never split across pages.
    void Sparkline<TValue>(IEnumerable<TValue> values, Action<SparklineBuilder>? describe = null);  // Sparkline: a small chart without axes or labels, e.g. a trend in a table cell. It takes the full width; its height is Height when set, otherwise one line of the inherited text (1.2 × the font size). NaN values leave a gap.
    void PageBreak();  // The rest of the page stays empty; content continues on the next one.
    void Component(IComponent component);
    void Empty();  // Empty content (the box still draws its background/border and takes its specified size).
    Box();
}
```

### Color

RGB color (8 bits per channel).

<!-- snippet kind=none -->
```csharp
readonly struct Color
{
    static readonly Color Black;
    static readonly Color White;
    Color(byte R, byte G, byte B);
    static Color FromHex(string hex);  // From #RRGGBB, RRGGBB or short #RGB notation.
    byte R { get; init; }
    byte G { get; init; }
    byte B { get; init; }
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

### DocumentInfo

Document metadata (Document Information dictionary).

<!-- snippet kind=none -->
```csharp
sealed class DocumentInfo
{
    DocumentInfo();
    string? Title { get; set; }
    string? Author { get; set; }
    string? Subject { get; set; }
    string? Keywords { get; set; }
    string? Creator { get; set; }  // Application that created the content.
    string Producer { get; set; }  // Defaults to "BlitzPdf x.y.z".
    DateTimeOffset? CreationDate { get; set; }
    DateTimeOffset? ModifiedDate { get; set; }
}
```

### HAlign

Horizontal alignment of content inside a box.

<!-- snippet kind=none -->
```csharp
enum HAlign
{
    Left,
    Center,
    Right,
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
}
```

### Margins

Page margins in pt. A number converts implicitly to equal margins on all four sides.

<!-- snippet kind=none -->
```csharp
readonly struct Margins
{
    Margins(double Top, double Right, double Bottom, double Left);
    static implicit operator Margins(double all);
    static Margins Symmetric(double vertical, double horizontal);  // Vertical (top/bottom) and horizontal (left/right) margins.
    double Top { get; init; }
    double Right { get; init; }
    double Bottom { get; init; }
    double Left { get; init; }
}
```

### Page

A page section: size, margins, header (top of every page), content (flows across pages) and footer (bottom of every page).

<!-- snippet kind=none -->
```csharp
sealed class Page
{
    Page();
    PageSize Size { get; set; }  // Page size; defaults to A4 portrait.
    Margins Margin { get; set; }
    Color? Background { get; set; }  // Background color of the whole page (null = no background).
    Action<BackdropBuilder, PageInfo>? Backdrop { get; set; }  // Layers over the whole page (without margins), painted above Background and under the header, content and footer. They are composed for each page, so pages can differ: An image used on several pages is stored once, when the same Image instance is used.
    bool RestartPageNumbers { get; set; }  // Page numbers start at 1 again with this section. The total page count then covers the pages up to the next section that restarts the numbers.
    Func<TextStyle, TextStyle>? TextStyle { get; set; }  // Text style modification for this section (e.g. s => s.WithSize(9)).
    Box Header { get; }
    Box Content { get; }
    Box Footer { get; }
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
    bool IsFirst { get; }
    bool IsLast { get; }
}
```

### PageSize

Page size in PDF points (1 pt = 1/72 inch).

<!-- snippet kind=none -->
```csharp
readonly struct PageSize
{
    static readonly PageSize A3;
    static readonly PageSize A4;
    static readonly PageSize A5;
    static readonly PageSize A6;
    static readonly PageSize Letter;
    static readonly PageSize Legal;
    PageSize(double Width, double Height);
    static PageSize FromMillimeters(double width, double height);
    PageSize Landscape();
    PageSize Portrait();
    double Width { get; init; }
    double Height { get; init; }
}
```

### PdfDocument

A PDF document described in code. Data can come from any source (plain C#): The description can be rendered multiple times (`WriteTo`); it is laid out anew each time.

<!-- snippet kind=none -->
```csharp
sealed class PdfDocument
{
    PdfDocument AddPage(Action<Page> compose);  // Adds a page section: content flows across as many pages as needed, and the header and footer repeat on each one.
    PdfDocument AddPage(PageSize size, Margins margin, Action<Page> compose);
    void WriteTo(Stream output);  // Writes the PDF to a stream (the stream is left open).
    byte[] ToArray();  // The PDF as a byte array.
    void Save(string path);  // Saves the PDF to a file (an existing file is overwritten).
    PdfDocument();
    DocumentInfo Info { get; }  // Metadata (title, author, dates…).
    TextStyle TextStyle { get; set; }  // Default text style for the whole document (Lato 12 pt, black).
    FontLibrary Fonts { get; set; }  // Fonts available to the document (by default the embedded Lato + registered fonts).
    CompressionLevel Compression { get; set; }  // Flate compression level for content streams and fonts.
    bool ObjectStreams { get; set; }  // Objects without streams (pages, links, fonts, metadata) are packed into compressed object streams, and the xref table becomes an xref stream (PDF 1.5, supported by every modern reader). The file is smaller, by up to ~30 % for documents with many links. false = classic xref table, for very old tools.
    IReadOnlyList<Page> Pages { get; }  // Page definitions (sections) in the order they were added.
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
    PdfDocument CreateDocument(object? data = null, IReadOnlyDictionary<string, object?>? variables = null);  // Creates a document from data. Fields of the root data are directly available in expressions ({shops}), and variables take precedence (e.g. source, now, images).
    void Render(Stream output, object? data = null, IReadOnlyDictionary<string, object?>? variables = null);  // Renders the PDF directly into a stream.
    CultureInfo Culture { get; }  // Culture for formatting numbers and dates (the document's culture attribute, otherwise invariant).
}
```

### RichText

Paragraph made of parts (spans) with their own styles.

<!-- snippet kind=none -->
```csharp
sealed class RichText
{
    RichText Style(Func<TextStyle, TextStyle> modify);  // Modifies the style of all parts of this paragraph.
    RichText Span(string text, Func<TextStyle, TextStyle>? style = null);
    RichText PageNumber(Func<TextStyle, TextStyle>? style = null);  // Current page number.
    RichText TotalPages(Func<TextStyle, TextStyle>? style = null);  // Total number of pages in the document.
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

Table: columns, header (repeated on every page) and cells row by row.

<!-- snippet kind=none -->
```csharp
sealed class TableBuilder
{
    TableBuilder Columns(params string[] specs);  // Columns from spec strings: "24" (pt) or "*" / "2.2*" (relative).
    TableBuilder ConstantColumn(double width);
    TableBuilder RelativeColumn(double weight = 1);
    Box HeaderCell(int columnSpan = 1);  // Header cell (the header is drawn at the top of the table on every page).
    TableBuilder Header(params string[] titles);  // Header made of texts, one per column (styling from HeaderCellStyle).
    Box Cell(int columnSpan = 1);  // Next cell (filled row by row, left to right).
    TableBuilder Row(params string[] texts);  // Row made of texts (styling from CellStyle).
    TableBuilder();
    Action<Box>? HeaderCellStyle { get; set; }  // Styling of cells created by Header (e.g. background, padding, bold).
    Action<Box>? CellStyle { get; set; }  // Styling of cells created by Row.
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

### VAlign

Vertical alignment of content inside a box.

<!-- snippet kind=none -->
```csharp
enum VAlign
{
    Top,
    Middle,
    Bottom,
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
    QrErrorCorrection ErrorCorrection { get; }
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
    ChartBuilder Legend(ChartLegendPosition position);
    ChartBuilder Stacking(ChartStacking stacking);
    ChartBuilder Stacked();  // Stacks column, bar and area series on top of each other.
    ChartBuilder Stacked100();  // Stacks column, bar and area series so that every category adds up to 100 %.
    ChartBuilder Palette(params Color[] colors);  // Series colors (and pie slice colors), used in order and repeated: the n-th series gets the n-th color unless it has its own.
    ChartBuilder Palette(params string[] colors);  // Palette from hex colors (#RRGGBB).
    ChartBuilder AspectRatio(double heightToWidth);  // Height as a fraction of the width (default 0.6; 0.75 for pies) when the box has no height of its own. With Height the chart fills that height instead.
    ChartBuilder Culture(CultureInfo culture);  // Culture for numbers on the axes and in labels (default: the current culture when the chart is described).
    ChartSeries Column<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value);
    ChartSeries Bar<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value);
    ChartSeries Line<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value);
    ChartSeries Area<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value);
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
    Top,
    Bottom,
    Right,
    None,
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
    ChartSeries Color(string hex);
    ChartSeries Dashed(bool dashed = true);  // Dashed line (line and area series).
    ChartSeries Markers(bool show = true);  // Dots at the data points (line, area). By default, lines with at most 20 points have them.
    ChartSeries LineWidth(double width);  // Line thickness in points (line, area, scatter outline; default 1.5).
    ChartSeries Labels(string? format = null);  // Shows the values next to the points, bars or slices, formatted with format (a .NET numeric format such as N0 or C). For a pie, a percent format (P0, P1) shows each slice's share of the total.
    ChartSeries Donut(double hole = 0.55);  // Turns a pie into a ring; hole is the inner radius as a fraction of the outer one.
    ChartSeriesType Type { get; }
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
    SparklineBuilder Type(SparklineType type);
    SparklineBuilder Line();
    SparklineBuilder Area();
    SparklineBuilder Column();
    SparklineBuilder WinLoss();
    SparklineBuilder Color(Color color);  // Color of the line, area or (positive) columns.
    SparklineBuilder Color(string hex);
    SparklineBuilder NegativeColor(Color color);  // Color of negative columns and win/loss bars (and of Negative markers).
    SparklineBuilder NegativeColor(string hex);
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
    None,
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
    static TabularData Read(string path, CsvOptions? options = null);
    static TabularData Read(Stream stream, CsvOptions? options = null);
    static TabularData ReadText(string csv, CsvOptions? options = null);
    static TabularData Read(TextReader reader, CsvOptions? options = null);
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
    DataItem(object? value, IDataAccessor accessor);
    string ToString(string? format, IFormatProvider? provider);  // Formatted scalar value (N2, dd.MM.yyyy.…); null → empty string.
    static DataItem From(object? value);  // A value from a C# object: POCO/record (generated accessor from [PdfModel] or reflection), dictionary, JSON (JsonElement), TabularData, list or scalar.
    object? Value { get; }
    IDataAccessor Accessor { get; }
    static DataItem Null { get; }
    DataKind Kind { get; }
    bool IsNull { get; }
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
    Null,
    Scalar,
    Object,
    List,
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
    DataItem GetValue(object? instance);
    string Name { get; }
}
```

### ModelAccessor\<T>

Base for generated (and hand-written) accessors of POCO types: fields are ready-made delegates, no reflection. The source generator for `[PdfModel]` creates a derived class and registers it.

<!-- snippet kind=none -->
```csharp
abstract class ModelAccessor<T>
{
    ModelAccessor(IEnumerable<IMemberAccessor> members);
    DataKind GetKind(object? value);
    IMemberAccessor? GetMember(string name);
    IEnumerable<DataItem> GetItems(object? value);
    object? GetScalar(object? value);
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
    TabularData(IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows);
    int IndexOf(string column);  // Column index by name (case-insensitive), -1 if it does not exist.
    TabularData Rename(params (string From, string To)[] map);  // A new table with renamed columns, e.g. ("Shop", "Name"), ("Web page", "Website"). Columns not listed keep their names.
    TabularData Where(Func<TabularRow, bool> predicate);  // Only rows that satisfy the condition (e.g. without an empty name).
    static TabularData FromDataReader(IDataReader reader);  // Loads all rows from an IDataReader (SQL query, CSV reader…).
    static TabularData FromDataTable(DataTable table);
    IEnumerator<TabularRow> GetEnumerator();
    IReadOnlyList<string> Columns { get; }  // Column names (from the header row).
    IReadOnlyList<object?[]> Rows { get; }  // Values per row (null for empty cells).
    int Count { get; }
    TabularRow this[int index] { get; }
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
    object? this[int column] { get; }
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
    static TabularData Read(string path, XlsxOptions? options = null);
    static TabularData Read(Stream stream, XlsxOptions? options = null);
    static IReadOnlyList<string> SheetNames(string path);
}
```

## BlitzPdf.Fonts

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
    static FontFace Load(string path, int collectionIndex = 0);
    static FontFace Load(Stream stream, int collectionIndex = 0);
    ushort GetGlyphId(int codePoint);  // Glyph ID for a Unicode code point; 0 (.notdef) if the font does not have it.
    bool HasGlyph(int codePoint);
    int GetAdvance(ushort glyphId);  // Glyph width in font units.
    int GetKerning(ushort left, ushort right);  // Kerning between two adjacent glyphs, in font units (negative = closer).
    double MeasureText(ReadOnlySpan<char> text, double fontSize);  // Text width in pt for the given font size (without kerning).
    int Id { get; }  // Unique ID within the process (key for caches).
    string FamilyName { get; }
    string StyleName { get; }
    string PostScriptName { get; }
    int Weight { get; }  // 100 (Thin) – 900 (Black); 400 = Regular, 700 = Bold.
    bool IsItalic { get; }
    bool IsFixedPitch { get; }
    bool IsCff { get; }  // True for OpenType with CFF outlines (embedded whole, without subsetting).
    int UnitsPerEm { get; }
    int NumGlyphs { get; }
    short Ascender { get; }  // hhea metrics (used for the line height).
    short Descender { get; }
    short LineGap { get; }
    short TypoAscender { get; }  // OS/2 typo metrics.
    short TypoDescender { get; }
    short TypoLineGap { get; }
    int WinAscent { get; }
    int WinDescent { get; }
    short CapHeight { get; }
    short XHeight { get; }
    double ItalicAngle { get; }
    short UnderlinePosition { get; }
    short UnderlineThickness { get; }
    short StrikeoutPosition { get; }
    short StrikeoutSize { get; }
    FontBoundingBox BoundingBox { get; }
    int EmbeddingFlags { get; }  // OS/2 fsType: embedding permissions (0 = unrestricted).
    bool HasKerning { get; }  // Whether the font has kerning (GPOS 'kern' or the legacy 'kern' table).
}
```

### FontFormatException

The font file is invalid, corrupted or unsupported.

<!-- snippet kind=none -->
```csharp
sealed class FontFormatException : Exception
{
    FontFormatException(string message);
    FontFormatException(string message, Exception inner);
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
    void SetFallbackFamilies(params string[] families);  // Sets FallbackFamilies (the families must be registered).
    FontLibrary Clone();  // A copy of the library (shares already loaded fonts): adding fonts to the copy does not change the original, e.g. FontLibrary.Default.Clone() + your own fonts.
    FontFace Register(FontFace face, string family);  // Registers a font under the given family name (instead of the name from the file).
    FontFace Register(FontFace face);  // Registers an already parsed font under its family name, weight and style.
    FontFace Register(string path, int collectionIndex = 0);  // Registers a font from a file (.ttf, .otf; for .ttc specify the index).
    FontFace Register(byte[] data, int collectionIndex = 0);
    FontFace Register(Stream stream, int collectionIndex = 0);
    FontFace? Find(string family, int weight = 400, bool italic = false);  // The best font for the requested family, weight and style, or null if the family does not exist. The weight is chosen by CSS rules (e.g. 500 → 400 if there is no 500; 600 → 700 if there is no 600).
    FontFace Get(string family, int weight = 400, bool italic = false);  // Like Find, but throws an exception listing the available families.
    static FontLibrary Default { get; }  // Global library with the built-in Lato fonts.
    IReadOnlyList<string> Families { get; }  // Names of the registered families.
    IReadOnlyList<string> FallbackFamilies { get; }  // Families that are tried, in order, for a character missing from the style's font (e.g. emoji, CJK, Cyrillic in a font without Cyrillic). Empty = the character is rendered as .notdef.
}
```

## BlitzPdf.Images

### Image

An image for PDF (JPEG or PNG). The header is read immediately (dimensions), while preparation for PDF (PNG decoding when needed) is done once and shared between all documents and pages: the same instance is embedded only once in a single PDF.

<!-- snippet kind=none -->
```csharp
sealed class Image
{
    static Image FromBytes(byte[] data);
    static Image FromFile(string path);
    static Image FromStream(Stream stream);
    int Width { get; }
    int Height { get; }
    ImageFormat Format { get; }
    double DpiX { get; }  // DPI from the file (JFIF / pHYs), 0 if not recorded.
    double DpiY { get; }  // DPI from the file (JFIF / pHYs), 0 if not recorded.
    double AspectRatio { get; }  // Ratio of width to height.
}
```

### ImageFormat

Format of the source image.

<!-- snippet kind=none -->
```csharp
enum ImageFormat
{
    Jpeg,
    Png,
}
```

### ImageFormatException

Invalid or unsupported image file.

<!-- snippet kind=none -->
```csharp
sealed class ImageFormatException : Exception
{
    ImageFormatException(string message);
    ImageFormatException(string message, Exception inner);
}
```

### SvgImage

A vector image in SVG format, drawn as PDF vector graphics (sharp at any zoom, text stays text). Parse it once and reuse the instance: in a document it is written once, and every further use costs a few bytes. Supported are shapes, paths, transforms, styles (attributes, the style attribute and simple <style> rules), opacity, linear and radial gradients, clip paths, <use>/<symbol>, text (in registered fonts) and embedded PNG/JPEG images. Filters, masks, patterns and markers are skipped. See the documentation for details.

<!-- snippet kind=none -->
```csharp
sealed class SvgImage
{
    static SvgImage Parse(string svg);  // Parses SVG markup (the text of an .svg file).
    static SvgImage FromFile(string path);  // Loads an .svg file. Images referenced by a relative path (<image href="logo.png">) are read from the file's folder; remote URLs are never fetched.
    static SvgImage FromBytes(byte[] data);
    static SvgImage FromStream(Stream stream);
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

### TextAlignment

Horizontal alignment of paragraph lines.

<!-- snippet kind=none -->
```csharp
enum TextAlignment
{
    Left,
    Center,
    Right,
    Justify,  // Both sides: spaces are stretched so the line fills the width (except the last line of the paragraph).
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
}
```

### TextStyle

Text appearance. Immutable (record), so styles can be freely shared and used as cache keys. Derived style: `style with { FontWeight = 700 }`.

<!-- snippet kind=none -->
```csharp
sealed record TextStyle
{
    TextStyle Bold();
    TextStyle SemiBold();
    TextStyle WithSize(double size);
    TextStyle WithColor(Color color);
    TextStyle WithColor(string hex);  // Color from hex notation (#RRGGBB or #RGB).
    TextStyle WithFont(string family);
    TextStyle WithWeight(int weight);
    TextStyle Light();
    TextStyle Normal();
    TextStyle Italicized(bool italic = true);
    TextStyle Underlined(bool underline = true);
    TextStyle StruckThrough(bool strikethrough = true);
    TextStyle WithLetterSpacing(double em);
    TextStyle WithLineHeight(double? multiplier);
    TextStyle();
    static TextStyle Default { get; }  // Lato 12 pt, black.
    string FontFamily { get; init; }
    double FontSize { get; init; }  // Font size in pt.
    int FontWeight { get; init; }  // 100–900; 400 = normal, 600 = semibold, 700 = bold.
    bool Italic { get; init; }
    Color Color { get; init; }
    bool Underline { get; init; }
    bool Strikethrough { get; init; }
    double LetterSpacing { get; init; }  // Extra spacing after each character, in em (0.05 = 5 % of the font size).
    double? LineHeight { get; init; }  // Line height as a multiple of the font size (1.5 = 150 %). null = the natural font height (ascender − descender + lineGap; 1.2 for Lato).
}
```
