using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace BlitzPdf.Fonts.OpenType;

/// <summary>Big-endian readers over raw table bytes (bounds checked by the span).</summary>
internal static class Be
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int U16(ReadOnlySpan<byte> d, int offset) => BinaryPrimitives.ReadUInt16BigEndian(d.Slice(offset, 2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int S16(ReadOnlySpan<byte> d, int offset) => BinaryPrimitives.ReadInt16BigEndian(d.Slice(offset, 2));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint U32(ReadOnlySpan<byte> d, int offset) => BinaryPrimitives.ReadUInt32BigEndian(d.Slice(offset, 4));
}

/// <summary>
/// The common part of the OpenType 'GSUB' and 'GPOS' tables: ScriptList, FeatureList and LookupList, plus the shared
/// Coverage and ClassDef formats. The table is read in place (no object model); per lookup only a small accelerator
/// is built on first use.
/// </summary>
internal sealed class LayoutTable
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly int _scriptList;
    private readonly int _featureList;
    private readonly int _lookupList;
    private readonly int _numGlyphs;
    private readonly LookupInfo?[] _lookups;

    private LayoutTable(ReadOnlyMemory<byte> data, bool isGpos, int numGlyphs)
    {
        _data = data;
        IsGpos = isGpos;
        _numGlyphs = numGlyphs;
        var d = data.Span;
        _scriptList = Be.U16(d, 4);
        _featureList = Be.U16(d, 6);
        _lookupList = Be.U16(d, 8);
        ScriptCount = _scriptList == 0 ? 0 : Be.U16(d, _scriptList);
        FeatureCount = _featureList == 0 ? 0 : Be.U16(d, _featureList);
        LookupCount = _lookupList == 0 ? 0 : Be.U16(d, _lookupList);
        _lookups = new LookupInfo?[LookupCount];
    }

    /// <summary>Parses the header; null when the table is unusable.</summary>
    public static LayoutTable? TryLoad(ReadOnlyMemory<byte> data, bool isGpos, int numGlyphs)
    {
        try
        {
            if (data.Length < 10 || Be.U16(data.Span, 0) != 1)
                return null;
            var table = new LayoutTable(data, isGpos, numGlyphs);
            return table.LookupCount == 0 || table.FeatureCount == 0 ? null : table;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    public bool IsGpos { get; }
    public ReadOnlySpan<byte> Data => _data.Span;
    public int ScriptCount { get; }
    public int FeatureCount { get; }
    public int LookupCount { get; }

    // ---- Scripts and features -------------------------------------------------------------------

    /// <summary>Offset of the Script table with the given tag, or -1.</summary>
    public int FindScript(uint tag)
    {
        var d = Data;
        for (var i = 0; i < ScriptCount; i++)
        {
            var rec = _scriptList + 2 + i * 6;
            if (Be.U32(d, rec) == tag)
                return _scriptList + Be.U16(d, rec + 4);
        }
        return -1;
    }

    /// <summary>Offset of the LangSys table for a language tag (0 = default), falling back to the default; -1 when none.</summary>
    public int FindLangSys(int script, uint language)
    {
        var d = Data;
        if (language != 0)
        {
            var count = Be.U16(d, script + 2);
            for (var i = 0; i < count; i++)
            {
                var rec = script + 4 + i * 6;
                if (Be.U32(d, rec) == language)
                    return script + Be.U16(d, rec + 4);
            }
        }
        var defaultLangSys = Be.U16(d, script);
        return defaultLangSys == 0 ? -1 : script + defaultLangSys;
    }

    /// <summary>The required feature of a LangSys (or -1) and its feature indices.</summary>
    public int LangSysFeatures(int langSys, List<int> featureIndices)
    {
        var d = Data;
        var required = Be.U16(d, langSys + 2);
        var count = Be.U16(d, langSys + 4);
        for (var i = 0; i < count; i++)
        {
            var index = Be.U16(d, langSys + 6 + i * 2);
            if (index < FeatureCount)
                featureIndices.Add(index);
        }
        return required == 0xFFFF || required >= FeatureCount ? -1 : required;
    }

    public uint FeatureTag(int featureIndex) => Be.U32(Data, _featureList + 2 + featureIndex * 6);

    /// <summary>Appends the lookup indices of a feature.</summary>
    public void FeatureLookups(int featureIndex, List<int> lookups)
    {
        var d = Data;
        var feature = _featureList + Be.U16(d, _featureList + 2 + featureIndex * 6 + 4);
        var count = Be.U16(d, feature + 2);
        for (var i = 0; i < count; i++)
        {
            var lookup = Be.U16(d, feature + 4 + i * 2);
            if (lookup < LookupCount)
                lookups.Add(lookup);
        }
    }

    /// <summary>True when any script of the table has a feature with this tag.</summary>
    public bool HasFeature(uint tag)
    {
        for (var i = 0; i < FeatureCount; i++)
        {
            if (FeatureTag(i) == tag)
                return true;
        }
        return false;
    }

    // ---- Lookups --------------------------------------------------------------------------------

    /// <summary>The accelerator of a lookup (built once, on first use; thread-safe).</summary>
    public LookupInfo GetLookup(int index)
    {
        var info = Volatile.Read(ref _lookups[index]);
        if (info is null)
        {
            info = BuildLookup(index);
            info = Interlocked.CompareExchange(ref _lookups[index], info, null) ?? info;
        }
        return info;
    }

    private LookupInfo BuildLookup(int index)
    {
        var d = Data;
        try
        {
            var lookup = _lookupList + Be.U16(d, _lookupList + 2 + index * 2);
            var type = Be.U16(d, lookup);
            var flag = Be.U16(d, lookup + 2);
            var subCount = Be.U16(d, lookup + 4);
            var markSet = (flag & LookupFlags.UseMarkFilteringSet) != 0 ? Be.U16(d, lookup + 6 + subCount * 2) : 0;
            var extensionType = IsGpos ? 9 : 7;

            var offsets = new int[subCount];
            var types = new byte[subCount];
            var coverage = new ulong[(_numGlyphs + 63) / 64];
            var digests = new ulong[subCount * 3];
            var count = 0;
            for (var s = 0; s < subCount; s++)
            {
                var offset = lookup + Be.U16(d, lookup + 6 + s * 2);
                var subType = type;
                if (type == extensionType)
                {
                    if (Be.U16(d, offset) != 1)
                        continue;
                    subType = Be.U16(d, offset + 2);
                    offset = checked(offset + (int)Be.U32(d, offset + 4));
                    if (subType == extensionType)
                        continue;
                }
                if (offset + 4 > d.Length)
                    continue;

                var primary = PrimaryCoverage(d, offset, subType);
                if (primary < 0)
                    continue;
                if (!AddCoverage(d, primary, coverage, digests.AsSpan(count * 3, 3)))
                {
                    digests.AsSpan(count * 3, 3).Clear();
                    continue;
                }
                offsets[count] = offset;
                types[count] = (byte)subType;
                count++;
            }
            if (count != subCount)
            {
                Array.Resize(ref offsets, count);
                Array.Resize(ref types, count);
                Array.Resize(ref digests, count * 3);
            }
            return new LookupInfo(index, type == extensionType && count > 0 ? types[0] : type, (ushort)flag, (ushort)markSet, offsets, types, coverage, digests);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            return new LookupInfo(index, 0, 0, 0, [], [], [], []);
        }
    }

    /// <summary>Offset of the Coverage table that decides whether a subtable can apply at a glyph; -1 for unknown formats.</summary>
    private int PrimaryCoverage(ReadOnlySpan<byte> d, int offset, int type)
    {
        var format = Be.U16(d, offset);
        var contextType = IsGpos ? 7 : 5;
        var chainType = IsGpos ? 8 : 6;
        if (type == contextType)
        {
            if (format is 1 or 2)
                return offset + Be.U16(d, offset + 2);
            if (format == 3 && Be.U16(d, offset + 2) > 0)
                return offset + Be.U16(d, offset + 6);
            return -1;
        }
        if (type == chainType)
        {
            if (format is 1 or 2)
                return offset + Be.U16(d, offset + 2);
            if (format == 3)
            {
                var backtrack = Be.U16(d, offset + 2);
                var input = offset + 4 + backtrack * 2;
                if (Be.U16(d, input) > 0)
                    return offset + Be.U16(d, input + 2);
            }
            return -1;
        }

        var known = IsGpos
            ? type is 1 or 2 && format is 1 or 2 || type is 3 or 4 or 5 or 6 && format == 1
            : type is 1 && format is 1 or 2 || type is 2 or 3 or 4 or 8 && format == 1;
        return known ? offset + Be.U16(d, offset + 2) : -1;
    }

    private bool AddCoverage(ReadOnlySpan<byte> d, int offset, ulong[] bits, Span<ulong> digest)
    {
        var format = Be.U16(d, offset);
        var count = Be.U16(d, offset + 2);
        if (format == 1)
        {
            for (var i = 0; i < count; i++)
            {
                var g = Be.U16(d, offset + 4 + i * 2);
                if (g < _numGlyphs)
                {
                    bits[g >> 6] |= 1UL << (g & 63);
                    LookupInfo.AddToDigest(digest, g, g);
                }
            }
            return true;
        }
        if (format == 2)
        {
            for (var i = 0; i < count; i++)
            {
                var rec = offset + 4 + i * 6;
                int start = Be.U16(d, rec), end = Math.Min(Be.U16(d, rec + 2), _numGlyphs - 1);
                for (var g = start; g <= end; g++)
                    bits[g >> 6] |= 1UL << (g & 63);
                if (start <= end)
                    LookupInfo.AddToDigest(digest, start, end);
            }
            return true;
        }
        return false;
    }

    // ---- Coverage and ClassDef ------------------------------------------------------------------

    /// <summary>Coverage index of a glyph, or -1 when the glyph is not covered.</summary>
    public static int CoverageIndex(ReadOnlySpan<byte> d, int offset, int glyph)
    {
        var format = Be.U16(d, offset);
        var count = Be.U16(d, offset + 2);
        if (format == 1)
        {
            var glyphs = d.Slice(offset + 4, count * 2);
            int lo = 0, hi = count - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) >>> 1;
                var g = BinaryPrimitives.ReadUInt16BigEndian(glyphs[(mid * 2)..]);
                if (g == glyph)
                    return mid;
                if (g < glyph)
                    lo = mid + 1;
                else
                    hi = mid - 1;
            }
            return -1;
        }
        if (format == 2)
        {
            var ranges = d.Slice(offset + 4, count * 6);
            int lo = 0, hi = count - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) >>> 1;
                var rec = ranges[(mid * 6)..];
                var start = BinaryPrimitives.ReadUInt16BigEndian(rec);
                if (glyph < start)
                {
                    hi = mid - 1;
                }
                else if (glyph > BinaryPrimitives.ReadUInt16BigEndian(rec[2..]))
                {
                    lo = mid + 1;
                }
                else
                {
                    return BinaryPrimitives.ReadUInt16BigEndian(rec[4..]) + glyph - start;
                }
            }
        }
        return -1;
    }

    /// <summary>Class of a glyph in a ClassDef table (0 when not listed).</summary>
    public static int ClassOf(ReadOnlySpan<byte> d, int offset, int glyph)
    {
        var format = Be.U16(d, offset);
        if (format == 1)
        {
            var start = Be.U16(d, offset + 2);
            var count = Be.U16(d, offset + 4);
            var i = glyph - start;
            return (uint)i < (uint)count ? Be.U16(d, offset + 6 + i * 2) : 0;
        }
        if (format == 2)
        {
            var count = Be.U16(d, offset + 2);
            var ranges = d.Slice(offset + 4, count * 6);
            int lo = 0, hi = count - 1;
            while (lo <= hi)
            {
                var mid = (lo + hi) >>> 1;
                var rec = ranges[(mid * 6)..];
                if (glyph < BinaryPrimitives.ReadUInt16BigEndian(rec))
                    hi = mid - 1;
                else if (glyph > BinaryPrimitives.ReadUInt16BigEndian(rec[2..]))
                    lo = mid + 1;
                else
                    return BinaryPrimitives.ReadUInt16BigEndian(rec[4..]);
            }
        }
        return 0;
    }
}

/// <summary>Lookup flag bits (OpenType LookupFlag).</summary>
internal static class LookupFlags
{
    public const int RightToLeft = 0x0001;
    public const int IgnoreBaseGlyphs = 0x0002;
    public const int IgnoreLigatures = 0x0004;
    public const int IgnoreMarks = 0x0008;
    public const int IgnoreMask = 0x000E;
    public const int UseMarkFilteringSet = 0x0010;
    public const int MarkAttachmentTypeMask = 0xFF00;
}

/// <summary>What the engine needs to know about one lookup: its subtables (extensions resolved) and the glyphs it can start at.</summary>
internal sealed class LookupInfo(int index, int type, ushort flag, ushort markFilteringSet, int[] subtables, byte[] subtableTypes, ulong[] coverage, ulong[] digests)
{
    private const int Shift0 = 4, Shift1 = 0, Shift2 = 9;

    /// <summary>
    /// Three 64-bit filters per subtable over its primary coverage (different bits of the glyph ID each): a glyph that
    /// misses any of them is certainly not covered, which saves the binary search in most subtables of a big lookup.
    /// </summary>
    private readonly ulong[] _digests = digests;

    internal static void AddToDigest(Span<ulong> digest, int first, int last)
    {
        Add(ref digest[0], first, last, Shift0);
        Add(ref digest[1], first, last, Shift1);
        Add(ref digest[2], first, last, Shift2);

        static void Add(ref ulong mask, int first, int last, int shift)
        {
            int a = first >> shift, b = last >> shift;
            if (b - a >= 63)
            {
                mask = ulong.MaxValue;
                return;
            }
            for (var v = a; v <= b; v++)
                mask |= 1UL << (v & 63);
        }
    }

    internal const int PairCacheBits = 11;
    private long[]? _pairCache;

    /// <summary>Direct-mapped cache of pair adjustment outcomes (GPOS type 2 lookups); entries are written atomically.</summary>
    internal long[] PairCache
    {
        get
        {
            var cache = _pairCache;
            if (cache is null)
            {
                Interlocked.CompareExchange(ref _pairCache, new long[1 << PairCacheBits], null);
                cache = _pairCache;
            }
            return cache;
        }
    }

    /// <summary>False when the subtable certainly does not cover the glyph.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool SubtableMayCover(int subtable, int glyph)
    {
        var d = _digests;
        var i = subtable * 3;
        return (d[i] & (1UL << ((glyph >> Shift0) & 63))) != 0
            && (d[i + 1] & (1UL << ((glyph >> Shift1) & 63))) != 0
            && (d[i + 2] & (1UL << ((glyph >> Shift2) & 63))) != 0;
    }

    public int Index { get; } = index;

    /// <summary>Lookup type (the real type when the lookup consists of extension subtables).</summary>
    public int Type { get; } = type;
    public ushort Flag { get; } = flag;
    public ushort MarkFilteringSet { get; } = markFilteringSet;

    /// <summary>Offsets of the subtables from the start of the table.</summary>
    public int[] Subtables { get; } = subtables;
    public byte[] SubtableTypes { get; } = subtableTypes;

    /// <summary>Bit per glyph: some subtable of the lookup has the glyph in its primary coverage.</summary>
    public ulong[] Coverage { get; } = coverage;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Covers(int glyph)
    {
        var word = glyph >> 6;
        return (uint)word < (uint)Coverage.Length && (Coverage[word] & (1UL << (glyph & 63))) != 0;
    }
}

/// <summary>
/// The 'GDEF' table: glyph classes (base, ligature, mark), mark attachment classes and mark glyph sets, which the
/// lookup flags of GSUB/GPOS refer to. Classes are expanded to one byte per glyph on load.
/// </summary>
internal sealed class GdefTable
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly byte[]? _glyphClasses;
    private readonly byte[]? _markAttachClasses;
    private readonly int[] _markSets;

    private GdefTable(ReadOnlyMemory<byte> data, byte[]? glyphClasses, byte[]? markAttachClasses, int[] markSets)
    {
        _data = data;
        _glyphClasses = glyphClasses;
        _markAttachClasses = markAttachClasses;
        _markSets = markSets;
    }

    /// <summary>A font without GDEF: no classes.</summary>
    public static readonly GdefTable Empty = new(default, null, null, []);

    /// <summary>Whether the font classifies its glyphs (otherwise marks are recognized by their Unicode category).</summary>
    public bool HasGlyphClasses => _glyphClasses is not null;

    public static GdefTable Load(ReadOnlyMemory<byte> data, int numGlyphs)
    {
        try
        {
            var d = data.Span;
            if (d.Length < 12 || Be.U16(d, 0) != 1)
                return Empty;
            var minor = Be.U16(d, 2);
            var glyphClassDef = Be.U16(d, 4);
            var markAttachClassDef = Be.U16(d, 10);
            var markGlyphSets = minor >= 2 && d.Length >= 14 ? Be.U16(d, 12) : 0;

            var glyphClasses = glyphClassDef != 0 ? ExpandClassDef(d, glyphClassDef, numGlyphs) : null;
            var markClasses = markAttachClassDef != 0 ? ExpandClassDef(d, markAttachClassDef, numGlyphs) : null;
            int[] sets = [];
            if (markGlyphSets != 0 && Be.U16(d, markGlyphSets) == 1)
            {
                sets = new int[Be.U16(d, markGlyphSets + 2)];
                for (var i = 0; i < sets.Length; i++)
                    sets[i] = checked(markGlyphSets + (int)Be.U32(d, markGlyphSets + 4 + i * 4));
            }
            return new GdefTable(data, glyphClasses, markClasses, sets);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            return Empty;
        }
    }

    private static byte[] ExpandClassDef(ReadOnlySpan<byte> d, int offset, int numGlyphs)
    {
        var classes = new byte[numGlyphs];
        var format = Be.U16(d, offset);
        if (format == 1)
        {
            int start = Be.U16(d, offset + 2), count = Be.U16(d, offset + 4);
            for (var i = 0; i < count && start + i < numGlyphs; i++)
                classes[start + i] = (byte)Math.Min(Be.U16(d, offset + 6 + i * 2), 255);
        }
        else if (format == 2)
        {
            var count = Be.U16(d, offset + 2);
            for (var i = 0; i < count; i++)
            {
                var rec = offset + 4 + i * 6;
                int start = Be.U16(d, rec), end = Be.U16(d, rec + 2);
                var cls = (byte)Math.Min(Be.U16(d, rec + 4), 255);
                for (var g = start; g <= end && g < numGlyphs; g++)
                    classes[g] = cls;
            }
        }
        return classes;
    }

    /// <summary>1 base, 2 ligature, 3 mark, 4 component; 0 unclassified.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GlyphClass(int glyph)
    {
        var classes = _glyphClasses;
        if (classes is null || (uint)glyph >= (uint)classes.Length)
            return 0;
        var c = classes[glyph];
        return c <= 4 ? c : 0;
    }

    public int MarkAttachClass(int glyph)
    {
        var classes = _markAttachClasses;
        return classes is null || (uint)glyph >= (uint)classes.Length ? 0 : classes[glyph];
    }

    public bool MarkSetCovers(int set, int glyph) =>
        (uint)set < (uint)_markSets.Length && LayoutTable.CoverageIndex(_data.Span, _markSets[set], glyph) >= 0;
}
