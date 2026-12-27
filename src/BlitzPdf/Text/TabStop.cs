namespace BlitzPdf.Text;

/// <summary>How the text after a tab is placed at its <see cref="TabStop"/>.</summary>
public enum TabAlignment
{
    /// <summary>The text starts at the stop.</summary>
    Left,

    /// <summary>The text is centered on the stop.</summary>
    Center,

    /// <summary>The text ends at the stop, for example the page number in a table of contents.</summary>
    Right,
}

/// <summary>
/// A place that a tab character (<c>\t</c>) moves to; set with <see cref="TextStyle.WithTabStops"/>. Every tab goes to the
/// next stop after the text before it. Behind the last stop, a tab is a space.
/// </summary>
/// <param name="Position">Distance in pt from the left edge of the text.</param>
/// <param name="Alignment">How the text after the tab is placed.</param>
/// <param name="Leader">Characters that fill the gap, for example <c>"."</c> or <c>" ."</c>; null = empty.</param>
public sealed record TabStop(double Position, TabAlignment Alignment = TabAlignment.Left, string? Leader = null)
{
    /// <summary>Distance in pt from the left edge of the text; positive infinity = the right edge.</summary>
    public double Position { get; init; } = Position > 0 ? Position : throw new ArgumentOutOfRangeException(nameof(Position), Position, "Expected a position greater than 0.");

    /// <summary>The right edge of the text: what follows the tab ends there.</summary>
    /// <param name="leader">Characters that fill the gap, for example <c>"."</c>.</param>
    public static TabStop AtEnd(string? leader = null) => new(double.PositiveInfinity, TabAlignment.Right, leader);
}

/// <summary>A sharp copy of the text behind it; set with <see cref="TextStyle.WithShadow(double, double, Color)"/>.</summary>
/// <param name="OffsetX">Distance to the right in pt (negative = left).</param>
/// <param name="OffsetY">Distance down in pt (negative = up).</param>
/// <param name="Color">Color of the shadow; it may be transparent.</param>
public sealed record TextShadow(double OffsetX, double OffsetY, Color Color)
{
    /// <summary>Distance to the right in pt (negative = left).</summary>
    public double OffsetX { get; init; } = Guard.Finite(OffsetX);

    /// <summary>Distance down in pt (negative = up).</summary>
    public double OffsetY { get; init; } = Guard.Finite(OffsetY);
}
