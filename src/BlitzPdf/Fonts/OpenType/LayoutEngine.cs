using System.Numerics;
using BlitzPdf.Text.Shaping;

namespace BlitzPdf.Fonts.OpenType;

/// <summary>State of applying one lookup to a glyph buffer.</summary>
internal ref struct ApplyContext
{
    public ReadOnlySpan<byte> Data;
    public GlyphBuffer Buffer;
    public LayoutTable Table;
    public GdefTable Gdef;
    public bool IsGpos;
    public bool RightToLeft;

    /// <summary>Only glyphs whose mask intersects this one are touched (input sequence only).</summary>
    public uint Mask;
    public int Flag;
    public int MarkSet;

    /// <summary>ZWJ is transparent in input sequences (off for scripts where it is meaningful, e.g. Indic).</summary>
    public bool AutoZwj;
    public bool AutoZwnj;

    /// <summary>Input sequences do not cross syllable boundaries.</summary>
    public bool PerSyllable;

    /// <summary>Zero-based alternate for AlternateSubst (feature value - 1).</summary>
    public int AlternateIndex;
    public int Nesting;

    /// <summary>The current glyph; a subtable that applies moves it to the next glyph to process.</summary>
    public int Index;
}

/// <summary>
/// Applies OpenType lookups to a <see cref="GlyphBuffer"/>: GSUB types 1–8 and GPOS types 1–9, with lookup flags,
/// mark filtering, contextual lookups (all formats) and nested lookups. Reads the tables in place; allocates nothing.
/// </summary>
/// <remarks>
/// A corrupted table surfaces as <see cref="ArgumentOutOfRangeException"/>/<see cref="IndexOutOfRangeException"/>
/// from the span accesses; the caller (the shaper) catches them and leaves the rest of the text unshaped.
/// </remarks>
internal static class LayoutEngine
{
    private const int MaxContext = 64;
    private const int MaxNesting = 6;

    private const int MatchGlyph = 0;
    private const int MatchClass = 1;
    private const int MatchCoverage = 2;

    /// <summary>Applies one lookup over the whole buffer.</summary>
    public static void ApplyLookup(LayoutTable table, GdefTable gdef, GlyphBuffer buffer, int lookupIndex, uint mask,
        bool autoZwj, bool autoZwnj, bool perSyllable, int alternateIndex, bool rightToLeft)
    {
        if ((uint)lookupIndex >= (uint)table.LookupCount || buffer.Count == 0)
            return;
        var info = table.GetLookup(lookupIndex);
        if (info.Subtables.Length == 0)
            return;

        var c = new ApplyContext
        {
            Data = table.Data,
            Buffer = buffer,
            Table = table,
            Gdef = gdef,
            IsGpos = table.IsGpos,
            RightToLeft = rightToLeft,
            Mask = mask,
            Flag = info.Flag,
            MarkSet = info.MarkFilteringSet,
            AutoZwj = autoZwj,
            AutoZwnj = autoZwnj,
            PerSyllable = perSyllable,
            AlternateIndex = alternateIndex,
        };

        if (!table.IsGpos && info.Type == 8)
        {
            // Reverse chaining substitution runs from the end of the text.
            for (var i = buffer.Count - 1; i >= 0; i--)
            {
                if ((buffer.Masks[i] & mask) != 0 && info.Covers(buffer.Glyphs[i]) && CheckGlyphProperty(ref c, i, c.Flag))
                {
                    c.Index = i;
                    ApplySubtables(ref c, info);
                }
            }
            return;
        }

        // A guard against lookups that keep growing the buffer.
        var budget = buffer.Count * 16 + 1024;
        var index = 0;
        while (index < buffer.Count)
        {
            if ((buffer.Masks[index] & mask) != 0 && info.Covers(buffer.Glyphs[index]) && CheckGlyphProperty(ref c, index, c.Flag))
            {
                var before = buffer.Count;
                c.Index = index;
                if (ApplySubtables(ref c, info))
                {
                    if (c.Index > index)
                        index = c.Index;
                    else if (buffer.Count >= before)
                        index++;
                    if (--budget < 0)
                        return;
                    continue;
                }
            }
            index++;
        }
    }

    private static bool ApplySubtables(ref ApplyContext c, LookupInfo info)
    {
        if (c.IsGpos && info.Type == 2)
            return ApplyPairLookup(ref c, info);
        var offsets = info.Subtables;
        var types = info.SubtableTypes;
        var glyph = c.Buffer.Glyphs[c.Index];
        for (var s = 0; s < offsets.Length; s++)
        {
            if (!info.SubtableMayCover(s, glyph))
                continue;
            var applied = c.IsGpos ? ApplyGpos(ref c, types[s], offsets[s]) : ApplyGsub(ref c, types[s], offsets[s]);
            if (applied)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Pair adjustment for a whole lookup. Kerning lookups have many subtables and are asked about every pair of
    /// the text, so the outcome per glyph pair (which subtable and record matched, or none) is cached.
    /// </summary>
    private static bool ApplyPairLookup(ref ApplyContext c, LookupInfo info)
    {
        var b = c.Buffer;
        var index = c.Index;
        var second = NextUnskipped(ref c, index, c.Flag);
        if (second < 0)
            return false;
        int glyph = b.Glyphs[index], secondGlyph = b.Glyphs[second];
        var d = c.Data;

        // Entry: pair (32 bits) | state (8 bits: 0 empty, 1 no match, n + 2 = subtable n) | value offset (24 bits).
        var pair = (uint)glyph << 16 | (uint)secondGlyph;
        var cache = info.PairCache;
        ref var slot = ref cache[(pair * 0x9E3779B1u) >> (32 - LookupInfo.PairCacheBits)];
        var entry = Volatile.Read(ref slot);
        int subtable, valueOffset;
        var state = (int)((ulong)entry >> 24) & 0xFF;
        if ((uint)((ulong)entry >> 32) == pair && state != 0)
        {
            subtable = state - 2;
            valueOffset = (int)entry & 0xFFFFFF;
        }
        else
        {
            subtable = -1;
            valueOffset = 0;
            var offsets = info.Subtables;
            for (var s = 0; s < offsets.Length; s++)
            {
                if (info.SubtableMayCover(s, glyph) && FindPair(d, offsets[s], glyph, secondGlyph, out valueOffset))
                {
                    subtable = s;
                    break;
                }
            }
            if (subtable < 0)
                valueOffset = 0;
            if (subtable < 250 && valueOffset < 1 << 24)
                Volatile.Write(ref slot, (long)((ulong)pair << 32 | (uint)(subtable + 2) << 24 | (uint)valueOffset));
        }
        if (subtable < 0)
            return false;

        var offset = info.Subtables[subtable];
        var format1 = Be.U16(d, offset + 4);
        var format2 = Be.U16(d, offset + 6);
        ApplyValue(ref c, index, format1, valueOffset);
        ApplyValue(ref c, second, format2, valueOffset + ValueSize(format1));
        c.Index = format2 != 0 ? second + 1 : second;
        return true;
    }

    /// <summary>Whether a PairPos subtable applies to the pair, and where its two value records are.</summary>
    private static bool FindPair(ReadOnlySpan<byte> d, int offset, int glyph, int secondGlyph, out int valueOffset)
    {
        valueOffset = 0;
        var format = Be.U16(d, offset);
        var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
        if (coverage < 0)
            return false;
        int size1 = ValueSize(Be.U16(d, offset + 4)), size2 = ValueSize(Be.U16(d, offset + 6));

        if (format == 1)
        {
            if (coverage >= Be.U16(d, offset + 8))
                return false;
            var set = offset + Be.U16(d, offset + 10 + coverage * 2);
            var recordSize = 2 + size1 + size2;
            int lo = 0, hi = Be.U16(d, set) - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) >>> 1;
                var rec = set + 2 + mid * recordSize;
                var g = Be.U16(d, rec);
                if (g == secondGlyph)
                {
                    valueOffset = rec + 2;
                    return true;
                }
                if (g < secondGlyph)
                    lo = mid + 1;
                else
                    hi = mid - 1;
            }
            return false;
        }
        if (format == 2)
        {
            var class1 = LayoutTable.ClassOf(d, offset + Be.U16(d, offset + 8), glyph);
            var class2 = LayoutTable.ClassOf(d, offset + Be.U16(d, offset + 10), secondGlyph);
            var class1Count = Be.U16(d, offset + 12);
            var class2Count = Be.U16(d, offset + 14);
            if (class1 >= class1Count || class2 >= class2Count)
                return false;
            valueOffset = offset + 16 + (class1 * class2Count + class2) * (size1 + size2);
            return true;
        }
        return false;
    }

    private static bool ApplyNested(ref ApplyContext c, int lookupIndex)
    {
        if (c.Nesting >= MaxNesting || (uint)lookupIndex >= (uint)c.Table.LookupCount)
            return false;
        var info = c.Table.GetLookup(lookupIndex);
        if (!c.IsGpos && info.Type == 8)
            return false;
        if (!info.Covers(c.Buffer.Glyphs[c.Index]))
            return false;

        var flag = c.Flag;
        var markSet = c.MarkSet;
        c.Flag = info.Flag;
        c.MarkSet = info.MarkFilteringSet;
        c.Nesting++;
        var applied = ApplySubtables(ref c, info);
        c.Nesting--;
        c.Flag = flag;
        c.MarkSet = markSet;
        return applied;
    }

    // ---- Glyph filtering ------------------------------------------------------------------------

    private static bool CheckGlyphProperty(ref ApplyContext c, int index, int flag)
    {
        var cls = c.Buffer.Props[index] & GlyphBuffer.ClassMask;
        if ((flag & LookupFlags.IgnoreMask) != 0)
        {
            if (cls == GlyphBuffer.ClassBase && (flag & LookupFlags.IgnoreBaseGlyphs) != 0)
                return false;
            if (cls == GlyphBuffer.ClassLigature && (flag & LookupFlags.IgnoreLigatures) != 0)
                return false;
            if (cls == GlyphBuffer.ClassMark && (flag & LookupFlags.IgnoreMarks) != 0)
                return false;
        }
        if (cls == GlyphBuffer.ClassMark)
        {
            if ((flag & LookupFlags.UseMarkFilteringSet) != 0)
                return c.Gdef.MarkSetCovers(c.MarkSet, c.Buffer.Glyphs[index]);
            if ((flag & LookupFlags.MarkAttachmentTypeMask) != 0)
                return flag >> 8 == c.Gdef.MarkAttachClass(c.Buffer.Glyphs[index]);
        }
        return true;
    }

    /// <summary>0 = must be matched, 1 = skipped, 2 = skipped unless it matches explicitly (invisible characters).</summary>
    private static int MaySkip(ref ApplyContext c, int index, int flag, bool contextMatch)
    {
        if (!CheckGlyphProperty(ref c, index, flag))
            return 1;
        var props = c.Buffer.CharProps[index];
        if ((props & GlyphBuffer.DefaultIgnorable) != 0 && (c.Buffer.Props[index] & GlyphBuffer.Substituted) == 0)
        {
            var ignoreZwnj = c.IsGpos || (contextMatch && c.AutoZwnj);
            var ignoreZwj = contextMatch || c.AutoZwj;
            if ((ignoreZwnj || (props & GlyphBuffer.Zwnj) == 0) && (ignoreZwj || (props & GlyphBuffer.Zwj) == 0))
                return 2;
        }
        return 0;
    }

    private static int NextUnskipped(ref ApplyContext c, int from, int flag)
    {
        for (var j = from + 1; j < c.Buffer.Count; j++)
        {
            if (MaySkip(ref c, j, flag, false) == 0)
                return j;
        }
        return -1;
    }

    private static int PreviousUnskipped(ref ApplyContext c, int from, int flag)
    {
        for (var j = from - 1; j >= 0; j--)
        {
            if (MaySkip(ref c, j, flag, false) == 0)
                return j;
        }
        return -1;
    }

    // ---- Sequence matching ------------------------------------------------------------------------

    private static bool MatchValue(ReadOnlySpan<byte> d, int glyph, int value, int kind, int matchBase) => kind switch
    {
        MatchGlyph => glyph == value,
        MatchClass => LayoutTable.ClassOf(d, matchBase, glyph) == value,
        _ => LayoutTable.CoverageIndex(d, matchBase + value, glyph) >= 0,
    };

    private static int LigComp(GlyphBuffer b, int i) => (b.Props[i] & GlyphBuffer.LigatureBase) != 0 ? 0 : b.LigComps[i];

    private static int NumComps(GlyphBuffer b, int i) =>
        (b.Props[i] & GlyphBuffer.LigatureBase) != 0 && (b.Props[i] & GlyphBuffer.ClassMask) == GlyphBuffer.ClassLigature
            ? Math.Max((int)b.LigComps[i], 1)
            : 1;

    /// <summary>
    /// Matches an input sequence that starts at the current glyph. <paramref name="valuesOffset"/> points at the values
    /// of the 2nd..count-th glyph. Fills <paramref name="positions"/> and returns the index after the last matched glyph.
    /// </summary>
    private static bool MatchInput(ref ApplyContext c, int count, int valuesOffset, int kind, int matchBase, scoped Span<int> positions, out int end)
    {
        end = 0;
        if (count > MaxContext)
            return false;
        var b = c.Buffer;
        var j = c.Index;
        positions[0] = j;
        var syllable = c.PerSyllable ? b.Syllables[j] : (byte)0;
        var firstLigId = b.LigIds[j];
        var firstLigComp = LigComp(b, j);

        for (var i = 1; i < count; i++)
        {
            var value = Be.U16(c.Data, valuesOffset + (i - 1) * 2);
            while (true)
            {
                if (++j >= b.Count)
                    return false;
                var skip = MaySkip(ref c, j, c.Flag, false);
                if (skip == 1)
                    continue;
                if ((b.Masks[j] & c.Mask) != 0 && (syllable == 0 || b.Syllables[j] == syllable) && MatchValue(c.Data, b.Glyphs[j], value, kind, matchBase))
                    break;
                if (skip == 0)
                    return false;
            }

            // Marks that belong to different components of a ligature do not combine.
            var ligId = b.LigIds[j];
            var ligComp = LigComp(b, j);
            if (firstLigId != 0 && firstLigComp != 0)
            {
                if (firstLigId != ligId || firstLigComp != ligComp)
                    return false;
            }
            else if (ligId != 0 && ligComp != 0 && ligId != firstLigId)
            {
                return false;
            }
            positions[i] = j;
        }
        end = j + 1;
        return true;
    }

    private static bool MatchBacktrack(ref ApplyContext c, int count, int valuesOffset, int kind, int matchBase)
    {
        var b = c.Buffer;
        var j = c.Index;
        for (var i = 0; i < count; i++)
        {
            var value = Be.U16(c.Data, valuesOffset + i * 2);
            while (true)
            {
                if (--j < 0)
                    return false;
                var skip = MaySkip(ref c, j, c.Flag, true);
                if (skip == 1)
                    continue;
                if (MatchValue(c.Data, b.Glyphs[j], value, kind, matchBase))
                    break;
                if (skip == 0)
                    return false;
            }
        }
        return true;
    }

    private static bool MatchLookahead(ref ApplyContext c, int count, int valuesOffset, int kind, int matchBase, int start)
    {
        var b = c.Buffer;
        var j = start - 1;
        for (var i = 0; i < count; i++)
        {
            var value = Be.U16(c.Data, valuesOffset + i * 2);
            while (true)
            {
                if (++j >= b.Count)
                    return false;
                var skip = MaySkip(ref c, j, c.Flag, true);
                if (skip == 1)
                    continue;
                if (MatchValue(c.Data, b.Glyphs[j], value, kind, matchBase))
                    break;
                if (skip == 0)
                    return false;
            }
        }
        return true;
    }

    /// <summary>Matches backtrack + input + lookahead and applies the nested lookups.</summary>
    private static bool ApplyChainRule(ref ApplyContext c,
        int backCount, int backOffset, int backKind, int backBase,
        int inputCount, int inputOffset, int inputKind, int inputBase,
        int lookCount, int lookOffset, int lookKind, int lookBase,
        int recordCount, int recordOffset)
    {
        if (inputCount == 0)
            return false;
        Span<int> positions = stackalloc int[MaxContext];
        if (!MatchInput(ref c, inputCount, inputOffset, inputKind, inputBase, positions, out var end))
            return false;
        if (backCount > 0 && !MatchBacktrack(ref c, backCount, backOffset, backKind, backBase))
            return false;
        if (lookCount > 0 && !MatchLookahead(ref c, lookCount, lookOffset, lookKind, lookBase, end))
            return false;

        ApplyLookupRecords(ref c, inputCount, positions, recordOffset, recordCount, end);
        return true;
    }

    private static void ApplyLookupRecords(ref ApplyContext c, int count, scoped Span<int> positions, int recordOffset, int recordCount, int matchEnd)
    {
        var b = c.Buffer;
        var end = matchEnd;
        for (var r = 0; r < recordCount; r++)
        {
            var sequenceIndex = Be.U16(c.Data, recordOffset + r * 4);
            var lookupIndex = Be.U16(c.Data, recordOffset + r * 4 + 2);
            if (sequenceIndex >= count)
                continue;

            var originalLength = b.Count;
            c.Index = positions[sequenceIndex];
            if (c.Index >= b.Count || !ApplyNested(ref c, lookupIndex))
                continue;

            var delta = b.Count - originalLength;
            if (delta == 0)
                continue;

            // The nested lookup changed the length: shift the positions after it.
            end += delta;
            if (end < positions[sequenceIndex])
            {
                delta += positions[sequenceIndex] - end;
                end = positions[sequenceIndex];
            }
            var next = sequenceIndex + 1;
            if (delta > 0)
            {
                if (delta + count > MaxContext)
                    break;
            }
            else
            {
                delta = Math.Max(delta, next - count);
                next -= delta;
            }
            positions.Slice(next, count - next).CopyTo(positions[(next + delta)..]);
            next += delta;
            count += delta;
            for (var j = sequenceIndex + 1; j < next; j++)
                positions[j] = positions[j - 1] + 1;
            for (; next < count; next++)
                positions[next] += delta;
        }
        c.Index = Math.Min(Math.Max(end, 0), b.Count);
    }

    /// <summary>Context (GSUB 5 / GPOS 7) and chaining context (GSUB 6 / GPOS 8), formats 1–3.</summary>
    private static bool ApplyContextual(ref ApplyContext c, int offset, bool chain)
    {
        var d = c.Data;
        var b = c.Buffer;
        var glyph = b.Glyphs[c.Index];
        var format = Be.U16(d, offset);

        if (format == 1 || format == 2)
        {
            var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
            if (coverage < 0)
                return false;

            int setIndex, setCountOffset, kind;
            int backBase = 0, inputBase = 0, lookBase = 0;
            if (format == 1)
            {
                kind = MatchGlyph;
                setIndex = coverage;
                setCountOffset = offset + 4;
            }
            else
            {
                kind = MatchClass;
                if (chain)
                {
                    backBase = offset + Be.U16(d, offset + 4);
                    inputBase = offset + Be.U16(d, offset + 6);
                    lookBase = offset + Be.U16(d, offset + 8);
                    setCountOffset = offset + 10;
                }
                else
                {
                    inputBase = offset + Be.U16(d, offset + 4);
                    setCountOffset = offset + 6;
                }
                setIndex = LayoutTable.ClassOf(d, inputBase, glyph);
            }

            if (setIndex >= Be.U16(d, setCountOffset))
                return false;
            var setOffset = Be.U16(d, setCountOffset + 2 + setIndex * 2);
            if (setOffset == 0)
                return false;
            var set = offset + setOffset;
            var ruleCount = Be.U16(d, set);
            for (var r = 0; r < ruleCount; r++)
            {
                var rule = set + Be.U16(d, set + 2 + r * 2);
                bool applied;
                if (chain)
                {
                    var backCount = Be.U16(d, rule);
                    var backOffset = rule + 2;
                    var inputCountOffset = backOffset + backCount * 2;
                    var inputCount = Be.U16(d, inputCountOffset);
                    var inputOffset = inputCountOffset + 2;
                    var lookCountOffset = inputOffset + Math.Max(inputCount - 1, 0) * 2;
                    var lookCount = Be.U16(d, lookCountOffset);
                    var lookOffset = lookCountOffset + 2;
                    var recordCountOffset = lookOffset + lookCount * 2;
                    applied = ApplyChainRule(ref c,
                        backCount, backOffset, kind, backBase,
                        inputCount, inputOffset, kind, inputBase,
                        lookCount, lookOffset, kind, lookBase,
                        Be.U16(d, recordCountOffset), recordCountOffset + 2);
                }
                else
                {
                    var inputCount = Be.U16(d, rule);
                    var recordCount = Be.U16(d, rule + 2);
                    var inputOffset = rule + 4;
                    applied = ApplyChainRule(ref c,
                        0, 0, kind, 0,
                        inputCount, inputOffset, kind, inputBase,
                        0, 0, kind, 0,
                        recordCount, inputOffset + Math.Max(inputCount - 1, 0) * 2);
                }
                if (applied)
                    return true;
            }
            return false;
        }

        if (format == 3)
        {
            if (chain)
            {
                var backCount = Be.U16(d, offset + 2);
                var backOffset = offset + 4;
                var inputCountOffset = backOffset + backCount * 2;
                var inputCount = Be.U16(d, inputCountOffset);
                if (inputCount == 0)
                    return false;
                var inputOffset = inputCountOffset + 2;
                if (LayoutTable.CoverageIndex(d, offset + Be.U16(d, inputOffset), glyph) < 0)
                    return false;
                var lookCountOffset = inputOffset + inputCount * 2;
                var lookCount = Be.U16(d, lookCountOffset);
                var lookOffset = lookCountOffset + 2;
                var recordCountOffset = lookOffset + lookCount * 2;
                return ApplyChainRule(ref c,
                    backCount, backOffset, MatchCoverage, offset,
                    inputCount, inputOffset + 2, MatchCoverage, offset,
                    lookCount, lookOffset, MatchCoverage, offset,
                    Be.U16(d, recordCountOffset), recordCountOffset + 2);
            }
            else
            {
                var inputCount = Be.U16(d, offset + 2);
                var recordCount = Be.U16(d, offset + 4);
                if (inputCount == 0 || LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 6), glyph) < 0)
                    return false;
                return ApplyChainRule(ref c,
                    0, 0, MatchCoverage, 0,
                    inputCount, offset + 8, MatchCoverage, offset,
                    0, 0, MatchCoverage, 0,
                    recordCount, offset + 6 + inputCount * 2);
            }
        }
        return false;
    }

    // ---- GSUB -----------------------------------------------------------------------------------

    private static void SetGlyph(ref ApplyContext c, int index, int glyph, byte flags, byte classGuess)
    {
        var b = c.Buffer;
        b.Glyphs[index] = (ushort)glyph;
        var props = (byte)(b.Props[index] | GlyphBuffer.Substituted | flags);
        if (c.Gdef.HasGlyphClasses)
            props = (byte)(props & ~GlyphBuffer.ClassMask | c.Gdef.GlyphClass(glyph));
        else if (classGuess != 0)
            props = (byte)(props & ~GlyphBuffer.ClassMask | classGuess);
        b.Props[index] = props;
    }

    private static bool ApplyGsub(ref ApplyContext c, int type, int offset)
    {
        var d = c.Data;
        var b = c.Buffer;
        var index = c.Index;
        var glyph = b.Glyphs[index];

        switch (type)
        {
            case 1: // Single
            {
                var format = Be.U16(d, offset);
                var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
                if (coverage < 0)
                    return false;
                int substitute;
                if (format == 1)
                {
                    substitute = (glyph + Be.S16(d, offset + 4)) & 0xFFFF;
                }
                else
                {
                    if (coverage >= Be.U16(d, offset + 4))
                        return false;
                    substitute = Be.U16(d, offset + 6 + coverage * 2);
                }
                SetGlyph(ref c, index, substitute, 0, 0);
                c.Index = index + 1;
                return true;
            }

            case 2: // Multiple
            {
                var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
                if (coverage < 0 || coverage >= Be.U16(d, offset + 4))
                    return false;
                var sequence = offset + Be.U16(d, offset + 6 + coverage * 2);
                var count = Be.U16(d, sequence);
                if (count == 0)
                {
                    // Deletion: the neighbours keep the cluster alive.
                    if (index + 1 < b.Count)
                        b.Clusters[index + 1] = Math.Min(b.Clusters[index + 1], b.Clusters[index]);
                    b.RemoveAt(index);
                    c.Index = index;
                    return true;
                }
                if (count == 1)
                {
                    SetGlyph(ref c, index, Be.U16(d, sequence + 2), 0, 0);
                    c.Index = index + 1;
                    return true;
                }
                if (!b.InsertCopies(index, count - 1))
                    return false;
                for (var i = 0; i < count; i++)
                    SetGlyph(ref c, index + i, Be.U16(d, sequence + 2 + i * 2), GlyphBuffer.Multiplied, 0);
                c.Index = index + count;
                return true;
            }

            case 3: // Alternate
            {
                var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
                if (coverage < 0 || coverage >= Be.U16(d, offset + 4))
                    return false;
                var set = offset + Be.U16(d, offset + 6 + coverage * 2);
                var count = Be.U16(d, set);
                if ((uint)c.AlternateIndex >= (uint)count)
                    return false;
                SetGlyph(ref c, index, Be.U16(d, set + 2 + c.AlternateIndex * 2), 0, 0);
                c.Index = index + 1;
                return true;
            }

            case 4: // Ligature
            {
                var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
                if (coverage < 0 || coverage >= Be.U16(d, offset + 4))
                    return false;
                var set = offset + Be.U16(d, offset + 6 + coverage * 2);
                var count = Be.U16(d, set);
                Span<int> positions = stackalloc int[MaxContext];
                for (var l = 0; l < count; l++)
                {
                    var ligature = set + Be.U16(d, set + 2 + l * 2);
                    var components = Be.U16(d, ligature + 2);
                    if (components == 0)
                        continue;
                    if (components == 1)
                    {
                        SetGlyph(ref c, index, Be.U16(d, ligature), 0, 0);
                        c.Index = index + 1;
                        return true;
                    }
                    if (!MatchInput(ref c, components, ligature + 4, MatchGlyph, 0, positions, out var end))
                        continue;
                    Ligate(ref c, components, positions, end, Be.U16(d, ligature));
                    return true;
                }
                return false;
            }

            case 5:
                return ApplyContextual(ref c, offset, chain: false);

            case 6:
                return ApplyContextual(ref c, offset, chain: true);

            case 8: // Reverse chaining single
            {
                if (c.Nesting != 0)
                    return false;
                var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
                if (coverage < 0)
                    return false;
                var backCount = Be.U16(d, offset + 4);
                var backOffset = offset + 6;
                var lookCountOffset = backOffset + backCount * 2;
                var lookCount = Be.U16(d, lookCountOffset);
                var lookOffset = lookCountOffset + 2;
                var glyphCountOffset = lookOffset + lookCount * 2;
                if (coverage >= Be.U16(d, glyphCountOffset))
                    return false;
                if (backCount > 0 && !MatchBacktrack(ref c, backCount, backOffset, MatchCoverage, offset))
                    return false;
                if (lookCount > 0 && !MatchLookahead(ref c, lookCount, lookOffset, MatchCoverage, offset, index + 1))
                    return false;
                SetGlyph(ref c, index, Be.U16(d, glyphCountOffset + 2 + coverage * 2), 0, 0);
                return true;
            }
        }
        return false;
    }

    /// <summary>Replaces the matched components with the ligature glyph and keeps track of which marks belong to which component.</summary>
    private static void Ligate(ref ApplyContext c, int count, scoped Span<int> positions, int matchEnd, int ligatureGlyph)
    {
        var b = c.Buffer;
        var first = positions[0];

        var isBaseLigature = b.GlyphClass(first) == GlyphBuffer.ClassBase;
        var isMarkLigature = b.GlyphClass(first) == GlyphBuffer.ClassMark;
        for (var i = 1; i < count; i++)
        {
            if (b.GlyphClass(positions[i]) != GlyphBuffer.ClassMark)
            {
                isBaseLigature = false;
                isMarkLigature = false;
                break;
            }
        }
        var isLigature = !isBaseLigature && !isMarkLigature;
        var ligId = isLigature ? b.AllocateLigId() : (byte)0;

        var total = 0;
        for (var i = 0; i < count; i++)
            total += NumComps(b, positions[i]);

        var lastLigId = b.LigIds[first];
        var lastNumComps = NumComps(b, first);
        var compsSoFar = lastNumComps;

        b.MergeClusters(first, matchEnd);
        SetGlyph(ref c, first, ligatureGlyph, GlyphBuffer.Ligated, isLigature ? GlyphBuffer.ClassLigature : (byte)0);
        if (isLigature)
        {
            b.LigIds[first] = ligId;
            b.LigComps[first] = (byte)Math.Min(total, 255);
            b.Props[first] |= GlyphBuffer.LigatureBase;
        }

        for (var i = 1; i < count; i++)
        {
            if (isLigature)
            {
                // Glyphs skipped between two components (marks) now belong to a component of the new ligature.
                for (var j = positions[i - 1] + 1; j < positions[i]; j++)
                {
                    var comp = LigComp(b, j);
                    if (comp == 0)
                        comp = lastNumComps;
                    var newComp = compsSoFar - lastNumComps + Math.Min(comp, lastNumComps);
                    b.LigIds[j] = ligId;
                    b.LigComps[j] = (byte)Math.Min(newComp, 255);
                    b.Props[j] &= unchecked((byte)~GlyphBuffer.LigatureBase);
                }
            }
            lastLigId = b.LigIds[positions[i]];
            lastNumComps = NumComps(b, positions[i]);
            compsSoFar += lastNumComps;
        }

        if (!isMarkLigature && lastLigId != 0)
        {
            // Marks after the last component that belonged to that component.
            for (var j = positions[count - 1] + 1; j < b.Count; j++)
            {
                if (b.LigIds[j] != lastLigId)
                    break;
                var comp = LigComp(b, j);
                if (comp == 0)
                    break;
                var newComp = compsSoFar - lastNumComps + Math.Min(comp, lastNumComps);
                b.LigIds[j] = ligId;
                b.LigComps[j] = (byte)Math.Min(newComp, 255);
            }
        }

        for (var i = count - 1; i >= 1; i--)
            b.RemoveAt(positions[i]);
        c.Index = first + 1;
    }

    /// <summary>
    /// Whether a lookup would substitute exactly this glyph sequence (used by the Indic shaper to ask the font which
    /// forms a consonant has). With <paramref name="zeroContext"/> rules that need backtrack or lookahead do not count.
    /// </summary>
    public static bool WouldSubstitute(LayoutTable table, int lookupIndex, ReadOnlySpan<ushort> glyphs, bool zeroContext)
    {
        if (table.IsGpos || (uint)lookupIndex >= (uint)table.LookupCount || glyphs.IsEmpty)
            return false;
        var info = table.GetLookup(lookupIndex);
        if (!info.Covers(glyphs[0]))
            return false;
        var d = table.Data;
        for (var s = 0; s < info.Subtables.Length; s++)
        {
            if (info.SubtableMayCover(s, glyphs[0]) && WouldApply(d, info.SubtableTypes[s], info.Subtables[s], glyphs, zeroContext))
                return true;
        }
        return false;
    }

    private static bool WouldApply(ReadOnlySpan<byte> d, int type, int offset, ReadOnlySpan<ushort> glyphs, bool zeroContext)
    {
        var format = Be.U16(d, offset);
        switch (type)
        {
            case 1:
            case 2:
            case 3:
                return glyphs.Length == 1 && LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyphs[0]) >= 0;

            case 4:
            {
                var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyphs[0]);
                if (coverage < 0 || coverage >= Be.U16(d, offset + 4))
                    return false;
                var set = offset + Be.U16(d, offset + 6 + coverage * 2);
                var count = Be.U16(d, set);
                for (var l = 0; l < count; l++)
                {
                    var ligature = set + Be.U16(d, set + 2 + l * 2);
                    if (Be.U16(d, ligature + 2) != glyphs.Length)
                        continue;
                    var match = true;
                    for (var i = 1; i < glyphs.Length && match; i++)
                        match = Be.U16(d, ligature + 4 + (i - 1) * 2) == glyphs[i];
                    if (match)
                        return true;
                }
                return false;
            }

            case 5:
            case 6:
            {
                var chain = type == 6;
                if (format is 1 or 2)
                {
                    var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyphs[0]);
                    if (coverage < 0)
                        return false;
                    var kind = format == 1 ? MatchGlyph : MatchClass;
                    var inputBase = format == 1 ? 0 : offset + Be.U16(d, offset + (chain ? 6 : 4));
                    var setCountOffset = format == 1 ? offset + 4 : offset + (chain ? 10 : 6);
                    var setIndex = format == 1 ? coverage : LayoutTable.ClassOf(d, inputBase, glyphs[0]);
                    if (setIndex >= Be.U16(d, setCountOffset))
                        return false;
                    var setOffset = Be.U16(d, setCountOffset + 2 + setIndex * 2);
                    if (setOffset == 0)
                        return false;
                    var set = offset + setOffset;
                    var ruleCount = Be.U16(d, set);
                    for (var r = 0; r < ruleCount; r++)
                    {
                        var rule = set + Be.U16(d, set + 2 + r * 2);
                        int inputCount, inputOffset;
                        if (chain)
                        {
                            var backCount = Be.U16(d, rule);
                            var inputCountOffset = rule + 2 + backCount * 2;
                            inputCount = Be.U16(d, inputCountOffset);
                            inputOffset = inputCountOffset + 2;
                            var lookCount = Be.U16(d, inputOffset + Math.Max(inputCount - 1, 0) * 2);
                            if (zeroContext && (backCount != 0 || lookCount != 0))
                                continue;
                        }
                        else
                        {
                            inputCount = Be.U16(d, rule);
                            inputOffset = rule + 4;
                        }
                        if (inputCount != glyphs.Length)
                            continue;
                        var match = true;
                        for (var i = 1; i < inputCount && match; i++)
                            match = MatchValue(d, glyphs[i], Be.U16(d, inputOffset + (i - 1) * 2), kind, inputBase);
                        if (match)
                            return true;
                    }
                    return false;
                }
                if (format == 3)
                {
                    int inputCount, inputOffset;
                    if (chain)
                    {
                        var backCount = Be.U16(d, offset + 2);
                        var inputCountOffset = offset + 4 + backCount * 2;
                        inputCount = Be.U16(d, inputCountOffset);
                        inputOffset = inputCountOffset + 2;
                        var lookCount = Be.U16(d, inputOffset + inputCount * 2);
                        if (zeroContext && (backCount != 0 || lookCount != 0))
                            return false;
                    }
                    else
                    {
                        inputCount = Be.U16(d, offset + 2);
                        inputOffset = offset + 6;
                    }
                    if (inputCount != glyphs.Length)
                        return false;
                    for (var i = 0; i < inputCount; i++)
                    {
                        if (LayoutTable.CoverageIndex(d, offset + Be.U16(d, inputOffset + i * 2), glyphs[i]) < 0)
                            return false;
                    }
                    return true;
                }
                return false;
            }
        }
        return false;
    }

    // ---- GPOS -----------------------------------------------------------------------------------

    private static int ValueSize(int format) => BitOperations.PopCount((uint)format & 0xFF) * 2;

    private static void ApplyValue(ref ApplyContext c, int index, int format, int offset)
    {
        if (format == 0)
            return;
        var d = c.Data;
        var b = c.Buffer;
        if ((format & 0x1) != 0)
        {
            b.XOffsets[index] += Be.S16(d, offset);
            offset += 2;
        }
        if ((format & 0x2) != 0)
        {
            b.YOffsets[index] += Be.S16(d, offset);
            offset += 2;
        }
        if ((format & 0x4) != 0)
            b.XAdvances[index] += Be.S16(d, offset);
        // YAdvance (vertical text) and device tables (pixel hinting) do not apply to PDF output.
    }

    private static void ReadAnchor(ReadOnlySpan<byte> d, int offset, out int x, out int y)
    {
        // Formats 1–3 start with the same coordinates (2 adds a contour point, 3 device tables).
        x = Be.S16(d, offset + 2);
        y = Be.S16(d, offset + 4);
    }

    private static bool ApplyGpos(ref ApplyContext c, int type, int offset)
    {
        var d = c.Data;
        var b = c.Buffer;
        var index = c.Index;
        var glyph = b.Glyphs[index];

        switch (type)
        {
            case 1: // Single adjustment
            {
                var format = Be.U16(d, offset);
                var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
                if (coverage < 0)
                    return false;
                var valueFormat = Be.U16(d, offset + 4);
                if (format == 1)
                {
                    ApplyValue(ref c, index, valueFormat, offset + 6);
                }
                else
                {
                    if (coverage >= Be.U16(d, offset + 6))
                        return false;
                    ApplyValue(ref c, index, valueFormat, offset + 8 + coverage * ValueSize(valueFormat));
                }
                c.Index = index + 1;
                return true;
            }

            case 2: // Pair adjustment (reached only as a nested lookup; see ApplyPairLookup)
            {
                var second = NextUnskipped(ref c, index, c.Flag);
                if (second < 0 || !FindPair(d, offset, glyph, b.Glyphs[second], out var valueOffset))
                    return false;
                var format1 = Be.U16(d, offset + 4);
                var format2 = Be.U16(d, offset + 6);
                ApplyValue(ref c, index, format1, valueOffset);
                ApplyValue(ref c, second, format2, valueOffset + ValueSize(format1));
                c.Index = format2 != 0 ? second + 1 : second;
                return true;
            }

            case 3: // Cursive attachment
            {
                var coverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
                if (coverage < 0 || coverage >= Be.U16(d, offset + 4))
                    return false;
                var entryOffset = Be.U16(d, offset + 6 + coverage * 4);
                if (entryOffset == 0)
                    return false;
                var previous = PreviousUnskipped(ref c, index, c.Flag);
                if (previous < 0)
                    return false;
                var previousCoverage = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), b.Glyphs[previous]);
                if (previousCoverage < 0 || previousCoverage >= Be.U16(d, offset + 4))
                    return false;
                var exitOffset = Be.U16(d, offset + 6 + previousCoverage * 4 + 2);
                if (exitOffset == 0)
                    return false;

                ReadAnchor(d, offset + entryOffset, out var entryX, out var entryY);
                ReadAnchor(d, offset + exitOffset, out var exitX, out var exitY);

                // 'previous' exits into 'index'. Along the line the advances are adjusted so the anchors meet.
                if (!c.RightToLeft)
                {
                    b.XAdvances[previous] = exitX + b.XOffsets[previous];
                    var shift = entryX + b.XOffsets[index];
                    b.XAdvances[index] -= shift;
                    b.XOffsets[index] -= shift;
                }
                else
                {
                    var shift = exitX + b.XOffsets[previous];
                    b.XAdvances[previous] -= shift;
                    b.XOffsets[previous] -= shift;
                    b.XAdvances[index] = entryX + b.XOffsets[index];
                }

                // Across the line one glyph hangs off the other (which one depends on the RightToLeft lookup flag).
                var child = previous;
                var parent = index;
                var yOffset = entryY - exitY;
                if ((c.Flag & LookupFlags.RightToLeft) == 0)
                {
                    (child, parent) = (parent, child);
                    yOffset = -yOffset;
                }
                // Break a loop where the parent already hangs off the child.
                if (b.AttachChains[parent] == child - parent && b.AttachTypes[parent] != 0)
                {
                    b.AttachChains[parent] = 0;
                    b.AttachTypes[parent] = 0;
                }
                b.AttachTypes[child] = 2;
                b.AttachChains[child] = (short)(parent - child);
                b.YOffsets[child] = yOffset;
                c.Index = index + 1;
                return true;
            }

            case 4: // Mark to base
            {
                var markIndex = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
                if (markIndex < 0)
                    return false;
                var baseGlyph = PreviousUnskipped(ref c, index, LookupFlags.IgnoreMarks);
                if (baseGlyph < 0)
                    return false;
                var baseIndex = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 4), b.Glyphs[baseGlyph]);
                if (baseIndex < 0)
                    return false;
                var classCount = Be.U16(d, offset + 6);
                var baseArray = offset + Be.U16(d, offset + 10);
                if (baseIndex >= Be.U16(d, baseArray))
                    return false;
                return Attach(ref c, offset + Be.U16(d, offset + 8), markIndex, classCount, baseArray, baseArray + 2 + baseIndex * classCount * 2, baseGlyph);
            }

            case 5: // Mark to ligature
            {
                var markIndex = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
                if (markIndex < 0)
                    return false;
                var ligature = PreviousUnskipped(ref c, index, LookupFlags.IgnoreMarks);
                if (ligature < 0)
                    return false;
                var ligatureIndex = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 4), b.Glyphs[ligature]);
                if (ligatureIndex < 0)
                    return false;
                var classCount = Be.U16(d, offset + 6);
                var ligatureArray = offset + Be.U16(d, offset + 10);
                if (ligatureIndex >= Be.U16(d, ligatureArray))
                    return false;
                var attach = ligatureArray + Be.U16(d, ligatureArray + 2 + ligatureIndex * 2);
                var componentCount = Be.U16(d, attach);
                if (componentCount == 0)
                    return false;

                // The mark goes to the component it followed in the text; otherwise to the last one.
                var component = componentCount - 1;
                var ligId = b.LigIds[ligature];
                var markComp = LigComp(b, index);
                if (ligId != 0 && ligId == b.LigIds[index] && markComp > 0)
                    component = Math.Min(componentCount, markComp) - 1;
                return Attach(ref c, offset + Be.U16(d, offset + 8), markIndex, classCount, attach, attach + 2 + component * classCount * 2, ligature);
            }

            case 6: // Mark to mark
            {
                var markIndex = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 2), glyph);
                if (markIndex < 0)
                    return false;
                var previous = PreviousUnskipped(ref c, index, c.Flag & ~LookupFlags.IgnoreMask);
                if (previous < 0 || b.GlyphClass(previous) != GlyphBuffer.ClassMark)
                    return false;

                // Both marks must sit on the same base or the same ligature component.
                int id1 = b.LigIds[index], id2 = b.LigIds[previous];
                int comp1 = LigComp(b, index), comp2 = LigComp(b, previous);
                bool good;
                if (id1 == id2)
                    good = id1 == 0 || comp1 == comp2;
                else
                    good = (id1 > 0 && comp1 == 0) || (id2 > 0 && comp2 == 0);
                if (!good)
                    return false;

                var mark2Index = LayoutTable.CoverageIndex(d, offset + Be.U16(d, offset + 4), b.Glyphs[previous]);
                if (mark2Index < 0)
                    return false;
                var classCount = Be.U16(d, offset + 6);
                var mark2Array = offset + Be.U16(d, offset + 10);
                if (mark2Index >= Be.U16(d, mark2Array))
                    return false;
                return Attach(ref c, offset + Be.U16(d, offset + 8), markIndex, classCount, mark2Array, mark2Array + 2 + mark2Index * classCount * 2, previous);
            }

            case 7:
                return ApplyContextual(ref c, offset, chain: false);

            case 8:
                return ApplyContextual(ref c, offset, chain: true);
        }
        return false;
    }

    /// <summary>Positions the current mark so its anchor meets the anchor of <paramref name="target"/> for the mark's class.</summary>
    private static bool Attach(ref ApplyContext c, int markArray, int markIndex, int classCount, int anchorBase, int anchorRow, int target)
    {
        var d = c.Data;
        var b = c.Buffer;
        if (markIndex >= Be.U16(d, markArray))
            return false;
        var record = markArray + 2 + markIndex * 4;
        var markClass = Be.U16(d, record);
        if (markClass >= classCount)
            return false;
        var targetAnchor = Be.U16(d, anchorRow + markClass * 2);
        if (targetAnchor == 0)
            return false;

        ReadAnchor(d, markArray + Be.U16(d, record + 2), out var markX, out var markY);
        ReadAnchor(d, anchorBase + targetAnchor, out var baseX, out var baseY);

        var index = c.Index;
        b.XOffsets[index] = baseX - markX;
        b.YOffsets[index] = baseY - markY;
        b.AttachTypes[index] = 1;
        b.AttachChains[index] = (short)(target - index);
        c.Index = index + 1;
        return true;
    }

    /// <summary>
    /// After all GPOS lookups: turns "relative to the glyph I am attached to" into offsets from the pen position.
    /// </summary>
    public static void FinishPositions(GlyphBuffer b, bool rightToLeft)
    {
        for (var i = 0; i < b.Count; i++)
        {
            if (b.AttachChains[i] != 0)
                Propagate(b, i, rightToLeft, 0);
        }
    }

    private static void Propagate(GlyphBuffer b, int i, bool rightToLeft, int depth)
    {
        var chain = b.AttachChains[i];
        var type = b.AttachTypes[i];
        if (chain == 0)
            return;
        b.AttachChains[i] = 0;
        var j = i + chain;
        if ((uint)j >= (uint)b.Count || depth > 64)
            return;
        Propagate(b, j, rightToLeft, depth + 1);

        if (type == 2)
        {
            b.YOffsets[i] += b.YOffsets[j];
            return;
        }

        b.XOffsets[i] += b.XOffsets[j];
        b.YOffsets[i] += b.YOffsets[j];
        if (j < i)
        {
            // The mark is drawn after everything between its base and itself (left-to-right), or before it (right-to-left,
            // where the run is drawn from the last glyph to the first).
            if (!rightToLeft)
            {
                for (var k = j; k < i; k++)
                    b.XOffsets[i] -= b.XAdvances[k];
            }
            else
            {
                for (var k = j + 1; k <= i; k++)
                    b.XOffsets[i] += b.XAdvances[k];
            }
        }
    }
}
