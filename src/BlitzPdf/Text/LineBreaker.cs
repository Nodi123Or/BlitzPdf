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

/// <summary>The text appended to the last line of a paragraph cut by <see cref="TextStyle.MaxLines"/>.</summary>
internal sealed class TextEllipsis(GlyphRun run, ushort[] glyphs, int[] codePoints, double width)
{
    public GlyphRun Run { get; } = run;
    public ushort[] Glyphs { get; } = glyphs;
    public int[] CodePoints { get; } = codePoints;
    public double Width { get; } = width;
}

/// <summary>Result of laying out a paragraph for a single width.</summary>
internal class TextLayout
{
    public TextLayout(ShapedParagraph paragraph, TextLine[] lines, double maxWidth, Dictionary<int, Tab>? tabs = null)
    {
        Tabs = tabs;
        Paragraph = paragraph;
        Lines = lines;
        MaxWidth = maxWidth;
        var width = 0.0;
        var height = 0.0;
        for (var i = 0; i < lines.Length; i++)
        {
            var lineWidth = lines[i].Width + IndentOf(i);
            width = i == 0 ? lineWidth : Math.Max(width, lineWidth);
            height += lines[i].Height;
        }
        Width = width;
        Height = height;
    }

    public ShapedParagraph Paragraph { get; }
    public TextLine[] Lines { get; }

    /// <summary>The width it was laid out for (the line-break limit).</summary>
    public double MaxWidth { get; }

    /// <summary>Width of the widest line (with its indentation).</summary>
    public double Width { get; }

    public double Height { get; }

    /// <summary>Drawn after the last line, when the paragraph was cut (null otherwise).</summary>
    public virtual TextEllipsis? Ellipsis => null;

    /// <summary>Width and leader of every tab, by the index of its glyph; null = none.</summary>
    public Dictionary<int, Tab>? Tabs { get; }

    public readonly record struct Tab(double Width, string? Leader);

    /// <summary>Indentation of line <paramref name="index"/> in pt (<see cref="TextStyle.FirstLineIndent"/>).</summary>
    public double IndentOf(int index)
    {
        var indent = Paragraph.DefaultRun.Style.FirstLineIndent;
        return indent == 0 ? 0 : IndentOf(indent, index == 0 || Lines[index - 1].IsHardEnd);
    }

    /// <summary>A positive indentation is for the first line of a paragraph, a negative one for all others.</summary>
    public static double IndentOf(double indent, bool isFirst) => Math.Max(0, isFirst ? indent : -indent);
}

/// <summary>A layout cut by <see cref="TextStyle.MaxLines"/>, with the text appended to its last line.</summary>
internal sealed class ClampedTextLayout(ShapedParagraph paragraph, TextLine[] lines, double maxWidth, TextEllipsis ellipsis, Dictionary<int, TextLayout.Tab>? tabs)
    : TextLayout(paragraph, lines, maxWidth, tabs)
{
    public override TextEllipsis? Ellipsis { get; } = ellipsis;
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
        // Paragraph-level settings come from the style of the first part.
        var paragraphStyle = paragraph.DefaultRun.Style;
        var indent = paragraphStyle.FirstLineIndent;
        var fullWidth = maxWidth;
        var paragraphStart = true;
        // The run of the glyph being scanned, with its range of glyphs (a line can start before the previous one ended).
        int runFirst = 0, runEnd = 0;
        FontFace? face = null;
        double scale = 0, letterSpacing = 0, wordSpacing = 0;
        Dictionary<int, TextLayout.Tab>? tabs = null;

        var start = 0;
        while (start < count)
        {
            // The first line of a paragraph (or, with a hanging indent, every other line) is narrower by the indentation.
            var lineIndent = indent != 0 ? TextLayout.IndentOf(indent, paragraphStart) : 0;
            maxWidth = lineIndent != 0 ? Math.Max(0, fullWidth - lineIndent) : fullWidth;
            // A width up to this limit cannot overflow after rounding down, so the exact check is skipped for it.
            var certainFit = maxWidth - 1e-6;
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

                if ((flags & (GlyphFlags.Newline | GlyphFlags.SoftHyphen | GlyphFlags.Invisible | GlyphFlags.Tab)) != 0)
                {
                    if ((flags & GlyphFlags.Newline) != 0)
                    {
                        end = i + 1;
                        hard = true;
                        break;
                    }
                    if ((flags & GlyphFlags.Invisible) != 0)
                    {
                        if ((flags & GlyphFlags.BreakAfter) != 0 && visibleEnd > start)
                        {
                            lastBreak = i;
                            breakVisibleEnd = visibleEnd;
                            breakVisibleWidth = visibleWidth;
                            breakVisibleSpaces = visibleSpaces;
                        }
                        continue;
                    }
                    if ((flags & GlyphFlags.Tab) != 0)
                    {
                        var tab = TabAt(paragraph, i, lineIndent + width, fullWidth);
                        if (i > start && Overflows(width + tab.Width, maxWidth))
                        {
                            end = lastBreak >= start ? lastBreak + 1 : i;
                            break; // the tab starts the next line
                        }
                        (tabs ??= [])[i] = tab;
                        width += tab.Width;
                        lastBreak = i;
                        visibleEnd = breakVisibleEnd = i + 1;
                        visibleWidth = breakVisibleWidth = width;
                        visibleSpaces = breakVisibleSpaces = spaces;
                        continue;
                    }
                    // Soft hyphen: nothing inside a line. The line may end here if the hyphen, drawn then, still fits.
                    var hyphenated = width + paragraph.HyphenAdvance(i);
                    if (i > start && !Overflows(hyphenated, maxWidth))
                    {
                        lastBreak = i;
                        breakVisibleEnd = i + 1;
                        breakVisibleWidth = hyphenated;
                        breakVisibleSpaces = spaces;
                    }
                    continue;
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
                    wordSpacing = run.WordSpacing;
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
                    var tooLongWord = i - wordStart > 1 && IsLongerThan(paragraph, wordStart, maxWidth);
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
                        // A cluster (a letter with its marks, a syllable) is never split.
                        while (end > start + 1 && (g[end].Flags & GlyphFlags.NoBreakBefore) != 0)
                            end--;
                        if (end < i)
                            visibleEnd = start; // the sums of the scan no longer hold: the line is measured again
                    }
                    break;
                }

                if (isSpace)
                {
                    spaces++;
                    width += advance + wordSpacing; // the same sum as ShapedParagraph.Advance
                }
                else
                {
                    width += advance;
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
            var line = singleRun && visibleEnd > start
                ? SingleRunLine(paragraph, start, end, visibleEnd, visibleWidth, visibleSpaces, hard)
                : MakeLine(paragraph, start, end, hard, tabs);
            lines.Add(line);
            paragraphStart = hard;
            start = end;

            // Text ending with '\n' has one more (empty) line.
            if (start == count && (g[count - 1].Flags & GlyphFlags.Newline) != 0)
                lines.Add(EmptyLine(paragraph, count - 1));
        }

        maxWidth = fullWidth;
        TextEllipsis? ellipsis = null;
        if (paragraphStyle.MaxLines is { } maxLines && lines.Count > maxLines)
            ellipsis = Clamp(paragraph, lines, maxLines, maxWidth, tabs);
        var spacing = paragraphStyle.ParagraphSpacing;
        if (spacing != 0)
        {
            // Space after every paragraph but the last one (the text itself is followed by the spacing of its container).
            for (var i = 0; i < lines.Count - 1; i++)
                if (lines[i].IsHardEnd)
                    lines[i] = lines[i] with { Height = lines[i].Height + spacing };
        }

        return ellipsis is null ? new TextLayout(paragraph, [.. lines], maxWidth, tabs) : new ClampedTextLayout(paragraph, [.. lines], maxWidth, ellipsis, tabs);
    }

    /// <summary>The width of the tab at glyph <paramref name="index"/>, which starts <paramref name="position"/> pt from the left edge of the text.</summary>
    private static TextLayout.Tab TabAt(ShapedParagraph p, int index, double position, double fullWidth)
    {
        const double Closest = 0.01; // a stop that the text has just reached is behind it
        var style = p.DefaultRun.Style;
        TabStop? stop = null;
        // A hanging indent is a stop of its own.
        if (-style.FirstLineIndent > position + Closest)
            stop = new TabStop(-style.FirstLineIndent);
        foreach (var candidate in style.TabStops ?? [])
        {
            if (Math.Min(candidate.Position, fullWidth) <= position + Closest)
                continue;
            if (stop is null || candidate.Position < stop.Position)
                stop = candidate;
            break; // they are in order
        }
        if (stop is null)
        {
            var run = p.Runs[p.RunAt(index)];
            return new TextLayout.Tab(run.Face.GetAdvance(run.Face.GetGlyphId(' ')) * run.Scale, null);
        }

        var room = Math.Min(stop.Position, fullWidth) - position;
        if (stop.Alignment == TabAlignment.Left)
            return new TextLayout.Tab(room, stop.Leader);
        var g = p.Glyphs;
        var following = 0.0;
        var last = index;
        for (var i = index + 1; i < p.Count && (g[i].Flags & (GlyphFlags.Tab | GlyphFlags.Newline)) == 0 && following < 2 * room; i++)
        {
            following += p.Advance(i);
            last = i;
        }
        for (; last > index && (g[last].Flags & GlyphFlags.Space) != 0; last--)
            following -= p.Advance(last); // spaces at the end hang over
        if (stop.Alignment == TabAlignment.Center)
            following /= 2;
        return new TextLayout.Tab(Math.Max(0, room - following), stop.Leader);
    }

    /// <summary>Keeps the first <paramref name="maxLines"/> lines and makes room for the ellipsis at the end of the last one.</summary>
    private static TextEllipsis? Clamp(ShapedParagraph p, List<TextLine> lines, int maxLines, double maxWidth, Dictionary<int, TextLayout.Tab>? tabs)
    {
        lines.RemoveRange(maxLines, lines.Count - maxLines);
        var last = lines[^1];
        var run = last.VisibleEnd > last.Start ? p.Runs[p.RunAt(last.VisibleEnd - 1)] : p.DefaultRun;
        if (run.Inline is not null)
            run = p.DefaultRun;

        var text = p.DefaultRun.Style.Ellipsis;
        if (text.Length > 0 && !run.Face.HasGlyph(char.ConvertToUtf32(text, 0)))
            text = "...";
        var glyphs = new List<ushort>(text.Length);
        var codePoints = new List<int>(text.Length);
        var width = 0.0;
        for (var i = 0; i < text.Length; i++)
        {
            var cp = char.ConvertToUtf32(text, i);
            if (char.IsHighSurrogate(text[i]))
                i++;
            var glyph = run.Face.GetGlyphId(cp);
            glyphs.Add(glyph);
            codePoints.Add(cp);
            width += run.Face.GetAdvance(glyph) * run.Scale + run.LetterSpacing;
        }

        // Glyphs are removed from the end of the line until the ellipsis fits.
        var limit = maxWidth - TextLayout.IndentOf(p.DefaultRun.Style.FirstLineIndent, lines.Count == 1 || lines[^2].IsHardEnd);
        var end = last.VisibleEnd;
        var line = MakeLine(p, last.Start, end, hard: true, tabs);
        while (end > last.Start && Overflows(line.Width + width, limit))
            line = MakeLine(p, last.Start, --end, hard: true, tabs);
        lines[^1] = line with { Width = line.Width + width, End = last.End };
        return glyphs.Count == 0 ? null : new TextEllipsis(run, [.. glyphs], [.. codePoints], width);
    }

    [ThreadStatic]
    private static List<TextLine>? t_lines;

    /// <summary>
    /// Word length for the "word too long" decision:
    /// glyphs are summed from the start of the word, stopping AT the glyph after which there is a break opportunity
    /// (hyphen, '/', the last character of the text) or at a space/newline, without counting it. The sum ends as soon as
    /// it is over the limit: this is asked for every line of a word that is many lines long.
    /// </summary>
    private static bool IsLongerThan(ShapedParagraph p, int from, double limit)
    {
        var g = p.Glyphs;
        var count = p.Count;
        var length = 0.0;
        for (var i = from; i < count; i++)
        {
            if ((g[i].Flags & (GlyphFlags.Space | GlyphFlags.Newline | GlyphFlags.BreakAfter)) != 0 || i == count - 1)
                break;
            length += p.Advance(i);
            if (length > limit)
                return true;
        }
        return false;
    }

    private static TextLine MakeLine(ShapedParagraph p, int start, int end, bool hard, Dictionary<int, TextLayout.Tab>? tabs)
    {
        var g = p.Glyphs;
        var visibleEnd = end;
        while (visibleEnd > start && (g[visibleEnd - 1].Flags & (GlyphFlags.Space | GlyphFlags.Newline)) != 0)
            visibleEnd--;

        var width = 0.0;
        var spaces = 0;
        var hasTab = false;
        double ascent = 0, descent = 0, height = 0;
        var lastRun = -1;
        var runEnd = start;
        for (var i = start; i < visibleEnd; i++)
        {
            width += p.Advance(i);
            if ((g[i].Flags & GlyphFlags.Space) != 0)
                spaces++;
            if (tabs is not null && (g[i].Flags & GlyphFlags.Tab) != 0)
            {
                width += tabs[i].Width;
                hasTab = true;
            }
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
        {
            width -= p.Kern(visibleEnd - 1);
            // A soft hyphen that ends the line is drawn.
            if (!hard && visibleEnd == end && (g[visibleEnd - 1].Flags & GlyphFlags.SoftHyphen) != 0)
                width += p.HyphenAdvance(visibleEnd - 1);
        }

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
            SpaceCount = hasTab ? 0 : spaces, // text at a tab stop is not moved by justification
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
