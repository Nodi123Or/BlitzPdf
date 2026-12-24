using System.Buffers.Binary;

namespace BlitzPdf.Fonts;

/// <summary>
/// Pair kerning from the OpenType GPOS table (feature 'kern', lookup type 2 and extension type 9),
/// with a fallback to the legacy 'kern' table (format 0). Values are in font units.
/// </summary>
/// <remarks>
/// The application rules of OpenType GPOS: lookups are applied in order and their values are summed;
/// within a single lookup the FIRST subtable that applies to the pair wins. Format 2 (classes) is
/// applied as soon as the left glyph is in the coverage, even when the value is 0.
/// The structures are dense (an array per glyph ID), so a query is O(1) per subtable, with no allocations.
/// </remarks>
internal sealed class KerningTable
{
    private const ushort None = 0xFFFF;

    private readonly Subtable[][] _lookups;
    private readonly Dictionary<uint, short>? _legacyPairs;

    private KerningTable(Subtable[][] lookups, Dictionary<uint, short>? legacyPairs)
    {
        _lookups = lookups;
        _legacyPairs = legacyPairs;
    }

    public static readonly KerningTable Empty = new([], null);

    public bool IsEmpty => _lookups.Length == 0 && _legacyPairs is null;

    /// <summary>Kerning between two adjacent glyphs (font units; negative = closer).</summary>
    public int Get(ushort left, ushort right)
    {
        if (_legacyPairs is not null)
            return _legacyPairs.TryGetValue((uint)left << 16 | right, out var v) ? v : 0;

        var total = 0;
        foreach (var lookup in _lookups)
        {
            foreach (var subtable in lookup)
            {
                if (subtable.TryGet(left, right, out var value))
                {
                    total += value;
                    break;
                }
            }
        }
        return total;
    }

    public static KerningTable Load(FontFace face)
    {
        try
        {
            if (face.TryTable("GPOS", out var gpos))
            {
                var table = LoadGpos(gpos, face.NumGlyphs);
                if (table is not null)
                    return table;
            }
            if (face.TryTable("kern", out var kern))
                return LoadLegacyKern(kern);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // A corrupted GPOS must not break generation: the text is then laid out without kerning.
        }
        return Empty;
    }

    // ---- GPOS ----------------------------------------------------------------------------------

    private static KerningTable? LoadGpos(ReadOnlySpan<byte> gpos, int numGlyphs)
    {
        var scriptList = U16(gpos, 4);
        var featureList = U16(gpos, 6);
        var lookupList = U16(gpos, 8);

        var featureIndices = FindLangSysFeatures(gpos, scriptList);
        if (featureIndices is null)
            return null;

        var lookupIndices = new SortedSet<int>();
        var featureCount = U16(gpos, featureList);
        foreach (var fi in featureIndices)
        {
            if (fi >= featureCount)
                continue;
            var rec = featureList + 2 + fi * 6;
            if (!gpos.Slice(rec, 4).SequenceEqual("kern"u8))
                continue;
            var feature = featureList + U16(gpos, rec + 4);
            var count = U16(gpos, feature + 2);
            for (var i = 0; i < count; i++)
                lookupIndices.Add(U16(gpos, feature + 4 + i * 2));
        }
        if (lookupIndices.Count == 0)
            return null;

        var lookups = new List<Subtable[]>();
        var lookupCount = U16(gpos, lookupList);
        foreach (var li in lookupIndices)
        {
            if (li >= lookupCount)
                continue;
            var lookup = lookupList + U16(gpos, lookupList + 2 + li * 2);
            var type = U16(gpos, lookup);
            var subCount = U16(gpos, lookup + 4);
            var subtables = new List<Subtable>(subCount);
            for (var s = 0; s < subCount; s++)
            {
                var offset = lookup + U16(gpos, lookup + 6 + s * 2);
                var subType = type;
                if (type == 9) // Extension: the actual type and a 32-bit offset
                {
                    subType = U16(gpos, offset + 2);
                    offset += (int)BinaryPrimitives.ReadUInt32BigEndian(gpos[(offset + 4)..]);
                }
                if (subType != 2)
                    continue;

                var format = U16(gpos, offset);
                Subtable? parsed = format switch
                {
                    1 => PairFormat1.Parse(gpos, offset, numGlyphs),
                    2 => PairFormat2.Parse(gpos, offset, numGlyphs),
                    _ => null,
                };
                if (parsed is not null)
                    subtables.Add(parsed);
            }
            if (subtables.Count > 0)
                lookups.Add([.. subtables]);
        }

        return lookups.Count == 0 ? null : new KerningTable([.. lookups], null);
    }

    /// <summary>Feature indices for the 'latn' (or 'DFLT') script, default language.</summary>
    private static List<int>? FindLangSysFeatures(ReadOnlySpan<byte> gpos, int scriptList)
    {
        var count = U16(gpos, scriptList);
        int script = -1, fallback = -1;
        for (var i = 0; i < count; i++)
        {
            var rec = scriptList + 2 + i * 6;
            var tag = gpos.Slice(rec, 4);
            var offset = scriptList + U16(gpos, rec + 4);
            if (tag.SequenceEqual("latn"u8))
                script = offset;
            else if (tag.SequenceEqual("DFLT"u8) || fallback < 0)
                fallback = offset;
        }
        if (script < 0)
            script = fallback;
        if (script < 0)
            return null;

        var defaultLangSys = U16(gpos, script);
        if (defaultLangSys == 0)
            return null;
        var langSys = script + defaultLangSys;

        var result = new List<int>();
        var required = U16(gpos, langSys + 2);
        if (required != 0xFFFF)
            result.Add(required);
        var featureCount = U16(gpos, langSys + 4);
        for (var i = 0; i < featureCount; i++)
            result.Add(U16(gpos, langSys + 6 + i * 2));
        return result;
    }

    private abstract class Subtable
    {
        public abstract bool TryGet(ushort left, ushort right, out int value);
    }

    /// <summary>Individual pairs: for each left glyph a sorted list of right glyphs.</summary>
    private sealed class PairFormat1 : Subtable
    {
        private readonly ushort[] _coverage;
        private readonly ushort[][] _seconds;
        private readonly short[][] _values;

        private PairFormat1(ushort[] coverage, ushort[][] seconds, short[][] values)
        {
            _coverage = coverage;
            _seconds = seconds;
            _values = values;
        }

        public static PairFormat1 Parse(ReadOnlySpan<byte> s, int offset, int numGlyphs)
        {
            var coverage = ReadCoverage(s, offset + U16(s, offset + 2), numGlyphs);
            var format1 = U16(s, offset + 4);
            var format2 = U16(s, offset + 6);
            var setCount = U16(s, offset + 8);
            var recordSize = 2 + ValueSize(format1) + ValueSize(format2);
            var xAdvance = XAdvanceOffset(format1);

            var seconds = new ushort[setCount][];
            var values = new short[setCount][];
            for (var i = 0; i < setCount; i++)
            {
                var set = offset + U16(s, offset + 10 + i * 2);
                var pairs = U16(s, set);
                seconds[i] = new ushort[pairs];
                values[i] = new short[pairs];
                for (var p = 0; p < pairs; p++)
                {
                    var rec = set + 2 + p * recordSize;
                    seconds[i][p] = U16(s, rec);
                    values[i][p] = xAdvance >= 0 ? BinaryPrimitives.ReadInt16BigEndian(s[(rec + 2 + xAdvance)..]) : (short)0;
                }
            }
            return new PairFormat1(coverage, seconds, values);
        }

        public override bool TryGet(ushort left, ushort right, out int value)
        {
            value = 0;
            if (left >= _coverage.Length)
                return false;
            var index = _coverage[left];
            if (index == None || index >= _seconds.Length)
                return false;
            var found = Array.BinarySearch(_seconds[index], right);
            if (found < 0)
                return false;
            value = _values[index][found];
            return true;
        }
    }

    /// <summary>Class-based kerning: value = matrix[class(left), class(right)].</summary>
    private sealed class PairFormat2 : Subtable
    {
        private readonly ushort[] _coverage;
        private readonly ushort[] _class1;
        private readonly ushort[] _class2;
        private readonly short[] _matrix;
        private readonly int _class1Count;
        private readonly int _class2Count;

        private PairFormat2(ushort[] coverage, ushort[] class1, ushort[] class2, short[] matrix, int class1Count, int class2Count)
        {
            _coverage = coverage;
            _class1 = class1;
            _class2 = class2;
            _matrix = matrix;
            _class1Count = class1Count;
            _class2Count = class2Count;
        }

        public static PairFormat2 Parse(ReadOnlySpan<byte> s, int offset, int numGlyphs)
        {
            var coverage = ReadCoverage(s, offset + U16(s, offset + 2), numGlyphs);
            var format1 = U16(s, offset + 4);
            var format2 = U16(s, offset + 6);
            var class1 = ReadClassDef(s, offset + U16(s, offset + 8), numGlyphs);
            var class2 = ReadClassDef(s, offset + U16(s, offset + 10), numGlyphs);
            var class1Count = U16(s, offset + 12);
            var class2Count = U16(s, offset + 14);

            var recordSize = ValueSize(format1) + ValueSize(format2);
            var xAdvance = XAdvanceOffset(format1);
            var matrix = new short[class1Count * class2Count];
            if (xAdvance >= 0)
            {
                var records = offset + 16;
                for (var i = 0; i < matrix.Length; i++)
                    matrix[i] = BinaryPrimitives.ReadInt16BigEndian(s[(records + i * recordSize + xAdvance)..]);
            }
            return new PairFormat2(coverage, class1, class2, matrix, class1Count, class2Count);
        }

        public override bool TryGet(ushort left, ushort right, out int value)
        {
            value = 0;
            if (left >= _coverage.Length || _coverage[left] == None)
                return false;
            int c1 = _class1[left];
            int c2 = right < _class2.Length ? _class2[right] : 0;
            if (c1 >= _class1Count || c2 >= _class2Count)
                return false;
            value = _matrix[c1 * _class2Count + c2];
            return true;
        }
    }

    private static ushort[] ReadCoverage(ReadOnlySpan<byte> s, int offset, int numGlyphs)
    {
        var map = new ushort[numGlyphs];
        Array.Fill(map, None);
        var format = U16(s, offset);
        if (format == 1)
        {
            var count = U16(s, offset + 2);
            for (var i = 0; i < count; i++)
            {
                var glyph = U16(s, offset + 4 + i * 2);
                if (glyph < numGlyphs)
                    map[glyph] = (ushort)i;
            }
        }
        else if (format == 2)
        {
            var count = U16(s, offset + 2);
            for (var i = 0; i < count; i++)
            {
                var rec = offset + 4 + i * 6;
                int start = U16(s, rec), end = U16(s, rec + 2), index = U16(s, rec + 4);
                for (var g = start; g <= end && g < numGlyphs; g++)
                    map[g] = (ushort)(index + g - start);
            }
        }
        return map;
    }

    private static ushort[] ReadClassDef(ReadOnlySpan<byte> s, int offset, int numGlyphs)
    {
        var classes = new ushort[numGlyphs];
        var format = U16(s, offset);
        if (format == 1)
        {
            int start = U16(s, offset + 2), count = U16(s, offset + 4);
            for (var i = 0; i < count && start + i < numGlyphs; i++)
                classes[start + i] = U16(s, offset + 6 + i * 2);
        }
        else if (format == 2)
        {
            var count = U16(s, offset + 2);
            for (var i = 0; i < count; i++)
            {
                var rec = offset + 4 + i * 6;
                int start = U16(s, rec), end = U16(s, rec + 2);
                var cls = U16(s, rec + 4);
                for (var g = start; g <= end && g < numGlyphs; g++)
                    classes[g] = cls;
            }
        }
        return classes;
    }

    /// <summary>ValueRecord size: 2 bytes per set format bit.</summary>
    private static int ValueSize(ushort format) => System.Numerics.BitOperations.PopCount(format) * 2;

    /// <summary>Position of XAdvance (bit 0x0004) within the ValueRecord, or -1.</summary>
    private static int XAdvanceOffset(ushort format) =>
        (format & 0x0004) == 0 ? -1 : System.Numerics.BitOperations.PopCount(format & 0x0003u) * 2;

    // ---- Legacy 'kern' table (format 0) -------------------------------------------------------

    private static KerningTable LoadLegacyKern(ReadOnlySpan<byte> kern)
    {
        var pairs = new Dictionary<uint, short>();
        var tables = U16(kern, 2);
        var pos = 4;
        for (var t = 0; t < tables && pos + 6 <= kern.Length; t++)
        {
            var length = U16(kern, pos + 2);
            var coverage = U16(kern, pos + 4);
            var horizontal = (coverage & 0x1) != 0;
            var format = coverage >> 8;
            if (horizontal && format == 0 && (coverage & 0x4) == 0)
            {
                var count = U16(kern, pos + 6);
                for (var i = 0; i < count; i++)
                {
                    var rec = pos + 14 + i * 6;
                    var key = (uint)U16(kern, rec) << 16 | U16(kern, rec + 2);
                    pairs.TryAdd(key, BinaryPrimitives.ReadInt16BigEndian(kern[(rec + 4)..]));
                }
            }
            pos += Math.Max((int)length, 6);
        }
        return pairs.Count == 0 ? Empty : new KerningTable([], pairs);
    }

    private static ushort U16(ReadOnlySpan<byte> s, int offset) => BinaryPrimitives.ReadUInt16BigEndian(s[offset..]);
}
