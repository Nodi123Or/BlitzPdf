using BlitzPdf.Fonts;

namespace BlitzPdf.Text;

/// <summary>
/// Text appearance. Immutable (record), so styles can be freely shared and used as cache keys.
/// Derived style: <c>style with { FontWeight = 700 }</c>.
/// </summary>
public sealed record TextStyle
{
    /// <summary>Lato 12 pt, black.</summary>
    public static TextStyle Default { get; } = new();

    public string FontFamily { get; init; } = FontLibrary.DefaultFamily;

    /// <summary>Font size in pt.</summary>
    public double FontSize { get; init => field = Guard.Positive(value, nameof(FontSize)); } = 12;

    /// <summary>100–900; 400 = normal, 600 = semibold, 700 = bold.</summary>
    public int FontWeight
    {
        get;
        init => field = value is >= 1 and <= 1000 ? value : throw new ArgumentOutOfRangeException(nameof(FontWeight), value, "Font weight must be 1–1000.");
    } = 400;

    public bool Italic { get; init; }

    public Color Color { get; init; } = Color.Black;

    public bool Underline { get; init; }

    public bool Strikethrough { get; init; }

    /// <summary>Extra spacing after each character, in em (0.05 = 5 % of the font size).</summary>
    public double LetterSpacing { get; init => field = Guard.Finite(value, nameof(LetterSpacing)); }

    /// <summary>
    /// Line height as a multiple of the font size (1.5 = 150 %). <c>null</c> = the natural font height
    /// (ascender − descender + lineGap; 1.2 for Lato).
    /// </summary>
    public double? LineHeight { get; init => field = value is { } v ? Guard.Positive(v, nameof(LineHeight)) : null; }

    public TextStyle Bold() => this with { FontWeight = 700 };

    public TextStyle SemiBold() => this with { FontWeight = 600 };

    public TextStyle WithSize(double size) => this with { FontSize = size };

    public TextStyle WithColor(Color color) => this with { Color = color };

    /// <summary>Color from hex notation (<c>#RRGGBB</c> or <c>#RGB</c>).</summary>
    public TextStyle WithColor(string hex) => this with { Color = Color.FromHex(hex) };

    public TextStyle WithFont(string family) => this with { FontFamily = family };

    public TextStyle WithWeight(int weight) => this with { FontWeight = weight };

    public TextStyle Light() => this with { FontWeight = 300 };

    public TextStyle Normal() => this with { FontWeight = 400, Italic = false };

    public TextStyle Italicized(bool italic = true) => this with { Italic = italic };

    public TextStyle Underlined(bool underline = true) => this with { Underline = underline };

    public TextStyle StruckThrough(bool strikethrough = true) => this with { Strikethrough = strikethrough };

    public TextStyle WithLetterSpacing(double em) => this with { LetterSpacing = em };

    public TextStyle WithLineHeight(double? multiplier) => this with { LineHeight = multiplier };
}

/// <summary>A part of a paragraph with a single style.</summary>
public readonly record struct TextSpan(string Text, TextStyle Style);

/// <summary>Horizontal alignment of paragraph lines.</summary>
public enum TextAlignment
{
    Left,
    Center,
    Right,

    /// <summary>Both sides: spaces are stretched so the line fills the width (except the last line of the paragraph).</summary>
    Justify,
}
