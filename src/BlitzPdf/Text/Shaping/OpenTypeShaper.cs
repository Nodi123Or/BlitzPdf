using System.Buffers;
using BlitzPdf.Fonts;
using BlitzPdf.Fonts.OpenType;

namespace BlitzPdf.Text.Shaping;

/// <summary>
/// Shapes one run of text (one font, one script, one direction) into positioned glyphs with the font's OpenType
/// Layout tables: character composition, cmap, GSUB (ligatures, contextual and stylistic forms, Arabic joining,
/// Indic conjuncts and reordering) and GPOS (kerning, mark and cursive attachment).
/// </summary>
/// <remarks>
/// <para>The output is in LOGICAL order, also for right-to-left runs: the caller places runs and glyphs visually using
/// the bidi levels (<see cref="BidiParagraph.ReorderLine"/>) and draws a right-to-left run from its last glyph to its
/// first. Mirrored characters ('(' ↔ ')') are already swapped for right-to-left runs.</para>
/// <para>Cost: the plan is compiled once per (font, script, direction, features) and cached; shaping allocates nothing
/// once the <see cref="GlyphBuffer"/> has grown. For simple scripts the caller can avoid the call altogether, see
/// <see cref="ShapePlan.IsComplex"/> and <see cref="ShapePlan.RequiresEngine(ushort)"/>.</para>
/// </remarks>
internal static class OpenTypeShaper
{
    /// <summary>
    /// Shapes <paramref name="codePoints"/> (logical order) into <paramref name="output"/>. Cluster values are indices
    /// into <paramref name="codePoints"/>.
    /// </summary>
    /// <param name="face">The font of the run.</param>
    /// <param name="codePoints">The characters of the run, in logical order.</param>
    /// <param name="script">The script of the run (<see cref="ScriptItemizer"/>).</param>
    /// <param name="rightToLeft">True for a run with an odd bidi level.</param>
    /// <param name="features">User feature settings; null for the defaults.</param>
    /// <param name="output">Receives the glyphs; previous contents are discarded.</param>
    public static void Shape(FontFace face, ReadOnlySpan<int> codePoints, ScriptTag script, bool rightToLeft,
        FontFeatureSet? features, GlyphBuffer output) =>
        Shape(face.Layout.GetPlan(script, rightToLeft, features), codePoints, output);

    /// <summary>Shapes UTF-16 text; cluster values are indices into <paramref name="text"/>.</summary>
    public static void Shape(FontFace face, ReadOnlySpan<char> text, ScriptTag script, bool rightToLeft,
        FontFeatureSet? features, GlyphBuffer output) =>
        Shape(face.Layout.GetPlan(script, rightToLeft, features), text, output);

    /// <summary>Shapes UTF-16 text with a plan obtained from <see cref="OpenTypeLayout.GetPlan"/>.</summary>
    public static void Shape(ShapePlan plan, ReadOnlySpan<char> text, GlyphBuffer output)
    {
        var codePoints = ArrayPool<int>.Shared.Rent(text.Length);
        var starts = ArrayPool<int>.Shared.Rent(text.Length);
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            starts[count] = i;
            int cp = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                cp = char.ConvertToUtf32(text[i], text[++i]);
            codePoints[count++] = cp;
        }
        Shape(plan, codePoints.AsSpan(0, count), output);
        if (count != text.Length)
        {
            for (var i = 0; i < output.Count; i++)
                output.Clusters[i] = starts[output.Clusters[i]];
        }
        ArrayPool<int>.Shared.Return(codePoints);
        ArrayPool<int>.Shared.Return(starts);
    }

    /// <summary>Shapes code points with a plan obtained from <see cref="OpenTypeLayout.GetPlan"/>.</summary>
    public static void Shape(ShapePlan plan, ReadOnlySpan<int> codePoints, GlyphBuffer output)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(output);
        output.Clear();
        if (codePoints.IsEmpty)
            return;

        var face = plan.Face;
        var layout = face.Layout;
        try
        {
            Fill(plan, codePoints, output);
            if (plan.Kind == ShaperKind.Arabic)
                ArabicShaper.ReorderMarks(face, output);
            else if (plan.Script == ScriptTag.Hebrew)
                ArabicShaper.ReorderHebrewMarks(output);
            MapGlyphs(plan, output);

            switch (plan.Kind)
            {
                case ShaperKind.Arabic:
                    ArabicShaper.SetupMasks(plan, output);
                    break;
                case ShaperKind.Indic:
                    IndicShaper.SetupSyllables(plan, output);
                    break;
            }

            Substitute(plan, layout, output);
            Position(plan, layout, output);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // A corrupted layout table must not break the document: fall back to plain character → glyph mapping.
            output.Clear();
            for (var i = 0; i < codePoints.Length; i++)
                output.Add(codePoints[i], i);
            MapGlyphs(plan, output);
            for (var i = 0; i < output.Count; i++)
                output.XAdvances[i] = face.GetAdvance(output.Glyphs[i]);
        }
        HideDefaultIgnorables(face, output);
    }

    // ---- Characters ---------------------------------------------------------------------------

    /// <summary>
    /// Copies the characters into the buffer with the "normalization-lite": mirroring for right-to-left runs,
    /// decomposing characters the font lacks (and, for Indic scripts, all multi-part vowel signs), putting the marks
    /// on a base into the order fonts expect, composing base + mark when the font has the precomposed glyph, and
    /// Thai/Lao SARA AM.
    /// </summary>
    private static void Fill(ShapePlan plan, ReadOnlySpan<int> codePoints, GlyphBuffer b)
    {
        var face = plan.Face;
        var indic = plan.Kind == ShaperKind.Indic;
        var thai = plan.Script == ScriptTag.Thai || plan.Script == ScriptTag.Lao;
        // Hebrew presentation forms stand in for mark positioning the font does not have.
        var hebrewForms = plan.Script == ScriptTag.Hebrew && plan.MaskOf("mark") == 0;
        b.EnsureCapacity(codePoints.Length);
        var saraAmAt = -1;   // index of a SARA AM whose nikhahit has already been emitted
        var saraAmBase = 0;

        b.Variations?.Clear();
        for (var i = 0; i < codePoints.Length; i++)
        {
            var cp = codePoints[i];
            if (i > 0 && (cp is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF) && b.Count > 0 && face.GetVariation(codePoints[i - 1], cp) is >= 0 and var variation)
            {
                // The font knows the character with this selector: the two are one glyph.
                if (variation > 0)
                    (b.Variations ??= [])[b.Clusters[b.Count - 1]] = (ushort)variation;
                continue;
            }
            if (cp < 0x300)
            {
                // Fast path: nothing below U+0300 combines with what precedes it or decomposes for a script.
                if (plan.RightToLeft && cp is not (< 0x28 or (> 0x3E and < 0x5B) or (> 0x5D and < 0x7B) or (> 0x7D and < 0xAB)))
                {
                    var mirrored = UnicodeTables.GetMirror(cp);
                    if (mirrored != cp && face.GetGlyphId(mirrored) != 0)
                        cp = mirrored;
                }
                if (cp < 0xC0 || face.GetGlyphId(cp) != 0)
                {
                    b.Add(cp, i);
                    continue;
                }
            }
            else if (plan.RightToLeft)
            {
                var mirrored = UnicodeTables.GetMirror(cp);
                if (mirrored != cp && face.GetGlyphId(mirrored) != 0)
                    cp = mirrored;
            }

            if (thai && cp is (>= 0x0E00 and < 0x0F00))
            {
                // SARA AM is NIKHAHIT (a mark above) + SARA AA; the nikhahit goes before the tone marks that
                // directly precede the vowel, so that they stack on top of it.
                if (cp is 0x0E33 or 0x0EB3)
                {
                    if (saraAmAt == i)
                    {
                        Emit(face, b, cp - 1, i, false, false); // SARA AA
                        b.MergeClusters(saraAmBase, b.Count);
                        continue;
                    }
                    if (face.GetGlyphId(cp + 0x1A) != 0 && face.GetGlyphId(cp - 1) != 0)
                    {
                        var baseIndex = Math.Max(b.Count - 1, 0);
                        Emit(face, b, cp + 0x1A, i, false, false); // NIKHAHIT
                        Emit(face, b, cp - 1, i, false, false);
                        b.MergeClusters(baseIndex, b.Count);
                        continue;
                    }
                }
                else if (saraAmAt < i && IsThaiAboveMark(cp))
                {
                    var j = i + 1;
                    while (j < codePoints.Length && IsThaiAboveMark(codePoints[j]))
                        j++;
                    if (j < codePoints.Length && codePoints[j] is 0x0E33 or 0x0EB3
                        && face.GetGlyphId(codePoints[j] + 0x1A) != 0 && face.GetGlyphId(codePoints[j] - 1) != 0)
                    {
                        saraAmAt = j;
                        saraAmBase = Math.Max(b.Count - 1, 0);
                        Emit(face, b, codePoints[j] + 0x1A, i, false, false); // NIKHAHIT, ahead of the tone marks
                    }
                    else
                    {
                        saraAmAt = j - 1; // no SARA AM after this mark sequence: do not look again
                    }
                }
            }

            // Indic: every multi-part vowel sign is split (its left part is reordered); otherwise only characters
            // the font lacks are replaced by their parts (ǘ → ü + ◌́ → u + ◌̈ + ◌́).
            var decompose = indic
                ? cp is >= 0x900 and < 0xD80 and not (0x0931 or 0x09DC or 0x09DD or 0x0B94)
                : face.GetGlyphId(cp) == 0;
            if (decompose && UnicodeTables.Decompose(cp, out var first, out var second) && face.GetGlyphId(second) != 0)
            {
                if (UnicodeTables.Decompose(first, out var a1, out var a2) && (indic || face.GetGlyphId(first) == 0)
                    && face.GetGlyphId(a1) != 0 && face.GetGlyphId(a2) != 0)
                {
                    Emit(face, b, a1, i, hebrewForms, indic);
                    Emit(face, b, a2, i, hebrewForms, indic);
                    Emit(face, b, second, i, hebrewForms, indic);
                    continue;
                }
                if (face.GetGlyphId(first) != 0)
                {
                    Emit(face, b, first, i, hebrewForms, indic);
                    Emit(face, b, second, i, hebrewForms, indic);
                    continue;
                }
            }
            Emit(face, b, cp, i, hebrewForms, indic);
        }
    }

    /// <summary>
    /// Appends one character. A mark joins the marks of its base: the base is split into its parts when the font has
    /// them (é + ◌̨ is e + ◌̨ + ◌́), the marks are put in canonical order (by combining class), and whatever the font
    /// has as one glyph is composed again (ę + ◌́). <see cref="GlyphBuffer.Positions"/> holds the combining class meanwhile.
    /// </summary>
    private static void Emit(FontFace face, GlyphBuffer b, int cp, int cluster, bool hebrewForms, bool indic)
    {
        var count = b.Count;
        if (count == 0 || cp >= 0x3100 || !UnicodeTables.IsMark(cp))
        {
            b.Add(cp, cluster);
            return;
        }

        // The base: the last character that is not a reorderable mark.
        var starter = count - 1;
        while (starter > 0 && b.Positions[starter] != 0)
            starter--;
        var hasStarter = b.Positions[starter] == 0;
        if (hasStarter && !indic)
            DecomposeStarter(face, b, starter);

        AddMark(b, cp, cluster);
        if (!hasStarter)
            return;

        // Compose again, in order; a mark of the same or a higher class in between blocks composition.
        for (var i = starter + 1; i < b.Count;)
        {
            var blocked = i != starter + 1 && b.Positions[i - 1] >= b.Positions[i];
            var starterCp = b.CodePoints[starter];
            // Indic vowel signs stay split; a consonant + nukta may compose.
            if (!blocked && !(indic && UnicodeTables.IsMark(starterCp)))
            {
                var mark = b.CodePoints[i];
                var composed = UnicodeTables.Compose(starterCp, mark);
                if (composed == 0 && hebrewForms)
                    composed = UnicodeTables.ComposeHebrew(starterCp, mark);
                else if (composed == 0 && starterCp == 0x09AF && mark == 0x09BC)
                    composed = 0x09DF;
                if (composed != 0 && face.GetGlyphId(composed) != 0)
                {
                    b.CodePoints[starter] = composed;
                    b.MergeClusters(starter, i + 1);
                    b.RemoveAt(i);
                    continue;
                }
            }
            i++;
        }
    }

    /// <summary>Appends a mark and sorts it into the marks before it by combining class (stable).</summary>
    private static void AddMark(GlyphBuffer b, int cp, int cluster)
    {
        var count = b.Count;
        var ccc = (byte)UnicodeTables.GetModifiedCombiningClass(cp);
        b.Add(cp, cluster);
        b.Positions[count] = ccc;
        if (ccc == 0)
            return;
        var target = count;
        while (target > 0 && b.Positions[target - 1] > ccc)
            target--;
        if (target != count)
        {
            b.Move(count, target);
            b.MergeClusters(Math.Max(target - 1, 0), count + 1);
        }
    }

    /// <summary>Replaces a precomposed base by its base letter and marks, as deep as the font has the parts.</summary>
    private static void DecomposeStarter(FontFace face, GlyphBuffer b, int starter)
    {
        var current = b.CodePoints[starter];
        if (current < 0xC0)
            return;
        Span<int> marks = stackalloc int[4];
        var depth = 0;
        var validBase = 0;
        var validDepth = 0;
        while (depth < marks.Length && UnicodeTables.Decompose(current, out var first, out var second)
               && UnicodeTables.GetCombiningClass(second) != 0 && face.GetGlyphId(second) != 0)
        {
            marks[depth++] = second;
            current = first;
            if (face.GetGlyphId(first) != 0)
            {
                validBase = first;
                validDepth = depth;
            }
        }
        if (validDepth == 0)
            return;

        b.CodePoints[starter] = validBase;
        var cluster = b.Clusters[starter];
        // The marks of the base come before the marks that already follow it; the innermost one was found last.
        var insertAt = starter + 1;
        for (var i = validDepth - 1; i >= 0; i--)
        {
            b.Add(marks[i], cluster);
            b.Positions[b.Count - 1] = (byte)UnicodeTables.GetModifiedCombiningClass(marks[i]);
            b.Move(b.Count - 1, insertAt++);
        }
        // Restore canonical order (stable insertion sort by combining class).
        for (var i = starter + 2; i < b.Count; i++)
        {
            var ccc = b.Positions[i];
            var target = i;
            while (target > starter + 1 && b.Positions[target - 1] > ccc)
                target--;
            if (target != i)
                b.Move(i, target);
        }
        b.MergeClusters(starter, b.Count);
    }

    /// <summary>Thai and Lao marks above the consonant (Lao mirrors the layout of the Thai block).</summary>
    private static bool IsThaiAboveMark(int c)
    {
        var t = c is >= 0x0E80 and < 0x0F00 ? c - 0x80 : c;
        return t is 0x0E31 or (>= 0x0E34 and <= 0x0E37) or 0x0E3B or (>= 0x0E47 and <= 0x0E4E);
    }

    /// <summary>cmap, glyph classes and the initial masks.</summary>
    private static void MapGlyphs(ShapePlan plan, GlyphBuffer b)
    {
        var face = plan.Face;
        var gdef = face.Layout.Gdef;
        var hasClasses = gdef.HasGlyphClasses;
        var ascii = face.AsciiGlyphs;
        for (var i = 0; i < b.Count; i++)
        {
            var cp = b.CodePoints[i];
            ushort glyph;
            byte charProps = 0;
            var mark = false;
            if ((uint)cp < 128)
            {
                glyph = ascii[cp];
            }
            else
            {
                glyph = face.GetGlyphId(cp);
                if (b.Variations is { Count: > 0 } variations && variations.TryGetValue(b.Clusters[i], out var variation) && !UnicodeTables.IsMark(cp))
                    glyph = variation;
                if (cp >= 0x300)
                {
                    if (UnicodeTables.IsDefaultIgnorable(cp))
                    {
                        charProps = GlyphBuffer.DefaultIgnorable;
                        if (cp == 0x200C)
                            charProps |= GlyphBuffer.Zwnj;
                        else if (cp == 0x200D)
                            charProps |= GlyphBuffer.Zwj;
                    }
                    else if (UnicodeTables.IsMark(cp))
                    {
                        charProps = GlyphBuffer.UnicodeMark;
                        mark = UnicodeTables.IsNonSpacingMark(cp);
                    }
                }
                else if (cp == 0xAD)
                {
                    charProps = GlyphBuffer.DefaultIgnorable;
                }
            }

            b.Glyphs[i] = glyph;
            b.CharProps[i] = charProps;
            b.Props[i] = hasClasses ? (byte)gdef.GlyphClass(glyph) : mark ? GlyphBuffer.ClassMark : GlyphBuffer.ClassBase;
            b.Masks[i] = ShapePlan.GlobalMask;
        }
    }

    // ---- Substitution and positioning ------------------------------------------------------------

    private static void Substitute(ShapePlan plan, OpenTypeLayout layout, GlyphBuffer b)
    {
        var gsub = layout.Gsub;
        var lookups = plan.GsubLookups;
        var next = 0;
        for (var stage = 0; stage < plan.GsubStageEnds.Length; stage++)
        {
            if (gsub is not null)
            {
                for (var end = plan.GsubStageEnds[stage]; next < end; next++)
                {
                    var l = lookups[next];
                    LayoutEngine.ApplyLookup(gsub, layout.Gdef, b, l.Index, l.Mask, l.AutoZwj, l.AutoZwnj, l.PerSyllable, l.Alternate, plan.RightToLeft);
                }
            }
            switch (plan.Pauses[stage])
            {
                case PlanPause.IndicInitialReordering:
                    IndicShaper.InitialReordering(plan, b);
                    break;
                case PlanPause.IndicFinalReordering:
                    IndicShaper.FinalReordering(plan, b);
                    break;
            }
        }
    }

    private static void Position(ShapePlan plan, OpenTypeLayout layout, GlyphBuffer b)
    {
        var face = plan.Face;
        for (var i = 0; i < b.Count; i++)
        {
            b.XAdvances[i] = face.GetAdvance(b.Glyphs[i]);
            b.XOffsets[i] = 0;
            b.YOffsets[i] = 0;
            b.AttachTypes[i] = 0;
            b.AttachChains[i] = 0;
        }

        var gpos = layout.Gpos;
        if (gpos is not null)
        {
            foreach (var l in plan.GposLookups)
                LayoutEngine.ApplyLookup(gpos, layout.Gdef, b, l.Index, l.Mask, l.AutoZwj, l.AutoZwnj, l.PerSyllable, l.Alternate, plan.RightToLeft);
        }
        if (plan.KerningEnabled && !plan.HasGposKerning && !layout.GposHasKerning && face.HasKerning)
        {
            // Legacy 'kern' table (fonts whose GPOS, if any, does not kern). Marks are skipped.
            var previous = -1;
            for (var i = 0; i < b.Count; i++)
            {
                if (b.IsMark(i))
                    continue;
                if (previous >= 0)
                    b.XAdvances[previous] += face.GetKerning(b.Glyphs[previous], b.Glyphs[i]);
                previous = i;
            }
        }

        // Marks do not advance the pen. (Indic fonts class spacing vowel signs as marks: their advances stay.)
        if (plan.Kind != ShaperKind.Indic)
        {
            var adjust = gpos is null && !plan.RightToLeft;
            for (var i = 0; i < b.Count; i++)
            {
                if (!b.IsMark(i) || b.XAdvances[i] == 0)
                    continue;
                if (adjust)
                    b.XOffsets[i] -= b.XAdvances[i];
                b.XAdvances[i] = 0;
            }
        }

        LayoutEngine.FinishPositions(b, plan.RightToLeft);
    }

    /// <summary>Invisible characters (ZWJ, ZWNJ, soft hyphen, variation selectors, bidi controls) draw nothing and take no space.</summary>
    private static void HideDefaultIgnorables(FontFace face, GlyphBuffer b)
    {
        ushort space = 0;
        var haveSpace = false;
        for (var i = 0; i < b.Count; i++)
        {
            if ((b.CharProps[i] & GlyphBuffer.DefaultIgnorable) == 0 || (b.Props[i] & GlyphBuffer.Substituted) != 0)
                continue;
            if (!haveSpace)
            {
                space = face.AsciiGlyphs[' '];
                haveSpace = true;
            }
            b.Glyphs[i] = space;
            b.XAdvances[i] = 0;
            b.XOffsets[i] = 0;
            b.YOffsets[i] = 0;
        }
    }
}

/// <summary>Shaping queries on a font, for callers that want to skip the shaping engine when it cannot change anything.</summary>
internal static class FontFaceShapingExtensions
{
    /// <summary>
    /// True when text of this script in this font has to go through <see cref="OpenTypeShaper"/>: the script itself is
    /// complex (joining, reordering, mandatory marks). For other scripts ask the plan per glyph
    /// (<see cref="ShapePlan.RequiresEngine(ushort)"/>) or per font (<see cref="HasSubstitutionFeatures"/>).
    /// </summary>
    public static bool NeedsComplexShaping(this FontFace face, ScriptTag script) => script.IsComplex;

    /// <summary>
    /// Whether the default (or given) features of the script substitute or position anything beyond pair kerning in
    /// this font. False means: cmap + advances + <see cref="FontFace.GetKerning"/> is already the full result.
    /// </summary>
    public static bool HasSubstitutionFeatures(this FontFace face, ScriptTag script, FontFeatureSet? features = null)
    {
        var plan = face.Layout.GetPlan(script, rightToLeft: false, features);
        return plan.HasSubstitutions || plan.HasNonKerningPositioning;
    }
}
