using System.Globalization;
using BlitzPdf.Fonts;
using BlitzPdf.Text.Shaping;

namespace BlitzPdf.Text;

/// <summary>
/// What a paragraph shaped by <see cref="ComplexTextShaper"/> has besides its glyphs. Glyphs are stored in logical
/// (reading) order; <see cref="Levels"/> give the order they are drawn in on a line.
/// </summary>
internal sealed class ComplexGlyphs
{
    /// <summary>Displacement of each glyph from the pen position, in font units (x right, y up).</summary>
    public required short[] XOffsets { get; init; }

    /// <inheritdoc cref="XOffsets"/>
    public required short[] YOffsets { get; init; }

    /// <summary>Bidi embedding level of each glyph (odd = right to left).</summary>
    public required byte[] Levels { get; init; }

    /// <summary>Index in <see cref="Text"/> of the first character each glyph came from.</summary>
    public required int[] Clusters { get; init; }

    /// <summary>The text of the paragraph (every line break as '\n', tabs as spaces, U+FFFC for an element in the line).</summary>
    public required string Text { get; init; }

    /// <summary>The base direction of the (first) paragraph is right to left.</summary>
    public bool RightToLeft { get; init; }

    /// <summary>Some glyph is drawn right to left: lines need reordering.</summary>
    public bool AnyRightToLeft { get; init; }

    /// <summary>Some glyph is displaced from the pen position (marks).</summary>
    public bool AnyOffset { get; init; }

    /// <summary>The characters of glyphs that stand for several characters (ligatures), by glyph index.</summary>
    public Dictionary<int, string>? Ligatures { get; init; }
}

/// <summary>
/// Shaping of text that needs more than cmap + kerning: right-to-left and bidirectional text (UAX #9), scripts whose
/// letters join or reorder (Arabic, Indic, Thai…) and OpenType features asked for by the style. Used only for
/// paragraphs that need it (<see cref="TextShaper"/> decides), so plain Latin text never pays for it.
/// </summary>
internal static class ComplexTextShaper
{
    /// <summary>Characters that make a paragraph take this path: right-to-left and joining/reordering scripts, bidi controls.</summary>
    public static bool IsComplex(int cp) =>
        cp < 0x10A0                                   // Hebrew, Arabic, Syriac, Thaana, N'Ko, Indic, Thai, Lao, Tibetan, Myanmar
        || cp is >= 0x1780 and < 0x18B0               // Khmer, Mongolian
        || cp is 0x200E or 0x200F
        || cp is >= 0x202A and <= 0x202E
        || cp is >= 0x2066 and <= 0x2069
        || cp is >= 0xFB1D and <= 0xFDFF              // Hebrew and Arabic presentation forms
        || cp is >= 0xFE70 and <= 0xFEFC
        || cp is >= 0x10800 and <= 0x11FFF            // right-to-left and Indic scripts of the supplementary plane
        || cp is >= 0x1E800 and <= 0x1EFFF;

    public static ShapedParagraph Shape(ReadOnlySpan<TextSpan> spans, FontLibrary library)
    {
        // 1. The text of all parts as one string, with the part every character belongs to.
        var total = 0;
        for (var s = 0; s < spans.Length; s++)
            total += spans[s].Inline is null ? spans[s].Text.Length : 1;
        var text = new char[total];
        var spanEnds = new int[spans.Length];
        var n = 0;
        for (var s = 0; s < spans.Length; s++)
        {
            if (spans[s].Inline is not null)
            {
                text[n++] = '\uFFFC';
            }
            else
            {
                var part = spans[s].Text;
                for (var i = 0; i < part.Length; i++)
                {
                    var c = part[i];
                    if (c == '\r' && TextShaper.NextCharacter(spans, s, i) == '\n')
                        continue;
                    text[n++] = c == '\t' && !spans[0].Style.HasTabs ? ' ' : TextShaper.IsLineBreak(c) ? '\n' : c;
                }
            }
            spanEnds[s] = n;
        }
        var chars = text.AsSpan(0, n);

        // 2. Bidi levels, paragraph by paragraph.
        var direction = spans.Length == 0 ? TextDirection.Auto : spans[0].Style.Direction;
        var bidiDirection = direction switch
        {
            TextDirection.LeftToRight => BidiDirection.LeftToRight,
            TextDirection.RightToLeft => BidiDirection.RightToLeft,
            _ => BidiDirection.Auto,
        };
        var levels = new byte[n];
        bool[]? removed = null;
        var rightToLeft = false;
        var anyRtl = false;
        var first = true;
        for (var a = 0; a <= n;)
        {
            var b = a;
            while (b < n && chars[b] != '\n')
                b++;
            var segment = chars[a..b];
            if (direction != TextDirection.LeftToRight && IsPlainRightToLeft(segment))
            {
                levels.AsSpan(a, Math.Min(b + 1, n) - a).Fill(1);
                if (first)
                    rightToLeft = true;
                anyRtl = true;
            }
            else if (direction == TextDirection.RightToLeft || BidiAlgorithm.NeedsBidi(segment))
            {
                var bidi = BidiAlgorithm.Resolve(segment, bidiDirection);
                bidi.Levels.CopyTo(levels.AsSpan(a));
                if (b < n)
                    levels[b] = bidi.ParagraphLevel;
                if (first)
                    rightToLeft = (bidi.ParagraphLevel & 1) != 0;
                anyRtl |= bidi.HasRightToLeft || bidi.ParagraphLevel != 0;
                for (var i = 0; i < segment.Length; i++)
                    if (bidi.IsRemoved(i))
                        (removed ??= new bool[n])[a + i] = true;
            }
            first = false;
            a = b + 1;
        }

        // 3. Scripts.
        var scripts = t_scripts ??= new List<ScriptRun>(8);
        scripts.Clear();
        ScriptItemizer.Itemize(chars, scripts);

        // 4. Items of one part, font, level and script, each shaped on its own.
        var glyphs = new ShapedGlyph[Math.Max(n + 8, 16)];
        var xOffsets = new short[glyphs.Length];
        var yOffsets = new short[glyphs.Length];
        var glyphLevels = new byte[glyphs.Length];
        var clusters = new int[glyphs.Length];
        Dictionary<int, string>? ligatures = null;
        var count = 0;
        var anyOffset = false;
        var anyBackground = false;

        var runs = new List<GlyphRun>(8);
        var runStarts = new List<int>(8);
        GlyphRun? defaultRun = null;
        GlyphRun? run = null;
        var runSpan = -1;
        var buffer = t_buffer ??= new GlyphBuffer();
        t_buffer = null; // not shared with an element in the text that shapes text itself

        var spanIndex = 0;
        var scriptIndex = 0;
        for (var i = 0; i < n;)
        {
            while (i >= spanEnds[spanIndex])
                spanIndex++;
            var span = spans[spanIndex];
            var style = span.Style;
            var primary = library.Get(style.FontFamily, style.FontWeight, style.Italic);
            defaultRun ??= TextShaper.RunFor(primary, style);
            anyBackground |= style.BackgroundColor is not null;
            var spanEnd = spanEnds[spanIndex];
            var c = chars[i];

            if (span.Inline is { } inline)
            {
                run = new GlyphRun(primary, style, inline, inline.Width, inline.Height);
                runs.Add(run);
                runStarts.Add(count);
                runSpan = -1;
                Reserve(1);
                glyphLevels[count] = levels[i];
                clusters[count] = i;
                glyphs[count++] = new ShapedGlyph(0xFFFC, GlyphFlags.None, 0);
                i++;
                continue;
            }

            if (c == '\t')
            {
                runs.Add(new GlyphRun(primary, style, span.Link, span.IsSectionLink) { IsTab = true });
                runStarts.Add(count);
                run = null; // the text after it starts a run of its own
                Reserve(1);
                glyphLevels[count] = levels[i];
                clusters[count] = i;
                glyphs[count++] = new ShapedGlyph('\t', GlyphFlags.Tab | GlyphFlags.BreakAfter, 0);
                i++;
                continue;
            }

            if (c == '\n' || c == '\u00AD')
            {
                if (run is null || runSpan != spanIndex || run.Face != primary)
                    StartRun(primary, span, style);
                Reserve(1);
                glyphLevels[count] = levels[i];
                clusters[count] = i;
                if (c == '\n')
                {
                    glyphs[count++] = new ShapedGlyph('\n', GlyphFlags.Newline, 0);
                }
                else
                {
                    var hyphen = primary.GetGlyphId('-');
                    if (hyphen == 0)
                        hyphen = primary.GetGlyphId(0x2010);
                    glyphs[count++] = new ShapedGlyph(0x00AD, GlyphFlags.SoftHyphen | GlyphFlags.BreakAfter, hyphen);
                }
                i++;
                continue;
            }

            if (removed is not null && removed[i])
            {
                i++;
                continue;
            }

            while (i >= scripts[scriptIndex].End)
                scriptIndex++;
            var limit = Math.Min(spanEnd, scripts[scriptIndex].End);
            var level = levels[i];
            var end = Unit(chars, i, null, out var face);
            while (end < limit && levels[end] == level && chars[end] != '\n' && chars[end] != '\t' && chars[end] != '\u00AD' && !(removed is not null && removed[end]))
            {
                var next = Unit(chars, end, face, out var nextFace);
                if (nextFace != face)
                    break;
                end = next;
            }

            // The end of the character at a position, or of an emoji of several characters, and its font.
            int Unit(ReadOnlySpan<char> text, int at, FontFace? current, out FontFace font)
            {
                var cp = CodePointAt(text, at, out var length);
                if (at + length < limit && EmojiSequence.End(text, at, limit) is > 0 and var sequenceEnd)
                {
                    font = EmojiSequence.Font(library, style, primary, cp) ?? FaceFor(library, style, primary, current, cp);
                    return sequenceEnd;
                }
                // The text after an emoji is in the font of the style again, spaces and digits included.
                font = FaceFor(library, style, primary, current?.Colors is null || Attaches(cp) ? current : null, cp);
                return at + length;
            }

            if (run is null || runSpan != spanIndex || run.Face != face)
                StartRun(face, span, style);

            var rtl = (level & 1) != 0;
            var features = FeaturesOf(style);
            var script = scripts[scriptIndex].Tag;
            var breakAnywhere = style.BreakAnywhere;
            var spaceGlyph = face.GetGlyphId(' ');
            var itemStart = count;
            // Kerning with a space is the font's pair kerning, as in plain text (left-to-right only).
            var spaceKerning = !rtl && KerningEnabled(features);

            // Word by word: nothing joins or kerns across a space, and the words of a document repeat, so a word
            // shaped once is taken from the cache the next time.
            for (var ws = i; ws < end;)
            {
                if (chars[ws] == ' ')
                {
                    Reserve(1);
                    if (spaceKerning && count > itemStart)
                        glyphs[count - 1].KernUnits = ToShort(glyphs[count - 1].KernUnits + face.GetKerning(glyphs[count - 1].Glyph, spaceGlyph));
                    glyphs[count] = new ShapedGlyph(' ', breakAnywhere ? GlyphFlags.Space | GlyphFlags.BreakAfter : GlyphFlags.Space, spaceGlyph);
                    xOffsets[count] = 0;
                    yOffsets[count] = 0;
                    glyphLevels[count] = level;
                    clusters[count] = ws;
                    count++;
                    ws++;
                    continue;
                }
                var we = ws + 1;
                while (we < end && chars[we] != ' ')
                    we++;
                var word = WordCache.Get(face, features, script, rtl, chars[ws..we], buffer);
                Reserve(word.Length);
                if (spaceKerning && ws > i && word.Length > 0)
                    glyphs[count - 1].KernUnits = ToShort(face.GetKerning(spaceGlyph, word[0].Glyph));
                for (var k = 0; k < word.Length; k++)
                {
                    ref readonly var w = ref word[k];
                    var cluster = w.Cluster;
                    var flags = w.CodePoint is '\u3000' or '\u2002' or '\u2003' or '\u2009' ? GlyphFlags.Space : GlyphFlags.None;
                    var sameCluster = k > 0 && word[k - 1].Cluster == cluster;
                    if (sameCluster || (k > 0 && (w.IsMark || w.CodePoint == 0x200D || EmojiSequence.IsPart(w.CodePoint) && !IsFlagStart(word, k) || word[k - 1].CodePoint == 0x200D)))
                        flags |= GlyphFlags.NoBreakBefore;
                    if (!sameCluster && TextShaper.IsIgnorable(w.CodePoint) && (w.Glyph == 0 || w.Glyph == spaceGlyph || w.CodePoint == 0x200B))
                        flags |= GlyphFlags.Invisible;
                    if (breakAnywhere)
                        flags |= GlyphFlags.BreakAfter;

                    // The shaped advance is kept as a difference from the font's own (the same field kerning uses).
                    anyOffset |= w.XOffset != 0 || w.YOffset != 0;
                    glyphs[count] = new ShapedGlyph(w.CodePoint, flags, w.Glyph) { KernUnits = w.AdvanceDelta };
                    xOffsets[count] = w.XOffset;
                    yOffsets[count] = w.YOffset;
                    glyphLevels[count] = level;
                    clusters[count] = ws + cluster;

                    // One glyph for several characters: all of them are what a reader copies from it.
                    if (!sameCluster && (k + 1 == word.Length || word[k + 1].Cluster != cluster))
                    {
                        var clusterEnd = k + 1 < word.Length ? word[k + 1].Cluster : we - ws;
                        var size = clusterEnd - cluster;
                        if (size > 2 || (size == 2 && !char.IsHighSurrogate(chars[ws + cluster])))
                            (ligatures ??= [])[count] = new string(chars.Slice(ws + cluster, size));
                    }
                    count++;
                }
                ws = we;
            }
            i = end;
        }
        t_buffer = buffer;

        void Reserve(int more)
        {
            if (count + more <= glyphs.Length)
                return;
            var size = Math.Max(glyphs.Length * 2, count + more);
            Array.Resize(ref glyphs, size);
            Array.Resize(ref xOffsets, size);
            Array.Resize(ref yOffsets, size);
            Array.Resize(ref glyphLevels, size);
            Array.Resize(ref clusters, size);
        }

        void StartRun(FontFace face, in TextSpan span, TextStyle style)
        {
            run = span.Link is null ? TextShaper.RunFor(face, style) : new GlyphRun(face, style, span.Link, span.IsSectionLink);
            runs.Add(run);
            runStarts.Add(count);
            runSpan = spanIndex;
        }

        defaultRun ??= new GlyphRun(library.Get(FontLibrary.DefaultFamily), TextStyle.Default);
        TextShaper.MarkBreakOpportunities(glyphs, count);
        // Never between the glyphs of one cluster or before a mark.
        for (var i = 0; i + 1 < count; i++)
            if ((glyphs[i + 1].Flags & GlyphFlags.NoBreakBefore) != 0 && (glyphs[i].Flags & GlyphFlags.SoftHyphen) == 0)
                glyphs[i].Flags &= ~GlyphFlags.BreakAfter;

        var complex = new ComplexGlyphs
        {
            XOffsets = xOffsets,
            YOffsets = yOffsets,
            Levels = glyphLevels,
            Clusters = clusters,
            Text = new string(chars),
            RightToLeft = rightToLeft,
            AnyRightToLeft = anyRtl,
            AnyOffset = anyOffset,
            Ligatures = ligatures,
        };

        int[]? runEnds = null;
        if (runs.Count > 1)
        {
            runEnds = new int[runs.Count];
            for (var r = 0; r < runEnds.Length; r++)
                runEnds[r] = r + 1 < runEnds.Length ? runStarts[r + 1] : count;
        }
        return new ComplexShapedParagraph(glyphs, count, [.. runs], defaultRun, runEnds, complex) { HasBackground = anyBackground };
    }

    /// <summary>One glyph of a shaped word.</summary>
    private readonly record struct WordGlyph(ushort Glyph, short AdvanceDelta, short XOffset, short YOffset, int CodePoint, int Cluster, bool IsMark);

    /// <summary>
    /// The last shaped words of this thread: a fixed table where a word replaces the one that was in its slot.
    /// Text repeats its words, so most of a document is shaped from here.
    /// </summary>
    private static class WordCache
    {
        private const int Size = 4096;
        private const int MaxLength = 32;

        private sealed record Entry(FontFace Face, FontFeatureSet? Features, uint Script, bool RightToLeft, string Text, WordGlyph[] Glyphs);

        [ThreadStatic]
        private static Entry?[]? t_entries;

        public static ReadOnlySpan<WordGlyph> Get(FontFace face, FontFeatureSet? features, ScriptTag script, bool rightToLeft,
            ReadOnlySpan<char> text, GlyphBuffer buffer)
        {
            if (text.Length > MaxLength)
                return Shape(face, features, script, rightToLeft, text, buffer);

            var hash = string.GetHashCode(text) ^ System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(face) ^ (int)script.Value ^ (rightToLeft ? 0x5bd1e995 : 0);
            var entries = t_entries ??= new Entry?[Size];
            ref var slot = ref entries[(uint)hash % Size];
            if (slot is { } hit && ReferenceEquals(hit.Face, face) && hit.Script == script.Value && hit.RightToLeft == rightToLeft
                && text.SequenceEqual(hit.Text) && (ReferenceEquals(hit.Features, features) || (features is not null && features.Equals(hit.Features))))
                return hit.Glyphs;

            var glyphs = Shape(face, features, script, rightToLeft, text, buffer);
            slot = new Entry(face, features, script.Value, rightToLeft, new string(text), glyphs);
            return glyphs;
        }

        private static WordGlyph[] Shape(FontFace face, FontFeatureSet? features, ScriptTag script, bool rightToLeft, ReadOnlySpan<char> text, GlyphBuffer buffer)
        {
            OpenTypeShaper.Shape(face, text, script, rightToLeft, features, buffer);
            var glyphs = new WordGlyph[buffer.Count];
            var count = 0;
            for (var k = 0; k < glyphs.Length; k++)
            {
                var glyph = buffer.Glyphs[k];
                // An invisible character that a ligature was made around (a variation selector) has done its work.
                if (k > 0 && buffer.Clusters[k] == buffer.Clusters[k - 1] && buffer.XAdvances[k] == 0 && glyph == face.AsciiGlyphs[' '] && TextShaper.IsIgnorable(buffer.CodePoints[k]))
                    continue;
                glyphs[count++] = new WordGlyph(glyph, ToShort(buffer.XAdvances[k] - face.GetAdvance(glyph)), ToShort(buffer.XOffsets[k]),
                    ToShort(buffer.YOffsets[k]), buffer.CodePoints[k], buffer.Clusters[k], buffer.IsMark(k));
            }
            return count == glyphs.Length ? glyphs : glyphs[..count];
        }
    }

    /// <summary>A flag is two letters: a line may break before the first one.</summary>
    private static bool IsFlagStart(ReadOnlySpan<WordGlyph> word, int index)
    {
        if (word[index].CodePoint is not (>= 0x1F1E6 and <= 0x1F1FF))
            return false;
        var letters = 0;
        while (index > 0 && word[index - 1].CodePoint is >= 0x1F1E6 and <= 0x1F1FF)
        {
            letters++;
            index--;
        }
        return letters % 2 == 0;
    }

    private static bool KerningEnabled(FontFeatureSet? features)
    {
        if (features is null)
            return true;
        var kern = FontFace.Tag("kern");
        for (var i = 0; i < features.Count; i++)
            if (features.TagAt(i) == kern)
                return features.ValueAt(i) != 0;
        return true;
    }

    /// <summary>
    /// A paragraph of only right-to-left letters, their marks, spaces and punctuation has every character at level 1:
    /// the bidi algorithm is not needed. Digits, Latin letters and bidi controls take the full algorithm.
    /// </summary>
    private static bool IsPlainRightToLeft(ReadOnlySpan<char> text)
    {
        var letters = false;
        foreach (var c in text)
        {
            if (c is >= '\u05D0' and <= '\u05EA' or >= '\u0620' and <= '\u064A' or >= '\u066E' and <= '\u06D5' or >= '\u06FA' and <= '\u06FF')
            {
                letters = true;
                continue;
            }
            if (c is ' ' or '.' or ',' or ':' or ';' or '!' or '?' or '-' or '"' or '\'' or '\u060C' or '\u061B' or '\u061F' or '\u0640'
                or >= '\u064B' and <= '\u065F' or '\u0670' or >= '\u0591' and <= '\u05C7')
                continue;
            return false;
        }
        return letters;
    }

    private static short ToShort(int value) => (short)Math.Clamp(value, short.MinValue, short.MaxValue);

    private static int CodePointAt(ReadOnlySpan<char> text, int index, out int length)
    {
        var c = text[index];
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            length = 2;
            return char.ConvertToUtf32(c, text[index + 1]);
        }
        length = 1;
        return c;
    }

    /// <summary>
    /// The font of a character: the style's font when it has the character, otherwise the font of the text before it
    /// when that one has it (or the character only attaches to its neighbours), otherwise a fallback font.
    /// </summary>
    private static FontFace FaceFor(FontLibrary library, TextStyle style, FontFace primary, FontFace? current, int cp)
    {
        if (current is not null && current != primary && (current.HasGlyph(cp) || Attaches(cp)))
            return current;
        if (primary.HasGlyph(cp) || TextShaper.IsIgnorable(cp))
            return primary;
        if (current is not null && Attaches(cp))
            return current;
        var fallback = TextShaper.FindFallback(library, style, cp);
        if (fallback is not null)
            return fallback;
        if (library.ThrowOnMissingGlyphs)
            throw new MissingGlyphException(cp, primary.FamilyName);
        return primary;
    }

    /// <summary>Marks and joiners stay in the font of the letter they belong to.</summary>
    private static bool Attaches(int cp)
    {
        if (cp is 0x200C or 0x200D)
            return true;
        if (cp < 0x300)
            return false;
        var category = cp <= 0xFFFF ? CharUnicodeInfo.GetUnicodeCategory((char)cp) : CharUnicodeInfo.GetUnicodeCategory(cp);
        return category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
    }

    /// <summary>The features of a style as the shaper wants them; styles are shared, so the last one is remembered.</summary>
    private static FontFeatureSet? FeaturesOf(TextStyle style)
    {
        var features = style.FontFeatures;
        if (features is null)
            return null;
        if (ReferenceEquals(t_lastFeatures, features))
            return t_lastSet;
        var set = FontFeatureSet.Default;
        foreach (var (tag, enabled) in features)
            set = set.With(tag, enabled ? 1 : 0);
        t_lastFeatures = features;
        return t_lastSet = set;
    }

    [ThreadStatic]
    private static IReadOnlyList<(string Tag, bool Enabled)>? t_lastFeatures;

    [ThreadStatic]
    private static FontFeatureSet? t_lastSet;

    [ThreadStatic]
    private static GlyphBuffer? t_buffer;

    [ThreadStatic]
    private static List<ScriptRun>? t_scripts;
}
