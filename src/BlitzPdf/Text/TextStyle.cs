using BlitzPdf.Fonts;

namespace BlitzPdf.Text;

/// <summary>How a text decoration line (underline, strikethrough, overline) is drawn.</summary>
public enum TextDecorationStyle
{
    /// <summary>One continuous line.</summary>
    Solid,
    /// <summary>Two parallel lines.</summary>
    Double,
    /// <summary>A wavy line.</summary>
    Wavy,
    /// <summary>A line of dots.</summary>
    Dotted,
    /// <summary>A line of dashes.</summary>
    Dashed,
}

/// <summary>Vertical position of text relative to the line.</summary>
public enum TextPosition
{
    /// <summary>On the baseline, at full size (default).</summary>
    Normal,

    /// <summary>Smaller and raised (footnote marks, exponents).</summary>
    Superscript,

    /// <summary>Smaller and lowered (chemical formulas, indexes).</summary>
    Subscript,
}

/// <summary>Reading direction of a paragraph.</summary>
public enum TextDirection
{
    /// <summary>From the first strongly directional character (Latin = left to right, Arabic/Hebrew = right to left).</summary>
    Auto,
    /// <summary>Left to right, whatever the text contains.</summary>
    LeftToRight,
    /// <summary>Right to left, whatever the text contains.</summary>
    RightToLeft,
}

/// <summary>
/// Text appearance. Immutable (record), so styles can be freely shared and used as cache keys.
/// Derived style: <c>style with { FontWeight = 700 }</c>.
/// </summary>
public sealed record TextStyle
{
    /// <summary>Lato 12 pt, black.</summary>
    public static TextStyle Default { get; } = new();

    /// <summary>Font family name as registered in the <see cref="FontLibrary"/>; defaults to <see cref="FontLibrary.DefaultFamily"/>.</summary>
    public string FontFamily { get; init; } = FontLibrary.DefaultFamily;

    /// <summary>
    /// Families tried, in order, for characters missing from <see cref="FontFamily"/>, before the library-wide
    /// <see cref="FontLibrary.FallbackFamilies"/>.
    /// </summary>
    public IReadOnlyList<string>? FontFallbacks { get; init; }

    /// <summary>Font size in pt.</summary>
    public double FontSize { get; init => field = Guard.Positive(value, nameof(FontSize)); } = 12;

    /// <summary>100–900; 400 = normal, 600 = semibold, 700 = bold.</summary>
    public int FontWeight
    {
        get;
        init => field = value is >= 1 and <= 1000 ? value : throw new ArgumentOutOfRangeException(nameof(FontWeight), value, "Font weight must be 1–1000.");
    } = 400;

    /// <summary>Italic text (default false).</summary>
    public bool Italic { get; init; }

    /// <summary>Text color; defaults to black.</summary>
    public Color Color { get; init; } = Color.Black;

    /// <summary>Color painted behind the text (the full line height); null = none.</summary>
    public Color? BackgroundColor { get; init; }

    /// <summary>A line under the text.</summary>
    public bool Underline { get; init; }

    /// <summary>A line through the middle of the text.</summary>
    public bool Strikethrough { get; init; }

    /// <summary>A line above the text.</summary>
    public bool Overline { get; init; }

    /// <summary>Color of underline, strikethrough and overline; null = the text color.</summary>
    public Color? DecorationColor { get; init; }

    /// <summary>Thickness of decoration lines as a multiple of the font's own line thickness.</summary>
    public double DecorationThickness { get; init => field = Guard.Positive(value, nameof(DecorationThickness)); } = 1;

    /// <summary>How underline, strikethrough and overline are drawn; defaults to <see cref="TextDecorationStyle.Solid"/>.</summary>
    public TextDecorationStyle DecorationStyle { get; init; }

    /// <summary>Superscript or subscript.</summary>
    public TextPosition Position { get; init; }

    /// <summary>Extra spacing after each character, in em (0.05 = 5 % of the font size).</summary>
    public double LetterSpacing { get; init => field = Guard.Finite(value, nameof(LetterSpacing)); }

    /// <summary>Extra width of every space, in em (0.25 = a quarter of the font size).</summary>
    public double WordSpacing { get; init => field = Guard.Finite(value, nameof(WordSpacing)); }

    /// <summary>
    /// Line height as a multiple of the font size (1.5 = 150 %). <c>null</c> = the natural font height
    /// (ascender − descender + lineGap; 1.2 for Lato).
    /// </summary>
    public double? LineHeight { get; init => field = value is { } v ? Guard.Positive(v, nameof(LineHeight)) : null; }

    /// <summary>Extra space in pt after every paragraph of a text (paragraphs are separated by line breaks). Paragraph-level: taken from the first part of a text.</summary>
    public double ParagraphSpacing { get; init => field = Guard.Length(value, nameof(ParagraphSpacing)); }

    /// <summary>
    /// Indentation in pt of the first line of every paragraph. A negative value is a hanging indent: the first line starts at
    /// the edge and all others are indented by that distance, which is also the first tab stop (<c>"1.\tText"</c>).
    /// Paragraph-level: taken from the first part of a text.
    /// </summary>
    public double FirstLineIndent { get; init => field = Guard.Finite(value, nameof(FirstLineIndent)); }

    /// <summary>
    /// The places that tab characters (<c>\t</c>) move to, from left to right; null = a tab is a space. Paragraph-level: taken
    /// from the first part of a text.
    /// </summary>
    public IReadOnlyList<TabStop>? TabStops { get; init; }

    /// <summary>A sharp shadow behind the text; null = none.</summary>
    public TextShadow? Shadow { get; init; }

    /// <summary>A tab moves to a stop, instead of being a space.</summary>
    internal bool HasTabs => TabStops is { Count: > 0 } || FirstLineIndent < 0;

    /// <summary>At most this many lines are shown; the rest is cut and <see cref="Ellipsis"/> is appended. Paragraph-level.</summary>
    public int? MaxLines { get; init => field = value is null or > 0 ? value : throw new ArgumentOutOfRangeException(nameof(MaxLines), value, "Expected at least 1 line."); }

    /// <summary>Text appended to the last line when <see cref="MaxLines"/> cuts the text.</summary>
    public string Ellipsis { get; init; } = "…";

    /// <summary>A line may break after any character, not only between words (long identifiers, URLs, CJK-like text).</summary>
    public bool BreakAnywhere { get; init; }

    /// <summary>Reading direction. Paragraph-level: taken from the first part of a text.</summary>
    public TextDirection Direction { get; init; }

    /// <summary>
    /// OpenType features switched on or off for this text, e.g. <c>("liga", false)</c> or <c>("smcp", true)</c>
    /// (see the <c>FontFeatures</c> class for the tags). Null = the font's defaults.
    /// </summary>
    public IReadOnlyList<(string Tag, bool Enabled)>? FontFeatures { get; init; }

    /// <summary>The same style with weight 700 (bold).</summary>
    public TextStyle Bold() => this with { FontWeight = 700 };

    /// <summary>The same style with weight 600 (semibold).</summary>
    public TextStyle SemiBold() => this with { FontWeight = 600 };

    /// <summary>The same style with the given font size in pt (must be greater than 0).</summary>
    public TextStyle WithSize(double size) => this with { FontSize = size };

    /// <summary>The same style with the given text color.</summary>
    public TextStyle WithColor(Color color) => this with { Color = color };

    /// <summary>Color from hex notation (<c>#RRGGBB</c> or <c>#RGB</c>).</summary>
    public TextStyle WithColor(string hex) => this with { Color = Color.FromHex(hex) };

    /// <summary>The same style with the given color behind the text; null removes it.</summary>
    public TextStyle WithBackground(Color? color) => this with { BackgroundColor = color };

    /// <summary>The same style with the given font family; <see cref="FontFallbacks"/> are kept.</summary>
    public TextStyle WithFont(string family) => this with { FontFamily = family };

    /// <summary>Font family with fallbacks for characters it does not have, e.g. <c>WithFont("Lato", "Noto Sans", "Noto Emoji")</c>.</summary>
    public TextStyle WithFont(string family, params string[] fallbacks) => this with { FontFamily = family, FontFallbacks = fallbacks is { Length: > 0 } ? fallbacks : null };

    /// <summary>The same style with the given font weight (1–1000; 400 = normal, 700 = bold).</summary>
    public TextStyle WithWeight(int weight) => this with { FontWeight = weight };

    /// <summary>The same style with weight 300 (light).</summary>
    public TextStyle Light() => this with { FontWeight = 300 };

    /// <summary>The same style with weight 400 and not italic.</summary>
    public TextStyle Normal() => this with { FontWeight = 400, Italic = false };

    /// <summary>The same style with italic switched on (or off).</summary>
    public TextStyle Italicized(bool italic = true) => this with { Italic = italic };

    /// <summary>The same style with the underline switched on (or off).</summary>
    public TextStyle Underlined(bool underline = true) => this with { Underline = underline };

    /// <summary>The same style with the strikethrough line switched on (or off).</summary>
    public TextStyle StruckThrough(bool strikethrough = true) => this with { Strikethrough = strikethrough };

    /// <summary>The same style with the line above the text switched on (or off).</summary>
    public TextStyle Overlined(bool overline = true) => this with { Overline = overline };

    /// <summary>Appearance of underline, strikethrough and overline (null = unchanged).</summary>
    public TextStyle WithDecoration(Color? color = null, double? thickness = null, TextDecorationStyle? style = null) => this with
    {
        DecorationColor = color ?? DecorationColor,
        DecorationThickness = thickness ?? DecorationThickness,
        DecorationStyle = style ?? DecorationStyle,
    };

    /// <summary>The same style, smaller and raised (<see cref="TextPosition.Superscript"/>).</summary>
    public TextStyle Superscript() => this with { Position = TextPosition.Superscript };

    /// <summary>The same style, smaller and lowered (<see cref="TextPosition.Subscript"/>).</summary>
    public TextStyle Subscript() => this with { Position = TextPosition.Subscript };

    /// <summary>The same style back on the baseline at full size (undoes <see cref="Superscript"/> and <see cref="Subscript"/>).</summary>
    public TextStyle NormalPosition() => this with { Position = TextPosition.Normal };

    /// <summary>The same style with extra spacing after each character, in em (may be negative).</summary>
    public TextStyle WithLetterSpacing(double em) => this with { LetterSpacing = em };

    /// <summary>The same style with extra width of every space, in em (may be negative).</summary>
    public TextStyle WithWordSpacing(double em) => this with { WordSpacing = em };

    /// <summary>The same style with the line height as a multiple of the font size; null = the natural height of the font.</summary>
    public TextStyle WithLineHeight(double? multiplier) => this with { LineHeight = multiplier };

    /// <summary>The same style with extra space in pt after every paragraph.</summary>
    public TextStyle WithParagraphSpacing(double points) => this with { ParagraphSpacing = points };

    /// <summary>
    /// The same style with the first line of every paragraph indented by the given distance in pt; a negative distance indents
    /// all other lines instead (a hanging indent).
    /// </summary>
    public TextStyle WithFirstLineIndent(double points) => this with { FirstLineIndent = points };

    /// <summary>The same style with these tab stops; without any, a tab is a space.</summary>
    /// <example><code>
    /// column.Item().Text(t => t.Style(s => s.WithTabStops(TabStop.AtEnd("."))).Span("Introduction\t").BeginPageNumberOfSection("intro"));
    /// </code></example>
    public TextStyle WithTabStops(params TabStop[] stops)
    {
        ArgumentNullException.ThrowIfNull(stops);
        return this with { TabStops = stops.Length == 0 ? null : [.. stops.OrderBy(s => s.Position)] };
    }

    /// <summary>The same style with a sharp shadow behind the text; the distances are in pt, to the right and down.</summary>
    public TextStyle WithShadow(double offsetX, double offsetY, Color color) => this with { Shadow = new TextShadow(offsetX, offsetY, color) };

    /// <summary>The same style with the given shadow; null removes it.</summary>
    public TextStyle WithShadow(TextShadow? shadow) => this with { Shadow = shadow };

    /// <summary>Shows at most <paramref name="maxLines"/> lines and ends a cut text with <paramref name="ellipsis"/>.</summary>
    public TextStyle ClampLines(int maxLines, string ellipsis = "…") => this with { MaxLines = maxLines, Ellipsis = ellipsis ?? "" };

    /// <summary>The same style where a line may break after any character (or, with false, only between words).</summary>
    public TextStyle WithBreakAnywhere(bool anywhere = true) => this with { BreakAnywhere = anywhere };

    /// <summary>The same style with the given reading direction.</summary>
    public TextStyle WithDirection(TextDirection direction) => this with { Direction = direction };

    /// <summary>Switches an OpenType feature on, e.g. <c>EnableFontFeature(FontFeatures.SmallCapitals)</c>.</summary>
    public TextStyle EnableFontFeature(string tag) => WithFeature(tag, true);

    /// <summary>Switches an OpenType feature off, e.g. <c>DisableFontFeature(FontFeatures.StandardLigatures)</c>.</summary>
    public TextStyle DisableFontFeature(string tag) => WithFeature(tag, false);

    private TextStyle WithFeature(string tag, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (tag.Length != 4)
            throw new ArgumentException($"An OpenType feature tag has 4 characters, got '{tag}'.", nameof(tag));
        var features = new List<(string, bool)>();
        if (FontFeatures is { } existing)
            foreach (var feature in existing)
                if (feature.Tag != tag)
                    features.Add(feature);
        features.Add((tag, enabled));
        return this with { FontFeatures = features };
    }
}

/// <summary>A part of a paragraph with a single style.</summary>
public readonly record struct TextSpan(string Text, TextStyle Style)
{
    /// <summary>Link target of this part: a URI, or the name of a section when <see cref="IsSectionLink"/> is set.</summary>
    public string? Link { get; init; }

    /// <summary><see cref="Link"/> is the name of a section of this document (<see cref="Box.Section"/>).</summary>
    public bool IsSectionLink { get; init; }

    /// <summary>An element placed in the line instead of text (the text is then ignored).</summary>
    internal Layout.InlineElement? Inline { get; init; }
}

/// <summary>Horizontal alignment of paragraph lines.</summary>
public enum TextAlignment
{
    /// <summary>Lines start at the left edge.</summary>
    Left,
    /// <summary>Lines are centered.</summary>
    Center,
    /// <summary>Lines end at the right edge.</summary>
    Right,

    /// <summary>Both sides: spaces are stretched so the line fills the width (except the last line of the paragraph).</summary>
    Justify,

    /// <summary>The side where reading starts: left, or right in right-to-left text.</summary>
    Start,

    /// <summary>The side where reading ends: right, or left in right-to-left text.</summary>
    End,
}
