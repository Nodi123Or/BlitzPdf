using BlitzPdf.Fonts;

namespace BlitzPdf.Text;

[Flags]
internal enum GlyphFlags : byte
{
    None = 0,
    /// <summary>Space (may hang at the end of a line, stretched by justify).</summary>
    Space = 1,
    /// <summary>The line may break AFTER this glyph.</summary>
    BreakAfter = 2,
    /// <summary>Mandatory break ('\n'); the glyph is not drawn and has no width.</summary>
    Newline = 4,
    /// <summary>
    /// Soft hyphen (U+00AD): invisible and without width inside a line; a line may break after it, and only then
    /// it is drawn (as a hyphen) and counts in the width of that line.
    /// </summary>
    SoftHyphen = 8,
    /// <summary>The glyph belongs to the one before it (same cluster, or a mark): a word broken by characters never breaks here.</summary>
    NoBreakBefore = 16,
    /// <summary>An invisible character (zero width space, joiner, control character): it guides the line breaks, but has no width and is not drawn.</summary>
    Invisible = 32,
    /// <summary>A tab that moves to a <see cref="TabStop"/>: a run of its own, whose width is known only on its line (<see cref="TextLayout.Tabs"/>).</summary>
    Tab = 64,
}

/// <summary>A single shaped glyph. Widths are in pt.</summary>
internal struct ShapedGlyph
{
    // 8 bytes per character (the bulk of allocations for long paragraphs). The width is not stored but computed from
    // the run (ShapedParagraph.Advance), with the same expression as during shaping, so the double is identical.
    // The run is not stored either: runs are consecutive ranges of glyphs (ShapedParagraph.RunAt).

    private uint _codePointAndFlags; // code point (21 bits) | flags in the top byte

    /// <summary>A glyph without kerning.</summary>
    public ShapedGlyph(int codePoint, GlyphFlags flags, ushort glyph)
    {
        _codePointAndFlags = (uint)codePoint | (uint)flags << 24;
        Glyph = glyph;
    }

    public int CodePoint
    {
        readonly get => (int)(_codePointAndFlags & 0xFFFFFF);
        set => _codePointAndFlags = _codePointAndFlags & 0xFF000000 | (uint)value;
    }

    public GlyphFlags Flags
    {
        readonly get => (GlyphFlags)(_codePointAndFlags >> 24);
        set => _codePointAndFlags = _codePointAndFlags & 0xFFFFFF | (uint)value << 24;
    }

    public ushort Glyph;

    /// <summary>
    /// Kerning towards the NEXT glyph in font units (already included in <see cref="ShapedParagraph.Advance"/>);
    /// does not apply at the end of a line. In pt: <see cref="ShapedParagraph.Kern"/> (the same double as during shaping).
    /// </summary>
    public short KernUnits;
}

/// <summary>Consecutive glyphs of the same font and style (the drawing unit: one Tf + TJ).</summary>
internal sealed class GlyphRun
{
    /// <summary>Font size factor of superscript and subscript.</summary>
    private const double SmallScale = 0.62;

    public GlyphRun(FontFace face, TextStyle style, string? link = null, bool sectionLink = false)
    {
        Face = face;
        Style = style;
        Link = link;
        IsSectionLink = sectionLink;

        var size = style.FontSize;
        var natural = size / face.UnitsPerEm;
        if (style.Position != TextPosition.Normal)
        {
            // Smaller glyphs on a shifted baseline; the line keeps the height of normal text.
            BaselineShift = style.Position == TextPosition.Superscript ? size * 0.34 : -size * 0.14;
            size *= SmallScale;
        }
        FontSize = size;
        Scale = size / face.UnitsPerEm;
        LetterSpacing = style.LetterSpacing * size;
        WordSpacing = style.WordSpacing * size;
        Ascent = face.Ascender * Scale + BaselineShift;
        Descent = -face.Descender * Scale - BaselineShift;
        LineHeight = style.LineHeight is { } m
            ? m * style.FontSize
            : (face.Ascender - face.Descender + face.LineGap) * natural;
        HasExtras = style.Underline || style.Strikethrough || style.Overline || link is not null;
    }

    /// <summary>A run that holds one element placed in the line (<see cref="Inline"/>): its "glyph" is as wide as the element.</summary>
    public GlyphRun(FontFace face, TextStyle style, Layout.InlineElement inline, double width, double height) : this(face, style)
    {
        Inline = inline;
        InlineHeight = height;
        // Advance = glyph advance × Scale + LetterSpacing: with a zero scale the advance is exactly the element's width.
        var textAscent = Ascent;
        var textDescent = Descent;
        Scale = 0;
        LetterSpacing = width;
        WordSpacing = 0;
        BaselineShift = 0;
        HasExtras = false;
        switch (inline.Alignment)
        {
            case InlineAlignment.AboveBaseline:
                Ascent = height;
                Descent = 0;
                break;
            case InlineAlignment.Bottom:
                Ascent = height - textDescent;
                Descent = textDescent;
                break;
            case InlineAlignment.Top:
                Ascent = textAscent;
                Descent = height - textAscent;
                break;
            default:
                // The middle of the element at the middle of the text (between ascent and descent).
                Ascent = (textAscent - textDescent) / 2 + height / 2;
                Descent = height - Ascent;
                break;
        }
        LineHeight = Math.Max(LineHeight, height);
    }

    public FontFace Face { get; }
    public TextStyle Style { get; }

    /// <summary>The size the glyphs are drawn at (smaller than the style's size for superscript and subscript).</summary>
    public double FontSize { get; }

    /// <summary>pt per font unit.</summary>
    public double Scale { get; }

    /// <summary>Letter spacing in pt.</summary>
    public double LetterSpacing { get; }

    /// <summary>Extra width of a space in pt.</summary>
    public double WordSpacing { get; }

    public double Ascent { get; }
    public double Descent { get; }

    /// <summary>Line height for this run (natural or from <see cref="TextStyle.LineHeight"/>).</summary>
    public double LineHeight { get; }

    /// <summary>How far the baseline of this run is raised above the line's baseline (superscript), in pt.</summary>
    public double BaselineShift { get; }

    /// <summary>Link target of this run (URI or section name).</summary>
    public string? Link { get; }

    public bool IsSectionLink { get; }

    /// <summary>The run has decorations or a link: its width is needed after the glyphs are written.</summary>
    public bool HasExtras { get; }

    /// <summary>The run is one tab.</summary>
    public bool IsTab { get; init; }

    /// <summary>The element this run stands for, instead of glyphs.</summary>
    public Layout.InlineElement? Inline { get; }

    public double InlineHeight { get; }

    /// <summary>This run as an array of one (the runs of most paragraphs), created once.</summary>
    public GlyphRun[] AsArray => _asArray ??= [this];

    private GlyphRun[]? _asArray;
}

/// <summary>
/// A paragraph after shaping: glyphs with widths (cmap + GPOS kerning + fallback fonts) and
/// break opportunities. It does not depend on the width, so it is shaped once and broken for any width.
/// </summary>
internal class ShapedParagraph
{
    /// <param name="runEnds">End (exclusive) of the glyphs of each run; not needed for at most one run.</param>
    public ShapedParagraph(ShapedGlyph[] glyphs, int count, GlyphRun[] runs, GlyphRun defaultRun, int[]? runEnds = null)
    {
        if (runs.Length > 1 && (runEnds is null || runEnds.Length != runs.Length))
            throw new ArgumentException("A paragraph of several runs needs the end of each run.", nameof(runEnds));
        Glyphs = glyphs;
        Count = count;
        Runs = runs;
        DefaultRun = defaultRun;
        _runEnds = runs.Length > 1 ? runEnds : null;
    }

    private readonly int[]? _runEnds;

    public ShapedGlyph[] Glyphs { get; }
    public int Count { get; }
    public GlyphRun[] Runs { get; }

    /// <summary>Some run paints a background behind its text (drawn in a separate pass before the glyphs).</summary>
    public bool HasBackground { get; init; }

    /// <summary>Set for bidirectional or complex-script text and text with OpenType features; null for plain text.</summary>
    public virtual ComplexGlyphs? Complex => null;

    /// <summary>Width in pt of the soft hyphen <paramref name="index"/> when it ends a line.</summary>
    public double HyphenAdvance(int index)
    {
        var run = Runs[RunAt(index)];
        return run.Face.GetAdvance(Glyphs[index].Glyph) * run.Scale + run.LetterSpacing;
    }

    /// <summary>Index of the run of glyph <paramref name="index"/> (runs are consecutive ranges of glyphs).</summary>
    public int RunAt(int index)
    {
        var ends = _runEnds;
        if (ends is null)
            return 0;
        // The first run that ends after the glyph.
        int low = 0, high = ends.Length - 1;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (ends[middle] > index)
                high = middle;
            else
                low = middle + 1;
        }
        return low;
    }

    /// <summary>Index of the first glyph of run <paramref name="run"/>.</summary>
    public int RunStart(int run) => run == 0 || _runEnds is null ? 0 : _runEnds[run - 1];

    /// <summary>Index after the last glyph of run <paramref name="run"/>.</summary>
    public int RunEnd(int run) => _runEnds is { } ends ? ends[run] : Count;

    /// <summary>Metrics for an empty paragraph or an empty line (style of the first span).</summary>
    public GlyphRun DefaultRun { get; }

    public ReadOnlySpan<ShapedGlyph> Span => Glyphs.AsSpan(0, Count);

    /// <summary>
    /// Full width of glyph <paramref name="index"/> in pt: advance + letter spacing + kerning towards
    /// the next glyph; '\n' has no width.
    /// </summary>
    public double Advance(int index)
    {
        ref readonly var g = ref Glyphs[index];
        var flags = g.Flags;
        if ((flags & (GlyphFlags.Newline | GlyphFlags.SoftHyphen | GlyphFlags.Invisible | GlyphFlags.Tab)) != 0)
            return 0;
        var run = Runs[RunAt(index)];
        var advance = run.Face.GetAdvance(g.Glyph) * run.Scale + run.LetterSpacing;
        if (g.KernUnits != 0)
            advance += g.KernUnits * run.Scale;
        if ((flags & GlyphFlags.Space) != 0)
            advance += run.WordSpacing;
        return advance;
    }

    /// <summary>Kerning of glyph <paramref name="index"/> towards the next one, in pt.</summary>
    public double Kern(int index)
    {
        ref readonly var g = ref Glyphs[index];
        return g.KernUnits == 0 ? 0 : g.KernUnits * Runs[RunAt(index)].Scale;
    }
}

/// <summary>A paragraph shaped by <see cref="ComplexTextShaper"/> (a class of its own keeps plain paragraphs small).</summary>
internal sealed class ComplexShapedParagraph(ShapedGlyph[] glyphs, int count, GlyphRun[] runs, GlyphRun defaultRun, int[]? runEnds, ComplexGlyphs complex)
    : ShapedParagraph(glyphs, count, runs, defaultRun, runEnds)
{
    public override ComplexGlyphs Complex { get; } = complex;
}
