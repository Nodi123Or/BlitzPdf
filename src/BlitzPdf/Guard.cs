using System.Runtime.CompilerServices;

namespace BlitzPdf;

/// <summary>
/// Validation of public API numbers: NaN, infinity or a negative length would silently produce an invalid PDF
/// (e.g. <c>NaN</c> in a content stream) or a meaningless layout, so they are rejected immediately, at the call site.
/// </summary>
internal static class Guard
{
    /// <summary>Finite number ≥ 0 (margins, padding, border, dimensions, spacing).</summary>
    public static double Length(double value, [CallerArgumentExpression(nameof(value))] string? name = null) =>
        double.IsFinite(value) && value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(name, value, "Expected a finite number ≥ 0.");

    /// <summary>Finite number &gt; 0 (font size, page size, relative weight).</summary>
    public static double Positive(double value, [CallerArgumentExpression(nameof(value))] string? name = null) =>
        double.IsFinite(value) && value > 0
            ? value
            : throw new ArgumentOutOfRangeException(name, value, "Expected a finite number > 0.");

    /// <summary>Any finite number (e.g. letter spacing may be negative).</summary>
    public static double Finite(double value, [CallerArgumentExpression(nameof(value))] string? name = null) =>
        double.IsFinite(value)
            ? value
            : throw new ArgumentOutOfRangeException(name, value, "Expected a finite number.");
}
