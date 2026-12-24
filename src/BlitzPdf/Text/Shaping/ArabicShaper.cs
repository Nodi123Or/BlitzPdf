namespace BlitzPdf.Text.Shaping;

/// <summary>
/// Joining analysis for cursive scripts (Arabic, Syriac, N'Ko, Mongolian, Mandaic, Adlam, Hanifi Rohingya): decides
/// for each letter whether it takes its isolated, initial, medial or final form from the Unicode Joining_Type of its
/// neighbours, and enables the matching feature ('isol', 'init', 'medi', 'fina'; Syriac also 'fin2', 'fin3', 'med2')
/// on that glyph only. The font's GSUB lookups do the actual substitution.
/// </summary>
internal static class ArabicShaper
{
    private const byte Isol = 0, Fina = 1, Fin2 = 2, Fin3 = 3, Medi = 4, Med2 = 5, Init = 6, None = 7;

    // Columns: non-joining, left-joining, right-joining, dual-joining, Syriac ALAPH, Syriac DALATH/RISH.
    // Each entry: action for the previous letter, action for this letter, next state.
    private static ReadOnlySpan<byte> StateTable =>
    [
        // State 0: previous was non-joining.
        None, None, 0,  None, Isol, 2,  None, Isol, 1,  None, Isol, 2,  None, Isol, 1,  None, Isol, 6,
        // State 1: previous was right-joining or an isolated ALAPH.
        None, None, 0,  None, Isol, 2,  None, Isol, 1,  None, Isol, 2,  None, Fin2, 5,  None, Isol, 6,
        // State 2: previous was dual- or left-joining, in isolated form so far.
        None, None, 0,  None, Isol, 2,  Init, Fina, 1,  Init, Fina, 3,  Init, Fina, 4,  Init, Fina, 6,
        // State 3: previous was dual-joining, in final form so far.
        None, None, 0,  None, Isol, 2,  Medi, Fina, 1,  Medi, Fina, 3,  Medi, Fina, 4,  Medi, Fina, 6,
        // State 4: previous was a final ALAPH.
        None, None, 0,  None, Isol, 2,  Med2, Isol, 1,  Med2, Isol, 2,  Med2, Fin2, 5,  Med2, Isol, 6,
        // State 5: previous was a FIN2/FIN3 ALAPH.
        None, None, 0,  None, Isol, 2,  Isol, Isol, 1,  Isol, Isol, 2,  Isol, Fin2, 5,  Isol, Isol, 6,
        // State 6: previous was DALATH or RISH.
        None, None, 0,  None, Isol, 2,  None, Isol, 1,  None, Isol, 2,  None, Fin3, 5,  None, Isol, 6,
    ];

    private static readonly string[] s_features = ["isol", "fina", "fin2", "fin3", "medi", "med2", "init"];

    /// <summary>
    /// Arabic mark reordering (Unicode UTR #53): the "modifier" marks that change the letter itself (hamza above and
    /// below, small high letters, ...) go before the vowel marks of the same letter, below-marks first, so that fonts
    /// stack the vowel on top of the modifier. Runs after the marks are in canonical order, with the combining
    /// classes still in <see cref="GlyphBuffer.Positions"/>.
    /// </summary>
    public static void ReorderMarks(BlitzPdf.Fonts.FontFace face, GlyphBuffer b)
    {
        var positions = b.Positions;
        // ALEF WITH MADDA ABOVE is alef + madda when the font has the parts: the madda then heads the above-marks.
        var maddaIsMark = face.GetGlyphId(0x0653) != 0 && face.GetGlyphId(0x0627) != 0;
        for (var start = 0; start < b.Count; start++)
        {
            if (positions[start] == 0)
                continue;
            var end = start + 1;
            while (end < b.Count && positions[end] != 0)
                end++;
            var leadingAbove = maddaIsMark && start > 0 && b.CodePoints[start - 1] == 0x0622;
            ReorderMarkRun(b, start, end, leadingAbove);
            start = end;
        }
    }

    /// <summary>
    /// Hebrew: a below-accent or meteg after patah/qamats + sheva/hiriq goes between the two points (the order fonts
    /// are built for). Same preconditions as <see cref="ReorderMarks"/>.
    /// </summary>
    public static void ReorderHebrewMarks(GlyphBuffer b)
    {
        var positions = b.Positions;
        for (var i = 2; i < b.Count; i++)
        {
            int c0 = positions[i - 2], c1 = positions[i - 1], c2 = positions[i];
            if (c0 is 20 or 21 && c1 is 22 or 23 && c2 is 25 or 220)
            {
                b.MergeClusters(i - 1, i + 1);
                b.Move(i, i - 1);
                // At most one swap per mark sequence.
                while (i < b.Count && positions[i] != 0)
                    i++;
            }
        }
    }

    private static void ReorderMarkRun(GlyphBuffer b, int start, int end, bool leadingAbove)
    {
        var positions = b.Positions;
        var i = start;
        for (var ccc = 220; ccc <= 230; ccc += 10)
        {
            while (i < end && positions[i] < ccc)
                i++;
            if (i == end)
                break;
            if (positions[i] > ccc)
                continue;
            var j = i;
            while (j < end && positions[j] == ccc && IsModifierMark(b.CodePoints[j]) && !(leadingAbove && ccc == 230))
                j++;
            if (i == j)
                continue;

            // Move [i, j) to the front of the run and give it a class below all Arabic vowel marks.
            var moved = j - i;
            if (i > start)
            {
                for (var k = 0; k < moved; k++)
                    b.Move(i + k, start + k);
                b.MergeClusters(start, j);
            }
            var newClass = (byte)(ccc == 220 ? 25 : 26);
            for (var k = 0; k < moved; k++)
                positions[start + k] = newClass;
            start += moved;
            i = j;
        }
    }

    private static bool IsModifierMark(int cp) =>
        cp is 0x0654 or 0x0655 or 0x0658 or 0x06DC or 0x06E3 or 0x06E7 or 0x06E8 or 0x08CA or 0x08CB or 0x08CD or 0x08CE or 0x08CF or 0x08D3 or 0x08F3;

    public static void SetupMasks(ShapePlan plan, GlyphBuffer b)
    {
        Span<uint> masks = stackalloc uint[8];
        for (var i = 0; i < s_features.Length; i++)
            masks[i] = plan.MaskOf(s_features[i]);

        var table = StateTable;
        var state = 0;
        var previous = -1;
        for (var i = 0; i < b.Count; i++)
        {
            var cp = b.CodePoints[i];
            var type = UnicodeTables.GetJoiningType(cp);
            if (type == JoiningType.Transparent)
            {
                // Marks and format characters do not interrupt joining.
                b.Categories[i] = None;
                continue;
            }

            var column = type switch
            {
                JoiningType.Left => 1,
                JoiningType.Right => 2,
                JoiningType.Dual or JoiningType.JoinCausing => 3,
                _ => 0,
            };
            if (cp == 0x0710)
                column = 4;
            else if (cp is 0x0715 or 0x0716 or 0x072A or 0x072F)
                column = 5;

            var entry = (state * 6 + column) * 3;
            var previousAction = table[entry];
            if (previousAction != None && previous >= 0)
                b.Categories[previous] = previousAction;
            b.Categories[i] = table[entry + 1];
            previous = i;
            state = table[entry + 2];
        }

        for (var i = 0; i < b.Count; i++)
            b.Masks[i] |= masks[b.Categories[i]];
    }
}
