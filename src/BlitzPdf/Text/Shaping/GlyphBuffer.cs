namespace BlitzPdf.Text.Shaping;

/// <summary>
/// The glyphs of one shaped run as a struct of arrays. Reusable: <see cref="Clear"/> keeps the arrays, so shaping
/// many runs with one buffer allocates nothing once the arrays have grown to the longest run.
/// </summary>
/// <remarks>
/// After <see cref="OpenTypeShaper.Shape(ShapePlan, ReadOnlySpan{int}, GlyphBuffer)"/> the first <see cref="Count"/>
/// entries of <see cref="Glyphs"/>, <see cref="Clusters"/>, <see cref="XAdvances"/>, <see cref="XOffsets"/> and
/// <see cref="YOffsets"/> are the result, in LOGICAL order (also for right-to-left runs). All metrics are in font units.
/// A glyph is drawn at (pen.x + XOffset, pen.y + YOffset), then the pen moves by XAdvance. A right-to-left run is drawn
/// by walking the buffer from the last glyph to the first with the same rule (the offsets are computed for that).
/// </remarks>
internal sealed class GlyphBuffer
{
    // Glyph properties (Props).
    internal const byte ClassMask = 0x07;
    internal const byte ClassBase = 1;
    internal const byte ClassLigature = 2;
    internal const byte ClassMark = 3;
    internal const byte Substituted = 0x08;
    internal const byte Ligated = 0x10;
    internal const byte Multiplied = 0x20;
    /// <summary>The glyph is a ligature that carries a ligature ID; <see cref="LigComps"/> is its component count.</summary>
    internal const byte LigatureBase = 0x40;

    // Character properties (CharProps).
    internal const byte DefaultIgnorable = 0x01;
    internal const byte Zwnj = 0x02;
    internal const byte Zwj = 0x04;
    internal const byte UnicodeMark = 0x08;

    private const int MaxLength = 1 << 20;

    /// <summary>Number of glyphs.</summary>
    public int Count;

    /// <summary>Glyph IDs.</summary>
    public ushort[] Glyphs = [];

    /// <summary>Glyphs of characters with a variation selector, by cluster.</summary>
    public Dictionary<int, ushort>? Variations;

    /// <summary>
    /// For each glyph the index of the first source code point it came from. Glyphs of one cluster (a ligature, a
    /// base with its marks after reordering, an Indic syllable) share the value. Monotonic in logical order.
    /// </summary>
    public int[] Clusters = [];

    /// <summary>The (first) source code point of each glyph; 0 for glyphs inserted by the font.</summary>
    public int[] CodePoints = [];

    /// <summary>Horizontal advance in font units (kerning included).</summary>
    public int[] XAdvances = [];

    /// <summary>Horizontal offset of the glyph from the pen position, in font units.</summary>
    public int[] XOffsets = [];

    /// <summary>Vertical offset (up is positive), in font units.</summary>
    public int[] YOffsets = [];

    // ---- Engine state -------------------------------------------------------------------------

    /// <summary>Feature mask: which selectively applied features may touch the glyph.</summary>
    internal uint[] Masks = [];
    internal byte[] Props = [];
    internal byte[] CharProps = [];
    /// <summary>Ligature ID (0 = none): a ligature and the marks that belong to its components share it.</summary>
    internal byte[] LigIds = [];
    /// <summary>For a mark: the 1-based ligature component it belongs to; for a ligature: the number of components.</summary>
    internal byte[] LigComps = [];
    internal byte[] Syllables = [];
    /// <summary>Shaper-specific category (Arabic joining action, Indic category).</summary>
    internal byte[] Categories = [];
    /// <summary>Shaper-specific position (Indic).</summary>
    internal byte[] Positions = [];
    /// <summary>GPOS attachment: 0 none, 1 mark, 2 cursive.</summary>
    internal byte[] AttachTypes = [];
    /// <summary>Relative index of the glyph this one is attached to.</summary>
    internal short[] AttachChains = [];

    private byte _nextLigId;

    /// <summary>Removes all glyphs, keeping the arrays.</summary>
    public void Clear()
    {
        Count = 0;
        _nextLigId = 0;
    }

    /// <summary>True when the glyph is a mark (by the font's GDEF table, or by Unicode when the font has no classes).</summary>
    public bool IsMark(int index) => (Props[index] & ClassMask) == ClassMark;

    internal int GlyphClass(int index) => Props[index] & ClassMask;

    internal byte AllocateLigId()
    {
        if (++_nextLigId == 0)
            _nextLigId = 1;
        return _nextLigId;
    }

    internal void EnsureCapacity(int capacity)
    {
        if (capacity <= Glyphs.Length)
            return;
        var size = Math.Max(capacity, Math.Max(16, Glyphs.Length * 2));
        Array.Resize(ref Glyphs, size);
        Array.Resize(ref Clusters, size);
        Array.Resize(ref CodePoints, size);
        Array.Resize(ref XAdvances, size);
        Array.Resize(ref XOffsets, size);
        Array.Resize(ref YOffsets, size);
        Array.Resize(ref Masks, size);
        Array.Resize(ref Props, size);
        Array.Resize(ref CharProps, size);
        Array.Resize(ref LigIds, size);
        Array.Resize(ref LigComps, size);
        Array.Resize(ref Syllables, size);
        Array.Resize(ref Categories, size);
        Array.Resize(ref Positions, size);
        Array.Resize(ref AttachTypes, size);
        Array.Resize(ref AttachChains, size);
    }

    /// <summary>Appends a character (the glyph is assigned later).</summary>
    internal void Add(int codePoint, int cluster)
    {
        EnsureCapacity(Count + 1);
        var i = Count++;
        ResetEntry(i);
        CodePoints[i] = codePoint;
        Clusters[i] = cluster;
    }

    private void ResetEntry(int i)
    {
        Glyphs[i] = 0;
        CodePoints[i] = 0;
        XAdvances[i] = 0;
        XOffsets[i] = 0;
        YOffsets[i] = 0;
        Masks[i] = 0;
        Props[i] = 0;
        CharProps[i] = 0;
        LigIds[i] = 0;
        LigComps[i] = 0;
        Syllables[i] = 0;
        Categories[i] = 0;
        Positions[i] = 0;
        AttachTypes[i] = 0;
        AttachChains[i] = 0;
    }

    /// <summary>
    /// Makes room for <paramref name="count"/> more entries after <paramref name="index"/>; each is a copy of the entry
    /// at <paramref name="index"/>. Returns false when the buffer would grow beyond any sane size.
    /// </summary>
    internal bool InsertCopies(int index, int count)
    {
        if (count <= 0)
            return true;
        if (Count + count > MaxLength)
            return false;
        EnsureCapacity(Count + count);
        var tail = Count - index - 1;
        ShiftRight(Glyphs, index, count, tail);
        ShiftRight(Clusters, index, count, tail);
        ShiftRight(CodePoints, index, count, tail);
        ShiftRight(XAdvances, index, count, tail);
        ShiftRight(XOffsets, index, count, tail);
        ShiftRight(YOffsets, index, count, tail);
        ShiftRight(Masks, index, count, tail);
        ShiftRight(Props, index, count, tail);
        ShiftRight(CharProps, index, count, tail);
        ShiftRight(LigIds, index, count, tail);
        ShiftRight(LigComps, index, count, tail);
        ShiftRight(Syllables, index, count, tail);
        ShiftRight(Categories, index, count, tail);
        ShiftRight(Positions, index, count, tail);
        ShiftRight(AttachTypes, index, count, tail);
        ShiftRight(AttachChains, index, count, tail);
        Count += count;
        return true;

        static void ShiftRight<T>(T[] a, int index, int count, int tail)
        {
            Array.Copy(a, index + 1, a, index + 1 + count, tail);
            a.AsSpan(index + 1, count).Fill(a[index]);
        }
    }

    /// <summary>Removes the entry at <paramref name="index"/>.</summary>
    internal void RemoveAt(int index)
    {
        var tail = Count - index - 1;
        if (tail > 0)
        {
            Array.Copy(Glyphs, index + 1, Glyphs, index, tail);
            Array.Copy(Clusters, index + 1, Clusters, index, tail);
            Array.Copy(CodePoints, index + 1, CodePoints, index, tail);
            Array.Copy(XAdvances, index + 1, XAdvances, index, tail);
            Array.Copy(XOffsets, index + 1, XOffsets, index, tail);
            Array.Copy(YOffsets, index + 1, YOffsets, index, tail);
            Array.Copy(Masks, index + 1, Masks, index, tail);
            Array.Copy(Props, index + 1, Props, index, tail);
            Array.Copy(CharProps, index + 1, CharProps, index, tail);
            Array.Copy(LigIds, index + 1, LigIds, index, tail);
            Array.Copy(LigComps, index + 1, LigComps, index, tail);
            Array.Copy(Syllables, index + 1, Syllables, index, tail);
            Array.Copy(Categories, index + 1, Categories, index, tail);
            Array.Copy(Positions, index + 1, Positions, index, tail);
            Array.Copy(AttachTypes, index + 1, AttachTypes, index, tail);
            Array.Copy(AttachChains, index + 1, AttachChains, index, tail);
        }
        Count--;
    }

    /// <summary>Moves the entry at <paramref name="from"/> to <paramref name="to"/>; the entries in between shift by one.</summary>
    internal void Move(int from, int to)
    {
        if (from == to)
            return;
        Rotate(Glyphs, from, to);
        Rotate(Clusters, from, to);
        Rotate(CodePoints, from, to);
        Rotate(XAdvances, from, to);
        Rotate(XOffsets, from, to);
        Rotate(YOffsets, from, to);
        Rotate(Masks, from, to);
        Rotate(Props, from, to);
        Rotate(CharProps, from, to);
        Rotate(LigIds, from, to);
        Rotate(LigComps, from, to);
        Rotate(Syllables, from, to);
        Rotate(Categories, from, to);
        Rotate(Positions, from, to);
        Rotate(AttachTypes, from, to);
        Rotate(AttachChains, from, to);

        static void Rotate<T>(T[] a, int from, int to)
        {
            var value = a[from];
            if (from < to)
                Array.Copy(a, from + 1, a, from, to - from);
            else
                Array.Copy(a, to, a, to + 1, from - to);
            a[to] = value;
        }
    }

    /// <summary>Gives the glyphs in [start, end) the smallest cluster value among them.</summary>
    internal void MergeClusters(int start, int end)
    {
        if (end - start < 2)
            return;
        var min = Clusters[start];
        for (var i = start + 1; i < end; i++)
            min = Math.Min(min, Clusters[i]);
        for (var i = start; i < end; i++)
            Clusters[i] = min;
    }
}
