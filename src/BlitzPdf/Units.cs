namespace BlitzPdf;

/// <summary>
/// Lengths in other units as PDF points (every length in the API is in pt, 1 pt = 1/72 inch):
/// <c>box.Width(40.Mm()).Padding(0.5.Cm())</c>.
/// </summary>
public static class Units
{
    private const double PointsPerMillimeter = 72.0 / 25.4;

    /// <summary>Millimeters to points.</summary>
    public static double Mm(this double value) => value * PointsPerMillimeter;

    /// <inheritdoc cref="Mm(double)"/>
    public static double Mm(this int value) => value * PointsPerMillimeter;

    /// <summary>Centimeters to points.</summary>
    public static double Cm(this double value) => value * PointsPerMillimeter * 10;

    /// <inheritdoc cref="Cm(double)"/>
    public static double Cm(this int value) => value * PointsPerMillimeter * 10;

    /// <summary>Inches to points.</summary>
    public static double Inch(this double value) => value * 72;

    /// <inheritdoc cref="Inch(double)"/>
    public static double Inch(this int value) => value * 72.0;

    /// <summary>Feet to points.</summary>
    public static double Feet(this double value) => value * 864;

    /// <inheritdoc cref="Feet(double)"/>
    public static double Feet(this int value) => value * 864.0;

    /// <summary>Thousandths of an inch to points.</summary>
    public static double Mil(this double value) => value * 0.072;

    /// <inheritdoc cref="Mil(double)"/>
    public static double Mil(this int value) => value * 0.072;
}
