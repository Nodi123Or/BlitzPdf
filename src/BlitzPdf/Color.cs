using System.Globalization;

namespace BlitzPdf;

/// <summary>
/// RGB color (8 bits per channel) with an optional opacity. A color is opaque unless made transparent with
/// <see cref="WithAlpha(byte)"/>, <see cref="FromArgb(byte, byte, byte, byte)"/> or an 8-digit hex notation.
/// </summary>
public readonly record struct Color(byte R, byte G, byte B)
{
    // Stored inverted, so that default(Color) and new Color(r, g, b) are opaque.
    private readonly byte _transparency;

    private Color(byte r, byte g, byte b, byte alpha) : this(r, g, b) => _transparency = (byte)(255 - alpha);

    /// <summary>Opaque black, <c>#000000</c>; also <c>default(Color)</c>.</summary>
    public static readonly Color Black = new(0, 0, 0);
    /// <summary>Opaque white, <c>#FFFFFF</c>.</summary>
    public static readonly Color White = new(255, 255, 255);

    /// <summary>Fully transparent (paints nothing).</summary>
    public static readonly Color Transparent = new(0, 0, 0, 0);

    /// <summary>Opacity: 255 = opaque (default), 0 = fully transparent.</summary>
    public byte A => (byte)(255 - _transparency);

    /// <summary>Whether the color is fully opaque.</summary>
    public bool IsOpaque => _transparency == 0;

    /// <summary>The same color with the given opacity (0–255).</summary>
    public Color WithAlpha(byte alpha) => new(R, G, B, alpha);

    /// <summary>The same color with the given opacity as a fraction (0 = transparent, 1 = opaque).</summary>
    public Color WithAlpha(double opacity) =>
        double.IsFinite(opacity) && opacity is >= 0 and <= 1
            ? new Color(R, G, B, (byte)Math.Round(opacity * 255))
            : throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "Expected an opacity from 0 to 1.");

    /// <summary>Opaque color from its red, green and blue components (0–255).</summary>
    public static Color FromRgb(byte red, byte green, byte blue) => new(red, green, blue);

    /// <summary>Color from its opacity (255 = opaque, 0 = fully transparent) and red, green and blue components.</summary>
    public static Color FromArgb(byte alpha, byte red, byte green, byte blue) => new(red, green, blue, alpha);

    /// <summary>From a number <c>0xAARRGGBB</c> (as in QuestPDF); <c>0xRRGGBB</c> without alpha is NOT accepted here, use <see cref="FromRgb(uint)"/>.</summary>
    public static Color FromArgb(uint argb) => new((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb, (byte)(argb >> 24));

    /// <summary>From a number <c>0xRRGGBB</c> (opaque).</summary>
    public static Color FromRgb(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>
    /// From <c>#RRGGBB</c>, <c>RRGGBB</c> or short <c>#RGB</c> notation; with opacity: <c>#AARRGGBB</c> or short <c>#ARGB</c>
    /// (alpha first).
    /// </summary>
    public static Color FromHex(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        var s = hex.AsSpan().Trim();
        if (s.StartsWith("#"))
            s = s[1..];

        if (s.Length == 3)
            return new Color(Expand(s[0]), Expand(s[1]), Expand(s[2]));

        if (s.Length == 4)
            return new Color(Expand(s[1]), Expand(s[2]), Expand(s[3]), Expand(s[0]));

        if (s.Length == 6 && uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            return new Color((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        if (s.Length == 8 && uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var argb))
            return FromArgb(argb);

        throw new FormatException($"Invalid color '{hex}'. Expected #RRGGBB, #RGB, #AARRGGBB or #ARGB.");

        static byte Expand(char c)
        {
            var v = HexValue(c);
            return (byte)(v << 4 | v);
        }

        static int HexValue(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => throw new FormatException($"Invalid hex digit '{c}' in color."),
        };
    }

    /// <summary>Hex notation that <see cref="FromHex"/> reads back: <c>#RRGGBB</c>, or <c>#AARRGGBB</c> when the color is not opaque.</summary>
    public override string ToString() => IsOpaque ? $"#{R:X2}{G:X2}{B:X2}" : $"#{A:X2}{R:X2}{G:X2}{B:X2}";
}
