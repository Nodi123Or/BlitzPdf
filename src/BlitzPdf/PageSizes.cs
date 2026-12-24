namespace BlitzPdf;

/// <summary>Page size in PDF points (1 pt = 1/72 inch).</summary>
public readonly record struct PageSize(double Width, double Height)
{
    /// <summary>Width in pt; must be finite and greater than 0.</summary>
    public double Width { get; init; } = Guard.Positive(Width);

    /// <summary>Height in pt; must be finite and greater than 0.</summary>
    public double Height { get; init; } = Guard.Positive(Height);

    private const double PointsPerMillimeter = 72.0 / 25.4;

    /// <summary>Size given in millimeters (1 mm = 72/25.4 pt).</summary>
    public static PageSize FromMillimeters(double width, double height) =>
        new(width * PointsPerMillimeter, height * PointsPerMillimeter);

    /// <summary>The same size turned so that the width is the longer side; unchanged when it already is.</summary>
    public PageSize Landscape() => Width >= Height ? this : new PageSize(Height, Width);

    /// <summary>The same size turned so that the height is the longer side; unchanged when it already is.</summary>
    public PageSize Portrait() => Width <= Height ? this : new PageSize(Height, Width);

    /// <summary>The largest page dimension PDF readers support (200 inches).</summary>
    public const double MaxDimension = 14400;

    /// <summary>841 × 1189 mm (2383.94 × 3370.39 pt).</summary>
    public static readonly PageSize A0 = FromMillimeters(841, 1189);
    /// <summary>594 × 841 mm (1683.78 × 2383.94 pt).</summary>
    public static readonly PageSize A1 = FromMillimeters(594, 841);
    /// <summary>420 × 594 mm (1190.55 × 1683.78 pt).</summary>
    public static readonly PageSize A2 = FromMillimeters(420, 594);
    /// <summary>297 × 420 mm (841.89 × 1190.55 pt).</summary>
    public static readonly PageSize A3 = FromMillimeters(297, 420);
    /// <summary>210 × 297 mm (595.28 × 841.89 pt).</summary>
    public static readonly PageSize A4 = FromMillimeters(210, 297);
    /// <summary>148 × 210 mm (419.53 × 595.28 pt).</summary>
    public static readonly PageSize A5 = FromMillimeters(148, 210);
    /// <summary>105 × 148 mm (297.64 × 419.53 pt).</summary>
    public static readonly PageSize A6 = FromMillimeters(105, 148);
    /// <summary>74 × 105 mm (209.76 × 297.64 pt).</summary>
    public static readonly PageSize A7 = FromMillimeters(74, 105);
    /// <summary>52 × 74 mm (147.4 × 209.76 pt).</summary>
    public static readonly PageSize A8 = FromMillimeters(52, 74);
    /// <summary>37 × 52 mm (104.88 × 147.4 pt).</summary>
    public static readonly PageSize A9 = FromMillimeters(37, 52);
    /// <summary>26 × 37 mm (73.7 × 104.88 pt).</summary>
    public static readonly PageSize A10 = FromMillimeters(26, 37);

    /// <summary>1000 × 1414 mm (2834.65 × 4008.19 pt).</summary>
    public static readonly PageSize B0 = FromMillimeters(1000, 1414);
    /// <summary>707 × 1000 mm (2004.09 × 2834.65 pt).</summary>
    public static readonly PageSize B1 = FromMillimeters(707, 1000);
    /// <summary>500 × 707 mm (1417.32 × 2004.09 pt).</summary>
    public static readonly PageSize B2 = FromMillimeters(500, 707);
    /// <summary>353 × 500 mm (1000.63 × 1417.32 pt).</summary>
    public static readonly PageSize B3 = FromMillimeters(353, 500);
    /// <summary>250 × 353 mm (708.66 × 1000.63 pt).</summary>
    public static readonly PageSize B4 = FromMillimeters(250, 353);
    /// <summary>176 × 250 mm (498.9 × 708.66 pt).</summary>
    public static readonly PageSize B5 = FromMillimeters(176, 250);
    /// <summary>125 × 176 mm (354.33 × 498.9 pt).</summary>
    public static readonly PageSize B6 = FromMillimeters(125, 176);
    /// <summary>88 × 125 mm (249.45 × 354.33 pt).</summary>
    public static readonly PageSize B7 = FromMillimeters(88, 125);
    /// <summary>62 × 88 mm (175.75 × 249.45 pt).</summary>
    public static readonly PageSize B8 = FromMillimeters(62, 88);
    /// <summary>44 × 62 mm (124.72 × 175.75 pt).</summary>
    public static readonly PageSize B9 = FromMillimeters(44, 62);
    /// <summary>31 × 44 mm (87.87 × 124.72 pt).</summary>
    public static readonly PageSize B10 = FromMillimeters(31, 44);

    /// <summary>917 × 1297 mm (2599.37 × 3676.54 pt).</summary>
    public static readonly PageSize C0 = FromMillimeters(917, 1297);
    /// <summary>648 × 917 mm (1836.85 × 2599.37 pt).</summary>
    public static readonly PageSize C1 = FromMillimeters(648, 917);
    /// <summary>458 × 648 mm (1298.27 × 1836.85 pt).</summary>
    public static readonly PageSize C2 = FromMillimeters(458, 648);
    /// <summary>324 × 458 mm (918.43 × 1298.27 pt).</summary>
    public static readonly PageSize C3 = FromMillimeters(324, 458);
    /// <summary>229 × 324 mm (649.13 × 918.43 pt).</summary>
    public static readonly PageSize C4 = FromMillimeters(229, 324);
    /// <summary>162 × 229 mm (459.21 × 649.13 pt).</summary>
    public static readonly PageSize C5 = FromMillimeters(162, 229);
    /// <summary>114 × 162 mm (323.15 × 459.21 pt).</summary>
    public static readonly PageSize C6 = FromMillimeters(114, 162);
    /// <summary>81 × 114 mm (229.61 × 323.15 pt).</summary>
    public static readonly PageSize C7 = FromMillimeters(81, 114);
    /// <summary>57 × 81 mm (161.57 × 229.61 pt).</summary>
    public static readonly PageSize C8 = FromMillimeters(57, 81);
    /// <summary>40 × 57 mm (113.39 × 161.57 pt).</summary>
    public static readonly PageSize C9 = FromMillimeters(40, 57);
    /// <summary>28 × 40 mm (79.37 × 113.39 pt).</summary>
    public static readonly PageSize C10 = FromMillimeters(28, 40);

    /// <summary>8.5 × 11 in (612 × 792 pt).</summary>
    public static readonly PageSize Letter = new(612, 792);
    /// <summary>8.5 × 14 in (612 × 1008 pt).</summary>
    public static readonly PageSize Legal = new(612, 1008);
    /// <summary>11 × 17 in (792 × 1224 pt).</summary>
    public static readonly PageSize Tabloid = new(792, 1224);
    /// <summary>17 × 11 in (1224 × 792 pt).</summary>
    public static readonly PageSize Ledger = new(1224, 792);
    /// <summary>7.25 × 10.5 in (522 × 756 pt).</summary>
    public static readonly PageSize Executive = new(522, 756);
    /// <summary>5.5 × 8.5 in (396 × 612 pt).</summary>
    public static readonly PageSize Statement = new(396, 612);
    /// <summary>8.5 × 13 in (612 × 936 pt).</summary>
    public static readonly PageSize Folio = new(612, 936);
    /// <summary>100 × 148 mm (283.46 × 419.53 pt).</summary>
    public static readonly PageSize Postcard = FromMillimeters(100, 148);
    /// <summary>9 × 12 in (648 × 864 pt).</summary>
    public static readonly PageSize ArchA = new(648, 864);
    /// <summary>12 × 18 in (864 × 1296 pt).</summary>
    public static readonly PageSize ArchB = new(864, 1296);
    /// <summary>18 × 24 in (1296 × 1728 pt).</summary>
    public static readonly PageSize ArchC = new(1296, 1728);
    /// <summary>24 × 36 in (1728 × 2592 pt).</summary>
    public static readonly PageSize ArchD = new(1728, 2592);
    /// <summary>36 × 48 in (2592 × 3456 pt).</summary>
    public static readonly PageSize ArchE = new(2592, 3456);
    /// <summary>110 × 220 mm (311.81 × 623.62 pt).</summary>
    public static readonly PageSize EnvelopeDL = FromMillimeters(110, 220);
    /// <summary>162 × 229 mm (459.21 × 649.13 pt).</summary>
    public static readonly PageSize EnvelopeC5 = FromMillimeters(162, 229);
    /// <summary>4.12 × 9.5 in (297 × 684 pt).</summary>
    public static readonly PageSize Envelope10 = new(297, 684);

    /// <summary>Size given in inches (1 inch = 72 pt).</summary>
    public static PageSize FromInches(double width, double height) => new(width * 72, height * 72);

    /// <summary>Size given in centimeters (1 cm = 720/25.4 pt).</summary>
    public static PageSize FromCentimeters(double width, double height) => FromMillimeters(width * 10, height * 10);
}
