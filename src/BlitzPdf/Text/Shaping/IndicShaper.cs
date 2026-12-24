namespace BlitzPdf.Text.Shaping;

/// <summary>
/// A basic shaper for the Indic scripts of India (Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu,
/// Kannada, Malayalam), following the OpenType Indic shaping model:
/// <list type="number">
/// <item>the text is split into syllables (consonant clusters with their vowel signs and modifiers);</item>
/// <item>initial reordering: the base consonant is found, a leading Ra + Halant is marked as reph, vowel signs that
/// are written before the consonant move to the front of the syllable, and each glyph gets the features of its
/// position (rphf, half, blwf, abvf, pstf);</item>
/// <item>the font's basic features build half forms, conjuncts, below- and post-base forms;</item>
/// <item>final reordering: pre-base vowel signs move next to the final base and the reph moves to its place after
/// the base;</item>
/// <item>the presentation features (pres, abvs, blws, psts, haln) and GPOS finish the job.</item>
/// </list>
/// </summary>
/// <remarks>
/// Not covered: insertion of a dotted circle for broken sequences and the script-specific exceptions of individual
/// shaping engines. Every syllable is one cluster.
/// </remarks>
internal static class IndicShaper
{
    internal const byte PosStart = 0;
    internal const byte PosRaToBecomeReph = 1;
    internal const byte PosPreM = 2;
    internal const byte PosPreC = 3;
    internal const byte PosBaseC = 4;
    internal const byte PosAfterMain = 5;
    internal const byte PosAboveC = 6;
    internal const byte PosBeforeSub = 7;
    internal const byte PosBelowC = 8;
    internal const byte PosAfterSub = 9;
    internal const byte PosBeforePost = 10;
    internal const byte PosPostC = 11;
    internal const byte PosAfterPost = 12;
    internal const byte PosSmvd = 13;
    internal const byte PosEnd = 14;

    /// <summary>Set on the syllable value of sequences that are not reordered (stray marks, other characters).</summary>
    private const byte NoReordering = 0x80;

    private const byte C = (byte)IndicCategory.Consonant;
    private const byte V = (byte)IndicCategory.Vowel;
    private const byte N = (byte)IndicCategory.Nukta;
    private const byte H = (byte)IndicCategory.Halant;
    private const byte M = (byte)IndicCategory.Matra;
    private const byte SM = (byte)IndicCategory.SyllableModifier;
    private const byte A = (byte)IndicCategory.Vedic;
    private const byte Placeholder = (byte)IndicCategory.Placeholder;
    private const byte Repha = (byte)IndicCategory.Repha;
    private const byte CM = (byte)IndicCategory.ConsonantMedial;
    private const byte Ra = (byte)IndicCategory.Ra;
    private const byte Zwj = (byte)IndicCategory.Zwj;
    private const byte Zwnj = (byte)IndicCategory.Zwnj;

    // ---- Categories and syllables ---------------------------------------------------------------

    /// <summary>Assigns a category and a position to each character and numbers the syllables.</summary>
    public static void SetupSyllables(ShapePlan plan, GlyphBuffer b)
    {
        var indic = plan.Indic!;
        var n = b.Count;
        var cat = b.Categories;
        var pos = b.Positions;
        for (var i = 0; i < n; i++)
        {
            var cp = b.CodePoints[i];
            var category = UnicodeTables.GetIndicCategory(cp, out var matraPosition);
            if (category == IndicCategory.Consonant && cp == indic.RaCodePoint)
                category = IndicCategory.Ra;
            cat[i] = (byte)category;
            pos[i] = category switch
            {
                IndicCategory.Matra => MatraPosition(cp, matraPosition),
                IndicCategory.SyllableModifier or IndicCategory.Vedic => PosSmvd,
                _ => PosBaseC,
            };
        }

        byte serial = 0;
        var index = 0;
        while (index < n)
        {
            var start = index;
            var reorder = ParseSyllable(cat, n, ref index);
            if (++serial >= NoReordering)
                serial = 1;
            var value = reorder ? serial : (byte)(serial | NoReordering);
            for (var i = start; i < index; i++)
                b.Syllables[i] = value;
        }
    }

    /// <summary>
    /// Where a vowel sign sorts within the syllable. The side comes from Unicode (Indic_Positional_Category); how far
    /// from the base it goes (before or after below-base and post-base consonants) differs per script.
    /// </summary>
    private static byte MatraPosition(int cp, int side)
    {
        var block = (cp - 0x900) >> 7; // 0 Deva, 1 Beng, 2 Guru, 3 Gujr, 4 Orya, 5 Taml, 6 Telu, 7 Knda, 8 Mlym
        switch (side)
        {
            case 1:
                return PosPreM;
            case 2: // above
                return block switch
                {
                    2 => PosAfterPost,
                    4 => PosAfterMain,
                    6 or 7 => PosBeforeSub,
                    _ => PosAfterSub,
                };
            case 3: // below
                return block switch
                {
                    2 or 3 or 5 or 8 => PosAfterPost,
                    6 or 7 => PosBeforeSub,
                    _ => PosAfterSub,
                };
            default: // right
                return block switch
                {
                    0 => PosAfterSub,
                    6 => cp <= 0x0C42 ? PosBeforeSub : PosAfterSub,
                    7 => cp is < 0x0CC3 or > 0x0CD6 ? PosBeforeSub : PosAfterSub,
                    _ => PosAfterPost,
                };
        }
    }

    private static bool IsConsonant(byte c) => c is C or Ra or CM or V or Placeholder;

    private static bool IsJoiner(byte c) => c is Zwj or Zwnj;

    /// <summary>Consumes one syllable starting at <paramref name="index"/>; false for a sequence that is not a well-formed syllable.</summary>
    private static bool ParseSyllable(byte[] cat, int n, ref int index)
    {
        var p = index;
        if (cat[p] == Repha && p + 1 < n && cat[p + 1] is C or Ra)
            p++;
        if (!(cat[p] is C or Ra or V or Placeholder))
        {
            index++;
            return false;
        }
        p++;

        var tail = false;
        while (true)
        {
            while (p < n && cat[p] == N)
                p++;
            // Halant group: [joiner] Halant [joiner], continuing with a consonant or ending the cluster.
            var q = p;
            if (q < n && IsJoiner(cat[q]))
                q++;
            if (q < n && cat[q] == H)
            {
                q++;
                var r = q;
                if (r < n && IsJoiner(cat[r]))
                    r++;
                if (r < n && cat[r] is C or Ra)
                {
                    p = r + 1;
                    continue;
                }
                p = r;
                tail = true;
            }
            break;
        }

        if (!tail)
        {
            while (p < n && cat[p] == CM)
                p++;
            // Vowel signs: ([joiner] Matra Nukta* [Halant])*
            while (true)
            {
                var q = p;
                if (q < n && IsJoiner(cat[q]))
                    q++;
                if (q < n && cat[q] == M)
                {
                    q++;
                    while (q < n && cat[q] == N)
                        q++;
                    if (q < n && cat[q] == H)
                        q++;
                    p = q;
                    continue;
                }
                break;
            }
        }

        while (p < n && cat[p] == SM)
            p++;
        while (p < n && cat[p] == A)
            p++;
        index = p;
        return true;
    }

    // ---- Initial reordering -----------------------------------------------------------------------

    public static void InitialReordering(ShapePlan plan, GlyphBuffer b)
    {
        var start = 0;
        while (start < b.Count)
        {
            var syllable = b.Syllables[start];
            var end = start + 1;
            while (end < b.Count && b.Syllables[end] == syllable)
                end++;
            if ((syllable & NoReordering) == 0)
                InitialReorderSyllable(plan.Indic!, b, start, end);
            start = end;
        }
    }

    private static void InitialReorderSyllable(IndicPlan indic, GlyphBuffer b, int start, int end)
    {
        var cat = b.Categories;
        var pos = b.Positions;

        // Ask the font which consonants have below-base or post-base forms.
        for (var i = start; i < end; i++)
        {
            if (cat[i] is C or Ra)
                pos[i] = indic.ConsonantPosition(b.Glyphs[i]);
        }

        // 1. Reph and base consonant.
        var limit = start;
        var hasReph = false;
        var basePos = end;
        if (indic.RephMask != 0 && start + 3 <= end && cat[start + 1] == H
            && ((indic.RephMode == IndicRephMode.Implicit && !IsJoiner(cat[start + 2]))
                || (indic.RephMode == IndicRephMode.Explicit && cat[start + 2] == Zwj)))
        {
            ReadOnlySpan<ushort> glyphs = [b.Glyphs[start], b.Glyphs[start + 1], b.Glyphs[start + 2]];
            if (indic.WouldFormReph(glyphs[..2]) || (indic.RephMode == IndicRephMode.Explicit && indic.WouldFormReph(glyphs)))
            {
                limit += 2;
                while (limit < end && IsJoiner(cat[limit]))
                    limit++;
                basePos = start;
                hasReph = true;
            }
        }
        else if (indic.RephMode == IndicRephMode.LogicalRepha && cat[start] == Repha)
        {
            limit += 1;
            while (limit < end && IsJoiner(cat[limit]))
                limit++;
            basePos = start;
            hasReph = true;
        }

        {
            // The base is the last consonant that does not take a below-base or post-base form.
            if (!hasReph)
                basePos = limit;
            var seenBelow = false;
            var i = end;
            do
            {
                i--;
                if (IsConsonant(cat[i]))
                {
                    if (pos[i] != PosBelowC && (pos[i] != PosPostC || seenBelow))
                    {
                        basePos = i;
                        break;
                    }
                    if (pos[i] == PosBelowC)
                        seenBelow = true;
                    basePos = i;
                }
                else if (start < i && cat[i] == Zwj && cat[i - 1] == H)
                {
                    // A ZWJ after a halant asks for a half form: the consonant before it cannot be the base.
                    break;
                }
            }
            while (i > limit);
        }

        // A lone Ra + Halant (+ joiner) is not a reph.
        if (hasReph && basePos == start && limit - basePos <= 2)
            hasReph = false;

        // 2. Positions.
        for (var i = start; i < basePos; i++)
            pos[i] = Math.Min(PosPreC, pos[i]);
        if (basePos < end)
            pos[basePos] = PosBaseC;
        if (hasReph)
            pos[start] = PosRaToBecomeReph;

        // Fonts with only the original script tag expect the halant after the consonant it joins to the base.
        if (indic.IsOldSpec)
        {
            for (var i = basePos + 1; i < end; i++)
            {
                if (cat[i] != H)
                    continue;
                var j = end - 1;
                while (j > i && !(IsConsonant(cat[j]) || (indic.IsKannada && cat[j] == H)))
                    j--;
                if (cat[j] != H && j > i)
                    b.Move(i, j);
                break;
            }
        }

        // Halants, nuktas and joiners stay with the character before them.
        {
            var last = PosStart;
            for (var i = start; i < end; i++)
            {
                if (cat[i] is Zwj or Zwnj or N or H)
                {
                    pos[i] = last;
                    if (cat[i] == H && pos[i] == PosPreM)
                    {
                        // A halant after a pre-base vowel sign belongs to the consonant before the sign.
                        for (var j = i; j > start; j--)
                        {
                            if (pos[j - 1] != PosPreM)
                            {
                                pos[i] = pos[j - 1];
                                break;
                            }
                        }
                    }
                }
                else if (pos[i] != PosSmvd)
                {
                    last = pos[i];
                }
            }
        }

        // A post-base consonant owns everything between the previous consonant (or vowel sign) and itself.
        {
            var last = basePos;
            for (var i = basePos + 1; i < end; i++)
            {
                if (IsConsonant(cat[i]))
                {
                    for (var j = last + 1; j < i; j++)
                    {
                        if (pos[j] < PosSmvd)
                            pos[j] = pos[i];
                    }
                    last = i;
                }
                else if (cat[i] == M)
                {
                    last = i;
                }
            }
        }

        // 3. Stable sort by position (insertion sort: syllables are short).
        for (var i = start + 1; i < end; i++)
        {
            var j = i;
            while (j > start && pos[j - 1] > pos[i])
                j--;
            if (j != i)
                b.Move(i, j);
        }
        b.MergeClusters(start, end);

        basePos = end;
        for (var i = start; i < end; i++)
        {
            if (pos[i] == PosBaseC)
            {
                basePos = i;
                break;
            }
        }

        // 4. Features by position.
        var masks = b.Masks;
        for (var i = start; i < end && pos[i] == PosRaToBecomeReph; i++)
            masks[i] |= indic.RephMask;

        var pre = indic.HalfMask;
        if (!indic.IsOldSpec && indic.BlwfPreAndPost)
            pre |= indic.BlwfMask;
        for (var i = start; i < basePos; i++)
            masks[i] |= pre;

        var post = indic.BlwfMask | indic.AbvfMask | indic.PstfMask;
        for (var i = basePos + 1; i < end; i++)
            masks[i] |= post;

        // A halant + consonant after the base that the font turns into a pre-base form ('pref', e.g. Malayalam and
        // Telugu Ra): marked here, moved in front of the base once the font has formed it.
        if (indic.PrefMask != 0 && basePos + 2 < end)
        {
            for (var i = basePos + 1; i + 1 < end; i++)
            {
                ReadOnlySpan<ushort> pair = [b.Glyphs[i], b.Glyphs[i + 1]];
                if (indic.WouldFormPreBase(pair))
                {
                    masks[i] |= indic.PrefMask;
                    masks[i + 1] |= indic.PrefMask;
                    break;
                }
            }
        }

        // ZWNJ after a halant keeps the halant visible: no half form for the consonant before it.
        for (var i = start + 1; i < end; i++)
        {
            if (cat[i] != Zwnj)
                continue;
            var j = i;
            do
            {
                j--;
                masks[j] &= ~indic.HalfMask;
            }
            while (j > start && !IsConsonant(cat[j]));
        }
    }

    // ---- Final reordering -------------------------------------------------------------------------

    public static void FinalReordering(ShapePlan plan, GlyphBuffer b)
    {
        var start = 0;
        var first = true;
        while (start < b.Count)
        {
            var syllable = b.Syllables[start];
            var end = start + 1;
            while (end < b.Count && b.Syllables[end] == syllable)
                end++;
            if ((syllable & NoReordering) == 0)
                FinalReorderSyllable(plan.Indic!, b, start, end, first);
            // A space or punctuation starts a new word (for the 'init' feature).
            first = (syllable & NoReordering) != 0 && !UnicodeTables.IsMark(b.CodePoints[end - 1]) && !IsLetter(b.CodePoints[end - 1]);
            start = end;
        }
    }

    private static bool IsLetter(int cp) => cp > 0x7F
        ? System.Globalization.CharUnicodeInfo.GetUnicodeCategory(cp) <= System.Globalization.UnicodeCategory.OtherLetter
        : (uint)((cp | 0x20) - 'a') <= 25;

    /// <summary>A glyph that came out of a ligature no longer counts as the category of its first component.</summary>
    private static bool Is(GlyphBuffer b, int i, byte category) =>
        (b.Props[i] & GlyphBuffer.Ligated) == 0 && b.Categories[i] == category;

    private static bool IsHalant(GlyphBuffer b, int i) => Is(b, i, H);

    /// <summary>The glyph is the result of a ligature substitution (and was not split up again).</summary>
    private static bool IsLigatedOnly(GlyphBuffer b, int i) =>
        (b.Props[i] & (GlyphBuffer.Ligated | GlyphBuffer.Multiplied)) == GlyphBuffer.Ligated;

    private static void FinalReorderSyllable(IndicPlan indic, GlyphBuffer b, int start, int end, bool wordStart)
    {
        var pos = b.Positions;

        // Find the base again: the basic features may have ligated glyphs around it.
        var tryPref = indic.PrefMask != 0;
        int basePos;
        for (basePos = start; basePos < end; basePos++)
        {
            if (pos[basePos] >= PosBaseC)
            {
                if (tryPref && basePos + 1 < end)
                {
                    for (var i = basePos + 1; i < end; i++)
                    {
                        if ((b.Masks[i] & indic.PrefMask) == 0)
                            continue;
                        if (!IsLigatedOnly(b, i))
                        {
                            // A pre-base candidate that the font did not form: the base is around here.
                            basePos = i;
                            while (basePos < end && IsHalant(b, basePos))
                                basePos++;
                            if (basePos < end)
                                pos[basePos] = PosBaseC;
                            tryPref = false;
                        }
                        break;
                    }
                    if (basePos == end)
                        break;
                }
                if (indic.IsMalayalam)
                {
                    // Skip over below-base forms the font did not form.
                    for (var i = basePos + 1; i < end; i++)
                    {
                        while (i < end && IsJoiner(b.Categories[i]))
                            i++;
                        if (i == end || !IsHalant(b, i))
                            break;
                        i++;
                        while (i < end && IsJoiner(b.Categories[i]))
                            i++;
                        if (i < end && (b.Props[i] & GlyphBuffer.Ligated) == 0 && IsConsonant(b.Categories[i]) && pos[i] == PosBelowC)
                        {
                            basePos = i;
                            pos[basePos] = PosBaseC;
                        }
                    }
                }
                if (start < basePos && pos[basePos] > PosBaseC)
                    basePos--;
                break;
            }
        }
        if (basePos == end && start < basePos && Is(b, basePos - 1, Zwj))
            basePos--;
        if (basePos < end)
        {
            while (start < basePos && (Is(b, basePos, N) || Is(b, basePos, H)))
                basePos--;
        }

        // Pre-base vowel signs: from the start of the syllable to just before the base and its conjunct, i.e. after
        // the last halant that is still visible before the base.
        if (start + 1 < end && start < basePos)
        {
            var newPos = basePos == end ? basePos - 2 : basePos - 1;
            if (!indic.IsMalayalamOrTamil)
            {
                while (newPos > start && !(Is(b, newPos, M) || Is(b, newPos, H)))
                    newPos--;
                if (IsHalant(b, newPos) && pos[newPos] != PosPreM)
                {
                    if (newPos + 1 < end && Is(b, newPos + 1, Zwj))
                        newPos++;
                }
                else
                {
                    newPos = start;
                }
            }

            if (start < newPos && pos[newPos] != PosPreM)
            {
                for (var i = newPos; i > start; i--)
                {
                    if (pos[i - 1] != PosPreM)
                        continue;
                    var oldPos = i - 1;
                    if (oldPos < basePos && basePos <= newPos)
                        basePos--;
                    b.Move(oldPos, newPos);
                    newPos--;
                }
            }
        }

        // Reph: from the start of the syllable to its place after the base.
        if (start + 1 < end && pos[start] == PosRaToBecomeReph
            && ((b.Categories[start] == Repha) ^ IsLigatedOnly(b, start)))
        {
            var newReph = FindRephPosition(indic, b, start, end, basePos);
            b.Move(start, newReph);
            if (start < basePos && basePos <= newReph)
                basePos--;
        }

        // Pre-base reordering consonant: the form the font built from halant + consonant goes before the base.
        if (tryPref && basePos + 1 < end)
        {
            for (var i = basePos + 1; i < end; i++)
            {
                if ((b.Masks[i] & indic.PrefMask) == 0)
                    continue;
                if (IsLigatedOnly(b, i))
                {
                    var newPos = basePos;
                    if (!indic.IsMalayalamOrTamil)
                    {
                        while (newPos > start && !(Is(b, newPos - 1, M) || Is(b, newPos - 1, H)))
                            newPos--;
                    }
                    if (newPos > start && IsHalant(b, newPos - 1) && newPos < end && IsJoiner(b.Categories[newPos]))
                        newPos++;
                    b.Move(i, newPos);
                    if (newPos <= basePos && basePos < i)
                        basePos++;
                }
                break;
            }
        }

        // 'init': the form of a pre-base vowel sign at the start of a word (Bengali).
        if (indic.InitMask != 0 && wordStart && pos[start] == PosPreM)
            b.Masks[start] |= indic.InitMask;

        b.MergeClusters(start, end);
    }

    private static int FindRephPosition(IndicPlan indic, GlyphBuffer b, int start, int end, int basePos)
    {
        var pos = b.Positions;
        var rephPos = indic.RephPosition;
        int newPos;

        // After the first explicit halant between the reph and the base, if there is one.
        if (rephPos != PosAfterPost)
        {
            newPos = start + 1;
            while (newPos < basePos && !IsHalant(b, newPos))
                newPos++;
            if (newPos < basePos && IsHalant(b, newPos))
            {
                if (newPos + 1 < basePos && IsJoiner(b.Categories[newPos + 1]))
                    newPos++;
                return newPos;
            }
        }

        if (rephPos == PosAfterMain)
        {
            newPos = basePos;
            while (newPos + 1 < end && pos[newPos + 1] <= PosAfterMain)
                newPos++;
            if (newPos < end)
                return newPos;
        }

        if (rephPos == PosAfterSub)
        {
            newPos = basePos;
            while (newPos + 1 < end && pos[newPos + 1] is not (PosPostC or PosAfterPost or PosSmvd))
                newPos++;
            if (newPos < end)
                return newPos;
        }

        if (rephPos == PosAfterPost)
        {
            newPos = start + 1;
            while (newPos < basePos && !IsHalant(b, newPos))
                newPos++;
            if (newPos < basePos && IsHalant(b, newPos))
            {
                if (newPos + 1 < basePos && IsJoiner(b.Categories[newPos + 1]))
                    newPos++;
                return newPos;
            }
        }

        // Otherwise the end of the syllable, before syllable modifiers.
        newPos = end - 1;
        while (newPos > start && pos[newPos] == PosSmvd)
            newPos--;
        // A final vowel sign + halant: the reph goes before the halant so that it can interact with the vowel sign.
        if (IsHalant(b, newPos))
        {
            for (var i = basePos + 1; i < newPos; i++)
            {
                if (b.Categories[i] == M)
                {
                    newPos--;
                    break;
                }
            }
        }
        return newPos;
    }
}
