using BlitzPdf.Barcodes;
using BlitzPdf.Images;
using BlitzPdf.Layout;
using BlitzPdf.Text;

namespace BlitzPdf;

/// <summary>Horizontal alignment of content inside a box.</summary>
public enum HAlign
{
    /// <summary>Left edge.</summary>
    Left,
    /// <summary>Horizontally centered.</summary>
    Center,
    /// <summary>Right edge.</summary>
    Right,

    /// <summary>The side where reading starts: left, or right in right-to-left content.</summary>
    Start,

    /// <summary>The side where reading ends.</summary>
    End,
}

/// <summary>Vertical alignment of content inside a box.</summary>
public enum VAlign
{
    /// <summary>Top edge.</summary>
    Top,

    /// <summary>Vertically centered.</summary>
    Middle,

    /// <summary>Bottom edge.</summary>
    Bottom,
}

/// <summary>How an image fits into the available space.</summary>
public enum ImageFit
{
    /// <summary>Full width, height from the aspect ratio (default).</summary>
    Width,

    /// <summary>Full height, width from the aspect ratio.</summary>
    Height,

    /// <summary>Largest size that fits, preserving the aspect ratio.</summary>
    Area,

    /// <summary>Stretch to fill the whole space.</summary>
    Stretch,

    /// <summary>Fills the whole space preserving the aspect ratio; what sticks out is cut off (CSS <c>object-fit: cover</c>).</summary>
    Cover,
}

/// <summary>Reusable part of a document (address block, line-item table…).</summary>
public interface IComponent
{
    /// <summary>Describes the component's content in the given box.</summary>
    void Compose(Box box);
}

/// <summary>
/// A rectangular slot for ONE piece of content (text, image, column, row, table…) with a CSS-like
/// box model, from the outside in:
/// <c>size → margin → background + border → padding → link → alignment → content</c>.
/// Styling methods return the same box, so they can be chained:
/// <code>cell.Background("#FAF7F8").BorderBottom(0.5, border).Padding(4).Text(shop.Name, s => s.SemiBold());</code>
/// The border takes up no space (it is drawn centered on the edge).
/// <para>
/// The order of the calls does not matter; the full order, from the outside in, is:
/// <c>ShowIf / ShowOnce / SkipOnce / Repeat / StopPaging → ZIndex → Offset → Rotate → Scale → Flip → ScaleToFit →
/// Extend / Shrink / Unconstrained → size and AspectRatio → margin → KeepTogether / ShowEntire / EnsureSpace →
/// Bookmark / Semantic… / Section / CapturePosition / DebugArea → shadow + background + border → padding → link → alignment → content</c>.
/// When another order is needed, nest a box: <c>box.Padding(10).Nested().Rotate(15).Padding(4).Text("…")</c>.
/// </para>
/// </summary>
public sealed partial class Box
{
    /// <summary>Creates an empty box.</summary>
    public Box()
    {
        // The live preview remembers which line of code created each box.
        if (Preview.PreviewInspector.Active)
            Preview.PreviewInspector.Created(this);
    }

    // Rarely used properties live in lazily allocated objects: a box is created for every
    // Item()/Cell(), and most have only content (fewer allocations while describing a document).
    private BoxEdges? _edges;
    private BoxExtras? _size;
    private string? _link;
    private Func<TextStyle, TextStyle>? _textStyle;

    // Content: a string (plain text, styled by _contentStyle) or a Func<BuildContext, Element>. Plain text is by far
    // the most common content, and keeping it in fields saves a closure and a delegate per box.
    private object? _content;
    private Func<TextStyle, TextStyle>? _contentStyle;
    private Color _backgroundColor;

    // 0 = not set, otherwise the enum value + 1.
    private byte _hAlign;
    private byte _vAlign;
    private byte _contentAlignment;

    // Bit 0: a background is set, bit 1: the link is a section link. (One byte keeps the box at 72 bytes.)
    private byte _flags;

    private Color? _background => (_flags & 1) != 0 ? _backgroundColor : null;

    internal bool IsEmpty => _content is null && _background is null && _size?.Height is null && _size?.MinHeight is null;

    // ---- Margin (space outside the background and border) --------------------------------------

    /// <summary>Margin (space outside the background and border) on all four sides, in pt.</summary>
    public Box Margin(double all) => Margin(all, all, all, all);

    /// <summary>Margin in pt: <paramref name="vertical"/> for top and bottom, <paramref name="horizontal"/> for left and right.</summary>
    public Box Margin(double vertical, double horizontal) => Margin(vertical, horizontal, vertical, horizontal);

    /// <summary>Margin in pt for each side (the CSS order: top, right, bottom, left). Replaces all four margins.</summary>
    public Box Margin(double top, double right, double bottom, double left)
    {
        (E.MT, E.MR, E.MB, E.ML) = (Guard.Length(top), Guard.Length(right), Guard.Length(bottom), Guard.Length(left));
        return this;
    }

    /// <summary>Top margin in pt; the other sides are unchanged.</summary>
    public Box MarginTop(double value) { E.MT = Guard.Length(value); return this; }
    /// <summary>Right margin in pt; the other sides are unchanged.</summary>
    public Box MarginRight(double value) { E.MR = Guard.Length(value); return this; }
    /// <summary>Bottom margin in pt; the other sides are unchanged.</summary>
    public Box MarginBottom(double value) { E.MB = Guard.Length(value); return this; }
    /// <summary>Left margin in pt; the other sides are unchanged.</summary>
    public Box MarginLeft(double value) { E.ML = Guard.Length(value); return this; }
    /// <summary>Top and bottom margin in pt.</summary>
    public Box MarginVertical(double value) { E.MT = E.MB = Guard.Length(value); return this; }
    /// <summary>Left and right margin in pt.</summary>
    public Box MarginHorizontal(double value) { E.ML = E.MR = Guard.Length(value); return this; }

    // ---- Padding (space inside the background and border) ---------------------------------------

    /// <summary>Padding (space inside the background and border) on all four sides, in pt.</summary>
    public Box Padding(double all) => Padding(all, all, all, all);

    /// <summary>Padding in pt: <paramref name="vertical"/> for top and bottom, <paramref name="horizontal"/> for left and right.</summary>
    public Box Padding(double vertical, double horizontal) => Padding(vertical, horizontal, vertical, horizontal);

    /// <summary>Padding in pt for each side (the CSS order: top, right, bottom, left). Replaces all four paddings.</summary>
    public Box Padding(double top, double right, double bottom, double left)
    {
        (E.PT, E.PR, E.PB, E.PL) = (Guard.Length(top), Guard.Length(right), Guard.Length(bottom), Guard.Length(left));
        return this;
    }

    /// <summary>Top padding in pt; the other sides are unchanged.</summary>
    public Box PaddingTop(double value) { E.PT = Guard.Length(value); return this; }
    /// <summary>Right padding in pt; the other sides are unchanged.</summary>
    public Box PaddingRight(double value) { E.PR = Guard.Length(value); return this; }
    /// <summary>Bottom padding in pt; the other sides are unchanged.</summary>
    public Box PaddingBottom(double value) { E.PB = Guard.Length(value); return this; }
    /// <summary>Left padding in pt; the other sides are unchanged.</summary>
    public Box PaddingLeft(double value) { E.PL = Guard.Length(value); return this; }
    /// <summary>Top and bottom padding in pt.</summary>
    public Box PaddingVertical(double value) { E.PT = E.PB = Guard.Length(value); return this; }
    /// <summary>Left and right padding in pt.</summary>
    public Box PaddingHorizontal(double value) { E.PL = E.PR = Guard.Length(value); return this; }

    // ---- Background and border ------------------------------------------------------------------

    /// <summary>Background color, painted inside the margin (under the padding and content).</summary>
    public Box Background(Color color) { _backgroundColor = color; _flags |= 1; return this; }

    /// <summary>Background color from hex notation (see <see cref="Color.FromHex"/>).</summary>
    public Box Background(string hex) => Background(Color.FromHex(hex));

    /// <summary>Border of the given width in pt on all four sides. The color is black unless set here or with <see cref="BorderColor"/>; null keeps the current color.</summary>
    public Box Border(double width, Color? color = null)
    {
        E.BT = E.BR = E.BB = E.BL = Guard.Length(width);
        return color is { } c ? BorderColor(c) : this;
    }

    /// <summary>Top border of the given width in pt. A color given here is for this side, and for the sides that have none of their own.</summary>
    public Box BorderTop(double width, Color? color = null) { E.BT = Guard.Length(width); return BorderSideColor(0, color); }
    /// <summary>Right border of the given width in pt. A color given here is for this side, and for the sides that have none of their own.</summary>
    public Box BorderRight(double width, Color? color = null) { E.BR = Guard.Length(width); return BorderSideColor(1, color); }
    /// <summary>Bottom border of the given width in pt. A color given here is for this side, and for the sides that have none of their own.</summary>
    public Box BorderBottom(double width, Color? color = null) { E.BB = Guard.Length(width); return BorderSideColor(2, color); }
    /// <summary>Left border of the given width in pt. A color given here is for this side, and for the sides that have none of their own.</summary>
    public Box BorderLeft(double width, Color? color = null) { E.BL = Guard.Length(width); return BorderSideColor(3, color); }
    /// <summary>Color of the borders of all sides (default black).</summary>
    public Box BorderColor(Color color)
    {
        E.BorderColor = color;
        E.ColoredSides = 15;
        if (_edges is FancyBoxEdges fancy)
            fancy.Look.SideColors = null;
        return this;
    }

    /// <summary>The color of one side (0 = top, then clockwise); sides without a color of their own take the last one given.</summary>
    internal Box BorderSideColor(int side, Color? color)
    {
        if (color is not { } c)
            return this;
        var e = E;
        var bit = (byte)(1 << side);
        // Most boxes have one color: the separate ones are kept only once two of them are different.
        if ((e.ColoredSides & ~bit) != 0 && e.BorderColor != c && L.SideColors is null)
        {
            var last = E.BorderColor;
            L.SideColors = [last, last, last, last];
        }
        e = E;
        e.ColoredSides |= bit;
        e.BorderColor = c;
        if (e is FancyBoxEdges { Look.SideColors: { } sides })
        {
            sides[side] = c;
            for (var i = 0; i < 4; i++)
                if ((e.ColoredSides & 1 << i) == 0)
                    sides[i] = c;
        }
        return this;
    }

    /// <summary>Background that changes color along a line at <paramref name="angle"/> (0° = left to right, 90° = top to bottom).</summary>
    public Box BackgroundGradient(double angle, params Color[] colors)
    {
        L.BackgroundGradient = Gradient(angle, colors);
        return this;
    }

    /// <summary>Border painted with a gradient instead of one color (see <see cref="BackgroundGradient"/>).</summary>
    public Box BorderGradient(double angle, params Color[] colors)
    {
        L.BorderGradient = Gradient(angle, colors);
        return this;
    }

    private static LinearGradient Gradient(double angle, Color[] colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Length < 2)
            throw new ArgumentException("A gradient needs at least two colors.", nameof(colors));
        return new LinearGradient(Guard.Finite(angle), [.. colors]);
    }

    /// <summary>Rounded corners of the background and border (radius in pt).</summary>
    public Box CornerRadius(double all) => CornerRadius(all, all, all, all);

    /// <summary>Rounded corners: top left, top right, bottom right, bottom left.</summary>
    public Box CornerRadius(double topLeft, double topRight, double bottomRight, double bottomLeft)
    {
        (L.RTL, L.RTR, L.RBR, L.RBL) = (Guard.Length(topLeft), Guard.Length(topRight), Guard.Length(bottomRight), Guard.Length(bottomLeft));
        return this;
    }

    /// <summary>Radius in pt of the top left corner; the other corners are unchanged.</summary>
    public Box CornerRadiusTopLeft(double value) { L.RTL = Guard.Length(value); return this; }
    /// <summary>Radius in pt of the top right corner; the other corners are unchanged.</summary>
    public Box CornerRadiusTopRight(double value) { L.RTR = Guard.Length(value); return this; }
    /// <summary>Radius in pt of the bottom right corner; the other corners are unchanged.</summary>
    public Box CornerRadiusBottomRight(double value) { L.RBR = Guard.Length(value); return this; }
    /// <summary>Radius in pt of the bottom left corner; the other corners are unchanged.</summary>
    public Box CornerRadiusBottomLeft(double value) { L.RBL = Guard.Length(value); return this; }

    /// <summary>Where the border is drawn relative to the edge of the box (default: centered on it).</summary>
    public Box BorderAlign(BorderAlignment alignment) { L.BorderAlign = alignment; return this; }

    /// <summary>Shadow behind the box. A blurred shadow is approximated by layers of transparent color.</summary>
    public Box Shadow(BoxShadow shadow)
    {
        ArgumentNullException.ThrowIfNull(shadow);
        L.Shadow = shadow;
        return this;
    }

    /// <inheritdoc cref="Shadow(BoxShadow)"/>
    public Box Shadow(double offsetX = 0, double offsetY = 2, double blur = 6, double spread = 0, Color? color = null) =>
        Shadow(new BoxShadow { OffsetX = Guard.Finite(offsetX), OffsetY = Guard.Finite(offsetY), Blur = blur, Spread = Guard.Finite(spread), Color = color ?? Color.Black.WithAlpha(0.25) });

    // ---- Alignment and size ---------------------------------------------------------------------

    /// <summary>Content takes its natural size and is aligned within the box. Text inherits the same alignment.</summary>
    public Box Align(HAlign? horizontal = null, VAlign? vertical = null)
    {
        if (horizontal is { } h) _hAlign = (byte)((int)h + 1);
        if (vertical is { } v) _vAlign = (byte)((int)v + 1);
        return this;
    }

    /// <summary>Aligns the content to the left (<see cref="Align"/> with <see cref="HAlign.Left"/>).</summary>
    public Box AlignLeft() => Align(HAlign.Left);
    /// <summary>Centers the content horizontally (<see cref="Align"/> with <see cref="HAlign.Center"/>).</summary>
    public Box AlignCenter() => Align(HAlign.Center);
    /// <summary>Aligns the content to the right (<see cref="Align"/> with <see cref="HAlign.Right"/>).</summary>
    public Box AlignRight() => Align(HAlign.Right);

    /// <summary>Aligns to the side where reading starts: left, or right inside <see cref="ContentFromRightToLeft"/>.</summary>
    public Box AlignStart() => Align(HAlign.Start);

    /// <summary>Aligns to the side where reading ends: right, or left inside <see cref="ContentFromRightToLeft"/>.</summary>
    public Box AlignEnd() => Align(HAlign.End);

    /// <summary>
    /// The content of this box reads from right to left: the first item of a row and the first column of a table are
    /// on the right, <see cref="AlignStart"/> means right and text is aligned right unless told otherwise.
    /// </summary>
    public Box ContentFromRightToLeft() { S.Direction = 2; return this; }

    /// <summary>Back to left to right inside <see cref="ContentFromRightToLeft"/>.</summary>
    public Box ContentFromLeftToRight() { S.Direction = 1; return this; }
    /// <summary>Aligns the content to the top (<see cref="Align"/> with <see cref="VAlign.Top"/>).</summary>
    public Box AlignTop() => Align(vertical: VAlign.Top);
    /// <summary>Centers the content vertically (<see cref="Align"/> with <see cref="VAlign.Middle"/>).</summary>
    public Box AlignMiddle() => Align(vertical: VAlign.Middle);
    /// <summary>Aligns the content to the bottom (<see cref="Align"/> with <see cref="VAlign.Bottom"/>).</summary>
    public Box AlignBottom() => Align(vertical: VAlign.Bottom);

    /// <summary>Fixed box width (includes margin).</summary>
    public Box Width(double value) { S.Width = Guard.Length(value); return this; }
    /// <summary>Smallest box width in pt (includes margin).</summary>
    public Box MinWidth(double value) { S.MinWidth = Guard.Length(value); return this; }
    /// <summary>Largest box width in pt (includes margin).</summary>
    public Box MaxWidth(double value) { S.MaxWidth = Guard.Length(value); return this; }

    /// <summary>
    /// Fixed box height (includes margin). Content that does not fit in it is an error (<see cref="LayoutException"/>);
    /// use <see cref="MinHeight"/> for "at least this high" or <see cref="MaxHeight"/> to continue on the next page.
    /// </summary>
    public Box Height(double value) { S.Height = Guard.Length(value); return this; }
    /// <summary>Smallest box height in pt (includes margin); the box grows when the content needs more.</summary>
    public Box MinHeight(double value) { S.MinHeight = Guard.Length(value); return this; }
    /// <summary>Largest box height in pt (includes margin) on one page; content that needs more continues on the next page.</summary>
    public Box MaxHeight(double value) { S.MaxHeight = Guard.Length(value); return this; }

    /// <summary>
    /// The box keeps the given width-to-height ratio. By default it takes the full width; <see cref="ImageFit.Height"/>
    /// takes the full height and <see cref="ImageFit.Area"/> the largest size that fits.
    /// </summary>
    public Box AspectRatio(double ratio, ImageFit fit = ImageFit.Width)
    {
        S.AspectRatio = Guard.Positive(ratio);
        S.AspectMode = Scaling(fit);
        return this;
    }

    /// <summary>The box takes all the space it is offered (both directions).</summary>
    public Box Extend() { S.ExtendH = S.ExtendV = true; return this; }
    /// <summary>The box takes all the width it is offered.</summary>
    public Box ExtendHorizontal() { S.ExtendH = true; return this; }
    /// <summary>The box takes all the height it is offered.</summary>
    public Box ExtendVertical() { S.ExtendV = true; return this; }

    /// <summary>The box takes only the space its content needs (both directions).</summary>
    public Box Shrink() { S.ShrinkH = S.ShrinkV = true; return this; }
    /// <summary>The box takes only the width its content needs.</summary>
    public Box ShrinkHorizontal() { S.ShrinkH = true; return this; }
    /// <summary>The box takes only the height its content needs.</summary>
    public Box ShrinkVertical() { S.ShrinkV = true; return this; }

    /// <summary>Content is laid out without size limits and may stick out of the space of the box (which takes none).</summary>
    public Box Unconstrained() { S.Unconstrained = true; return this; }

    // ---- Transformations --------------------------------------------------------------------------

    /// <summary>Draws the box moved by the given distance; the layout is not affected.</summary>
    public Box Offset(double x, double y)
    {
        (S.OffsetX, S.OffsetY) = (Guard.Finite(x), Guard.Finite(y));
        return this;
    }

    /// <summary>
    /// Draws the box rotated clockwise by the given angle (degrees) around its top left corner. The layout is not affected:
    /// the box takes the space it would take unrotated. For 90° turns that swap width and height see <see cref="RotateRight"/>.
    /// </summary>
    public Box Rotate(double degrees)
    {
        S.Rotate = Guard.Finite(degrees);
        return this;
    }

    /// <summary>Turns the box 90° clockwise; it is laid out in the turned space (text runs top to bottom).</summary>
    public Box RotateRight() { S.Turns = (sbyte)((S.Turns + 1) % 4); return this; }

    /// <summary>Turns the box 90° counterclockwise; it is laid out in the turned space (text runs bottom to top).</summary>
    public Box RotateLeft() { S.Turns = (sbyte)((S.Turns + 3) % 4); return this; }

    /// <summary>Scales the box; it is laid out in the space divided by the factor, so the scaled result fits.</summary>
    public Box Scale(double factor) => Scale(factor, factor);

    /// <inheritdoc cref="Scale(double)"/>
    public Box Scale(double horizontal, double vertical)
    {
        (S.ScaleX, S.ScaleY) = (Guard.Positive(horizontal), Guard.Positive(vertical));
        return this;
    }

    /// <summary>Scales the box horizontally only (see <see cref="Scale(double)"/>); the vertical factor is kept.</summary>
    public Box ScaleHorizontal(double factor) => Scale(factor, S.ScaleY);
    /// <summary>Scales the box vertically only (see <see cref="Scale(double)"/>); the horizontal factor is kept.</summary>
    public Box ScaleVertical(double factor) => Scale(S.ScaleX, factor);

    /// <summary>Scales the box down until all of its content fits in the space (never up). Content is then never split across pages.</summary>
    public Box ScaleToFit() { S.ScaleToFit = true; return this; }

    /// <summary>Mirrors the box left to right.</summary>
    public Box FlipHorizontal() { S.FlipH = !S.FlipH; return this; }

    /// <summary>Mirrors the box top to bottom.</summary>
    public Box FlipVertical() { S.FlipV = !S.FlipV; return this; }

    /// <summary>Mirrors the box in both directions (the same as a 180° turn).</summary>
    public Box FlipOver() => FlipHorizontal().FlipVertical();

    /// <summary>
    /// Drawing order among overlapping content of the page: higher values are painted over lower ones, whatever
    /// the order in the document (default 0).
    /// </summary>
    public Box ZIndex(int value) { S.ZIndex = value; return this; }

    // ---- Behaviour --------------------------------------------------------------------------------

    /// <summary>Clickable URI link over the content (inside the padding).</summary>
    public Box Link(string uri) { _link = uri; _flags &= unchecked((byte)~2); return this; }

    /// <summary>Link to a <see cref="Section"/> of this document, over the content.</summary>
    public Box SectionLink(string sectionName)
    {
        ArgumentException.ThrowIfNullOrEmpty(sectionName);
        _link = sectionName;
        _flags |= 2;
        return this;
    }

    /// <summary>
    /// Names this part of the document: the target of <see cref="SectionLink"/> and of the section page numbers
    /// (<see cref="RichText.BeginPageNumberOfSection"/> …).
    /// </summary>
    public Box Section(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        S.Section = name;
        S.Between = true;
        return this;
    }

    /// <summary>
    /// Content stays on one page when it can: it moves to the next page instead of being split. Content that does not
    /// fit on an empty page either is split as usual (for an error instead, see <see cref="ShowEntire"/>).
    /// </summary>
    public Box KeepTogether() { S.KeepTogether = true; S.Between = true; return this; }

    /// <summary>Content is never split across pages: it fits whole or moves to the next page; if it cannot fit on an empty page, layout fails.</summary>
    public Box ShowEntire() { S.ShowEntire = true; S.Between = true; return this; }

    /// <summary>Content starts on the next page unless at least <paramref name="minHeight"/> pt of it fits on this one (no lonely first line at the bottom of a page).</summary>
    public Box EnsureSpace(double minHeight = 150) { S.EnsureSpace = Guard.Length(minHeight); S.Between = true; return this; }

    /// <summary>Content is shown only on the first page it appears on (matters in repeated content: headers, footers, <see cref="Decoration"/>).</summary>
    public Box ShowOnce() { S.Occurrence = 1; return this; }

    /// <summary>Content is skipped on the first page it would appear on and shown on the following ones (e.g. "continued").</summary>
    public Box SkipOnce() { S.Occurrence = 2; return this; }

    /// <summary>Content is drawn again on every page its container spans (e.g. a side label next to a long table in a row).</summary>
    public Box Repeat() { S.Repeat = true; return this; }

    /// <summary>Only what fits on the current page is shown; the rest of the content is dropped instead of continuing on the next page.</summary>
    public Box StopPaging() { S.StopPaging = true; return this; }

    /// <summary>The box (with everything in it) exists only when the condition holds.</summary>
    public Box ShowIf(bool condition) { if (!condition) S.Hidden = true; return this; }

    /// <summary>The box is shown only on pages for which the condition holds (see <see cref="PagePosition"/>).</summary>
    public Box ShowIf(Func<PagePosition, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        S.ShowIf = condition;
        return this;
    }

    /// <summary>Records where the box is drawn, under the given name (<see cref="PdfDocument.CapturedPositions"/>).</summary>
    public Box CapturePosition(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        S.CaptureId = id;
        S.Between = true;
        return this;
    }

    /// <summary>Draws a colored frame with a label over the box, to see what space it takes while designing.</summary>
    public Box DebugArea(string? label = null, Color? color = null)
    {
        S.Debug = true;
        S.DebugLabel = label;
        S.DebugColor = color ?? new Color(229, 57, 53);
        S.Between = true;
        return this;
    }

    /// <summary>Gives the box a name that appears in layout error messages.</summary>
    public Box DebugPointer(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        S.DebugName = name;
        S.Between = true;
        return this;
    }

    /// <summary>Applies shared styling: <c>box.Apply(Card).Text("…")</c> with <c>static void Card(Box b) => b.Padding(8).Border(1);</c>.</summary>
    public Box Apply(Action<Box> style)
    {
        ArgumentNullException.ThrowIfNull(style);
        style(this);
        return this;
    }

    /// <summary>Applies the styling only when the condition holds.</summary>
    public Box ApplyIf(bool condition, Action<Box> style)
    {
        ArgumentNullException.ThrowIfNull(style);
        if (condition)
            style(this);
        return this;
    }

    /// <summary>Entry in the PDF outline (bookmarks), at the place where the box first appears.</summary>
    public Box Bookmark(string title, int level = 0)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        S.Bookmark = title;
        S.BookmarkLevel = level;
        S.Between = true;
        return this;
    }

    /// <summary>Modifies the default text style for all content of this box.</summary>
    public Box TextStyle(Func<TextStyle, TextStyle> modify)
    {
        var previous = _textStyle;
        _textStyle = previous is null ? modify : s => modify(previous(s));
        return this;
    }

    // ---- Content (exactly one) ------------------------------------------------------------------

    /// <summary>
    /// Text in the inherited style, optionally modified (<c>s => s.Bold().WithSize(10)</c>). A missing value (null) is
    /// empty text; it takes the height of one line.
    /// </summary>
    public void Text(string? text, Func<TextStyle, TextStyle>? style = null, TextAlignment? alignment = null)
    {
        text ??= "";
        if (_content is not null)
            throw new InvalidOperationException("The box already has content. Use Column or Row for multiple elements.");
        _content = text;
        _contentStyle = style;
        _contentAlignment = alignment is { } a ? (byte)((int)a + 1) : (byte)0;
    }

    /// <summary>Paragraph made of several differently styled parts, with page number and total page count.</summary>
    public void Text(Action<RichText> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var rich = new RichText();
        compose(rich);
        SetContent(rich.Build);
    }

    /// <summary>Raster image as the content of the box. <paramref name="fit"/> says how it uses the space (default: full width, height from the aspect ratio).</summary>
    public void Image(Image image, ImageFit fit = ImageFit.Width)
    {
        ArgumentNullException.ThrowIfNull(image);
        var scaling = Scaling(fit);
        SetContent(_ => new ImageElement(image, scaling));
    }

    /// <summary>
    /// Image chosen or made for the size of the space it gets (e.g. a chart rendered by another library at exactly that
    /// size). It fills the space of the box, so give the box a size. Null = nothing is drawn.
    /// </summary>
    public void Image(Func<ImageSize, Image?> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        SetContent(_ => new DynamicImageElement(source));
    }

    /// <summary>SVG markup made for the size of the space it gets; it fills the space of the box.</summary>
    public void Svg(Func<ImageSize, string?> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        SetContent(ctx => new DynamicSvgElement(source, ctx.Fonts, ctx.Style.FontFamily));
    }

    private static ImageScaling Scaling(ImageFit fit) => fit switch
    {
        ImageFit.Height => ImageScaling.FitHeight,
        ImageFit.Area => ImageScaling.FitArea,
        ImageFit.Stretch => ImageScaling.Resize,
        ImageFit.Cover => ImageScaling.Cover,
        _ => ImageScaling.FitWidth,
    };

    /// <summary>
    /// SVG vector image, sized like <see cref="Image(Images.Image, ImageFit)"/> (full width by default). Text in the
    /// SVG uses registered fonts: the first registered family of its font-family, otherwise the inherited font.
    /// </summary>
    public void Svg(Images.SvgImage svg, ImageFit fit = ImageFit.Width)
    {
        ArgumentNullException.ThrowIfNull(svg);
        var scaling = Scaling(fit == ImageFit.Cover ? ImageFit.Stretch : fit);
        SetContent(ctx => new Svg.SvgElement(svg, scaling, ctx.Fonts, ctx.Style.FontFamily));
    }

    /// <summary>SVG from markup (the text of an .svg file, not a path: use <see cref="Images.SvgImage.FromFile"/> for files).</summary>
    /// <exception cref="Images.ImageFormatException">The text is not an SVG document.</exception>
    public void Svg(string svgMarkup, ImageFit fit = ImageFit.Width) => Svg(Images.SvgImage.Parse(svgMarkup), fit);

    /// <summary>Elements stacked vertically; splits across pages.</summary>
    public void Column(Action<ColumnBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var column = new ColumnBuilder();
        compose(column);
        SetContent(column.Build);
    }

    /// <summary>Elements side by side (constant, relative and auto widths).</summary>
    public void Row(Action<RowBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var row = new RowBuilder();
        compose(row);
        SetContent(row.Build);
    }

    /// <summary>Table with a repeated header; rows split across pages.</summary>
    public void Table(Action<TableBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var table = new TableBuilder();
        compose(table);
        SetContent(table.Build);
    }

    /// <param name="dash">Lengths of dashes and gaps in pt, e.g. <c>[4, 2]</c>; null = a solid line.</param>
    public void LineHorizontal(double thickness, Color? color = null, double[]? dash = null) =>
        Line(true, thickness, color, dash, null);

    /// <inheritdoc cref="LineHorizontal(double, Color?, double[])"/>
    public void LineVertical(double thickness, Color? color = null, double[]? dash = null) =>
        Line(false, thickness, color, dash, null);

    /// <summary>Horizontal line whose color changes along its length.</summary>
    public void LineHorizontal(double thickness, Color[] gradient, double[]? dash = null) =>
        Line(true, thickness, null, dash, Gradient(0, gradient));

    /// <summary>Vertical line whose color changes along its length.</summary>
    public void LineVertical(double thickness, Color[] gradient, double[]? dash = null) =>
        Line(false, thickness, null, dash, Gradient(90, gradient));

    private void Line(bool horizontal, double thickness, Color? color, double[]? dash, LinearGradient? gradient)
    {
        Guard.Length(thickness);
        if (dash is not null)
        {
            if (dash.Length == 0)
                dash = null;
            else
                foreach (var d in dash)
                    Guard.Length(d, nameof(dash));
        }
        SetContent(_ => new LineElement(horizontal, thickness, color ?? Color.Black, dash, gradient));
    }

    /// <summary>
    /// QR code (vector, with quiet zone): the largest square that fits in the box. Set the size
    /// with <see cref="Width"/>/<see cref="Height"/>, e.g. <c>box.Width(90).QrCode(url)</c>.
    /// </summary>
    public void QrCode(string text, QrErrorCorrection errorCorrection = QrErrorCorrection.Medium, Color? color = null)
    {
        var code = Barcodes.QrCode.Encode(text, errorCorrection);
        SetContent(_ => new QrCodeElement(code, color ?? Color.Black));
    }

    /// <summary>Code 128 barcode across the full width (height 20 % of width, or <see cref="Height"/>).</summary>
    /// <param name="showText">Text centered below the bars (in the inherited style).</param>
    public void Code128(string text, Color? color = null, bool showText = false) =>
        Barcode(Barcodes.Code128.Encode(text), color, 0.2, showText);

    /// <summary>EAN-13 barcode (12 digits + computed check digit, or 13 with validation).</summary>
    public void Ean13(string digits, Color? color = null, bool showText = false) =>
        Barcode(Barcodes.Ean13.Encode(digits), color, 0.6, showText);

    private void Barcode(LinearBarcode code, Color? color, double aspect, bool showText) => SetContent(ctx =>
    {
        var bars = new LinearBarcodeElement(code, color ?? Color.Black, aspect);
        if (!showText)
            return bars;
        var text = new TextElement(code.Text, ctx.Style, TextAlignment.Center, ctx.Fonts);
        return new LabeledBarcodeElement(bars, text, aspect, ctx.Style.FontSize * 0.15);
    });

    /// <summary>
    /// Chart (column, bar, line, area, pie/donut or scatter), drawn as vector graphics in the inherited text style.
    /// Without a box height it takes the full width and width × aspect ratio in height (see
    /// <see cref="Charts.ChartBuilder.AspectRatio"/>); with <see cref="Height"/> or <see cref="MaxHeight"/> it fills that height.
    /// A chart is never split across pages.
    /// </summary>
    /// <exception cref="InvalidOperationException">The series cannot be combined (e.g. a pie with other series).</exception>
    public void Chart(Action<Charts.ChartBuilder> describe)
    {
        ArgumentNullException.ThrowIfNull(describe);
        var chart = new Charts.ChartBuilder();
        describe(chart);
        chart.Validate();
        SetContent(ctx => new Charts.ChartElement(chart, ctx.Style, ctx.Fonts, _size?.Height is not null || _size?.MaxHeight is not null));
    }

    /// <summary>
    /// Sparkline: a small chart without axes or labels, e.g. a trend in a table cell. It takes the full width;
    /// its height is <see cref="Height"/> when set, otherwise one line of the inherited text (1.2 × the font size).
    /// <see cref="double.NaN"/> values leave a gap.
    /// </summary>
    /// <example><c>cell.Sparkline(shop.MonthlySales, s => s.Column().Highlight(SparklinePoints.High));</c></example>
    public void Sparkline<TValue>(IEnumerable<TValue> values, Action<Charts.SparklineBuilder>? describe = null)
        where TValue : System.Numerics.INumberBase<TValue>
    {
        var spark = new Charts.SparklineBuilder(Charts.SparklineBuilder.ToValues(values));
        describe?.Invoke(spark);
        SetContent(ctx => new Charts.SparklineElement(spark, ctx.Style.FontSize * 1.2, _size?.Height is not null || _size?.MaxHeight is not null));
    }

    /// <summary>The rest of the page stays empty; content continues on the next one.</summary>
    public void PageBreak() => SetContent(_ => new PageBreakElement());

    /// <summary>Content described by a reusable component: <see cref="IComponent.Compose"/> is called once, now, with a new box that becomes the content of this one.</summary>
    public void Component(IComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        var inner = new Box();
        component.Compose(inner);
        SetContent(inner.Build);
    }

    /// <summary>Empty content (the box still draws its background/border and takes its specified size).</summary>
    public void Empty() => SetContent(_ => new EmptyElement());

    /// <summary>
    /// The content is another box, returned for further styling: a way to apply styling in a chosen order
    /// (<c>box.Border(1).Nested().Rotate(10).Text("…")</c>).
    /// </summary>
    public Box Nested()
    {
        var inner = new Box();
        SetContent(inner.Build);
        return inner;
    }

    /// <summary>Content described by a function (the same as <see cref="Nested"/>, for code that composes into a box).</summary>
    public void Element(Action<Box> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        compose(Nested());
    }

    /// <summary>
    /// Layers drawn over each other in the same space: a watermark over content, text over an image…
    /// The primary layer decides the size; the others get the same space.
    /// </summary>
    public void Layers(Action<LayersBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var layers = new LayersBuilder();
        compose(layers);
        SetContent(layers.Build);
    }

    /// <summary>
    /// Content with a part before and a part after it that repeat on every page the content spans (a heading, a
    /// "continued on the next page" line…).
    /// </summary>
    public void Decoration(Action<DecorationBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var decoration = new DecorationBuilder();
        compose(decoration);
        SetContent(decoration.Build);
    }

    /// <summary>Content flowing through several columns side by side, like a newspaper.</summary>
    public void MultiColumn(Action<MultiColumnBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var columns = new MultiColumnBuilder();
        compose(columns);
        SetContent(columns.Build);
    }

    /// <summary>Elements placed one after another like words in a paragraph, wrapping to new lines (tags, badges, thumbnails).</summary>
    public void Inlined(Action<InlinedBuilder> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var inlined = new InlinedBuilder();
        compose(inlined);
        SetContent(inlined.Build);
    }

    /// <summary>Content composed anew for every page by the component (see <see cref="IDynamicComponent{TState}"/>).</summary>
    public void Dynamic<TState>(IDynamicComponent<TState> component) where TState : struct
    {
        ArgumentNullException.ThrowIfNull(component);
        SetContent(ctx => new DynamicElement<TState>(component, ctx));
    }

    /// <summary>
    /// Content that is composed only when the layout reaches it and released as soon as it is drawn: a very long
    /// document made of many such parts needs memory for one part at a time.
    /// </summary>
    public void Lazy(Action<Box> compose) => Lazy(compose, cache: false);

    /// <summary>Like <see cref="Lazy(Action{Box})"/>, but the composed content is kept (for content that is drawn more than once, e.g. in a header).</summary>
    public void LazyWithCache(Action<Box> compose) => Lazy(compose, cache: true);

    private void Lazy(Action<Box> compose, bool cache)
    {
        ArgumentNullException.ThrowIfNull(compose);
        SetContent(ctx => new LazyElement(() =>
        {
            var box = new Box();
            compose(box);
            return box.Build(ctx);
        }, cache));
    }

    /// <summary>A gray area that stands for content that is not there yet, with an optional label; it fills the box.</summary>
    public void Placeholder(string? label = null) =>
        SetContent(ctx => new PlaceholderElement(label, ctx.Style, ctx.Fonts));

    /// <summary>Content is another box (nested; a box without styling adds nothing to the layout).</summary>
    internal void Nest(Box inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        SetContent(inner.Build);
    }

    private void SetContent(Func<BuildContext, Element> content)
    {
        if (_content is not null)
            throw new InvalidOperationException("The box already has content. Use Column or Row for multiple elements.");
        _content = content;
    }

    // ---- Conversion to layout ---------------------------------------------------------------------

    internal Element Build(BuildContext context) =>
        context.Memo is { Inspector: { } inspector } ? inspector.Wrap(BuildCore(context), this) : BuildCore(context);

    private Element BuildCore(BuildContext context)
    {
        StackGuard.Check();
        var size = _size;
        if (size is { Hidden: true })
            return new EmptyElement();
        if (_textStyle is { } modify)
            context = context with { Style = context.Apply(modify, context.Style) };

        Element element = _content switch
        {
            string text => new TextElement(text,
                _contentStyle is { } style ? context.Apply(style, context.Style) : context.Style,
                _contentAlignment == 0 ? null : (TextAlignment)(_contentAlignment - 1), context.Fonts),
            Func<BuildContext, Element> build => build(context),
            _ => new EmptyElement(),
        };

        if (_hAlign != 0 || _vAlign != 0)
            element = new AlignmentElement(element,
                _hAlign == 0 ? null : (HorizontalAlignment)(_hAlign - 1),
                _vAlign == 0 ? null : (VerticalAlignment)(_vAlign - 1));
        if (_link is { } uri)
            element = new HyperlinkElement(element, uri, (_flags & 2) != 0);

        // Padding, border, background and (when nothing sits between them) margin are one element.
        var edges = _edges;
        var padding = edges is not null && (edges.PT != 0 || edges.PR != 0 || edges.PB != 0 || edges.PL != 0);
        var border = edges is not null && (edges.BT != 0 || edges.BR != 0 || edges.BB != 0 || edges.BL != 0);
        var margin = edges is not null && (edges.MT != 0 || edges.MR != 0 || edges.MB != 0 || edges.ML != 0);
        var between = size is not null && size.Between;
        if (padding || border || _background is not null || (margin && !between) || edges is { IsFancy: true })
            element = new BoxElement(element, edges ?? BoxEdges.None, _background, padding, border, margin && !between);
        if (size is null)
            return element;
        if (between)
        {
            element = BuildBetween(element, size, context);
            if (margin)
                element = new PaddingElement(element, edges!.MT, edges.MR, edges.MB, edges.ML);
        }
        if (size.AspectRatio is { } ratio)
            element = new AspectRatioElement(element, ratio, size.AspectMode);
        if (size.Width is not null || size.MinWidth is not null || size.MaxWidth is not null || size.Height is not null || size.MinHeight is not null || size.MaxHeight is not null)
        {
            element = size.Height is not null
                ? new FixedHeightElement(element) { MinWidth = size.Width ?? size.MinWidth, MaxWidth = size.Width ?? size.MaxWidth, MinHeight = size.Height, MaxHeight = size.Height }
                : new ConstrainedElement(element)
                {
                    MinWidth = size.Width ?? size.MinWidth,
                    MaxWidth = size.Width ?? size.MaxWidth,
                    MinHeight = size.MinHeight,
                    MaxHeight = size.MaxHeight,
                };
        }
        if (size.Unconstrained)
            element = new UnconstrainedElement(element);
        if (size.ShrinkH || size.ShrinkV)
            element = new ShrinkElement(element, size.ShrinkH, size.ShrinkV);
        if (size.ExtendH || size.ExtendV)
            element = new ExtendElement(element, size.ExtendH, size.ExtendV);
        if (size.ScaleToFit)
            element = new ScaleToFitElement(element);
        if (size.FlipH || size.FlipV)
            element = new TransformElement(element, size.FlipH && size.FlipV ? TransformKind.FlipBoth : size.FlipH ? TransformKind.FlipHorizontal : TransformKind.FlipVertical);
        if (size.ScaleX != 1 || size.ScaleY != 1)
            element = new ScaleElement(element, size.ScaleX, size.ScaleY);
        switch (size.Turns)
        {
            case 1:
                element = new RotateLayoutElement(element, clockwise: true);
                break;
            case 2:
                element = new TransformElement(element, TransformKind.FlipBoth);
                break;
            case 3:
                element = new RotateLayoutElement(element, clockwise: false);
                break;
        }
        if (size.Rotate != 0)
            element = new TransformElement(element, TransformKind.Rotate, size.Rotate);
        if (size.OffsetX != 0 || size.OffsetY != 0)
            element = new TransformElement(element, TransformKind.Translate, size.OffsetX, size.OffsetY);
        if (size.Direction != 0)
            element = new DirectionElement(element, size.Direction == 2);
        if (size.ZIndex != 0)
            element = new ZIndexElement(element, size.ZIndex);
        if (size.StopPaging)
            element = new StopPagingElement(element);
        if (size.Occurrence != 0)
            element = new OccurrenceElement(element, skipFirst: size.Occurrence == 2);
        if (size.Repeat)
            element = new RepeatElement(element);
        if (size.ShowIf is { } condition)
            element = new ShowIfElement(element, condition);
        // Outermost, so that the name is in the path whichever layer of the box does not fit.
        if (size.DebugName is { } name)
            element = new NamedElement(element, name);
        return element;
    }

    /// <summary>The rarely used layers between the background/border and the margin, from the inside out.</summary>
    private static Element BuildBetween(Element element, BoxExtras size, BuildContext context)
    {
        if (size.Debug)
            element = new DebugAreaElement(element, size.DebugLabel, size.DebugColor, context.Style.WithSize(6), context.Fonts);
        if (size.CaptureId is { } id)
            element = new CapturePositionElement(element, id);
        if (size.Section is { } section)
            element = new SectionElement(element, section);
        if (size.Semantic is { } semantic)
            element = new SemanticElement(element, semantic);
        if (size.Bookmark is { } title)
            element = new BookmarkElement(element, title, size.BookmarkLevel);
        if (size.EnsureSpace is { } space)
            element = new EnsureSpaceElement(element, space);
        if (size.KeepTogether)
            element = new KeepTogetherElement(element);
        if (size.ShowEntire)
            element = new ShowEntireElement(element);
        return element;
    }

    private BoxEdges E => _edges ??= new BoxEdges();

    /// <summary>The rare appearance settings; the edges become <see cref="FancyBoxEdges"/> on first use.</summary>
    private BoxLook L
    {
        get
        {
            if (_edges is not FancyBoxEdges fancy)
                _edges = fancy = new FancyBoxEdges(_edges);
            return fancy.Look;
        }
    }

    private BoxExtras S => _size ??= new BoxExtras();

    /// <summary>Rarely used settings: size constraints, transformations, flow rules, names.</summary>
    private sealed class BoxExtras
    {
        public double? Width, MinWidth, MaxWidth, Height, MinHeight, MaxHeight, AspectRatio, EnsureSpace;
        public ImageScaling AspectMode;
        public string? Bookmark, Section, CaptureId, DebugName, DebugLabel;
        public int BookmarkLevel, ZIndex;

        /// <summary>Reading direction of the content: 0 = inherited, 1 = left to right, 2 = right to left.</summary>
        public byte Direction;
        public double OffsetX, OffsetY, Rotate, ScaleX = 1, ScaleY = 1;
        public sbyte Turns;
        public byte Occurrence;
        public Color DebugColor;
        public Func<PagePosition, bool>? ShowIf;
        public SemanticInfo? Semantic;
        public bool KeepTogether, ShowEntire, ExtendH, ExtendV, ShrinkH, ShrinkV, Unconstrained, ScaleToFit, FlipH, FlipV,
            Repeat, StopPaging, Hidden, Debug;

        /// <summary>Something is set that sits between the background/border and the margin (see <see cref="BuildBetween"/>).</summary>
        public bool Between;
    }
}

/// <summary>Layers of <see cref="Box.Layers"/>, drawn in the order they are added.</summary>
public sealed class LayersBuilder
{
    private readonly List<Box> _layers = [];
    private int _primary = -1;

    /// <summary>A layer that gets the space of the primary layer; added before the primary layer it is under it, after it over it.</summary>
    public Box Layer()
    {
        var box = new Box();
        _layers.Add(box);
        return box;
    }

    /// <summary>The layer that decides the size and the paging of the whole (exactly one).</summary>
    public Box PrimaryLayer()
    {
        if (_primary >= 0)
            throw new InvalidOperationException("Layers can have only one primary layer.");
        _primary = _layers.Count;
        return Layer();
    }

    internal Element Build(BuildContext context)
    {
        if (_primary < 0)
            throw new InvalidOperationException("Layers need a primary layer (PrimaryLayer()), which decides their size.");
        var layers = new Element[_layers.Count];
        for (var i = 0; i < layers.Length; i++)
            layers[i] = _layers[i].Build(context);
        return new LayersElement(layers, _primary);
    }
}

/// <summary>Parts of <see cref="Box.Decoration"/>.</summary>
public sealed class DecorationBuilder
{
    /// <summary>Repeated above the content on every page the content spans.</summary>
    public Box Before { get; } = new();

    /// <summary>The content (splits across pages).</summary>
    public Box Content { get; } = new();

    /// <summary>Repeated below the content on every page.</summary>
    public Box After { get; } = new();

    internal Element Build(BuildContext context) => new DecorationElement(
        Before.IsEmpty ? null : Before.Build(context), Content.Build(context), After.IsEmpty ? null : After.Build(context));
}

/// <summary>Settings and content of <see cref="Box.MultiColumn"/>.</summary>
public sealed class MultiColumnBuilder
{
    /// <summary>Number of columns (default 2).</summary>
    public int Columns { get; set => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Expected at least 1 column."); } = 2;

    /// <summary>Space between columns in pt.</summary>
    public double Spacing { get; set => field = Guard.Length(value); }

    /// <summary>On the last page the columns are made equally high instead of filling one after another.</summary>
    public bool BalanceHeight { get; set; }

    /// <summary>The content that flows through the columns.</summary>
    public Box Content { get; } = new();

    /// <summary>Drawn in the space between columns (e.g. a vertical line), repeated for every gap.</summary>
    public Box Spacer { get; } = new();

    internal Element Build(BuildContext context) =>
        new MultiColumnElement(Content.Build(context), Spacer.IsEmpty ? null : Spacer.Build(context), Columns, Spacing, BalanceHeight);
}

/// <summary>How the elements of a line of <see cref="Box.Inlined"/> are spread over the width.</summary>
public enum InlinedAlignment
{
    /// <summary>Elements start at the left edge.</summary>
    Left,
    /// <summary>Elements are centered; the free space is split between both edges.</summary>
    Center,
    /// <summary>Elements end at the right edge.</summary>
    Right,

    /// <summary>The first and last element touch the edges; the free space goes between elements.</summary>
    Justify,

    /// <summary>Equal free space around every element.</summary>
    SpaceAround,
}

/// <summary>Elements of <see cref="Box.Inlined"/> and how they are arranged.</summary>
public sealed class InlinedBuilder
{
    private readonly List<Box> _items = [];

    /// <summary>Space between elements of a line, in pt.</summary>
    public double HorizontalSpacing { get; set => field = Guard.Length(value); }

    /// <summary>Space between lines, in pt.</summary>
    public double VerticalSpacing { get; set => field = Guard.Length(value); }

    /// <summary>Sets <see cref="HorizontalSpacing"/> and <see cref="VerticalSpacing"/>.</summary>
    public double Spacing { set => HorizontalSpacing = VerticalSpacing = value; }

    /// <summary>How the elements of a line are spread over the width (default: left).</summary>
    public InlinedAlignment Alignment { get; set; }

    /// <summary>Where elements of different heights sit in their line (default: top).</summary>
    public VAlign LineAlignment { get; set; }

    /// <summary>Next element (it takes its natural size).</summary>
    public Box Item()
    {
        var box = new Box();
        _items.Add(box);
        return box;
    }

    internal Element Build(BuildContext context)
    {
        var items = new Element[_items.Count];
        for (var i = 0; i < items.Length; i++)
            items[i] = _items[i].Build(context);
        return new InlinedElement(items, HorizontalSpacing, VerticalSpacing, (InlineDistribution)(int)Alignment, (VerticalAlignment)(int)LineAlignment);
    }
}

/// <summary>Paragraph made of parts (spans) with their own styles.</summary>
public sealed class RichText
{
    private readonly record struct Part(TextItemKind Kind, string Text, Func<TextStyle, TextStyle>? Style)
    {
        public Func<int, string>? Format { get; init; }
        public string? Link { get; init; }
        public bool IsSectionLink { get; init; }
        public Box? Box { get; init; }
        public InlineAlignment Alignment { get; init; }
    }

    private readonly List<Part> _items = [];
    private Func<TextStyle, TextStyle>? _style;

    /// <summary>Set by the section page numbers below; the document then needs an extra layout pass (see <see cref="PdfDocument"/>).</summary>
    [ThreadStatic]
    internal static bool SectionPagesUsed;

    /// <summary>Line alignment (if unset: inherited from <see cref="Box.Align"/> or left).</summary>
    public TextAlignment? Alignment { get; set; }

    /// <summary>Modifies the style of all parts of this paragraph.</summary>
    public RichText Style(Func<TextStyle, TextStyle> modify)
    {
        _style = modify;
        return this;
    }

    /// <summary>Adds a part of text. <paramref name="style"/> modifies the style of the paragraph for this part only (null = the paragraph style).</summary>
    public RichText Span(string? text, Func<TextStyle, TextStyle>? style = null)
    {
        _items.Add(new Part(TextItemKind.Text, text ?? "", style));
        return this;
    }

    /// <summary>Text followed by a line break.</summary>
    public RichText Line(string? text = "", Func<TextStyle, TextStyle>? style = null)
    {
        return Span(text + "\n", style);
    }

    /// <summary>Text that opens a URI when clicked. Style it as you like (it is not underlined by itself).</summary>
    public RichText Hyperlink(string? text, string uri, Func<TextStyle, TextStyle>? style = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(uri);
        _items.Add(new Part(TextItemKind.Text, text ?? "", style) { Link = uri });
        return this;
    }

    /// <summary>Text that jumps to a <see cref="Box.Section"/> of this document when clicked.</summary>
    public RichText SectionLink(string? text, string sectionName, Func<TextStyle, TextStyle>? style = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(sectionName);
        _items.Add(new Part(TextItemKind.Text, text ?? "", style) { Link = sectionName, IsSectionLink = true });
        return this;
    }

    /// <summary>
    /// Any content placed in the line like a word (an icon, a small image, a badge). It takes its natural size, so give
    /// content that would otherwise fill the space (an image, a chart) a width or height.
    /// </summary>
    public RichText Element(Action<Box> compose, InlineAlignment alignment = InlineAlignment.AboveBaseline)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var box = new Box();
        compose(box);
        _items.Add(new Part(TextItemKind.Inline, "", null) { Box = box, Alignment = alignment });
        return this;
    }

    /// <summary>Current page number.</summary>
    /// <param name="format">Turns the number into text (e.g. Roman numerals); null = decimal digits.</param>
    public RichText PageNumber(Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null)
    {
        _items.Add(new Part(TextItemKind.PageNumber, "", style) { Format = format });
        return this;
    }

    /// <summary>Total number of pages in the document.</summary>
    public RichText TotalPages(Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null)
    {
        _items.Add(new Part(TextItemKind.TotalPages, "", style) { Format = format });
        return this;
    }

    /// <summary>The page a <see cref="Box.Section"/> starts on (e.g. in a table of contents).</summary>
    public RichText BeginPageNumberOfSection(string sectionName, Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null) =>
        Section(TextItemKind.SectionFirstPage, sectionName, style, format);

    /// <summary>The page a <see cref="Box.Section"/> ends on.</summary>
    public RichText EndPageNumberOfSection(string sectionName, Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null) =>
        Section(TextItemKind.SectionLastPage, sectionName, style, format);

    /// <summary>The number of the current page counted from the first page of the section.</summary>
    public RichText PageNumberWithinSection(string sectionName, Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null) =>
        Section(TextItemKind.PageInSection, sectionName, style, format);

    /// <summary>The number of pages the section spans.</summary>
    public RichText TotalPagesWithinSection(string sectionName, Func<TextStyle, TextStyle>? style = null, Func<int, string>? format = null) =>
        Section(TextItemKind.PagesInSection, sectionName, style, format);

    private RichText Section(TextItemKind kind, string name, Func<TextStyle, TextStyle>? style, Func<int, string>? format)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        SectionPagesUsed = true;
        _items.Add(new Part(kind, name, style) { Format = format });
        return this;
    }

    internal Element Build(BuildContext context)
    {
        var baseStyle = _style is null ? context.Style : context.Apply(_style, context.Style);
        if (_items.Count == 0)
            return new TextElement("", baseStyle, Alignment, context.Fonts);
        var items = new TextItem[_items.Count];
        for (var i = 0; i < items.Length; i++)
        {
            var part = _items[i];
            var style = part.Style is null ? baseStyle : context.Apply(part.Style, baseStyle);
            items[i] = part.Format is null && part.Link is null && part.Box is null
                ? new TextItem(part.Kind, part.Text, style)
                : new TextItem(part.Kind, part.Text, style)
                {
                    Format = part.Format,
                    Link = part.Link,
                    IsSectionLink = part.IsSectionLink,
                    Inline = part.Box is { } box ? new InlineElement(box.Build(context with { Style = style }), part.Alignment) : null,
                };
        }
        return TextElement.Create(items, Alignment, context.Fonts);
    }
}

/// <summary>Column: elements stacked vertically.</summary>
public sealed class ColumnBuilder
{
    private readonly List<Box> _items = [];

    /// <summary>Spacing between elements in pt.</summary>
    public double Spacing { get; set => field = Guard.Length(value); }

    /// <summary>New column element.</summary>
    public Box Item()
    {
        var box = new Box();
        _items.Add(box);
        return box;
    }

    internal Element Build(BuildContext context)
    {
        var items = _items;
        return new ColumnElement(ElementSource.Create(items.Count, i => items[i].Build(context)), Spacing);
    }
}

/// <summary>Row: elements side by side.</summary>
public sealed class RowBuilder
{
    private readonly List<(RowItemKind Kind, double Size, Box Box)> _items = [];

    /// <summary>Spacing between elements in pt.</summary>
    public double Spacing { get; set => field = Guard.Length(value); }

    /// <summary>Constant width in pt.</summary>
    public Box Constant(double width) => Add(RowItemKind.Constant, Guard.Length(width));

    /// <summary>Share of the remaining width proportional to the weight.</summary>
    public Box Relative(double weight = 1) => Add(RowItemKind.Relative, Guard.Positive(weight));

    /// <summary>Width of the content.</summary>
    public Box Auto() => Add(RowItemKind.Auto, 0);

    /// <summary>Width from a spec string: <c>"120"</c> (pt), <c>"*"</c> / <c>"2.5*"</c> (relative), <c>"auto"</c>.</summary>
    public Box Col(string spec)
    {
        var (relative, size, auto) = SizeSpec.Parse(spec);
        return auto ? Auto() : relative ? Relative(size) : Constant(size);
    }

    /// <inheritdoc cref="Constant"/>
    public Box Col(double width) => Constant(width);

    private Box Add(RowItemKind kind, double size)
    {
        var box = new Box();
        _items.Add((kind, size, box));
        return box;
    }

    internal Element Build(BuildContext context)
    {
        var children = new RowItem[_items.Count];
        for (var i = 0; i < children.Length; i++)
        {
            var (kind, size, box) = _items[i];
            children[i] = new RowItem(kind, size, box.Build(context));
        }
        return new RowElement(children, Spacing);
    }
}

/// <summary>Table: columns, header and footer (repeated on every page) and cells row by row.</summary>
public sealed class TableBuilder
{
    private readonly List<TableColumn> _columns = [];
    private readonly List<(Box Box, TableCellPlace Place)> _header = [];
    private readonly List<(Box Box, TableCellPlace Place)> _footer = [];
    private readonly List<(Box Box, TableCellPlace Place)> _cells = [];
    private bool _placed;

    /// <summary>Styling of cells created by <see cref="Header(string[])"/> (e.g. background, padding, bold).</summary>
    public Action<Box>? HeaderCellStyle { get; set; }

    /// <summary>Styling of cells created by <see cref="Footer(string[])"/>.</summary>
    public Action<Box>? FooterCellStyle { get; set; }

    /// <summary>Styling of cells created by <see cref="Row(string[])"/>.</summary>
    public Action<Box>? CellStyle { get; set; }

    /// <summary>
    /// When the table gets more height than its rows need, the cells of the last row are extended down to the bottom
    /// of that space (their backgrounds and borders reach the bottom).
    /// </summary>
    public bool ExtendLastCellsToBottom { get; set; }

    private int _splitRepeat = -1;
    private double _splitSpacing;

    /// <summary>
    /// Lets a table be wider than the page: the columns that do not fit continue in further tables below the first (on
    /// the following pages when there is no room), each starting with the first <paramref name="repeatedColumns"/>
    /// columns, usually the names of the rows. Header and footer cells go with their columns; a cell that spans columns
    /// of two parts is drawn in both. A relative column moves on when it would get less than 40 pt × its weight.
    /// </summary>
    /// <param name="repeatedColumns">How many columns every part starts with; 0 = none.</param>
    /// <param name="spacing">Space between two parts on the same page, in pt.</param>
    public TableBuilder SplitColumns(int repeatedColumns = 1, double spacing = 12)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(repeatedColumns);
        _splitSpacing = Guard.Length(spacing);
        _splitRepeat = repeatedColumns;
        return this;
    }

    /// <summary>Columns from spec strings: <c>"24"</c> (pt) or <c>"*"</c> / <c>"2.2*"</c> (relative).</summary>
    public TableBuilder Columns(params string[] specs)
    {
        foreach (var spec in specs)
        {
            var (relative, size, auto) = SizeSpec.Parse(spec);
            if (auto)
                throw new ArgumentException("A table column cannot be 'auto'.", nameof(specs));
            _columns.Add(relative ? TableColumn.Relative(size) : TableColumn.Constant(size));
        }
        return this;
    }

    /// <summary>Adds a column of a fixed width in pt.</summary>
    public TableBuilder ConstantColumn(double width)
    {
        _columns.Add(TableColumn.Constant(Guard.Length(width)));
        return this;
    }

    /// <summary>Adds a column that shares the width left over by the constant columns with the other relative columns, in proportion to <paramref name="weight"/> (must be greater than 0).</summary>
    public TableBuilder RelativeColumn(double weight = 1)
    {
        _columns.Add(TableColumn.Relative(Guard.Positive(weight)));
        return this;
    }

    /// <summary>Header cell (the header is drawn at the top of the table on every page).</summary>
    public Box HeaderCell(int columnSpan = 1, int rowSpan = 1) => Add(_header, columnSpan, rowSpan);

    /// <summary>Header made of texts, one per column (styling from <see cref="HeaderCellStyle"/>).</summary>
    public TableBuilder Header(params string?[] titles)
    {
        foreach (var title in titles)
        {
            var cell = HeaderCell();
            HeaderCellStyle?.Invoke(cell);
            cell.Text(title);
        }
        return this;
    }

    /// <summary>Footer cell (the footer is drawn at the bottom of the table on every page).</summary>
    public Box FooterCell(int columnSpan = 1, int rowSpan = 1) => Add(_footer, columnSpan, rowSpan);

    /// <summary>Footer made of texts, one per column (styling from <see cref="FooterCellStyle"/>).</summary>
    public TableBuilder Footer(params string?[] texts)
    {
        foreach (var text in texts)
        {
            var cell = FooterCell();
            FooterCellStyle?.Invoke(cell);
            cell.Text(text);
        }
        return this;
    }

    /// <summary>
    /// Next cell: placed row by row, left to right, in the first free place (places taken by cells that span rows are
    /// skipped). A cell spanning rows that does not fit on the page continues on the next one.
    /// </summary>
    public Box Cell(int columnSpan = 1, int rowSpan = 1) => Add(_cells, columnSpan, rowSpan);

    /// <summary>
    /// Cell at an exact place (row and column are 1-based), whatever the order of the calls. Cells placed this way may
    /// overlap other cells; the ones added later are drawn over the earlier ones.
    /// </summary>
    public Box CellAt(int row, int column, int columnSpan = 1, int rowSpan = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(row, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(column, 1);
        if (_columns.Count > 0 && column > _columns.Count)
            throw new ArgumentOutOfRangeException(nameof(column), column, $"The table has {_columns.Count} columns.");
        return Add(_cells, columnSpan, rowSpan, row, column);
    }

    /// <summary>Row made of texts (styling from <see cref="CellStyle"/>); null is an empty cell.</summary>
    public TableBuilder Row(params string?[] texts)
    {
        foreach (var text in texts)
        {
            var cell = Cell();
            CellStyle?.Invoke(cell);
            cell.Text(text);
        }
        return this;
    }

    private Box Add(List<(Box Box, TableCellPlace Place)> cells, int columnSpan, int rowSpan, int row = 0, int column = 0)
    {
        CheckSpan(columnSpan);
        if (rowSpan < 1)
            throw new ArgumentOutOfRangeException(nameof(rowSpan), rowSpan, "rowspan must be at least 1.");
        var place = new TableCellPlace(columnSpan, rowSpan, row, column);
        if (ReferenceEquals(cells, _cells) && !place.IsSimple)
            _placed = true;
        var box = new Box();
        cells.Add((box, place));
        return box;
    }

    internal Element Build(BuildContext context)
    {
        if (_columns.Count == 0)
            throw new InvalidOperationException("The table has no columns (Columns / ConstantColumn / RelativeColumn).");
        foreach (var (_, place) in _header.Concat(_cells).Concat(_footer))
            CheckSpan(place.ColumnSpan);
        if (_splitRepeat >= 0)
            return BuildSplit(context);
        var cells = _cells;
        var spans = new int[cells.Count];
        TableCellPlace[]? places = _placed ? new TableCellPlace[cells.Count] : null;
        for (var i = 0; i < spans.Length; i++)
        {
            spans[i] = cells[i].Place.ColumnSpan;
            if (places is not null)
                places[i] = cells[i].Place;
        }
        return new TableElement(_columns, BuildCells(_header, context),
            spans, ElementSource.Create(cells.Count, i => cells[i].Box.Build(context)), places,
            _footer.Count == 0 ? null : BuildCells(_footer, context))
        {
            ExtendLastCells = ExtendLastCellsToBottom,
        };
    }

    private SplitTableElement BuildSplit(BuildContext context)
    {
        if (_splitRepeat >= _columns.Count)
            throw new InvalidOperationException($"SplitColumns repeats {_splitRepeat} columns, but the table has {_columns.Count}: at least one more is needed.");
        var repeat = _splitRepeat;
        var extend = ExtendLastCellsToBottom;
        TableColumn[] columns = [.. _columns];
        var header = Located(_header);
        var footer = Located(_footer);
        var body = Located(_cells);
        return new SplitTableElement(columns, repeat, _splitSpacing, (from, to) =>
        {
            var (cells, places) = SplitTableElement.Select(body, repeat, from, to);
            return new TableElement([.. columns.AsSpan(0, repeat), .. columns.AsSpan(from, to - from)], Fixed(_header, header), places,
                ElementSource.Create(cells.Count, i => _cells[cells[i]].Box.Build(context)), Fixed(_footer, footer))
            {
                ExtendLastCells = extend,
            };

            (Element, CellPosition)[] Fixed(List<(Box Box, TableCellPlace Place)> all, CellPosition[] located)
            {
                var (selected, at) = SplitTableElement.Select(located, repeat, from, to);
                return [.. selected.Select((cell, i) => (all[cell].Box.Build(context), at[i]))];
            }
        });

        CellPosition[] Located(List<(Box Box, TableCellPlace Place)> all) => TableElement.Locate([.. all.Select(c => c.Place)], columns.Length);
    }

    /// <summary>colspan from 1 to the number of columns (checked immediately if columns are already defined, otherwise in Build).</summary>
    private void CheckSpan(int columnSpan)
    {
        if (columnSpan < 1)
            throw new ArgumentOutOfRangeException(nameof(columnSpan), columnSpan, "colspan must be at least 1.");
        if (_columns.Count > 0 && columnSpan > _columns.Count)
            throw new ArgumentOutOfRangeException(nameof(columnSpan), columnSpan, $"colspan {columnSpan} is greater than the number of table columns ({_columns.Count}).");
    }

    private static TableCell[] BuildCells(List<(Box Box, TableCellPlace Place)> cells, BuildContext context)
    {
        var built = new TableCell[cells.Count];
        for (var i = 0; i < built.Length; i++)
        {
            var place = cells[i].Place;
            built[i] = new TableCell(cells[i].Box.Build(context), place.ColumnSpan, place.RowSpan, place.Row, place.Column);
        }
        return built;
    }
}

internal static class SizeSpec
{
    public static (bool Relative, double Size, bool Auto) Parse(string spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var s = spec.Trim();
        if (s.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return (false, 0, true);
        if (s.EndsWith('*'))
        {
            var weight = s.Length == 1 ? 1 : Number(s[..^1], spec);
            return weight > 0 ? (true, weight, false) : throw new FormatException($"Relative width '{spec}' must be greater than 0.");
        }
        return (false, Number(s, spec), false);

        static double Number(string text, string spec) =>
            double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0
                ? v
                : throw new FormatException($"Invalid width '{spec}' (expected e.g. \"120\", \"*\", \"2.5*\", \"auto\").");
    }
}
