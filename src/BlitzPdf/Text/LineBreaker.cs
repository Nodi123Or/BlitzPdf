using BlitzPdf.Fonts;

namespace BlitzPdf.Text;

/// <summary>A single line of a paragraph. Indices refer to <see cref="ShapedParagraph.Glyphs"/>.</summary>
internal readonly record struct TextLine
{
    /// <summary>The first glyph of the line.</summary>
    public required int Start { get; init; }

    /// <summary>End of the line (exclusive), including trailing spaces and '\n'.</summary>
    public required int End { get; init; }

    /// <summary>End of the visible part (without trailing spaces and '\n'); drawing and measuring stop here.</summary>
    public required int VisibleEnd { get; init; }

    /// <summary>Width of the visible part in pt (without kerning towards the glyph on the next line).</summary>
    public required double Width { get; init; }

    /// <summary>Distance from the top of the line to the baseline.</summary>
    public required double Baseline { get; init; }

    public required double Height { get; init; }

    /// <summary>The line ends with a mandatory break or the end of the paragraph (justify does not stretch it).</summary>
    public required bool IsHardEnd { get; init; }

    /// <summary>Number of spaces within the visible part (for justify).</summary>
    public required int SpaceCount { get; init; }
}

/// <summary>Result of laying out a paragraph for a single width.</summary>
internal sealed class TextLayout(ShapedParagraph paragraph, TextLine[] lines, double maxWidth)
{
    public ShapedParagraph Paragraph { get; } = paragraph;
    public TextLine[] Lines { get; } = lines;

    /// <summary>The width it was laid out for (the line-break limit).</summary>
    public double MaxWidth { get; } = maxWidth;

    /// <summary>Width of the widest line.</summary>
    public double Width { get; } = MaxWidthOf(lines);

    public double Height { get; } = HeightOf(lines);

    private static double MaxWidthOf(TextLine[] lines)
    {
        var max = 0.0;
        for (var i = 0; i < lines.Length; i++)
            max = i == 0 ? lines[i].Width : Math.Max(max, lines[i].Width);
        return max;
    }

    private static double HeightOf(TextLine[] lines)
    {
        var sum = 0.0;
        foreach (var line in lines)
            sum += line.Height;
        return sum;
    }
}

/// <summary>
/// Greedy line breaking:
/// <list type="number">
/// <item>A line is filled while content fits; trailing spaces "hang" (they do not count towards the width).</item>
/// <item>A width "fits" if <c>floor(width × 100) / 100 ≤ max</c>.</item>
/// <item>When a character does not fit, the line breaks at the last break opportunity, EXCEPT when the word is too long
///   (wider than the whole line) and at least 2 of its characters are already on the line, or the line has no other words:
///   then the word is broken by characters and fills the current line.</item>
/// </list>
/// </summary>
internal static class LineBreaker
{
    /// <summary>Tolerance for width checks (e.g. a word on an empty line).</summary>
    private const double Epsilon = 1e-4;

    /// <summary>The width is rounded down to 2 decimals before comparing it with the maximum.</summary>
    private static bool Overflows(double width, double maxWidth) => Math.Floor(width * 100) / 100 > maxWidth;

    public static TextLayout Layout(ShapedParagraph paragraph, double maxWidth)
    {
        var g = paragraph.Glyphs;
        var count = paragraph.Count;
        if (count == 0)
            return new TextLayout(paragraph, [EmptyLine(paragraph, 0)], maxWidth);

        // Per-thread scratch list: the result is just an array of the exact length.
        var lines = t_lines ??= new List<TextLine>(16);
        lines.Clear();

        var runs = paragraph.Runs;
        var singleRun = runs.Length == 1;
        // A width up to this limit cannot overflow after rounding down, so the exact check is skipped for it.
        var certainFit = maxWidth - 1e-6;
        // The run of the glyph being scanned, with its range of glyphs (a line can start before the previous one ended).
        int runFirst = 0, runEnd = 0;
        FontFace? face = null;
        double scale = 0, letterSpacing = 0;

        var start = 0;
        while (start < count)
        {
            var width = 0.0;          // width up to and including glyph i (without the kern of the last one)
            var lastBreak = -1;       // the last glyph AFTER which a break is allowed
            var end = -1;
            var hard = false;
            var visibleEnd = start;   // after the last non-space glyph, with the width and spaces up to there
            var visibleWidth = 0.0;
            var visibleSpaces = 0;
            var spaces = 0;
            // The visible part as it was at the last break opportunity (the line ends there when it breaks at a word).
            var breakVisibleEnd = start;
            var breakVisibleWidth = 0.0;
            var breakVisibleSpaces = 0;

            for (var i = start; i < count; i++)
            {
                ref readonly var glyph = ref g[i];
                var flags = glyph.Flags;

                if ((flags & GlyphFlags.Newline) != 0)
                {
                    end = i + 1;
                    hard = true;
                    break;
                }

                if (i >= runEnd || i < runFirst)
                {
                    var runIndex = paragraph.RunAt(i);
                    runFirst = paragraph.RunStart(runIndex);
                    runEnd = paragraph.RunEnd(runIndex);
                    var run = runs[runIndex];
                    face = run.Face;
                    scale = run.Scale;
                    letterSpacing = run.LetterSpacing;
                }

                var isSpace = (flags & GlyphFlags.Space) != 0;
                // The advance includes kerning towards the next glyph.
                // The same expression as ShapedParagraph.Advance, so the doubles are identical.
                // Without kerning the last term is 0, which changes nothing; a branch on it would be mispredicted.
                var advance = face!.GetAdvance(glyph.Glyph) * scale + letterSpacing + glyph.KernUnits * scale;
                if (!isSpace && i > start && !(width + advance <= certainFit) && Overflows(width + advance, maxWidth))
                {
                    var hasWords = lastBreak >= start;
                    var wordStart = hasWords ? lastBreak + 1 : start;
                    var tooLongWord = WordLength(paragraph, wordStart) > maxWidth && i - wordStart > 1;
                    if (hasWords && !tooLongWord)
                    {
                        end = lastBreak + 1;
                        visibleEnd = breakVisibleEnd;
                        visibleWidth = breakVisibleWidth;
                        visibleSpaces = breakVisibleSpaces;
                    }
                    else
                    {
                        end = i;
                    }
                    break;
                }

                width += advance;
                if (isSpace)
                {
                    spaces++;
                }
                else
                {
                    visibleEnd = i + 1;
                    visibleWidth = width;
                    visibleSpaces = spaces;
                }
                if ((flags & GlyphFlags.BreakAfter) != 0)
                {
                    lastBreak = i;
                    breakVisibleEnd = visibleEnd;
                    breakVisibleWidth = visibleWidth;
                    breakVisibleSpaces = visibleSpaces;
                }
            }

            if (end < 0)
            {
                end = count;
                hard = true;
            }

            // The visible part was summed while scanning and has one font: the sums are already known (the same doubles).
            lines.Add(singleRun && visibleEnd > start
                ? SingleRunLine(paragraph, start, end, visibleEnd, visibleWidth, visibleSpaces, hard)
                : MakeLine(paragraph, start, end, hard));
            start = end;

            // Text ending with '\n' has one more (empty) line.
            if (start == count && (g[count - 1].Flags & GlyphFlags.Newline) != 0)
                lines.Add(EmptyLine(paragraph, count - 1));
        }

        return new TextLayout(paragraph, [.. lines], maxWidth);
    }

    [ThreadStatic]
    private static List<TextLine>? t_lines;

    /// <summary>
    /// Word length for the "word too long" decision:
    /// glyphs are summed from the start of the word, stopping AT the glyph after which there is a break opportunity
    /// (hyphen, '/', the last character of the text) or at a space/newline, without counting it.
    /// </summary>
    private static double WordLength(ShapedParagraph p, int from)
    {
        var g = p.Glyphs;
        var count = p.Count;
        var length = 0.0;
        for (var i = from; i < count; i++)
        {
            if ((g[i].Flags & (GlyphFlags.Space | GlyphFlags.Newline | GlyphFlags.BreakAfter)) != 0 || i == count - 1)
                break;
            length += p.Advance(i);
        }
        return length;
    }

    private static TextLine MakeLine(ShapedParagraph p, int start, int end, bool hard)
    {
        var g = p.Glyphs;
        var visibleEnd = end;
        while (visibleEnd > start && (g[visibleEnd - 1].Flags & (GlyphFlags.Space | GlyphFlags.Newline)) != 0)
            visibleEnd--;

        var width = 0.0;
        var spaces = 0;
        double ascent = 0, descent = 0, height = 0;
        var lastRun = -1;
        var runEnd = start;
        for (var i = start; i < visibleEnd; i++)
        {
            width += p.Advance(i);
            if ((g[i].Flags & GlyphFlags.Space) != 0)
                spaces++;
            if (i >= runEnd)
            {
                lastRun = p.RunAt(i);
                runEnd = p.RunEnd(lastRun);
                var run = p.Runs[lastRun];
                ascent = Math.Max(ascent, run.Ascent);
                descent = Math.Max(descent, run.Descent);
                height = Math.Max(height, run.LineHeight);
            }
        }
        if (visibleEnd > start)
            width -= p.Kern(visibleEnd - 1);

        if (lastRun < 0) // a line made only of spaces / '\n'
        {
            var run = start < p.Count ? p.Runs[p.RunAt(start)] : p.DefaultRun;
            ascent = run.Ascent;
            descent = run.Descent;
            height = run.LineHeight;
        }

        return new TextLine
        {
            Start = start,
            End = end,
            VisibleEnd = visibleEnd,
            Width = width,
            Baseline = Baseline(ascent, descent, height),
            Height = height,
            IsHardEnd = hard,
            SpaceCount = spaces,
        };
    }

    private static TextLine SingleRunLine(ShapedParagraph p, int start, int end, int visibleEnd, double width, int spaces, bool hard)
    {
        var run = p.Runs[0];
        double ascent = Math.Max(0, run.Ascent), descent = Math.Max(0, run.Descent), height = Math.Max(0, run.LineHeight);
        return new TextLine
        {
            Start = start,
            End = end,
            VisibleEnd = visibleEnd,
            Width = width - p.Kern(visibleEnd - 1),
            Baseline = Baseline(ascent, descent, height),
            Height = height,
            IsHardEnd = hard,
            SpaceCount = spaces,
        };
    }

    private static TextLine EmptyLine(ShapedParagraph p, int index)
    {
        var run = p.DefaultRun;
        return new TextLine
        {
            Start = index,
            End = index,
            VisibleEnd = index,
            Width = 0,
            Baseline = Baseline(run.Ascent, run.Descent, run.LineHeight),
            Height = run.LineHeight,
            IsHardEnd = true,
            SpaceCount = 0,
        };
    }

    /// <summary>Extra line height (line-height) is split half above, half below the text.</summary>
    private static double Baseline(double ascent, double descent, double height) =>
        ascent + (height - ascent - descent) / 2;
}
