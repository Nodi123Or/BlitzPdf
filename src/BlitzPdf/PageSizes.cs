namespace BlitzPdf;

/// <summary>Page size in PDF points (1 pt = 1/72 inch).</summary>
public readonly record struct PageSize(double Width, double Height)
{
    public double Width { get; init; } = Guard.Positive(Width);

    public double Height { get; init; } = Guard.Positive(Height);

    private const double PointsPerMillimeter = 72.0 / 25.4;

    public static PageSize FromMillimeters(double width, double height) =>
        new(width * PointsPerMillimeter, height * PointsPerMillimeter);

    public PageSize Landscape() => Width >= Height ? this : new PageSize(Height, Width);

    public PageSize Portrait() => Width <= Height ? this : new PageSize(Height, Width);

    public static readonly PageSize A3 = FromMillimeters(297, 420);
    public static readonly PageSize A4 = FromMillimeters(210, 297);
    public static readonly PageSize A5 = FromMillimeters(148, 210);
    public static readonly PageSize A6 = FromMillimeters(105, 148);
    public static readonly PageSize Letter = new(612, 792);
    public static readonly PageSize Legal = new(612, 1008);
}
