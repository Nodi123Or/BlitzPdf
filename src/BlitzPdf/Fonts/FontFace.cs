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

    private FontFace(ReadOnlyMemory<byte> data, int fontOffset, Dictionary<uint, TableRecord> tables, Instance? instance)
    {
        Id = Interlocked.Increment(ref _nextId);
        Data = data;
        _tables = tables;
        FontOffset = fontOffset;
        _instance = instance;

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
        PostScriptName = instance?.PostScriptName ?? SanitizePostScriptName(postScript ?? $"{family}-{subfamily}");

        _advances = ReadAdvances();
        // Subset fonts in a PDF have no 'cmap' (CID → glyph goes through /CIDToGIDMap); the map then stays empty.
        _cmap = TryTable("cmap", out var cmap) ? CmapReader.Read(cmap) : new GlyphMap();
        var ascii = new ushort[128];
        for (var c = 0; c < ascii.Length; c++)
            ascii[c] = GetGlyphId(c);
        AsciiGlyphs = ascii;

        if (_tables.ContainsKey(Tag("CFF2")))
            throw new FontFormatException("Variable fonts with CFF2 outlines are not supported, because PDF has no way to embed them; use the TrueType (.ttf) version of the font.");
        IsCff = _tables.ContainsKey(Tag("CFF "));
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
    internal static FontFace Load(ReadOnlyMemory<byte> data, int collectionIndex = 0) => Load(data, collectionIndex, null);

    private static FontFace Load(ReadOnlyMemory<byte> data, int collectionIndex, Instance? instance)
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

            return new FontFace(data, fontOffset, tables, instance);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException { ParamName: not nameof(collectionIndex) } or IndexOutOfRangeException)
        {
            throw new FontFormatException("The font is corrupted or truncated.", e);
        }
    }

    /// <summary>Parses a font file (.ttf, .otf or one font of a .ttc collection, chosen by <paramref name="collectionIndex"/>).</summary>
    public static FontFace Load(string path, int collectionIndex = 0) => Load(File.ReadAllBytes(path), collectionIndex);

    /// <summary>Parses a font from a stream, read to its end and left open (see <see cref="Load(byte[], int)"/>).</summary>
    public static FontFace Load(Stream stream, int collectionIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Load(ms.ToArray(), collectionIndex);
    }

    // ---- Public metrics (in font units, unless stated otherwise) -----------------------------

    /// <summary>Unique ID within the process (key for caches).</summary>
    public int Id { get; }

    /// <summary>Family name from the name table, e.g. "Lato".</summary>
    public string FamilyName { get; }
    /// <summary>Style (subfamily) name from the name table, e.g. "Bold Italic".</summary>
    public string StyleName { get; }
    /// <summary>PostScript name, reduced to the characters a PDF name allows; made of the family and style names when the font has none.</summary>
    public string PostScriptName { get; }

    /// <summary>100 (Thin) – 900 (Black); 400 = Regular, 700 = Bold.</summary>
    public int Weight { get; }
    /// <summary>Whether the font is italic (OS/2 fsSelection or head macStyle).</summary>
    public bool IsItalic { get; }
    /// <summary>Whether all glyphs have the same width (post table); false when the font has no post table.</summary>
    public bool IsFixedPitch { get; }

    /// <summary>True for OpenType with CFF outlines (embedded whole, without subsetting).</summary>
    public bool IsCff { get; }

    /// <summary>Font units per em (16–16384; usually 1000 or 2048). Metrics in font units are divided by it and multiplied by the font size.</summary>
    public int UnitsPerEm { get; }
    /// <summary>Number of glyphs in the font.</summary>
    public int NumGlyphs { get; }

    /// <summary>hhea ascender: distance from the baseline to the highest point (used for the line height).</summary>
    public short Ascender { get; }
    /// <summary>hhea descender: distance from the baseline to the lowest point, normally negative.</summary>
    public short Descender { get; }
    /// <summary>hhea line gap: extra space between lines.</summary>
    public short LineGap { get; }

    /// <summary>OS/2 typographic ascender; the hhea value when the font has no OS/2 table.</summary>
    public short TypoAscender { get; }
    /// <summary>OS/2 typographic descender, normally negative; the hhea value when the font has no OS/2 table.</summary>
    public short TypoDescender { get; }
    /// <summary>OS/2 typographic line gap; the hhea value when the font has no OS/2 table.</summary>
    public short TypoLineGap { get; }
    /// <summary>OS/2 usWinAscent; the hhea ascender when the font has no OS/2 table.</summary>
    public int WinAscent { get; }
    /// <summary>OS/2 usWinDescent, a positive distance below the baseline; the negated hhea descender when the font has no OS/2 table.</summary>
    public int WinDescent { get; }

    /// <summary>Height of capital letters; 70 % of the ascender when the font does not say.</summary>
    public short CapHeight { get; }
    /// <summary>Height of lowercase letters such as "x"; 50 % of the ascender when the font does not say.</summary>
    public short XHeight { get; }
    /// <summary>Slant in degrees counterclockwise from the vertical (post table): 0 for upright fonts, negative for fonts that lean to the right.</summary>
    public double ItalicAngle { get; }
    /// <summary>Position of the underline relative to the baseline (post table), normally negative.</summary>
    public short UnderlinePosition { get; }
    /// <summary>Thickness of the underline; 1/20 em when the font does not say.</summary>
    public short UnderlineThickness { get; }
    /// <summary>Position of the strikeout line above the baseline; half of <see cref="XHeight"/> when the font does not say.</summary>
    public short StrikeoutPosition { get; }
    /// <summary>Thickness of the strikeout line; <see cref="UnderlineThickness"/> when the font does not say.</summary>
    public short StrikeoutSize { get; }
    /// <summary>Bounding box of all glyphs (head table).</summary>
    public FontBoundingBox BoundingBox { get; }

    /// <summary>OS/2 fsType: embedding permissions (0 = unrestricted).</summary>
    public int EmbeddingFlags { get; }

    /// <summary>PostScript name, family, style and weight, for diagnostics.</summary>
    public override string ToString() => $"{PostScriptName} ({FamilyName} {StyleName}, {Weight}{(IsItalic ? " italic" : "")})";

    // ---- Variable fonts -----------------------------------------------------------------------

    /// <summary>What a face made from a variable font came from.</summary>
    private sealed record Instance(FontFace Source, double[] Values, string PostScriptName);

    private readonly Instance? _instance;
    private IReadOnlyList<FontAxis>? _axes;
    private System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<FontFace>>? _instances;

    /// <summary>
    /// The axes of a variable font (weight, width…); empty for other fonts. In a <see cref="FontLibrary"/> the weight,
    /// and italic when the font has a slant axis, follow the text style by themselves; the other axes keep their
    /// default, or the value of <see cref="WithVariation"/>.
    /// </summary>
    public IReadOnlyList<FontAxis> Axes => _axes ??= _instance?.Source.Axes ?? FontInstancer.ReadAxes(this);

    /// <summary>
    /// The variable font at another place on its axes. The other axes stay as they are, and values outside an axis are
    /// brought to its end. Outlines and widths are exact; kerning is that of the default place.
    /// </summary>
    /// <example><code>
    /// var face = FontFace.Load("fonts/RobotoFlex.ttf");
    /// fonts.Register(face.WithVariation(("wdth", 75)), "Roboto Condensed");
    /// </code></example>
    /// <exception cref="ArgumentException">The font does not have the axis.</exception>
    public FontFace WithVariation(params (string Axis, double Value)[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var source = _instance?.Source ?? this;
        var axes = source.Axes;
        var place = _instance is null ? axes.Select(a => a.Default).ToArray() : (double[])_instance.Values.Clone();
        foreach (var (axis, value) in values)
        {
            var index = -1;
            for (var i = 0; i < axes.Count; i++)
                if (axes[i].Tag == axis)
                    index = i;
            if (index < 0)
                throw new ArgumentException($"Font '{PostScriptName}' has no axis '{axis}'. Its axes: {(axes.Count == 0 ? "none (it is not a variable font)" : string.Join(", ", axes.Select(a => a.Tag)))}.", nameof(values));
            place[index] = Math.Clamp(value, axes[index].Minimum, axes[index].Maximum);
        }
        return source.At(place);
    }

    private FontFace At(double[] place)
    {
        var axes = Axes;
        if (Enumerable.Range(0, place.Length).All(i => place[i] == axes[i].Default))
            return this;
        var instances = _instances ?? Interlocked.CompareExchange(ref _instances, [], null) ?? _instances!;
        var key = string.Join(',', place.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
        return instances.GetOrAdd(key, _ => new Lazy<FontFace>(() =>
            Load(FontInstancer.Create(this, axes, place), 0, new Instance(this, place, InstanceName(axes, place))))).Value;
    }

    /// <summary>A PostScript name of its own for every place: "Inter-Bold", "Inter-wght450", "Roboto-Bold-wdth75".</summary>
    private string InstanceName(IReadOnlyList<FontAxis> axes, double[] place)
    {
        var dash = PostScriptName.IndexOf('-');
        var name = new StringBuilder(dash > 0 ? PostScriptName[..dash] : PostScriptName);
        for (var i = 0; i < place.Length; i++)
        {
            var value = place[i].ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            if (axes[i].Tag == "wght")
                name.Append('-').Append(place[i] switch
                {
                    100 => "Thin", 200 => "ExtraLight", 300 => "Light", 400 => "Regular", 500 => "Medium",
                    600 => "SemiBold", 700 => "Bold", 800 => "ExtraBold", 900 => "Black", _ => "wght" + value,
                });
            else if (place[i] != axes[i].Default)
                name.Append('-').Append(axes[i].Tag).Append(value.Replace('-', 'm'));
        }
        return SanitizePostScriptName(name.ToString());
    }

    /// <summary>The axis with this tag, or null.</summary>
    internal FontAxis? Axis(string tag) => Axes.FirstOrDefault(a => a.Tag == tag);

    // ---- Glyphs and measurement ---------------------------------------------------------------

    /// <summary>Glyph ID for a Unicode code point; 0 (.notdef) if the font does not have it or its cmap points outside the font.</summary>
    public ushort GetGlyphId(int codePoint)
    {
        var glyph = _cmap.Get(codePoint);
        return glyph < NumGlyphs ? glyph : (ushort)0;
    }

    /// <summary>Whether the font has a glyph for the Unicode code point.</summary>
    public bool HasGlyph(int codePoint) => GetGlyphId(codePoint) != 0;

    /// <summary>The color glyphs (emoji) of the font; null for other fonts. Read on first use.</summary>
    internal ColorGlyphs? Colors
    {
        get
        {
            if (!_colorsRead)
            {
                _colors = ColorGlyphs.Read(this);
                Volatile.Write(ref _colorsRead, true);
            }
            return _colors;
        }
    }

    private ColorGlyphs? _colors;
    private bool _colorsRead;
    private Dictionary<(int CodePoint, int Selector), int>? _variations;

    /// <summary>
    /// What the font does with a character and the variation selector after it (cmap format 14): the glyph for the two,
    /// 0 = the usual glyph of the character, -1 = it does not know the pair.
    /// </summary>
    internal int GetVariation(int codePoint, int selector)
    {
        var variations = _variations ??= TryTable("cmap", out var cmap) ? CmapReader.ReadVariations(cmap) : [];
        return variations.TryGetValue((codePoint, selector), out var glyph) && glyph < NumGlyphs ? glyph : -1;
    }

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

    internal IEnumerable<string> TableTags => _tables.Keys.Select(TagName);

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

    /// <summary>A table as memory (for parsers that keep the table and read it lazily).</summary>
    internal bool TryTableMemory(string tag, out ReadOnlyMemory<byte> table)
    {
        var found = _tables.TryGetValue(Tag(tag), out var rec);
        table = found ? Data.Slice(rec.Offset, rec.Length) : default;
        return found;
    }

    /// <summary>OpenType Layout (GSUB, GPOS, GDEF) for complex text shaping; parsed only on first use.</summary>
    internal OpenType.OpenTypeLayout Layout
    {
        get
        {
            var layout = Volatile.Read(ref _layout);
            if (layout is null)
            {
                Interlocked.CompareExchange(ref _layout, new OpenType.OpenTypeLayout(this), null);
                layout = _layout!;
            }
            return layout;
        }
    }

    private OpenType.OpenTypeLayout? _layout;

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
        // Some fonts put the width in the style ("Arial" + "Narrow Bold"): such a face must not replace the normal
        // one of the family, so the width becomes part of the family name ("Arial Narrow").
        if (f16 is not null && f17 is not null)
        {
            foreach (var word in f17.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word is "Narrow" or "Condensed" or "Compressed" or "Extended" or "Expanded" or "Wide"
                    && !family.Contains(word, StringComparison.OrdinalIgnoreCase))
                    family = $"{family} {word}";
            }
        }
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
    /// <summary>Creates the exception with a message.</summary>
    public FontFormatException(string message) : base(message) { }
    /// <summary>Creates the exception with a message and the exception that caused it.</summary>
    public FontFormatException(string message, Exception inner) : base(message, inner) { }
}
