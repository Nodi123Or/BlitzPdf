using BlitzPdf.Layout;

namespace BlitzPdf;

/// <summary>Where an element placed in a line of text sits relative to the text (<see cref="RichText.Element"/>).</summary>
public enum InlineAlignment
{
    /// <summary>The bottom of the element on the baseline (default).</summary>
    AboveBaseline,

    /// <summary>The bottom of the element at the bottom of the text (the descenders).</summary>
    Bottom,

    /// <summary>The middle of the element at the middle of the text.</summary>
    Middle,

    /// <summary>The top of the element at the top of the text (the ascenders).</summary>
    Top,
}

/// <summary>Where a border is drawn relative to the edge of its box.</summary>
public enum BorderAlignment
{
    /// <summary>Centered on the edge (default): half inside, half outside.</summary>
    Middle,

    /// <summary>Entirely inside the box.</summary>
    Inside,

    /// <summary>Entirely outside the box.</summary>
    Outside,
}

/// <summary>Shadow behind a box (<see cref="Box.Shadow(BoxShadow)"/>). Lengths are in pt.</summary>
public sealed record BoxShadow
{
    /// <summary>Shift to the right.</summary>
    public double OffsetX { get; init; }

    /// <summary>Shift down.</summary>
    public double OffsetY { get; init; } = 2;

    /// <summary>How far the edge of the shadow fades out (0 = a sharp edge).</summary>
    public double Blur { get; init => field = Guard.Length(value); } = 6;

    /// <summary>How much larger than the box the shadow is.</summary>
    public double Spread { get; init; }

    /// <summary>Color of the shadow at its darkest, usually partly transparent.</summary>
    public Color Color { get; init; } = Color.Black.WithAlpha(0.25);
}

/// <summary>Where recorded content was drawn (<see cref="Box.CapturePosition"/>): page (1-based) and area in pt from the top-left corner of the page.</summary>
public readonly record struct ContentPosition(int PageNumber, double X, double Y, double Width, double Height);

/// <summary>
/// The page content is being placed on (<see cref="Box.ShowIf(Func{PagePosition, bool})"/>).
/// <see cref="TotalPages"/> is 0 in page content, where the page count is not known yet; in headers and footers it is known.
/// </summary>
/// <param name="PageNumber">Printed page number (restarts with <see cref="Page.RestartPageNumbers"/>).</param>
/// <param name="TotalPages">Pages numbered together with this one, or 0 when not known yet.</param>
/// <param name="DocumentPage">Number of the page in the whole document (1-based, never restarts).</param>
public readonly record struct PagePosition(int PageNumber, int TotalPages, int DocumentPage);

/// <summary>Size in pt of the space an image is asked for (<see cref="Box.Image(Func{ImageSize, Images.Image?})"/>).</summary>
public readonly record struct ImageSize(double Width, double Height);

/// <summary>
/// Content composed anew for every page, by code that sees the page number and the space that is left
/// (<see cref="Box.Dynamic{TState}"/>): e.g. a table that prints a subtotal at the bottom of every page.
/// <see cref="State"/> is everything the component remembers between pages (e.g. the index of the next row); it must
/// be a value, because the layout tries a page before it draws it and then returns to the state before the trial.
/// </summary>
public interface IDynamicComponent<TState> where TState : struct
{
    /// <summary>State between pages. The layout reads and restores it; the component changes it in <see cref="Compose"/>.</summary>
    TState State { get; set; }

    /// <summary>
    /// Composes the content of the current page. Called more than once per page (measuring, then drawing), each time
    /// with <see cref="State"/> as it was when the page started, so it must return the same content for the same state.
    /// </summary>
    DynamicContent Compose(DynamicContext context);
}

/// <summary>What a dynamic component shows on the current page.</summary>
public sealed class DynamicContent
{
    /// <summary>Content of this page (null = nothing on this page).</summary>
    public DynamicBlock? Content { get; init; }

    /// <summary>The component has more to show: it is asked again on the next page.</summary>
    public bool HasMoreContent { get; init; }
}

/// <summary>Content made by <see cref="DynamicContext.CreateElement"/>, with the size it takes.</summary>
public sealed class DynamicBlock
{
    internal DynamicBlock(Element element, double width, double height) => (Element, Width, Height) = (element, width, height);

    internal Element Element { get; }

    /// <summary>Width the content takes, in pt.</summary>
    public double Width { get; }

    /// <summary>Height the content takes, in pt (may be more than <see cref="DynamicContext.AvailableHeight"/>: then it does not fit).</summary>
    public double Height { get; }
}

/// <summary>The page and space a dynamic component composes for.</summary>
public sealed class DynamicContext
{
    private readonly PageContext _page;
    private readonly BuildContext _build;

    internal DynamicContext(PageContext page, BuildContext build, double width, double height) =>
        (_page, _build, AvailableWidth, AvailableHeight) = (page, build, width, height);

    /// <summary>Printed page number.</summary>
    public int PageNumber => _page.PageNumber;

    /// <summary>Total page count, or 0 when it is not known yet (in page content).</summary>
    public int TotalPages => _page.TotalPages;

    /// <summary>Width of the space, in pt.</summary>
    public double AvailableWidth { get; }

    /// <summary>Height of the space that is left on this page, in pt.</summary>
    public double AvailableHeight { get; }

    /// <summary>
    /// Makes content and measures it at <see cref="AvailableWidth"/> and unlimited height, so the component can decide
    /// how much of its data fits on this page.
    /// </summary>
    public DynamicBlock CreateElement(Action<Box> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var box = new Box();
        compose(box);
        var element = box.Build(_build);
        var plan = element.Measure(_page, AvailableWidth, double.PositiveInfinity);
        if (plan.Kind != PlanKind.Full)
            throw new LayoutException("Content of a dynamic component cannot be measured (it does not fit in the available width).");
        return new DynamicBlock(element, plan.Width, plan.Height);
    }
}

/// <summary>
/// Ready-made formats for page numbers: <c>text.PageNumber(format: PageNumberFormat.RomanLower)</c>.
/// </summary>
public static class PageNumberFormat
{
    /// <summary>I, II, III, IV… (numbers below 1 or above 3999 are written in digits).</summary>
    public static string Roman(int number)
    {
        if (number is < 1 or > 3999)
            return number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ReadOnlySpan<int> values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
        string[] symbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < values.Length; i++)
        {
            while (number >= values[i])
            {
                sb.Append(symbols[i]);
                number -= values[i];
            }
        }
        return sb.ToString();
    }

    /// <summary>i, ii, iii, iv…</summary>
    public static string RomanLower(int number) => Roman(number).ToLowerInvariant();

    /// <summary>A, B, … Z, AA, AB…</summary>
    public static string Letters(int number)
    {
        if (number < 1)
            return number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var sb = new System.Text.StringBuilder();
        for (; number > 0; number = (number - 1) / 26)
            sb.Insert(0, (char)('A' + (number - 1) % 26));
        return sb.ToString();
    }

    /// <summary>a, b, … z, aa, ab…</summary>
    public static string LettersLower(int number) => Letters(number).ToLowerInvariant();

    /// <summary>Digits padded with zeros to the given length: 007.</summary>
    public static Func<int, string> Padded(int digits)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(digits, 1);
        return number => number.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(digits, '0');
    }
}
