using System.Buffers.Binary;
using System.Text;

namespace BlitzPdf.Fonts;

/// <summary>
/// A parsed TrueType/OpenType font (a single "face": e.g. Lato Bold). Immutable and thread-safe:
/// parsed once per process and shared between all documents.
/// </summary>
/// <remarks>
/// Reads only the tables needed for measuring and embedding: head, hhea, maxp, OS/2, hmtx, cmap, post,
/// name, loca, glyf. Text measurement is reading from arrays (no shaping and no native code).
/// </remarks>
public sealed class FontFace
{
    private static int _nextId;

    private readonly GlyphMap _cmap;
    private readonly ushort[] _advances;
    private readonly uint[]? _loca;
    private readonly TableRecord _glyf;
    private readonly Dictionary<uint, TableRecord> _tables;
    private KerningTable? _kerning;

    private FontFace(ReadOnlyMemory<byte> data, int fontOffset, Dictionary<uint, TableRecord> tables)
    {
        Id = Interlocked.Increment(ref _nextId);
        Data = data;
        _tables = tables;
        FontOffset = fontOffset;

        var head = Table("head");
        UnitsPerEm = ReadU16(head, 18);
        if (UnitsPerEm is < 16 or > 16384)
            throw new FontFormatException($"Invalid unitsPerEm ({UnitsPerEm}).");
        BoundingBox = new FontBoundingBox(ReadS16(head, 36), ReadS16(head, 38), ReadS16(head, 40), ReadS16(head, 42));
        var macStyle = ReadU16(head, 44);
        IndexToLocFormat = ReadS16(head, 50);

        var hhea = Table("hhea");
        Ascender = ReadS16(hhea, 4);
        Descender = ReadS16(hhea, 6);
        LineGap = ReadS16(hhea, 8);
        NumberOfHMetrics = ReadU16(hhea, 34);

        NumGlyphs = ReadU16(Table("maxp"), 4);
        if (NumGlyphs == 0)
            throw new FontFormatException("The font has no glyphs.");

        if (TryTable("OS/2", out var os2) && os2.Length >= 78)
        {
            Weight = ReadU16(os2, 4);
            EmbeddingFlags = ReadU16(os2, 8);
            StrikeoutSize = ReadS16(os2, 26);
            StrikeoutPosition = ReadS16(os2, 28);
            var fsSelection = ReadU16(os2, 62);
            IsItalic = (fsSelection & 0x0001) != 0 || (macStyle & 0x0002) != 0;
            TypoAscender = ReadS16(os2, 68);
            TypoDescender = ReadS16(os2, 70);
            TypoLineGap = ReadS16(os2, 72);
            WinAscent = ReadU16(os2, 74);
            WinDescent = ReadU16(os2, 76);
            var version = ReadU16(os2, 0);
            if (version >= 2 && os2.Length >= 90)
            {
                XHeight = ReadS16(os2, 86);
                CapHeight = ReadS16(os2, 88);
            }
        }
        else
        {
            Weight = (macStyle & 0x0001) != 0 ? 700 : 400;
            IsItalic = (macStyle & 0x0002) != 0;
            TypoAscender = Ascender;
            TypoDescender = Descender;
            TypoLineGap = LineGap;
            WinAscent = Ascender;
            WinDescent = -Descender;
        }
        if (CapHeight == 0)
            CapHeight = (short)(Ascender * 0.7);
        if (XHeight == 0)
            XHeight = (short)(Ascender * 0.5);

        if (TryTable("post", out var post) && post.Length >= 16)
        {
            ItalicAngle = BinaryPrimitives.ReadInt32BigEndian(post[4..]) / 65536.0;
            UnderlinePosition = ReadS16(post, 8);
            UnderlineThickness = ReadS16(post, 10);
            IsFixedPitch = BinaryPrimitives.ReadUInt32BigEndian(post[12..]) != 0;
        }
        if (UnderlineThickness == 0)
            UnderlineThickness = (short)Math.Max(1, UnitsPerEm / 20);
        if (StrikeoutSize == 0)
            StrikeoutSize = UnderlineThickness;
        if (StrikeoutPosition == 0)
            StrikeoutPosition = (short)(XHeight / 2);

        ReadNames(out var family, out var subfamily, out var postScript);
        FamilyName = family;
        StyleName = subfamily;
        PostScriptName = SanitizePostScriptName(postScript ?? $"{family}-{subfamily}");

        _advances = ReadAdvances();
        // Subset fonts in a PDF have no 'cmap' (CID → glyph goes through /CIDToGIDMap); the map then stays empty.
        _cmap = TryTable("cmap", out var cmap) ? CmapReader.Read(cmap) : new GlyphMap();
        var ascii = new ushort[128];
        for (var c = 0; c < ascii.Length; c++)
            ascii[c] = GetGlyphId(c);
        AsciiGlyphs = ascii;

        IsCff = _tables.ContainsKey(Tag("CFF ")) || _tables.ContainsKey(Tag("CFF2"));
        if (!IsCff)
        {
            if (!_tables.ContainsKey(Tag("glyf")) || !_tables.ContainsKey(Tag("loca")))
                throw new FontFormatException("TrueType font without 'glyf'/'loca' tables.");
            _glyf = _tables[Tag("glyf")];
            _loca = ReadLoca();
        }
    }

    // ---- Loading ------------------------------------------------------------------------------

    /// <summary>Parses a font from bytes (.ttf, .otf or a single font from a .ttc collection).</summary>
    /// <param name="data">File contents; must not be modified after the call.</param>
    /// <param name="collectionIndex">Index of the font in a .ttc collection (0 for regular files).</param>
    public static FontFace Load(byte[] data, int collectionIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Load((ReadOnlyMemory<byte>)data, collectionIndex);
    }

    /// <summary>Parses a font from memory that stays unchanged and alive as long as the font (e.g. an embedded resource).</summary>
    internal static FontFace Load(ReadOnlyMemory<byte> data, int collectionIndex = 0)
    {
        try
        {
            var span = data.Span;
            var fontOffset = 0;
            if (span.Length >= 12 && BinaryPrimitives.ReadUInt32BigEndian(span) == Tag("ttcf"))
            {
                var count = BinaryPrimitives.ReadInt32BigEndian(span[8..]);
                if ((uint)collectionIndex >= (uint)count)
                    throw new ArgumentOutOfRangeException(nameof(collectionIndex), $"The collection has {count} fonts.");
                fontOffset = BinaryPrimitives.ReadInt32BigEndian(span[(12 + 4 * collectionIndex)..]);
            }

            var version = BinaryPrimitives.ReadUInt32BigEndian(span[fontOffset..]);
            if (version is not (0x00010000 or 0x74727565 /* true */ or 0x4F54544F /* OTTO */))
                throw new FontFormatException("Not a TrueType/OpenType font.");

            var numTables = BinaryPrimitives.ReadUInt16BigEndian(span[(fontOffset + 4)..]);
            var tables = new Dictionary<uint, TableRecord>(numTables);
            for (var i = 0; i < numTables; i++)
            {
                var rec = span.Slice(fontOffset + 12 + 16 * i, 16);
                var tag = BinaryPrimitives.ReadUInt32BigEndian(rec);
                var offset = BinaryPrimitives.ReadInt32BigEndian(rec[8..]);
                var length = BinaryPrimitives.ReadInt32BigEndian(rec[12..]);
                if (offset < 0 || length < 0 || (long)offset + length > data.Length)
                    throw new FontFormatException($"Table '{TagName(tag)}' extends beyond the file.");
                tables[tag] = new TableRecord(offset, length);
            }

            return new FontFace(data, fontOffset, tables);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException { ParamName: not nameof(collectionIndex) } or IndexOutOfRangeException)
        {
            throw new FontFormatException("The font is corrupted or truncated.", e);
        }
    }

    public static FontFace Load(string path, int collectionIndex = 0) => Load(File.ReadAllBytes(path), collectionIndex);

    public static FontFace Load(Stream stream, int collectionIndex = 0)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Load(ms.ToArray(), collectionIndex);
    }

    // ---- Public metrics (in font units, unless stated otherwise) -----------------------------

    /// <summary>Unique ID within the process (key for caches).</summary>
    public int Id { get; }

    public string FamilyName { get; }
    public string StyleName { get; }
    public string PostScriptName { get; }

    /// <summary>100 (Thin) – 900 (Black); 400 = Regular, 700 = Bold.</summary>
    public int Weight { get; }
    public bool IsItalic { get; }
    public bool IsFixedPitch { get; }

    /// <summary>True for OpenType with CFF outlines (embedded whole, without subsetting).</summary>
    public bool IsCff { get; }

    public int UnitsPerEm { get; }
    public int NumGlyphs { get; }

    /// <summary>hhea metrics (used for the line height).</summary>
    public short Ascender { get; }
    public short Descender { get; }
    public short LineGap { get; }

    /// <summary>OS/2 typo metrics.</summary>
    public short TypoAscender { get; }
    public short TypoDescender { get; }
    public short TypoLineGap { get; }
    public int WinAscent { get; }
    public int WinDescent { get; }

    public short CapHeight { get; }
    public short XHeight { get; }
    public double ItalicAngle { get; }
    public short UnderlinePosition { get; }
    public short UnderlineThickness { get; }
    public short StrikeoutPosition { get; }
    public short StrikeoutSize { get; }
    public FontBoundingBox BoundingBox { get; }

    /// <summary>OS/2 fsType: embedding permissions (0 = unrestricted).</summary>
    public int EmbeddingFlags { get; }

    public override string ToString() => $"{PostScriptName} ({FamilyName} {StyleName}, {Weight}{(IsItalic ? " italic" : "")})";

    // ---- Glyphs and measurement ---------------------------------------------------------------

    /// <summary>Glyph ID for a Unicode code point; 0 (.notdef) if the font does not have it.</summary>
    /// <summary>Glyph for a character (0 = .notdef). A corrupted cmap must not yield a glyph outside the font.</summary>
    public ushort GetGlyphId(int codePoint)
    {
        var glyph = _cmap.Get(codePoint);
        return glyph < NumGlyphs ? glyph : (ushort)0;
    }

    public bool HasGlyph(int codePoint) => GetGlyphId(codePoint) != 0;

    /// <summary>Glyph IDs of the code points 0–127 (text shaping looks up almost only these).</summary>
    internal ushort[] AsciiGlyphs { get; }

    /// <summary>Glyph width in font units.</summary>
    public int GetAdvance(ushort glyphId) => glyphId < _advances.Length ? _advances[glyphId] : 0;

    /// <summary>Kerning between two adjacent glyphs, in font units (negative = closer).</summary>
    public int GetKerning(ushort left, ushort right)
    {
        // Direct-mapped cache; one slot = pair (32 bits) | valid bit | value, written atomically, so it is safe across threads.
        var cache = _kerningCache ?? CreateKerningCache();
        var pair = (uint)left << 16 | right;
        ref var slot = ref cache[(pair * 0x9E3779B1u) >> (32 - KerningCacheBits)];
        var entry = Volatile.Read(ref slot);
        if ((uint)(entry >>> 32) == pair && (entry & KerningCacheValid) != 0)
            return (short)entry;
        var value = Kerning.Get(left, right);
        if (value == (short)value)
            Volatile.Write(ref slot, (long)((ulong)pair << 32) | KerningCacheValid | (ushort)value);
        return value;
    }

    private const int KerningCacheBits = 11;
    private const long KerningCacheValid = 0x10000;
    private long[]? _kerningCache;

    private long[] CreateKerningCache()
    {
        Interlocked.CompareExchange(ref _kerningCache, new long[1 << KerningCacheBits], null);
        return _kerningCache;
    }

    /// <summary>Recently used subsets (see <see cref="Pdf.FontProgramCache"/>).</summary>
    internal Pdf.FontProgramCache Programs { get; } = new();

    /// <summary>Whether the font has kerning (GPOS 'kern' or the legacy 'kern' table).</summary>
    public bool HasKerning => !Kerning.IsEmpty;

    /// <summary>GPOS is parsed only on first use (fonts that are only measured without kerning do not pay for it).</summary>
    internal KerningTable Kerning
    {
        get
        {
            var table = Volatile.Read(ref _kerning);
            if (table is null)
            {
                table = KerningTable.Load(this);
                Interlocked.CompareExchange(ref _kerning, table, null);
                table = _kerning!;
            }
            return table;
        }
    }

    /// <summary>Text width in pt for the given font size (without kerning).</summary>
    public double MeasureText(ReadOnlySpan<char> text, double fontSize)
    {
        long units = 0;
        for (var i = 0; i < text.Length; i++)
        {
            int cp = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                cp = char.ConvertToUtf32(text[i], text[++i]);
            units += _advances[_cmap.Get(cp)];
        }
        return units * fontSize / UnitsPerEm;
    }

    // ---- Internal: raw data for subsetting/embedding ------------------------------------------

    internal ReadOnlyMemory<byte> Data { get; }
    internal int FontOffset { get; }
    internal short IndexToLocFormat { get; }
    internal int NumberOfHMetrics { get; }
    internal ReadOnlySpan<ushort> Advances => _advances;

    internal bool TryTable(string tag, out ReadOnlySpan<byte> table)
    {
        if (_tables.TryGetValue(Tag(tag), out var rec))
        {
            table = Data.Span.Slice(rec.Offset, rec.Length);
            return true;
        }
        table = default;
        return false;
    }

    internal ReadOnlySpan<byte> Table(string tag) =>
        TryTable(tag, out var table) ? table : throw new FontFormatException($"Required table '{tag}' is missing.");

    /// <summary>Glyph bytes in the 'glyf' table (empty for a glyph without an outline, e.g. space).</summary>
    internal ReadOnlySpan<byte> GlyphData(ushort glyphId)
    {
        if (_loca is null || glyphId >= NumGlyphs)
            return default;
        var start = _loca[glyphId];
        var end = _loca[glyphId + 1];
        if (end <= start)
            return default;
        var glyf = Data.Span.Slice(_glyf.Offset, _glyf.Length);
        if (end > glyf.Length)
            throw new FontFormatException($"Glyph {glyphId} extends beyond the 'glyf' table.");
        return glyf[(int)start..(int)end];
    }

    internal static uint Tag(string tag) =>
        (uint)tag[0] << 24 | (uint)tag[1] << 16 | (uint)tag[2] << 8 | tag[3];

    private static string TagName(uint tag) =>
        new([(char)(tag >> 24), (char)(tag >> 16 & 0xFF), (char)(tag >> 8 & 0xFF), (char)(tag & 0xFF)]);

    // ---- Table parsing ------------------------------------------------------------------------

    private ushort[] ReadAdvances()
    {
        var hmtx = Table("hmtx");
        var count = Math.Min(NumberOfHMetrics, NumGlyphs);
        if (count == 0 || hmtx.Length < count * 4)
            throw new FontFormatException("Invalid 'hmtx' table.");

        var advances = new ushort[NumGlyphs];
        for (var g = 0; g < count; g++)
            advances[g] = BinaryPrimitives.ReadUInt16BigEndian(hmtx[(g * 4)..]);
        // Glyphs past numberOfHMetrics share the last width (a monospace optimization of the format).
        for (var g = count; g < advances.Length; g++)
            advances[g] = advances[count - 1];
        return advances;
    }

    private uint[] ReadLoca()
    {
        var loca = Table("loca");
        var offsets = new uint[NumGlyphs + 1];
        if (IndexToLocFormat == 0)
        {
            if (loca.Length < offsets.Length * 2)
                throw new FontFormatException("Truncated 'loca' table.");
            for (var i = 0; i < offsets.Length; i++)
                offsets[i] = BinaryPrimitives.ReadUInt16BigEndian(loca[(i * 2)..]) * 2u;
        }
        else
        {
            if (loca.Length < offsets.Length * 4)
                throw new FontFormatException("Truncated 'loca' table.");
            for (var i = 0; i < offsets.Length; i++)
                offsets[i] = BinaryPrimitives.ReadUInt32BigEndian(loca[(i * 4)..]);
        }
        return offsets;
    }

    private void ReadNames(out string family, out string subfamily, out string? postScript)
    {
        string? f1 = null, f2 = null, f6 = null, f16 = null, f17 = null;
        if (TryTable("name", out var name) && name.Length >= 6)
        {
            var count = ReadU16(name, 2);
            var storage = ReadU16(name, 4);
            for (var i = 0; i < count; i++)
            {
                var rec = name.Slice(6 + 12 * i, 12);
                var platform = ReadU16(rec, 0);
                var encoding = ReadU16(rec, 2);
                var language = ReadU16(rec, 4);
                var nameId = ReadU16(rec, 6);
                var length = ReadU16(rec, 8);
                var offset = ReadU16(rec, 10);
                if (nameId is not (1 or 2 or 6 or 16 or 17) || storage + offset + length > name.Length)
                    continue;

                string? value = null;
                var bytes = name.Slice(storage + offset, length);
                if (platform == 3 && encoding is 0 or 1 or 10)
                    value = Encoding.BigEndianUnicode.GetString(bytes);
                else if (platform == 0)
                    value = Encoding.BigEndianUnicode.GetString(bytes);
                else if (platform == 1 && encoding == 0)
                    value = Encoding.Latin1.GetString(bytes);
                if (value is null)
                    continue;

                // Windows English takes precedence; other platforms only if we do not have the value yet.
                var preferred = platform == 3 && language == 0x409;
                switch (nameId)
                {
                    case 1 when preferred || f1 is null: f1 = value; break;
                    case 2 when preferred || f2 is null: f2 = value; break;
                    case 6 when preferred || f6 is null: f6 = value; break;
                    case 16 when preferred || f16 is null: f16 = value; break;
                    case 17 when preferred || f17 is null: f17 = value; break;
                }
            }
        }

        // Typographic family (16) groups all weights under one name ("Lato" instead of "Lato Semibold").
        family = f16 ?? f1 ?? "Unknown";
        subfamily = f17 ?? f2 ?? "Regular";
        postScript = f6;
    }

    private static string SanitizePostScriptName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            if (c is > ' ' and < (char)127 and not ('[' or ']' or '(' or ')' or '{' or '}' or '<' or '>' or '/' or '%'))
                sb.Append(c);
        return sb.Length > 0 ? sb.ToString() : "Font";
    }

    internal static ushort ReadU16(ReadOnlySpan<byte> s, int offset) => BinaryPrimitives.ReadUInt16BigEndian(s[offset..]);
    internal static short ReadS16(ReadOnlySpan<byte> s, int offset) => BinaryPrimitives.ReadInt16BigEndian(s[offset..]);

    internal readonly record struct TableRecord(int Offset, int Length);
}

/// <summary>Bounding box of all glyphs (head table), in font units.</summary>
public readonly record struct FontBoundingBox(short XMin, short YMin, short XMax, short YMax);

/// <summary>The font file is invalid, corrupted or unsupported.</summary>
public sealed class FontFormatException : Exception
{
    public FontFormatException(string message) : base(message) { }
    public FontFormatException(string message, Exception inner) : base(message, inner) { }
}
