using System.Globalization;

namespace BlitzPdf.Svg;

/// <summary>A fill or stroke: nothing, a color or a gradient (by reference, resolved when the shape is drawn).</summary>
internal abstract record SvgPaint
{
    public static readonly SvgPaint None = new NonePaint();

    public sealed record NonePaint : SvgPaint;

    public sealed record ColorPaint(Color Color, double Alpha) : SvgPaint;

    /// <summary><c>url(#id)</c> with the paint used when the reference cannot be resolved.</summary>
    public sealed record Reference(string Id, SvgPaint Fallback) : SvgPaint;

    /// <summary><c>currentColor</c>: the value of the 'color' property.</summary>
    public sealed record CurrentColor : SvgPaint;
}

/// <summary>Computed style of an element: inherited properties come from the parent, the rest are reset.</summary>
internal sealed record SvgStyle
{
    public static readonly SvgStyle Initial = new();

    // Inherited.
    public SvgPaint Fill { get; init; } = new SvgPaint.ColorPaint(Color.Black, 1);
    public double FillOpacity { get; init; } = 1;
    public bool FillEvenOdd { get; init; }
    public SvgPaint Stroke { get; init; } = SvgPaint.None;
    public double StrokeOpacity { get; init; } = 1;
    public SvgLength StrokeWidth { get; init; } = new(1, SvgUnit.User);
    public int LineCap { get; init; }
    public int LineJoin { get; init; }
    public double MiterLimit { get; init; } = 4;
    public SvgLength[]? Dash { get; init; }
    public SvgLength DashOffset { get; init; }
    public Color CurrentColor { get; init; } = Color.Black;
    public double CurrentColorAlpha { get; init; } = 1;
    public string[] FontFamily { get; init; } = [];
    public double FontSize { get; init; } = 16;
    public int FontWeight { get; init; } = 400;
    public bool Italic { get; init; }
    public string TextAnchor { get; init; } = "start";
    public string Baseline { get; init; } = "auto";
    public double LetterSpacing { get; init; }
    public bool Underline { get; init; }
    public bool LineThrough { get; init; }
    public bool Visible { get; init; } = true;
    public bool ClipEvenOdd { get; init; }
    public string? MarkerStart { get; init; }
    public string? MarkerMid { get; init; }
    public string? MarkerEnd { get; init; }

    // Not inherited (reset for every element).
    public double Opacity { get; init; } = 1;
    public bool Display { get; init; } = true;
    public string? ClipPath { get; init; }
    public Color StopColor { get; init; } = Color.Black;
    public double StopOpacity { get; init; } = 1;
    public string Overflow { get; init; } = "hidden";

    /// <summary>The style a child starts from: inherited properties kept, the others back to their initial values.</summary>
    public SvgStyle Inherit()
    {
        // Most elements have nothing to put back, and a style never changes: then no copy is needed.
        if (Opacity == 1 && Display && ClipPath is null && StopColor == Color.Black && StopOpacity == 1 && Overflow == "hidden")
            return this;
        return this with
        {
            Opacity = 1,
            Display = true,
            ClipPath = null,
            StopColor = Color.Black,
            StopOpacity = 1,
            Overflow = "hidden",
        };
    }

    /// <summary>Applies one property declaration; unknown properties and invalid values are ignored (as in browsers).</summary>
    public SvgStyle Apply(string name, string value, SvgStyle parent)
    {
        value = value.Trim();
        if (value.Length == 0)
            return this;
        if (value.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            return Inherit(name, parent);
        try
        {
            switch (name)
            {
                case "fill": return SvgValues.Paint(value) is { } fill ? this with { Fill = fill } : this;
                case "fill-opacity": return this with { FillOpacity = SvgValues.Opacity(value) };
                case "fill-rule": return this with { FillEvenOdd = value.Equals("evenodd", StringComparison.OrdinalIgnoreCase) };
                case "stroke": return SvgValues.Paint(value) is { } stroke ? this with { Stroke = stroke } : this;
                case "stroke-opacity": return this with { StrokeOpacity = SvgValues.Opacity(value) };
                case "stroke-width": return SvgValues.Length(value) is { } w && w.Value >= 0 ? this with { StrokeWidth = w } : this;
                case "stroke-linecap":
                    return value.ToLowerInvariant() switch
                    {
                        "butt" => this with { LineCap = 0 },
                        "round" => this with { LineCap = 1 },
                        "square" => this with { LineCap = 2 },
                        _ => this,
                    };
                case "stroke-linejoin":
                    return value.ToLowerInvariant() switch
                    {
                        "miter" or "miter-clip" or "arcs" => this with { LineJoin = 0 },
                        "round" => this with { LineJoin = 1 },
                        "bevel" => this with { LineJoin = 2 },
                        _ => this,
                    };
                case "stroke-miterlimit": return SvgValues.Number(value) is { } m && m >= 1 ? this with { MiterLimit = m } : this;
                case "stroke-dasharray": return this with { Dash = SvgValues.DashArray(value) };
                case "stroke-dashoffset": return SvgValues.Length(value) is { } o ? this with { DashOffset = o } : this;
                case "color":
                    return SvgValues.Color(value) is { } color ? this with { CurrentColor = color.Color, CurrentColorAlpha = color.Alpha } : this;
                case "font-family": return this with { FontFamily = SvgValues.FontFamilies(value) };
                case "font-size":
                    return SvgValues.FontSize(value, parent.FontSize) is { } size ? this with { FontSize = size } : this;
                case "font-weight":
                    return SvgValues.FontWeight(value, parent.FontWeight) is { } weight ? this with { FontWeight = weight } : this;
                case "font-style": return this with { Italic = value.ToLowerInvariant() is "italic" or "oblique" };
                case "font":
                    return this; // the shorthand is rare in generated SVG and ambiguous to parse
                case "text-anchor": return this with { TextAnchor = value.ToLowerInvariant() };
                case "dominant-baseline" or "alignment-baseline": return this with { Baseline = value.ToLowerInvariant() };
                case "letter-spacing":
                    return value.Equals("normal", StringComparison.OrdinalIgnoreCase) ? this with { LetterSpacing = 0 }
                        : SvgValues.Length(value) is { } ls ? this with { LetterSpacing = ls.ToUser(FontSize, 0) } : this;
                case "text-decoration" or "text-decoration-line":
                {
                    var lower = value.ToLowerInvariant();
                    return this with { Underline = lower.Contains("underline"), LineThrough = lower.Contains("line-through") };
                }
                case "visibility": return this with { Visible = value.ToLowerInvariant() is not ("hidden" or "collapse") };
                case "display": return this with { Display = !value.Equals("none", StringComparison.OrdinalIgnoreCase) };
                case "opacity": return this with { Opacity = SvgValues.Opacity(value) };
                case "clip-path":
                    return this with { ClipPath = SvgValues.UrlId(value) };
                case "clip-rule": return this with { ClipEvenOdd = value.Equals("evenodd", StringComparison.OrdinalIgnoreCase) };
                case "marker":
                {
                    var marker = SvgValues.UrlId(value);
                    return this with { MarkerStart = marker, MarkerMid = marker, MarkerEnd = marker };
                }
                case "marker-start": return this with { MarkerStart = SvgValues.UrlId(value) };
                case "marker-mid": return this with { MarkerMid = SvgValues.UrlId(value) };
                case "marker-end": return this with { MarkerEnd = SvgValues.UrlId(value) };
                case "stop-color":
                    return SvgValues.Color(value) is { } stop ? this with { StopColor = stop.Color, StopOpacity = StopOpacity * stop.Alpha } : this;
                case "stop-opacity": return this with { StopOpacity = SvgValues.Opacity(value) };
                case "overflow": return this with { Overflow = value.ToLowerInvariant() };
                default: return this;
            }
        }
        catch (FormatException)
        {
            return this;
        }
    }

    private SvgStyle Inherit(string name, SvgStyle p) => name switch
    {
        "fill" => this with { Fill = p.Fill },
        "fill-opacity" => this with { FillOpacity = p.FillOpacity },
        "stroke" => this with { Stroke = p.Stroke },
        "stroke-opacity" => this with { StrokeOpacity = p.StrokeOpacity },
        "stroke-width" => this with { StrokeWidth = p.StrokeWidth },
        "opacity" => this with { Opacity = p.Opacity },
        "color" => this with { CurrentColor = p.CurrentColor, CurrentColorAlpha = p.CurrentColorAlpha },
        "display" => this with { Display = p.Display },
        "stop-color" => this with { StopColor = p.StopColor },
        "stop-opacity" => this with { StopOpacity = p.StopOpacity },
        _ => this,
    };

    /// <summary>Property names that can be written as attributes (presentation attributes).</summary>
    public static readonly HashSet<string> Properties =
    [
        "fill", "fill-opacity", "fill-rule", "stroke", "stroke-opacity", "stroke-width", "stroke-linecap", "stroke-linejoin",
        "stroke-miterlimit", "stroke-dasharray", "stroke-dashoffset", "color", "font-family", "font-size", "font-weight",
        "font-style", "text-anchor", "dominant-baseline", "alignment-baseline", "letter-spacing", "text-decoration",
        "visibility", "display", "opacity", "clip-path", "clip-rule", "stop-color", "stop-opacity", "overflow",
        "marker-start", "marker-mid", "marker-end",
    ];
}

internal enum SvgUnit { User, Percent, Em, Ex }

/// <summary>A length: user units (px; absolute units already converted), a percentage of the viewport, or em/ex.</summary>
internal readonly record struct SvgLength(double Value, SvgUnit Unit)
{
    /// <param name="fontSize">For em and ex.</param>
    /// <param name="reference">100 % (the viewport width, height or diagonal).</param>
    public double ToUser(double fontSize, double reference) => Unit switch
    {
        SvgUnit.Percent => Value / 100 * reference,
        SvgUnit.Em => Value * fontSize,
        SvgUnit.Ex => Value * fontSize / 2,
        _ => Value,
    };
}

/// <summary>Parsers for SVG attribute values.</summary>
internal static class SvgValues
{
    public static double? Number(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
    }

    /// <summary>A length with an optional unit (px, pt, pc, mm, cm, in, em, ex, %); <c>null</c> when invalid.</summary>
    public static SvgLength? Length(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var s = text.Trim();
        var end = s.Length;
        while (end > 0 && (char.IsLetter(s[end - 1]) || s[end - 1] == '%'))
            end--;
        if (!double.TryParse(s.AsSpan(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v))
            return null;
        return s[end..].ToLowerInvariant() switch
        {
            "" or "px" => new SvgLength(v, SvgUnit.User),
            "pt" => new SvgLength(v * 96 / 72, SvgUnit.User),
            "pc" => new SvgLength(v * 16, SvgUnit.User),
            "mm" => new SvgLength(v * 96 / 25.4, SvgUnit.User),
            "cm" => new SvgLength(v * 96 / 2.54, SvgUnit.User),
            "in" => new SvgLength(v * 96, SvgUnit.User),
            "q" => new SvgLength(v * 96 / 101.6, SvgUnit.User),
            "em" or "rem" => new SvgLength(v, SvgUnit.Em),
            "ex" => new SvgLength(v, SvgUnit.Ex),
            "%" => new SvgLength(v, SvgUnit.Percent),
            _ => null,
        };
    }

    public static double Opacity(string text)
    {
        var s = text.Trim();
        var percent = s.EndsWith('%');
        var v = Number(percent ? s[..^1] : s) ?? throw new FormatException();
        return Math.Clamp(percent ? v / 100 : v, 0, 1);
    }

    public static SvgLength[]? DashArray(string text)
    {
        if (text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;
        var parts = text.Split([',', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        var result = new SvgLength[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (Length(parts[i]) is not { } l || l.Value < 0)
                return null; // an invalid list means no dashes
            result[i] = l;
        }
        return result.Length == 0 || result.All(l => l.Value == 0) ? null : result;
    }

    public static string[] FontFamilies(string text) =>
        [.. text.Split(',').Select(f => f.Trim().Trim('"', '\'').Trim()).Where(f => f.Length > 0)];

    public static double? FontSize(string text, double parent)
    {
        var lower = text.Trim().ToLowerInvariant();
        double? keyword = lower switch
        {
            "xx-small" => 9, "x-small" => 10, "small" => 13, "medium" => 16, "large" => 18, "x-large" => 24, "xx-large" => 32,
            "smaller" => parent / 1.2, "larger" => parent * 1.2,
            _ => null,
        };
        if (keyword is { } k)
            return k;
        return Length(text) is { } l && l.ToUser(parent, parent) is var v && v >= 0 ? v : null;
    }

    public static int? FontWeight(string text, int parent) => text.Trim().ToLowerInvariant() switch
    {
        "normal" => 400,
        "bold" => 700,
        "bolder" => Math.Min(900, parent + 300),
        "lighter" => Math.Max(100, parent - 300),
        var s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) && w is >= 1 and <= 1000 => w,
        _ => null,
    };

    /// <summary>The id in <c>url(#id)</c>, or <c>null</c> (e.g. <c>none</c>).</summary>
    public static string? UrlId(string text)
    {
        var s = text.Trim();
        if (!s.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
            return null;
        var close = s.IndexOf(')');
        if (close < 0)
            return null;
        var inner = s[4..close].Trim().Trim('"', '\'').Trim();
        return inner.StartsWith('#') ? inner[1..] : null;
    }

    public static SvgPaint? Paint(string text)
    {
        var s = text.Trim();
        if (s.Equals("none", StringComparison.OrdinalIgnoreCase))
            return SvgPaint.None;
        if (s.Equals("currentColor", StringComparison.OrdinalIgnoreCase))
            return new SvgPaint.CurrentColor();
        if (s.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            var close = s.IndexOf(')');
            var fallback = close >= 0 && close + 1 < s.Length ? Paint(s[(close + 1)..]) : null;
            return UrlId(s) is { } id ? new SvgPaint.Reference(id, fallback ?? SvgPaint.None) : fallback ?? SvgPaint.None;
        }
        if (s.StartsWith("context-", StringComparison.OrdinalIgnoreCase))
            return SvgPaint.None;
        return Color(s) is { } c ? new SvgPaint.ColorPaint(c.Color, c.Alpha) : null;
    }

    /// <summary>#rgb, #rgba, #rrggbb, #rrggbbaa, rgb(), rgba(), hsl(), hsla(), named colors and <c>transparent</c>.</summary>
    public static (Color Color, double Alpha)? Color(string text)
    {
        var s = text.Trim();
        if (s.Length == 0)
            return null;
        if (s[0] == '#')
        {
            var hex = s[1..];
            if (!hex.All(char.IsAsciiHexDigit))
                return null;
            int Nibble(int i) => Convert.ToInt32(hex[i].ToString(), 16) * 17;
            int Byte(int i) => Convert.ToInt32(hex.Substring(i, 2), 16);
            return hex.Length switch
            {
                3 => (new Color((byte)Nibble(0), (byte)Nibble(1), (byte)Nibble(2)), 1),
                4 => (new Color((byte)Nibble(0), (byte)Nibble(1), (byte)Nibble(2)), Nibble(3) / 255.0),
                6 => (new Color((byte)Byte(0), (byte)Byte(2), (byte)Byte(4)), 1),
                8 => (new Color((byte)Byte(0), (byte)Byte(2), (byte)Byte(4)), Byte(6) / 255.0),
                _ => null,
            };
        }
        var lower = s.ToLowerInvariant();
        if (lower == "transparent")
            return (BlitzPdf.Color.Black, 0);
        var open = lower.IndexOf('(');
        if (open > 0 && lower.EndsWith(')'))
        {
            var function = lower[..open].Trim();
            var args = lower[(open + 1)..^1].Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (args.Length is < 3 or > 4)
                return null;
            double Channel(string a) => a.EndsWith('%') ? (Number(a[..^1]) ?? throw new FormatException()) * 255 / 100 : Number(a) ?? throw new FormatException();
            double Alpha() => args.Length == 4 ? Opacity(args[3]) : 1;
            try
            {
                if (function is "rgb" or "rgba")
                    return (new Color(ToByte(Channel(args[0])), ToByte(Channel(args[1])), ToByte(Channel(args[2]))), Alpha());
                if (function is "hsl" or "hsla")
                {
                    var h = (Number(args[0].Replace("deg", "")) ?? throw new FormatException()) / 360;
                    var sat = (Number(args[1].TrimEnd('%')) ?? throw new FormatException()) / 100;
                    var light = (Number(args[2].TrimEnd('%')) ?? throw new FormatException()) / 100;
                    var (r, g, b) = Hsl(h - Math.Floor(h), Math.Clamp(sat, 0, 1), Math.Clamp(light, 0, 1));
                    return (new Color(ToByte(r * 255), ToByte(g * 255), ToByte(b * 255)), Alpha());
                }
            }
            catch (FormatException)
            {
                return null;
            }
            return null;
        }
        return NamedColors.TryGetValue(lower, out var rgb)
            ? (new Color((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb), 1)
            : null;
    }

    private static byte ToByte(double v) => (byte)Math.Clamp(Math.Round(v, MidpointRounding.AwayFromZero), 0, 255);

    private static (double R, double G, double B) Hsl(double h, double s, double l)
    {
        if (s == 0)
            return (l, l, l);
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        return (Hue(p, q, h + 1.0 / 3), Hue(p, q, h), Hue(p, q, h - 1.0 / 3));

        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            return t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        }
    }

    /// <summary>CSS Color Module Level 4 named colors.</summary>
    private static readonly Dictionary<string, int> NamedColors = new(StringComparer.Ordinal)
    {
        ["aliceblue"] = 0xF0F8FF, ["antiquewhite"] = 0xFAEBD7, ["aqua"] = 0x00FFFF, ["aquamarine"] = 0x7FFFD4, ["azure"] = 0xF0FFFF,
        ["beige"] = 0xF5F5DC, ["bisque"] = 0xFFE4C4, ["black"] = 0x000000, ["blanchedalmond"] = 0xFFEBCD, ["blue"] = 0x0000FF,
        ["blueviolet"] = 0x8A2BE2, ["brown"] = 0xA52A2A, ["burlywood"] = 0xDEB887, ["cadetblue"] = 0x5F9EA0, ["chartreuse"] = 0x7FFF00,
        ["chocolate"] = 0xD2691E, ["coral"] = 0xFF7F50, ["cornflowerblue"] = 0x6495ED, ["cornsilk"] = 0xFFF8DC, ["crimson"] = 0xDC143C,
        ["cyan"] = 0x00FFFF, ["darkblue"] = 0x00008B, ["darkcyan"] = 0x008B8B, ["darkgoldenrod"] = 0xB8860B, ["darkgray"] = 0xA9A9A9,
        ["darkgreen"] = 0x006400, ["darkgrey"] = 0xA9A9A9, ["darkkhaki"] = 0xBDB76B, ["darkmagenta"] = 0x8B008B, ["darkolivegreen"] = 0x556B2F,
        ["darkorange"] = 0xFF8C00, ["darkorchid"] = 0x9932CC, ["darkred"] = 0x8B0000, ["darksalmon"] = 0xE9967A, ["darkseagreen"] = 0x8FBC8F,
        ["darkslateblue"] = 0x483D8B, ["darkslategray"] = 0x2F4F4F, ["darkslategrey"] = 0x2F4F4F, ["darkturquoise"] = 0x00CED1, ["darkviolet"] = 0x9400D3,
        ["deeppink"] = 0xFF1493, ["deepskyblue"] = 0x00BFFF, ["dimgray"] = 0x696969, ["dimgrey"] = 0x696969, ["dodgerblue"] = 0x1E90FF,
        ["firebrick"] = 0xB22222, ["floralwhite"] = 0xFFFAF0, ["forestgreen"] = 0x228B22, ["fuchsia"] = 0xFF00FF, ["gainsboro"] = 0xDCDCDC,
        ["ghostwhite"] = 0xF8F8FF, ["gold"] = 0xFFD700, ["goldenrod"] = 0xDAA520, ["gray"] = 0x808080, ["green"] = 0x008000,
        ["greenyellow"] = 0xADFF2F, ["grey"] = 0x808080, ["honeydew"] = 0xF0FFF0, ["hotpink"] = 0xFF69B4, ["indianred"] = 0xCD5C5C,
        ["indigo"] = 0x4B0082, ["ivory"] = 0xFFFFF0, ["khaki"] = 0xF0E68C, ["lavender"] = 0xE6E6FA, ["lavenderblush"] = 0xFFF0F5,
        ["lawngreen"] = 0x7CFC00, ["lemonchiffon"] = 0xFFFACD, ["lightblue"] = 0xADD8E6, ["lightcoral"] = 0xF08080, ["lightcyan"] = 0xE0FFFF,
        ["lightgoldenrodyellow"] = 0xFAFAD2, ["lightgray"] = 0xD3D3D3, ["lightgreen"] = 0x90EE90, ["lightgrey"] = 0xD3D3D3, ["lightpink"] = 0xFFB6C1,
        ["lightsalmon"] = 0xFFA07A, ["lightseagreen"] = 0x20B2AA, ["lightskyblue"] = 0x87CEFA, ["lightslategray"] = 0x778899, ["lightslategrey"] = 0x778899,
        ["lightsteelblue"] = 0xB0C4DE, ["lightyellow"] = 0xFFFFE0, ["lime"] = 0x00FF00, ["limegreen"] = 0x32CD32, ["linen"] = 0xFAF0E6,
        ["magenta"] = 0xFF00FF, ["maroon"] = 0x800000, ["mediumaquamarine"] = 0x66CDAA, ["mediumblue"] = 0x0000CD, ["mediumorchid"] = 0xBA55D3,
        ["mediumpurple"] = 0x9370DB, ["mediumseagreen"] = 0x3CB371, ["mediumslateblue"] = 0x7B68EE, ["mediumspringgreen"] = 0x00FA9A, ["mediumturquoise"] = 0x48D1CC,
        ["mediumvioletred"] = 0xC71585, ["midnightblue"] = 0x191970, ["mintcream"] = 0xF5FFFA, ["mistyrose"] = 0xFFE4E1, ["moccasin"] = 0xFFE4B5,
        ["navajowhite"] = 0xFFDEAD, ["navy"] = 0x000080, ["oldlace"] = 0xFDF5E6, ["olive"] = 0x808000, ["olivedrab"] = 0x6B8E23,
        ["orange"] = 0xFFA500, ["orangered"] = 0xFF4500, ["orchid"] = 0xDA70D6, ["palegoldenrod"] = 0xEEE8AA, ["palegreen"] = 0x98FB98,
        ["paleturquoise"] = 0xAFEEEE, ["palevioletred"] = 0xDB7093, ["papayawhip"] = 0xFFEFD5, ["peachpuff"] = 0xFFDAB9, ["peru"] = 0xCD853F,
        ["pink"] = 0xFFC0CB, ["plum"] = 0xDDA0DD, ["powderblue"] = 0xB0E0E6, ["purple"] = 0x800080, ["rebeccapurple"] = 0x663399,
        ["red"] = 0xFF0000, ["rosybrown"] = 0xBC8F8F, ["royalblue"] = 0x4169E1, ["saddlebrown"] = 0x8B4513, ["salmon"] = 0xFA8072,
        ["sandybrown"] = 0xF4A460, ["seagreen"] = 0x2E8B57, ["seashell"] = 0xFFF5EE, ["sienna"] = 0xA0522D, ["silver"] = 0xC0C0C0,
        ["skyblue"] = 0x87CEEB, ["slateblue"] = 0x6A5ACD, ["slategray"] = 0x708090, ["slategrey"] = 0x708090, ["snow"] = 0xFFFAFA,
        ["springgreen"] = 0x00FF7F, ["steelblue"] = 0x4682B4, ["tan"] = 0xD2B48C, ["teal"] = 0x008080, ["thistle"] = 0xD8BFD8,
        ["tomato"] = 0xFF6347, ["turquoise"] = 0x40E0D0, ["violet"] = 0xEE82EE, ["wheat"] = 0xF5DEB3, ["white"] = 0xFFFFFF,
        ["whitesmoke"] = 0xF5F5F5, ["yellow"] = 0xFFFF00, ["yellowgreen"] = 0x9ACD32,
    };

    /// <summary>A transform list: matrix, translate, scale, rotate (with a center), skewX, skewY. Invalid text gives identity.</summary>
    public static Matrix Transform(string? text)
    {
        var result = Matrix.Identity;
        if (string.IsNullOrWhiteSpace(text))
            return result;
        var s = text.AsSpan();
        var i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ','))
                i++;
            if (i >= s.Length)
                break;
            var nameStart = i;
            while (i < s.Length && char.IsLetter(s[i]))
                i++;
            var name = s[nameStart..i].ToString();
            while (i < s.Length && char.IsWhiteSpace(s[i]))
                i++;
            if (i >= s.Length || s[i] != '(')
                return Matrix.Identity;
            var close = s[i..].IndexOf(')');
            if (close < 0)
                return Matrix.Identity;
            var args = new List<double>();
            var scanner = new NumberScanner(s[(i + 1)..(i + close)]);
            while (scanner.TryNumber(out var v))
                args.Add(v);
            i += close + 1;
            Matrix? m = (name, args.Count) switch
            {
                ("matrix", 6) => new Matrix(args[0], args[1], args[2], args[3], args[4], args[5]),
                ("translate", 1) => Matrix.Translate(args[0], 0),
                ("translate", 2) => Matrix.Translate(args[0], args[1]),
                ("scale", 1) => Matrix.Scale(args[0], args[0]),
                ("scale", 2) => Matrix.Scale(args[0], args[1]),
                ("rotate", 1) => Matrix.Rotate(args[0]),
                ("rotate", 3) => Matrix.Translate(args[1], args[2]).Then(Matrix.Rotate(args[0])).Then(Matrix.Translate(-args[1], -args[2])),
                ("skewX", 1) => new Matrix(1, 0, Math.Tan(args[0] * Math.PI / 180), 1, 0, 0),
                ("skewY", 1) => new Matrix(1, Math.Tan(args[0] * Math.PI / 180), 0, 1, 0, 0),
                _ => null,
            };
            if (m is null)
                return Matrix.Identity;
            result = result.Then(m.Value);
        }
        return result;
    }

    /// <summary>
    /// The transform from a viewBox to a viewport (SVG 1.1, 7.8 preserveAspectRatio): uniform scale with alignment
    /// (meet or slice) or, for <c>none</c>, a separate scale per axis.
    /// </summary>
    public static Matrix ViewBox((double X, double Y, double Width, double Height) box, double width, double height, string? preserve)
    {
        if (box.Width <= 0 || box.Height <= 0)
            return Matrix.Identity;
        var sx = width / box.Width;
        var sy = height / box.Height;
        var parts = (preserve ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var align = parts.Length > 0 ? parts[0] : "xMidYMid";
        if (align == "defer" && parts.Length > 1)
            align = parts[1];
        if (align == "none")
            return new Matrix(sx, 0, 0, sy, -box.X * sx, -box.Y * sy);
        var slice = parts.Length > 0 && parts[^1] == "slice";
        var scale = slice ? Math.Max(sx, sy) : Math.Min(sx, sy);
        var tx = -box.X * scale;
        var ty = -box.Y * scale;
        var extraX = width - box.Width * scale;
        var extraY = height - box.Height * scale;
        if (align.Contains("xMid", StringComparison.Ordinal)) tx += extraX / 2;
        else if (align.Contains("xMax", StringComparison.Ordinal)) tx += extraX;
        if (align.Contains("YMid", StringComparison.Ordinal)) ty += extraY / 2;
        else if (align.Contains("YMax", StringComparison.Ordinal)) ty += extraY;
        return new Matrix(scale, 0, 0, scale, tx, ty);
    }

    public static (double X, double Y, double Width, double Height)? ViewBoxValue(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var scanner = new NumberScanner(text);
        Span<double> v = stackalloc double[4];
        for (var i = 0; i < 4; i++)
            if (!scanner.TryNumber(out v[i]))
                return null;
        return v[2] > 0 && v[3] > 0 ? (v[0], v[1], v[2], v[3]) : null;
    }
}

/// <summary>
/// A small subset of CSS for &lt;style&gt; elements: rules with simple selectors (<c>*</c>, <c>tag</c>, <c>.class</c>,
/// <c>#id</c> and their combinations such as <c>text.label</c>), grouped with commas. Rules with combinators, pseudo
/// classes or attribute selectors are skipped, as are at-rules.
/// </summary>
internal sealed class SvgCss
{
    private readonly record struct Rule(Selector Selector, int Order, List<(string Name, string Value)> Declarations);

    /// <summary>The rules by the rarest part of their selector: "#id", ".class", the element name or "*".</summary>
    private readonly Dictionary<string, List<Rule>> _rules = new(StringComparer.Ordinal);
    private int _count;

    private readonly record struct Selector(string? Tag, string? Id, string[] Classes)
    {
        public int Specificity => (Id is null ? 0 : 10000) + Classes.Length * 100 + (Tag is null ? 0 : 1);

        public string Key => Id is not null ? "#" + Id : Classes.Length > 0 ? "." + Classes[0] : Tag ?? "*";

        public bool Matches(string tag, string? id, string[] classes) =>
            (Tag is null || Tag == tag) && (Id is null || Id == id) && Classes.All(c => classes.Contains(c));
    }

    public bool IsEmpty => _count == 0;

    public void Add(string css)
    {
        var text = RemoveComments(css);
        var i = 0;
        while (i < text.Length)
        {
            var open = text.IndexOf('{', i);
            if (open < 0)
                break;
            var selectors = text[i..open].Trim();
            var close = MatchingBrace(text, open);
            var body = text[(open + 1)..close];
            i = close + 1;
            if (selectors.StartsWith('@'))
                continue; // @media, @font-face, @import…
            var declarations = Declarations(body);
            foreach (var part in selectors.Split(','))
                if (ParseSelector(part.Trim()) is { } selector)
                {
                    if (!_rules.TryGetValue(selector.Key, out var rules))
                        _rules[selector.Key] = rules = [];
                    rules.Add(new Rule(selector, _count++, declarations));
                }
        }
    }

    /// <summary>Declarations that apply to an element, lowest priority first.</summary>
    public IEnumerable<(string Name, string Value)> For(string tag, string? id, string[] classes, SvgBudget budget)
    {
        List<Rule>? found = null;
        Look("*");
        Look(tag);
        if (id is not null)
            Look("#" + id);
        foreach (var c in classes.Length > 1 ? classes.Distinct() : classes)
            Look("." + c);
        if (found is null)
            return [];
        found.Sort((a, b) => a.Selector.Specificity != b.Selector.Specificity
            ? a.Selector.Specificity.CompareTo(b.Selector.Specificity) : a.Order.CompareTo(b.Order));
        return found.SelectMany(r => r.Declarations);

        void Look(string key)
        {
            if (!_rules.TryGetValue(key, out var rules))
                return;
            budget.Charge(rules.Count);
            foreach (var rule in rules)
            {
                if (!rule.Selector.Matches(tag, id, classes))
                    continue;
                (found ??= []).Add(rule);
                foreach (var (_, value) in rule.Declarations)
                    budget.Charge(1 + value.Length / 16);
            }
        }
    }

    public static List<(string Name, string Value)> Declarations(string body)
    {
        var result = new List<(string, string)>();
        foreach (var declaration in body.Split(';'))
        {
            var colon = declaration.IndexOf(':');
            if (colon <= 0)
                continue;
            var name = declaration[..colon].Trim().ToLowerInvariant();
            var value = declaration[(colon + 1)..].Trim();
            var important = value.IndexOf("!important", StringComparison.OrdinalIgnoreCase);
            if (important >= 0)
                value = value[..important].Trim();
            if (name.Length > 0 && value.Length > 0)
                result.Add((name, value));
        }
        return result;
    }

    private static Selector? ParseSelector(string text)
    {
        if (text.Length == 0 || text.IndexOfAny([' ', '>', '+', '~', ':', '[']) >= 0)
            return null;
        if (text == "*")
            return new Selector(null, null, []);
        string? tag = null, id = null;
        var classes = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            var kind = text[i] is '.' or '#' ? text[i] : ' ';
            var start = kind == ' ' ? i : i + 1;
            var end = start;
            while (end < text.Length && text[end] is not ('.' or '#'))
                end++;
            var name = text[start..end];
            if (name.Length == 0)
                return null;
            switch (kind)
            {
                case '.': classes.Add(name); break;
                case '#': id = name; break;
                default: tag = name == "*" ? null : name; break;
            }
            i = end;
        }
        return new Selector(tag, id, [.. classes]);
    }

    private static int MatchingBrace(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return i;
        }
        return text.Length - 1;
    }

    private static string RemoveComments(string css)
    {
        var result = new System.Text.StringBuilder(css.Length);
        var i = 0;
        while (i < css.Length)
        {
            var start = css.IndexOf("/*", i, StringComparison.Ordinal);
            if (start < 0)
            {
                result.Append(css, i, css.Length - i);
                break;
            }
            result.Append(css, i, start - i);
            var end = css.IndexOf("*/", start + 2, StringComparison.Ordinal);
            i = end < 0 ? css.Length : end + 2;
        }
        return result.ToString();
    }
}
