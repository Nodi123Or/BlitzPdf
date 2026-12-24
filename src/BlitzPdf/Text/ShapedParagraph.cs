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
internal sealed class GlyphRun(FontFace face, TextStyle style)
{
    public FontFace Face { get; } = face;
    public TextStyle Style { get; } = style;
    public double FontSize => Style.FontSize;

    /// <summary>pt per font unit.</summary>
    public double Scale { get; } = style.FontSize / face.UnitsPerEm;

    /// <summary>Letter spacing in pt.</summary>
    public double LetterSpacing { get; } = style.LetterSpacing * style.FontSize;

    public double Ascent => Face.Ascender * Scale;
    public double Descent => -Face.Descender * Scale;

    /// <summary>This run as an array of one (the runs of most paragraphs), created once.</summary>
    public GlyphRun[] AsArray => _asArray ??= [this];

    private GlyphRun[]? _asArray;

    /// <summary>Line height for this run (natural or from <see cref="TextStyle.LineHeight"/>).</summary>
    public double LineHeight => Style.LineHeight is { } m
        ? m * FontSize
        : (Face.Ascender - Face.Descender + Face.LineGap) * Scale;
}

/// <summary>
/// A paragraph after shaping: glyphs with widths (cmap + GPOS kerning + fallback fonts) and
/// break opportunities. It does not depend on the width, so it is shaped once and broken for any width.
/// </summary>
internal sealed class ShapedParagraph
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
        if ((g.Flags & GlyphFlags.Newline) != 0)
            return 0;
        var run = Runs[RunAt(index)];
        var advance = run.Face.GetAdvance(g.Glyph) * run.Scale + run.LetterSpacing;
        if (g.KernUnits != 0)
            advance += g.KernUnits * run.Scale;
        return advance;
    }

    /// <summary>Kerning of glyph <paramref name="index"/> towards the next one, in pt.</summary>
    public double Kern(int index)
    {
        ref readonly var g = ref Glyphs[index];
        return g.KernUnits == 0 ? 0 : g.KernUnits * Runs[RunAt(index)].Scale;
    }
}
