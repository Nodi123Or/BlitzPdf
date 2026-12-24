using System.Globalization;

namespace BlitzPdf;

/// <summary>RGB color (8 bits per channel).</summary>
public readonly record struct Color(byte R, byte G, byte B)
{
    public static readonly Color Black = new(0, 0, 0);
    public static readonly Color White = new(255, 255, 255);

    /// <summary>From <c>#RRGGBB</c>, <c>RRGGBB</c> or short <c>#RGB</c> notation.</summary>
    public static Color FromHex(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        var s = hex.AsSpan().Trim();
        if (s.StartsWith("#"))
            s = s[1..];

        if (s.Length == 3)
            return new Color(Expand(s[0]), Expand(s[1]), Expand(s[2]));

        if (s.Length == 6 && uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            return new Color((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        throw new FormatException($"Invalid color '{hex}'. Expected #RRGGBB or #RGB.");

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

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
}
