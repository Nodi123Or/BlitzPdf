namespace BlitzPdf.Text.Shaping;

/// <summary>Base direction of a paragraph (UAX #9, HL1).</summary>
internal enum BidiDirection : byte
{
    /// <summary>From the first strong character (rules P2–P3); left-to-right when there is none.</summary>
    Auto,
    LeftToRight,
    RightToLeft,
}

/// <summary>
/// The Unicode Bidirectional Algorithm (UAX #9): resolves embedding levels once per paragraph
/// (<see cref="Resolve(ReadOnlySpan{char}, BidiDirection)"/>), after which any line slice of the paragraph can be
/// reordered (<see cref="BidiParagraph.ReorderLine"/>), since line breaking works on the logical order.
/// </summary>
/// <remarks>
/// Implements P2–P3, X1–X10 (embeddings, overrides, isolates), W1–W7, N0 (bracket pairs), N1–N2, I1–I2, L1, L2 and
/// the data for L4 (<see cref="GetMirror"/>). The whole input is treated as ONE paragraph: a paragraph separator
/// (class B) inside the text gets the paragraph level, as in the reference implementation; callers that want
/// per-paragraph base direction detection split the text on paragraph separators first.
/// </remarks>
internal static class BidiAlgorithm
{
    private const int MaxDepth = 125;

    /// <summary>
    /// Fast check: false when the text certainly needs no bidi processing with a left-to-right base direction
    /// (no right-to-left characters and no explicit directional formatting characters).
    /// </summary>
    public static bool NeedsBidi(ReadOnlySpan<char> text)
    {
        // Everything below U+0590 is L, a number, a separator or neutral.
        foreach (var c in text)
        {
            if (c >= 0x0590 && NeedsBidi(c))
                return true;
        }
        return false;

        static bool NeedsBidi(char c)
        {
            if (c < 0x0900)
                return true; // Hebrew, Arabic, Syriac, Thaana, N'Ko, ...
            if (c is >= (char)0x200E and <= (char)0x200F or >= (char)0x202A and <= (char)0x202E or >= (char)0x2066 and <= (char)0x2069)
                return true;
            // Surrogates (possibly RTL planes), presentation forms.
            return c is >= (char)0xD800 and <= (char)0xDFFF or >= (char)0xFB1D and <= (char)0xFDFF or >= (char)0xFE70 and <= (char)0xFEFF;
        }
    }

    /// <summary><see cref="NeedsBidi(ReadOnlySpan{char})"/> for code points.</summary>
    public static bool NeedsBidi(ReadOnlySpan<int> codePoints)
    {
        foreach (var cp in codePoints)
        {
            if (cp < 0x0590)
                continue;
            var c = UnicodeTables.GetBidiClass(cp);
            if (c is BidiClass.R or BidiClass.AL or BidiClass.AN || c >= BidiClass.LRE)
                return true;
        }
        return false;
    }

    /// <summary>The mirrored character for rule L4 (e.g. '(' ↔ ')'); the same code point when there is none.</summary>
    public static int GetMirror(int codePoint) => UnicodeTables.GetMirror(codePoint);

    /// <summary>
    /// Resolves the levels of a paragraph given as UTF-16. Indices of the result are UTF-16 code unit indices
    /// (both halves of a surrogate pair get the same level).
    /// </summary>
    public static BidiParagraph Resolve(ReadOnlySpan<char> text, BidiDirection direction)
    {
        var hasSurrogates = false;
        foreach (var c in text)
        {
            if (char.IsSurrogate(c))
            {
                hasSurrogates = true;
                break;
            }
        }

        var classes = new byte[text.Length];
        if (!hasSurrogates)
        {
            var cps = new int[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                cps[i] = text[i];
                classes[i] = (byte)UnicodeTables.GetBidiClass(text[i]);
            }
            return ResolveCore(classes, cps, direction);
        }

        // Surrogate pairs: resolve per code point, then give both code units the level of the code point.
        var codePoints = new int[text.Length];
        var starts = new int[text.Length + 1];
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            starts[count] = i;
            int cp = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                cp = char.ConvertToUtf32(text[i], text[++i]);
            codePoints[count++] = cp;
        }
        starts[count] = text.Length;

        var cpClasses = new byte[count];
        for (var i = 0; i < count; i++)
            cpClasses[i] = (byte)UnicodeTables.GetBidiClass(codePoints[i]);
        var inner = ResolveCore(cpClasses, codePoints.AsSpan(0, count), direction);

        var levels = new byte[text.Length];
        for (var i = 0; i < count; i++)
        {
            for (var j = starts[i]; j < starts[i + 1]; j++)
            {
                levels[j] = inner.Levels[i];
                classes[j] = cpClasses[i];
            }
        }
        return new BidiParagraph(levels, classes, inner.ParagraphLevel);
    }

    /// <summary>Resolves the levels of a paragraph given as code points (indices of the result are code point indices).</summary>
    public static BidiParagraph Resolve(ReadOnlySpan<int> codePoints, BidiDirection direction)
    {
        var classes = new byte[codePoints.Length];
        for (var i = 0; i < classes.Length; i++)
            classes[i] = (byte)UnicodeTables.GetBidiClass(codePoints[i]);
        return ResolveCore(classes, codePoints, direction);
    }

    /// <summary>
    /// Resolves the levels from bidi classes. <paramref name="codePoints"/> is used only to pair brackets (N0) and
    /// may be empty (then no character is a bracket), which is what the class-based conformance test needs.
    /// </summary>
    internal static BidiParagraph ResolveClasses(ReadOnlySpan<BidiClass> classes, ReadOnlySpan<int> codePoints, BidiDirection direction)
    {
        var copy = new byte[classes.Length];
        for (var i = 0; i < copy.Length; i++)
            copy[i] = (byte)classes[i];
        return ResolveCore(copy, codePoints, direction);
    }

    private static bool IsRemovedByX9(BidiClass c) =>
        c is BidiClass.LRE or BidiClass.RLE or BidiClass.LRO or BidiClass.RLO or BidiClass.PDF or BidiClass.BN;

    private static bool IsIsolateInitiator(BidiClass c) => c is BidiClass.LRI or BidiClass.RLI or BidiClass.FSI;

    private static bool IsNeutralOrIsolate(BidiClass c) =>
        c is BidiClass.B or BidiClass.S or BidiClass.WS or BidiClass.ON or BidiClass.LRI or BidiClass.RLI or BidiClass.FSI or BidiClass.PDI;

    /// <param name="original">Original classes; the array is kept by the result (for rule L1).</param>
    private static BidiParagraph ResolveCore(byte[] original, ReadOnlySpan<int> codePoints, BidiDirection direction)
    {
        var n = original.Length;
        var levels = new byte[n];

        // Fast path: nothing that could produce a non-zero level.
        var simple = direction != BidiDirection.RightToLeft;
        if (simple)
        {
            foreach (var c in original)
            {
                var t = (BidiClass)c;
                if (t is BidiClass.R or BidiClass.AL or BidiClass.AN || t >= BidiClass.LRE)
                {
                    simple = false;
                    break;
                }
            }
        }
        if (simple)
            return new BidiParagraph(levels, original, 0);

        // BD9: matching PDI of each isolate initiator (and back).
        var matchingPdi = new int[n];
        var matchingInitiator = new int[n];
        Array.Fill(matchingPdi, -1);
        Array.Fill(matchingInitiator, -1);
        {
            var stack = new int[n];
            var depth = 0;
            for (var i = 0; i < n; i++)
            {
                var t = (BidiClass)original[i];
                if (IsIsolateInitiator(t))
                {
                    stack[depth++] = i;
                }
                else if (t == BidiClass.PDI && depth > 0)
                {
                    var open = stack[--depth];
                    matchingPdi[open] = i;
                    matchingInitiator[i] = open;
                }
            }
        }

        var paragraphLevel = direction switch
        {
            BidiDirection.LeftToRight => (byte)0,
            BidiDirection.RightToLeft => (byte)1,
            _ => FirstStrongLevel(original, matchingPdi, 0, n, 0),
        };

        // ---- X1–X8: explicit levels and overrides -------------------------------------------------
        var types = (byte[])original.Clone();
        {
            Span<byte> stackLevel = stackalloc byte[MaxDepth + 2];
            Span<byte> stackOverride = stackalloc byte[MaxDepth + 2]; // 0 neutral, else BidiClass.L + 1 / BidiClass.R + 1
            Span<bool> stackIsolate = stackalloc bool[MaxDepth + 2];
            var top = 0;
            stackLevel[0] = paragraphLevel;
            stackOverride[0] = 0;
            stackIsolate[0] = false;
            int overflowIsolate = 0, overflowEmbedding = 0, validIsolate = 0;

            for (var i = 0; i < n; i++)
            {
                var t = (BidiClass)original[i];
                switch (t)
                {
                    case BidiClass.RLE:
                    case BidiClass.LRE:
                    case BidiClass.RLO:
                    case BidiClass.LRO:
                    case BidiClass.RLI:
                    case BidiClass.LRI:
                    case BidiClass.FSI:
                    {
                        var isolate = IsIsolateInitiator(t);
                        bool rtl;
                        if (t == BidiClass.FSI)
                        {
                            var end = matchingPdi[i] < 0 ? n : matchingPdi[i];
                            rtl = FirstStrongLevel(original, matchingPdi, i + 1, end, 0) == 1;
                        }
                        else
                        {
                            rtl = t is BidiClass.RLE or BidiClass.RLO or BidiClass.RLI;
                        }

                        levels[i] = stackLevel[top];
                        if (isolate && stackOverride[top] != 0)
                            types[i] = (byte)(stackOverride[top] - 1);

                        var current = stackLevel[top];
                        var newLevel = rtl ? (current + 1) | 1 : (current + 2) & ~1;
                        if (newLevel <= MaxDepth && overflowIsolate == 0 && overflowEmbedding == 0)
                        {
                            if (isolate)
                                validIsolate++;
                            top++;
                            stackLevel[top] = (byte)newLevel;
                            stackOverride[top] = t switch
                            {
                                BidiClass.RLO => (byte)BidiClass.R + 1,
                                BidiClass.LRO => (byte)BidiClass.L + 1,
                                _ => 0,
                            };
                            stackIsolate[top] = isolate;
                        }
                        else if (isolate)
                        {
                            overflowIsolate++;
                        }
                        else if (overflowIsolate == 0)
                        {
                            overflowEmbedding++;
                        }
                        break;
                    }

                    case BidiClass.PDI:
                        if (overflowIsolate > 0)
                        {
                            overflowIsolate--;
                        }
                        else if (validIsolate > 0)
                        {
                            overflowEmbedding = 0;
                            while (!stackIsolate[top])
                                top--;
                            top--;
                            validIsolate--;
                        }
                        levels[i] = stackLevel[top];
                        if (stackOverride[top] != 0)
                            types[i] = (byte)(stackOverride[top] - 1);
                        break;

                    case BidiClass.PDF:
                        levels[i] = stackLevel[top];
                        if (overflowIsolate > 0)
                        {
                        }
                        else if (overflowEmbedding > 0)
                        {
                            overflowEmbedding--;
                        }
                        else if (!stackIsolate[top] && top >= 1)
                        {
                            top--;
                        }
                        break;

                    case BidiClass.B:
                        // X8: a paragraph separator ends all embeddings (the text is treated as one paragraph).
                        top = 0;
                        overflowIsolate = overflowEmbedding = validIsolate = 0;
                        levels[i] = paragraphLevel;
                        break;

                    case BidiClass.BN:
                        levels[i] = stackLevel[top];
                        break;

                    default:
                        levels[i] = stackLevel[top];
                        if (stackOverride[top] != 0)
                            types[i] = (byte)(stackOverride[top] - 1);
                        break;
                }
            }
        }

        // ---- X9–X10: level runs and isolating run sequences ---------------------------------------
        // A level run is [first, last] over the characters not removed by X9.
        var runFirst = new List<int>();
        var runLast = new List<int>();
        var runOf = new int[n];
        {
            var currentLevel = -1;
            for (var i = 0; i < n; i++)
            {
                if (IsRemovedByX9((BidiClass)original[i]))
                {
                    runOf[i] = -1;
                    continue;
                }
                if (levels[i] != currentLevel)
                {
                    currentLevel = levels[i];
                    runFirst.Add(i);
                    runLast.Add(i);
                }
                else
                {
                    runLast[^1] = i;
                }
                runOf[i] = runFirst.Count - 1;
            }
        }

        // The implicit levels go to a copy: sos/eos of later sequences look at the explicit levels.
        var resolved = (byte[])levels.Clone();
        var seq = new int[n];
        var seqTypes = new byte[n];
        var pairs = new List<(int Open, int Close)>();
        Span<int> bracketStackChar = stackalloc int[63];
        Span<int> bracketStackPos = stackalloc int[63];

        for (var r = 0; r < runFirst.Count; r++)
        {
            var first = runFirst[r];
            // A run that starts with a PDI matching an initiator continues an earlier sequence.
            if ((BidiClass)original[first] == BidiClass.PDI && matchingInitiator[first] >= 0)
                continue;

            var len = 0;
            var run = r;
            while (true)
            {
                for (var i = runFirst[run]; i <= runLast[run]; i++)
                {
                    if (runOf[i] >= 0)
                        seq[len++] = i;
                }
                var last = runLast[run];
                if (IsIsolateInitiator((BidiClass)original[last]) && matchingPdi[last] >= 0)
                    run = runOf[matchingPdi[last]];
                else
                    break;
            }

            ResolveSequence(seq.AsSpan(0, len), seqTypes.AsSpan(0, len), original, types, levels, resolved, codePoints, paragraphLevel,
                pairs, bracketStackChar, bracketStackPos);
        }

        // Characters removed by X9 take the level of the preceding character (they are invisible anyway).
        for (var i = 0; i < n; i++)
        {
            if (IsRemovedByX9((BidiClass)original[i]))
                resolved[i] = i == 0 ? paragraphLevel : resolved[i - 1];
        }

        return new BidiParagraph(resolved, original, paragraphLevel);
    }

    /// <summary>P2–P3: level from the first strong character in [start, end), skipping isolates.</summary>
    private static byte FirstStrongLevel(byte[] classes, int[] matchingPdi, int start, int end, byte fallback)
    {
        for (var i = start; i < end; i++)
        {
            var t = (BidiClass)classes[i];
            if (t == BidiClass.L)
                return 0;
            if (t is BidiClass.R or BidiClass.AL)
                return 1;
            if (IsIsolateInitiator(t))
            {
                if (matchingPdi[i] < 0)
                    return fallback;
                i = matchingPdi[i];
            }
        }
        return fallback;
    }

    private static void ResolveSequence(ReadOnlySpan<int> seq, Span<byte> t, byte[] original, byte[] types, byte[] levels, byte[] resolved,
        ReadOnlySpan<int> codePoints, byte paragraphLevel, List<(int Open, int Close)> pairs,
        Span<int> bracketStackChar, Span<int> bracketStackPos)
    {
        var len = seq.Length;
        var n = original.Length;
        var level = levels[seq[0]];
        for (var k = 0; k < len; k++)
            t[k] = types[seq[k]];

        // sos / eos (X10).
        int prevLevel = paragraphLevel;
        for (var i = seq[0] - 1; i >= 0; i--)
        {
            if (!IsRemovedByX9((BidiClass)original[i]))
            {
                prevLevel = levels[i];
                break;
            }
        }
        int nextLevel = paragraphLevel;
        var lastIndex = seq[len - 1];
        if (!IsIsolateInitiator((BidiClass)original[lastIndex]))
        {
            for (var i = lastIndex + 1; i < n; i++)
            {
                if (!IsRemovedByX9((BidiClass)original[i]))
                {
                    nextLevel = levels[i];
                    break;
                }
            }
        }
        var sos = (Math.Max(prevLevel, level) & 1) != 0 ? BidiClass.R : BidiClass.L;
        var eos = (Math.Max(nextLevel, level) & 1) != 0 ? BidiClass.R : BidiClass.L;
        var embedding = (level & 1) != 0 ? BidiClass.R : BidiClass.L;

        // W1: NSM takes the type of the previous character (ON after an isolate initiator or PDI).
        {
            var prev = sos;
            for (var k = 0; k < len; k++)
            {
                var c = (BidiClass)t[k];
                if (c == BidiClass.NSM)
                {
                    c = IsIsolateInitiator(prev) || prev == BidiClass.PDI ? BidiClass.ON : prev;
                    t[k] = (byte)c;
                }
                prev = c;
            }
        }

        // W2: EN after AL becomes AN.  W3: AL becomes R.  (One pass: W2 looks at the strong type before W3.)
        {
            var strong = sos;
            for (var k = 0; k < len; k++)
            {
                var c = (BidiClass)t[k];
                if (c is BidiClass.L or BidiClass.R or BidiClass.AL)
                    strong = c;
                else if (c == BidiClass.EN && strong == BidiClass.AL)
                    t[k] = (byte)BidiClass.AN;
            }
            for (var k = 0; k < len; k++)
            {
                if ((BidiClass)t[k] == BidiClass.AL)
                    t[k] = (byte)BidiClass.R;
            }
        }

        // W4: a single separator between two numbers of the same type.
        for (var k = 1; k < len - 1; k++)
        {
            var c = (BidiClass)t[k];
            if (c is not (BidiClass.ES or BidiClass.CS))
                continue;
            var before = (BidiClass)t[k - 1];
            var after = (BidiClass)t[k + 1];
            if (before == BidiClass.EN && after == BidiClass.EN)
                t[k] = (byte)BidiClass.EN;
            else if (c == BidiClass.CS && before == BidiClass.AN && after == BidiClass.AN)
                t[k] = (byte)BidiClass.AN;
        }

        // W5: a sequence of ET adjacent to EN becomes EN.
        for (var k = 0; k < len; k++)
        {
            if ((BidiClass)t[k] != BidiClass.ET)
                continue;
            var end = k;
            while (end < len && (BidiClass)t[end] == BidiClass.ET)
                end++;
            var adjacent = (k > 0 && (BidiClass)t[k - 1] == BidiClass.EN) || (end < len && (BidiClass)t[end] == BidiClass.EN);
            if (adjacent)
            {
                for (var j = k; j < end; j++)
                    t[j] = (byte)BidiClass.EN;
            }
            k = end - 1;
        }

        // W6: remaining separators and terminators become ON.
        for (var k = 0; k < len; k++)
        {
            if ((BidiClass)t[k] is BidiClass.ES or BidiClass.ET or BidiClass.CS)
                t[k] = (byte)BidiClass.ON;
        }

        // W7: EN after L becomes L.
        {
            var strong = sos;
            for (var k = 0; k < len; k++)
            {
                var c = (BidiClass)t[k];
                if (c is BidiClass.L or BidiClass.R)
                    strong = c;
                else if (c == BidiClass.EN && strong == BidiClass.L)
                    t[k] = (byte)BidiClass.L;
            }
        }

        // N0: bracket pairs.
        if (!codePoints.IsEmpty)
        {
            pairs.Clear();
            var depth = 0;
            for (var k = 0; k < len; k++)
            {
                if ((BidiClass)t[k] != BidiClass.ON)
                    continue;
                var cp = codePoints[seq[k]];
                var kind = UnicodeTables.GetBracket(cp, out var paired);
                if (kind == 1)
                {
                    if (depth == 63)
                    {
                        // BD16: no room on the stack: stop pairing for the rest of this sequence.
                        break;
                    }
                    bracketStackChar[depth] = paired;
                    bracketStackPos[depth] = k;
                    depth++;
                }
                else if (kind == 2)
                {
                    var canonical = UnicodeTables.CanonicalBracket(cp);
                    for (var s = depth - 1; s >= 0; s--)
                    {
                        if (bracketStackChar[s] == canonical)
                        {
                            pairs.Add((bracketStackPos[s], k));
                            depth = s;
                            break;
                        }
                    }
                }
            }

            if (pairs.Count > 0)
            {
                if (pairs.Count > 1)
                    pairs.Sort(static (a, b) => a.Open.CompareTo(b.Open));
                foreach (var (open, close) in pairs)
                {
                    var foundEmbedding = false;
                    var foundOpposite = false;
                    for (var k = open + 1; k < close; k++)
                    {
                        var s = StrongForN0((BidiClass)t[k]);
                        if (s == embedding)
                        {
                            foundEmbedding = true;
                            break;
                        }
                        if (s is BidiClass.L or BidiClass.R)
                            foundOpposite = true;
                    }

                    BidiClass result;
                    if (foundEmbedding)
                    {
                        result = embedding;
                    }
                    else if (foundOpposite)
                    {
                        // Context before the opening bracket decides.
                        var context = sos;
                        for (var k = open - 1; k >= 0; k--)
                        {
                            var s = StrongForN0((BidiClass)t[k]);
                            if (s is BidiClass.L or BidiClass.R)
                            {
                                context = s;
                                break;
                            }
                        }
                        result = context == embedding ? embedding : (embedding == BidiClass.L ? BidiClass.R : BidiClass.L);
                    }
                    else
                    {
                        continue;
                    }

                    t[open] = (byte)result;
                    t[close] = (byte)result;
                    // Marks after a bracket that changed follow the bracket.
                    for (var k = open + 1; k < close && (BidiClass)original[seq[k]] == BidiClass.NSM; k++)
                        t[k] = (byte)result;
                    for (var k = close + 1; k < len && (BidiClass)original[seq[k]] == BidiClass.NSM; k++)
                        t[k] = (byte)result;
                }
            }
        }

        // N1–N2: neutrals and isolates.
        for (var k = 0; k < len; k++)
        {
            if (!IsNeutralOrIsolate((BidiClass)t[k]))
                continue;
            var end = k;
            while (end < len && IsNeutralOrIsolate((BidiClass)t[end]))
                end++;

            var leading = k == 0 ? sos : StrongForN0((BidiClass)t[k - 1]);
            var trailing = end == len ? eos : StrongForN0((BidiClass)t[end]);
            var direction = leading == trailing ? leading : embedding;
            for (var j = k; j < end; j++)
                t[j] = (byte)direction;
            k = end - 1;
        }

        // I1–I2: implicit levels.
        for (var k = 0; k < len; k++)
        {
            var c = (BidiClass)t[k];
            var l = level;
            if ((level & 1) == 0)
            {
                if (c == BidiClass.R)
                    l += 1;
                else if (c is BidiClass.AN or BidiClass.EN)
                    l += 2;
            }
            else if (c is BidiClass.L or BidiClass.EN or BidiClass.AN)
            {
                l += 1;
            }
            resolved[seq[k]] = l;
        }
    }

    /// <summary>For N0–N2 numbers count as R.</summary>
    private static BidiClass StrongForN0(BidiClass c) => c switch
    {
        BidiClass.EN or BidiClass.AN => BidiClass.R,
        _ => c,
    };

    /// <summary>
    /// Rule L2 on an arbitrary array of levels (e.g. one level per glyph of a line): writes the visual order as indices
    /// into <paramref name="levels"/> (<c>order[visual] = logical</c>).
    /// </summary>
    public static void ReorderVisual(ReadOnlySpan<byte> levels, Span<int> order)
    {
        var n = levels.Length;
        for (var i = 0; i < n; i++)
            order[i] = i;
        if (n == 0)
            return;

        byte highest = 0;
        byte lowestOdd = byte.MaxValue;
        foreach (var l in levels)
        {
            if (l > highest)
                highest = l;
            if ((l & 1) != 0 && l < lowestOdd)
                lowestOdd = l;
        }
        if (lowestOdd == byte.MaxValue)
            return; // all even: already in visual order

        for (int level = highest; level >= lowestOdd; level--)
        {
            for (var i = 0; i < n; i++)
            {
                if (levels[order[i]] < level)
                    continue;
                var end = i + 1;
                while (end < n && levels[order[end]] >= level)
                    end++;
                order.Slice(i, end - i).Reverse();
                i = end;
            }
        }
    }
}

/// <summary>
/// The resolved embedding levels of one paragraph. Immutable; lines are reordered with <see cref="ReorderLine"/>.
/// </summary>
internal sealed class BidiParagraph
{
    private readonly byte[] _levels;
    private readonly byte[] _classes;

    internal BidiParagraph(byte[] levels, byte[] classes, byte paragraphLevel)
    {
        _levels = levels;
        _classes = classes;
        ParagraphLevel = paragraphLevel;
        foreach (var l in levels)
        {
            if (l != 0)
            {
                HasRightToLeft = true;
                break;
            }
        }
        if (paragraphLevel != 0)
            HasRightToLeft = true;
    }

    /// <summary>0 = left-to-right paragraph, 1 = right-to-left paragraph.</summary>
    public byte ParagraphLevel { get; }

    public int Length => _levels.Length;

    /// <summary>False when every level is 0: the logical order is the visual order and nothing needs to be done.</summary>
    public bool HasRightToLeft { get; }

    /// <summary>
    /// Resolved levels in logical order, before rule L1 (which depends on the line breaks). Odd = right-to-left.
    /// Characters removed by rule X9 (embedding/override controls, BN) carry the level of the preceding character.
    /// </summary>
    public ReadOnlySpan<byte> Levels => _levels;

    /// <summary>Original bidi class of each character.</summary>
    internal BidiClass ClassAt(int index) => (BidiClass)_classes[index];

    /// <summary>True for characters that rule X9 removes (they must not be drawn and have no place in the visual order).</summary>
    public bool IsRemoved(int index) =>
        (BidiClass)_classes[index] is BidiClass.LRE or BidiClass.RLE or BidiClass.LRO or BidiClass.RLO or BidiClass.PDF or BidiClass.BN;

    /// <summary>
    /// The levels of the line [start, end) after rule L1: trailing whitespace of the line, segment and paragraph
    /// separators (and the whitespace before them) get the paragraph level.
    /// </summary>
    public void GetLineLevels(int start, int end, Span<byte> lineLevels)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)end, (uint)_levels.Length, nameof(end));
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)start, (uint)end, nameof(start));
        _levels.AsSpan(start, end - start).CopyTo(lineLevels);
        if (!HasRightToLeft)
            return;

        var reset = true; // at the end of the line
        for (var i = end - 1; i >= start; i--)
        {
            var c = (BidiClass)_classes[i];
            if (c is BidiClass.B or BidiClass.S)
            {
                lineLevels[i - start] = ParagraphLevel;
                reset = true;
            }
            else if (c is BidiClass.WS or BidiClass.FSI or BidiClass.LRI or BidiClass.RLI or BidiClass.PDI
                     or BidiClass.LRE or BidiClass.RLE or BidiClass.LRO or BidiClass.RLO or BidiClass.PDF or BidiClass.BN)
            {
                if (reset)
                    lineLevels[i - start] = ParagraphLevel;
            }
            else
            {
                reset = false;
            }
        }
    }

    /// <summary>
    /// Rules L1 + L2 for the line [start, end): writes the visual order of the line, left to right, as logical indices
    /// into the paragraph (<c>visualToLogical[0]</c> is the leftmost character). The span must hold end - start entries.
    /// Characters for which <see cref="IsRemoved"/> is true are included (next to their neighbours); skip them when drawing.
    /// </summary>
    public void ReorderLine(int start, int end, Span<int> visualToLogical)
    {
        var count = end - start;
        if (!HasRightToLeft)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)end, (uint)_levels.Length, nameof(end));
            for (var i = 0; i < count; i++)
                visualToLogical[i] = start + i;
            return;
        }

        var rented = count > 256 ? System.Buffers.ArrayPool<byte>.Shared.Rent(count) : null;
        Span<byte> lineLevels = rented is null ? stackalloc byte[count] : rented.AsSpan(0, count);
        GetLineLevels(start, end, lineLevels);
        BidiAlgorithm.ReorderVisual(lineLevels, visualToLogical[..count]);
        for (var i = 0; i < count; i++)
            visualToLogical[i] += start;
        if (rented is not null)
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
    }
}
