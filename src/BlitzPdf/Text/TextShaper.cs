using System.Globalization;
using System.Text;
using BlitzPdf.Fonts;

namespace BlitzPdf.Text;

/// <summary>
/// Converts spans into glyphs: font selection (with per-character fallback), cmap, GPOS kerning,
/// letter spacing and break opportunities (simplified UAX #14).
/// </summary>
/// <remarks>
/// Kerning is applied only within the same run (same font and style):
/// each span is shaped separately. Ligatures (GSUB) are not in v1.
/// </remarks>
internal static class TextShaper
{
    public static ShapedParagraph Shape(ReadOnlySpan<TextSpan> spans, FontLibrary library)
    {
        var totalChars = 0;
        for (var s = 0; s < spans.Length; s++)
            totalChars += spans[s].Text.Length;

        var glyphs = new ShapedGlyph[Math.Max(totalChars, 1)];
        var runs = t_runs ??= new List<GlyphRun>(8);
        runs.Clear();
        var runStarts = t_runStarts ??= new List<int>(8);
        runStarts.Clear();
        var runStart = 0; // first glyph of the current run
        var count = 0;
        GlyphRun? defaultRun = null;
        var anyBackground = false;
        var breakAnywhere = false;

        for (var s = 0; s < spans.Length; s++)
        {
            var span = spans[s];
            var style = span.Style;
            var primary = library.Get(style.FontFamily, style.FontWeight, style.Italic);
            defaultRun ??= RunFor(primary, style);
            anyBackground |= style.BackgroundColor is not null;
            // Asked-for OpenType features and right-to-left text are shaped by the full engine.
            if (style.FontFeatures is not null || style.Direction == TextDirection.RightToLeft)
                return Complex(spans, library, runs);

            if (span.Inline is { } inline)
            {
                // One "glyph" as wide as the element, in a run of its own.
                runs.Add(new GlyphRun(primary, style, inline, inline.Width, inline.Height));
                runStarts.Add(count);
                runStart = count;
                if (count == glyphs.Length)
                    Array.Resize(ref glyphs, count + 8);
                glyphs[count++] = new ShapedGlyph(0xFFFC, GlyphFlags.None, 0);
                continue;
            }

            GlyphRun? run = null;
            var text = span.Text;
            var ascii = primary.AsciiGlyphs;
            var spanStart = count;

            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                int cp = c;
                // Fast path: printable ASCII in the primary font (the vast majority of characters).
                if (c is >= ' ' and <= '~' && run is not null && run.Face == primary)
                {
                    var g = ascii[c];
                    if (g != 0)
                    {
                        ref var previous = ref glyphs[count - 1]; // run != null, so there is a previous glyph
                        if (count > runStart && (previous.Flags & (GlyphFlags.Newline | GlyphFlags.SoftHyphen | GlyphFlags.Invisible)) == 0)
                            previous.KernUnits = checked((short)primary.GetKerning(previous.Glyph, g));
                        glyphs[count++] = new ShapedGlyph(c, c == ' ' ? GlyphFlags.Space : GlyphFlags.None, g);
                        continue;
                    }
                }
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    cp = char.ConvertToUtf32(c, text[++i]);
                if (c == '\r' && NextCharacter(spans, s, i) == '\n')
                    continue; // CR LF is one line break, also when the parts of the text meet between the two

                if (IsLineBreak(c))
                {
                    run ??= StartRun(primary);
                    glyphs[count++] = new ShapedGlyph { Glyph = 0, CodePoint = '\n', Flags = GlyphFlags.Newline };
                    continue;
                }

                if (c == '\t')
                {
                    if (spans[0].Style.HasTabs)
                    {
                        runs.Add(new GlyphRun(primary, style, span.Link, span.IsSectionLink) { IsTab = true });
                        runStarts.Add(count);
                        runStart = count;
                        run = null; // the text after it starts a run of its own
                        glyphs[count++] = new ShapedGlyph('\t', GlyphFlags.Tab | GlyphFlags.BreakAfter, 0);
                        continue;
                    }
                    cp = ' ';
                }

                if (cp == 0x00AD)
                {
                    // Soft hyphen: no width and not drawn, unless the line breaks after it (LineBreaker, TextRenderer).
                    run ??= StartRun(primary);
                    var hyphen = run.Face.GetGlyphId('-');
                    if (hyphen == 0)
                        hyphen = run.Face.GetGlyphId(0x2010);
                    glyphs[count++] = new ShapedGlyph(0x00AD, GlyphFlags.SoftHyphen | GlyphFlags.BreakAfter, hyphen);
                    continue;
                }

                // Emoji of several characters, and scripts that join, reorder or run right to left (never reached by Latin, Greek or Cyrillic text).
                if (cp >= 0x0590 && (ComplexTextShaper.IsComplex(cp) || EmojiSequence.IsPart(cp) || (cp == 0x200D && i > 0 && text[i - 1] >= 0x2190)))
                    return Complex(spans, library, runs);

                var face = primary;
                var glyph = primary.GetGlyphId(cp);
                if (glyph == 0 && !IsIgnorable(cp))
                {
                    var fallback = FindFallback(library, style, cp);
                    if (fallback is not null)
                    {
                        face = fallback;
                        glyph = fallback.GetGlyphId(cp);
                    }
                    else if (library.ThrowOnMissingGlyphs)
                    {
                        throw new MissingGlyphException(cp, primary.FamilyName);
                    }
                }

                if (cp == 0x200B || (glyph == 0 && IsIgnorable(cp)))
                {
                    // Nothing to show: drawn, it would be an empty box and stay in the copied text.
                    run ??= StartRun(primary);
                    glyphs[count++] = new ShapedGlyph(cp, GlyphFlags.Invisible, 0);
                    continue;
                }

                if (run is null || run.Face != face)
                    run = StartRun(face);

                // Kerning with the previous glyph of the same run.
                if (count > runStart)
                {
                    ref var prev = ref glyphs[count - 1];
                    if ((prev.Flags & (GlyphFlags.Newline | GlyphFlags.SoftHyphen | GlyphFlags.Invisible)) == 0)
                    {
                        var units = face.GetKerning(prev.Glyph, glyph);
                        if (units != 0)
                            prev.KernUnits = checked((short)units); // GPOS XAdvance is int16
                    }
                }

                var flags = cp is ' ' or '\u3000' or '\u2002' or '\u2003' or '\u2009' ? GlyphFlags.Space : GlyphFlags.None;
                glyphs[count++] = new ShapedGlyph
                {
                    Glyph = glyph,
                    CodePoint = cp,
                    Flags = flags,
                };
            }

            if (style.BreakAnywhere)
            {
                breakAnywhere = true;
                for (var k = spanStart; k < count; k++)
                    glyphs[k].Flags |= GlyphFlags.BreakAfter;
            }

            GlyphRun StartRun(FontFace face)
            {
                var created = span.Link is null ? RunFor(face, style) : new GlyphRun(face, style, span.Link, span.IsSectionLink);
                runs.Add(created);
                runStarts.Add(count);
                runStart = count;
                return created;
            }
        }
        _ = breakAnywhere;

        defaultRun ??= new GlyphRun(library.Get(FontLibrary.DefaultFamily), TextStyle.Default);
        MarkBreakOpportunities(glyphs, count);
        ShapedParagraph result;
        if (runs.Count == 0)
        {
            result = new ShapedParagraph(glyphs, count, [], defaultRun) { HasBackground = anyBackground };
        }
        else if (runs.Count == 1)
        {
            result = new ShapedParagraph(glyphs, count, runs[0].AsArray, defaultRun) { HasBackground = anyBackground };
        }
        else
        {
            // A run ends where the next one starts.
            var runEnds = new int[runs.Count];
            for (var r = 0; r < runEnds.Length; r++)
                runEnds[r] = r + 1 < runEnds.Length ? runStarts[r + 1] : count;
            result = new ShapedParagraph(glyphs, count, [.. runs], defaultRun, runEnds) { HasBackground = anyBackground };
        }
        runs.Clear(); // do not keep fonts and styles alive
        return result;
    }

    /// <summary>
    /// Characters that always end a line (UAX #14, classes BK, CR, LF and NL): LF, CR, vertical tab, form feed, NEL and
    /// the line and paragraph separators.
    /// </summary>
    internal static bool IsLineBreak(char c) => c is >= '\n' and <= '\r' or '\u0085' or '\u2028' or '\u2029';

    /// <summary>The character after position <paramref name="index"/> of a part, or the first one of the next part; '\0' = none.</summary>
    internal static char NextCharacter(ReadOnlySpan<TextSpan> spans, int part, int index)
    {
        if (index + 1 < spans[part].Text.Length)
            return spans[part].Text[index + 1];
        for (var s = part + 1; s < spans.Length && spans[s].Inline is null; s++)
            if (spans[s].Text.Length > 0)
                return spans[s].Text[0];
        return '\0';
    }

    private static ShapedParagraph Complex(ReadOnlySpan<TextSpan> spans, FontLibrary library, List<GlyphRun> runs)
    {
        runs.Clear(); // do not keep fonts and styles alive
        return ComplexTextShaper.Shape(spans, library);
    }

    /// <summary>The first font that has the character: the style's own fallbacks, then the library's.</summary>
    internal static FontFace? FindFallback(FontLibrary library, TextStyle style, int codePoint)
    {
        if (style.FontFallbacks is { } families)
        {
            foreach (var family in families)
            {
                var face = library.Get(family, style.FontWeight, style.Italic);
                if (face.HasGlyph(codePoint))
                    return face;
            }
        }
        return library.FindFallback(codePoint, style.FontWeight, style.Italic);
    }

    /// <summary>
    /// The run for a font and style. Runs are immutable, and paragraphs of one document share a few style objects,
    /// so the last runs of this thread are reused instead of creating one per paragraph.
    /// </summary>
    internal static GlyphRun RunFor(FontFace face, TextStyle style)
    {
        var recent = t_recentRuns ??= new GlyphRun?[8];
        foreach (var run in recent)
        {
            if (run is null)
                break;
            if (ReferenceEquals(run.Style, style) && run.Face == face)
                return run;
        }
        var created = new GlyphRun(face, style);
        recent[t_nextRun++ & 7] = created;
        return created;
    }

    [ThreadStatic]
    private static GlyphRun?[]? t_recentRuns;

    [ThreadStatic]
    private static int t_nextRun;

    [ThreadStatic]
    private static List<GlyphRun>? t_runs;

    [ThreadStatic]
    private static List<int>? t_runStarts;

    /// <summary>
    /// Simplified UAX #14: break after spaces, after hyphens between letters, after '/', '?', '!'
    /// and em dashes; never inside a word, before punctuation or after an opening bracket. Chinese and Japanese text has
    /// rules of its own (<see cref="CjkLineBreak"/>).
    /// </summary>
    internal static void MarkBreakOpportunities(ShapedGlyph[] g, int count)
    {
        for (var i = 0; i < count - 1; i++)
        {
            var cp = g[i].CodePoint;
            var next = g[i + 1].CodePoint;
            // Letters, digits and most punctuation never allow a break: only a space, '!', '-', '/', '?' (all up to
            // '?') and the dashes and spaces from U+2000 on can. Chinese and Japanese characters can, on either side.
            if (cp is > '?' and < 0x2000 && next < 0x2E80)
                continue;
            if (CjkLineBreak.MayApply(cp, next) && (g[i].Flags & (GlyphFlags.Space | GlyphFlags.Newline)) == 0
                && CjkLineBreak.Between(cp, next) is { } between)
            {
                if (between && (g[i + 1].Flags & (GlyphFlags.Space | GlyphFlags.Newline)) == 0)
                    g[i].Flags |= GlyphFlags.BreakAfter;
                continue;
            }
            if (cp is > '?' and < 0x2000)
                continue;
            var nextIsSpace = (g[i + 1].Flags & GlyphFlags.Space) != 0;
            var allowed = false;

            if ((g[i].Flags & GlyphFlags.Space) != 0)
            {
                allowed = !nextIsSpace && next != '\n';                      // LB18: after a space
            }
            else if (cp is '-' or '\u2010' or '\u2013')                       // HY/BA: hyphen, en dash
            {
                var prev = i > 0 ? g[i - 1].CodePoint : ' ';
                allowed = IsLetter(prev) && !nextIsSpace && !IsDigit(next) && !IsClosing(next) && !IsInfixPunctuation(next);
            }
            else if (cp is '\u2014')                                          // B2: em dash
            {
                allowed = !nextIsSpace && next != '\u2014'; // a dash made of two characters stays whole
            }
            else if (cp is '?' or '!')                                        // EX: after '?'/'!' (e.g. URL "a?id=1")
            {
                allowed = !nextIsSpace && !IsClosing(next) && !IsInfixPunctuation(next);
            }
            else if (cp is '/')                                               // SY: after '/', except before a number
            {
                allowed = !nextIsSpace && !IsDigit(next) && !IsClosing(next) && !IsInfixPunctuation(next);
            }
            else if (cp is '\u200B')                                          // ZWSP
            {
                allowed = true;
            }

            if (allowed)
                g[i].Flags |= GlyphFlags.BreakAfter;
        }
    }

    private static bool IsLetter(int cp) => cp <= 0xFFFF ? char.IsLetter((char)cp) : Rune.IsLetter(new Rune(cp));

    private static bool IsDigit(int cp) => cp is >= '0' and <= '9';

    private static bool IsClosing(int cp) => cp is ')' or ']' or '}' or '»' or '”' or '’';

    private static bool IsInfixPunctuation(int cp) => cp is '.' or ',' or ':' or ';' or '!' or '?';

    /// <summary>Control and invisible characters for which no fallback font is looked up.</summary>
    internal static bool IsIgnorable(int cp) =>
        cp < 0x20 || cp is >= 0x7F and < 0xA0 or 0x200B or 0x200C or 0x200D or 0xFEFF or 0x00AD
            or >= 0xFE00 and <= 0xFE0F or >= 0xE0000 and <= 0xE0FFF || // variation selectors, tags
        (cp <= 0xFFFF && CharUnicodeInfo.GetUnicodeCategory((char)cp) == UnicodeCategory.Format);
}
