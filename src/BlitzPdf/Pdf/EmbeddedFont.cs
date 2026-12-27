using System.Runtime.CompilerServices;
using System.Text;
using BlitzPdf.Fonts;

namespace BlitzPdf.Pdf;

/// <summary>
/// Usage of one <see cref="FontFace"/> within one document: tracks the used glyphs and their
/// Unicode values, and at the end of the document writes the font subset as Type0 / CIDFontType2 (Identity-H).
/// </summary>
/// <remarks>
/// Objects: Type0 → CIDFontType2 (/W widths) → FontDescriptor → FontFile2 (subset),
/// plus a ToUnicode CMap for copy/paste and text search.
/// </remarks>
internal sealed class EmbeddedFont : PdfFontResource
{
    private readonly bool[] _used;

    // The same glyphs as bits, with their number: the font is written from these without scanning every glyph.
    private readonly ulong[] _usedBits;
    private int _usedCount;
    private readonly GlyphUnicodeMap _unicode; // glyph ID → first Unicode code point that uses it (0 = none)

    internal EmbeddedFont(FontFace face, byte[] resourceName, PdfRef reference)
        : base(resourceName, reference)
    {
        if ((face.EmbeddingFlags & 0x000F) == 0x0002)
            throw new InvalidOperationException($"The license of font '{face.PostScriptName}' forbids embedding (OS/2 fsType = Restricted).");
        if ((face.EmbeddingFlags & 0x0200) != 0)
            throw new InvalidOperationException($"Font '{face.PostScriptName}' allows only bitmap embedding.");

        Face = face;
        _used = new bool[face.NumGlyphs];
        _usedBits = new ulong[(face.NumGlyphs + 63) >> 6];
        _unicode = new GlyphUnicodeMap(face.NumGlyphs);
        _used[0] = true; // .notdef is always in the font
        _usedBits[0] = 1;
        _usedCount = 1;
    }

    public FontFace Face { get; }

    public int UsedGlyphCount => _usedCount;

    /// <summary>Text used a character the font has no glyph for (it is shown as <c>.notdef</c>, which PDF/A and PDF/UA forbid).</summary>
    public bool UsesMissingGlyph => _unicode[0] != 0;

    /// <summary>
    /// Converts text to glyph IDs and records them as used.
    /// Returns the number of glyphs (≤ text.Length; surrogate pairs yield a single glyph).
    /// </summary>
    public int Encode(ReadOnlySpan<char> text, Span<ushort> glyphs)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            int cp = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                cp = char.ConvertToUtf32(text[i], text[++i]);

            var glyph = Face.GetGlyphId(cp);
            glyphs[count++] = glyph;
            MarkUsed(glyph, cp);
        }
        return count;
    }

    /// <summary>
    /// Records a glyph obtained some other way (e.g. shaping) together with its Unicode value. The result is the code
    /// for the content stream: the glyph itself, or a code of its own when the font has one glyph for two characters.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort MarkUsed(ushort glyph, int codePoint) =>
        // Nearly always: the glyph is recorded already, with this character (only recorded glyphs have one).
        glyph != 0 && codePoint != 0 && _unicode[glyph] == codePoint ? glyph : Record(glyph, codePoint);

    private ushort Record(ushort glyph, int codePoint)
    {
        // The first code point wins, so an already used glyph needs nothing (glyph 0 is pre-marked, without a code point).
        if (_used[glyph] && glyph != 0)
            return _unicode[glyph] == codePoint ? glyph : SharedGlyph(glyph, codePoint);
        if (!_used[glyph])
        {
            _used[glyph] = true;
            _usedBits[glyph >> 6] |= 1UL << (glyph & 63);
            _usedCount++;
        }
        // .notdef (a character the font lacks) is copied as U+FFFD: without a mapping, readers yield U+0000, which
        // many tools treat as the end of the string (the rest of the text "disappears" on copy/search).
        _unicode.SetIfEmpty(glyph, glyph == 0 ? 0xFFFD : codePoint);
        if (glyph == 0 && codePoint is not (0 or 0xFFFC))
            (_missing ??= []).Add(codePoint);
        return glyph;
    }

    /// <summary>Records a glyph that stands for several characters (a ligature): readers copy all of them.</summary>
    public ushort MarkUsed(ushort glyph, int codePoint, string text)
    {
        if (!_used[glyph] || glyph == 0)
            MarkUsed(glyph, codePoint);
        if (glyph != 0)
            _unicode.SetText(glyph, text);
        return glyph;
    }

    private SortedSet<int>? _missing;

    /// <summary>The characters of the text that the font has no glyph for, in the order of their code points.</summary>
    public IEnumerable<int> MissingCodePoints => _missing ?? Enumerable.Empty<int>();

    // Codes after the last glyph, for characters whose glyph already stands for another character ('a' and 'A' in a font
    // of capitals): with one code for both, text copied from the document would have the wrong letters.
    private Dictionary<(ushort Glyph, int CodePoint), ushort>? _sharedCodes;
    private List<(ushort Glyph, int CodePoint)>? _aliases;

    /// <summary>The glyph of a code in the content stream.</summary>
    public ushort GlyphOf(ushort code) =>
        code < Face.NumGlyphs || _aliases is null || code - Face.NumGlyphs >= _aliases.Count ? code : _aliases[code - Face.NumGlyphs].Glyph;

    private ushort SharedGlyph(ushort glyph, int codePoint)
    {
        if (Face.IsCff || codePoint == 0)
            return glyph; // the codes of these fonts are always the glyphs
        _sharedCodes ??= [];
        if (_sharedCodes.TryGetValue((glyph, codePoint), out var code))
            return code;
        code = glyph;
        // Only when the font itself maps both characters to the glyph (not a shaped form), and they are not variants of
        // one character (space and no-break space, micro sign and mu, the hyphens).
        if (Face.GetGlyphId(codePoint) == glyph && !SameText(_unicode[glyph], codePoint) && Face.NumGlyphs + (_aliases?.Count ?? 0) < ushort.MaxValue)
        {
            code = (ushort)(Face.NumGlyphs + (_aliases ??= []).Count);
            _aliases.Add((glyph, codePoint));
        }
        _sharedCodes.Add((glyph, codePoint), code);
        return code;
    }

    private static bool SameText(int a, int b)
    {
        if (a == 0 || IsHyphen(a) && IsHyphen(b))
            return true;
        if (!Rune.IsValid(a) || !Rune.IsValid(b))
            return true;
        return new Rune(a).ToString().Normalize(NormalizationForm.FormKC) == new Rune(b).ToString().Normalize(NormalizationForm.FormKC);

        static bool IsHyphen(int cp) => cp is '-' or 0xAD or 0x2010 or 0x2011 or 0x2212;
    }

    /// <summary>Writes all font objects. Called once, at the end of the document.</summary>
    public void Write(PdfWriter w)
    {
        var face = Face;
        if (!face.IsCff && w.CompressionEnabled && !_unicode.HasTexts && _aliases is null)
        {
            WriteObjects(w, face.Programs.Get(face, _used, _usedBits, _usedCount, _unicode, w), default);
            return;
        }
        using var subset = face.IsCff ? null : new ByteBuffer(64 * 1024);
        ReadOnlySpan<byte> fontFile;
        if (subset is null)
        {
            fontFile = face.Data.Span; // CFF/OpenType: the whole font is embedded (CFF subsetting is not in v1)
        }
        else
        {
            var used = (bool[])_used.Clone();
            FontSubsetter.AddCompositeComponents(face, used);
            FontSubsetter.Subset(face, used, subset);
            fontFile = subset.WrittenSpan;
        }
        WriteObjects(w, null, fontFile);
    }

    private void WriteObjects(PdfWriter w, FontProgram? program, ReadOnlySpan<byte> fontFile)
    {
        var face = Face;
        var baseFont = SubsetTag() + "+" + face.PostScriptName;
        var cidFontRef = w.Allocate();
        var descriptorRef = w.Allocate();
        var fontFileRef = w.Allocate();
        var toUnicodeRef = w.Allocate();
        var glyphMapRef = _aliases is null ? default : w.Allocate();
        var b = w.Out;

        // Type0 (the font used by the content stream)
        w.BeginObject(Reference);
        b.Write("<</Type/Font/Subtype/Type0/BaseFont"u8);
        b.WriteName(baseFont);
        b.Write("/Encoding/Identity-H/DescendantFonts["u8);
        b.WriteRef(cidFontRef);
        b.Write("]/ToUnicode "u8);
        b.WriteRef(toUnicodeRef);
        b.Write(">>"u8);
        w.EndObject();

        // CIDFont with widths
        w.BeginObject(cidFontRef);
        b.Write(face.IsCff ? "<</Type/Font/Subtype/CIDFontType0/BaseFont"u8 : "<</Type/Font/Subtype/CIDFontType2/BaseFont"u8);
        b.WriteName(baseFont);
        b.Write("/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>/FontDescriptor "u8);
        b.WriteRef(descriptorRef);
        if (_aliases is not null)
        {
            b.Write("/CIDToGIDMap "u8);
            b.WriteRef(glyphMapRef);
        }
        else if (!face.IsCff)
        {
            b.Write("/CIDToGIDMap/Identity"u8);
        }
        WriteWidths(b, face, _usedBits, _aliases);
        b.Write(">>"u8);
        w.EndObject();

        // Descriptor (metrics in units of 1/1000 em)
        var scale = 1000.0 / face.UnitsPerEm;
        w.BeginObject(descriptorRef);
        b.Write("<</Type/FontDescriptor/FontName"u8);
        b.WriteName(baseFont);
        b.Write("/Flags "u8);
        b.WriteInt(Flags(face));
        b.Write("/FontBBox["u8);
        b.WriteReal(face.BoundingBox.XMin * scale);
        b.Write((byte)' ');
        b.WriteReal(face.BoundingBox.YMin * scale);
        b.Write((byte)' ');
        b.WriteReal(face.BoundingBox.XMax * scale);
        b.Write((byte)' ');
        b.WriteReal(face.BoundingBox.YMax * scale);
        b.Write("]/ItalicAngle "u8);
        b.WriteReal(face.ItalicAngle);
        b.Write("/Ascent "u8);
        b.WriteReal(face.Ascender * scale);
        b.Write("/Descent "u8);
        b.WriteReal(face.Descender * scale);
        b.Write("/CapHeight "u8);
        b.WriteReal(face.CapHeight * scale);
        b.Write("/StemV "u8);
        b.WriteReal(StemV(face));
        b.Write(face.IsCff ? "/FontFile3 "u8 : "/FontFile2 "u8);
        b.WriteRef(fontFileRef);
        b.Write(">>"u8);
        w.EndObject();

        // The font itself
        using (var extra = new ByteBuffer(64))
        {
            if (face.IsCff)
            {
                extra.Write("/Subtype/OpenType"u8);
            }
            else
            {
                extra.Write("/Length1 "u8);
                extra.WriteInt(program?.Length ?? fontFile.Length);
            }
            if (program is not null)
            {
                w.WriteCompressedStream(fontFileRef, program.Compressed, extra.WrittenSpan);
                w.WriteCompressedStream(toUnicodeRef, program.ToUnicode, default);
                return;
            }
            w.WriteStream(fontFileRef, fontFile, extra.WrittenSpan);
        }

        // ToUnicode
        using var cmap = new ByteBuffer(4096);
        if (_aliases is null)
        {
            WriteToUnicode(cmap, _used, _unicode);
            w.WriteStream(toUnicodeRef, cmap.WrittenSpan);
            return;
        }

        // The codes after the last glyph: their characters, and the glyph of every code.
        var codes = face.NumGlyphs + _aliases.Count;
        var used = new bool[codes];
        _used.CopyTo(used, 0);
        used.AsSpan(face.NumGlyphs).Fill(true);
        var unicode = new GlyphUnicodeMap(codes);
        var map = new byte[codes * 2];
        for (var code = 0; code < codes; code++)
        {
            if (!used[code])
                continue;
            var alias = code - face.NumGlyphs;
            var glyph = alias < 0 ? code : _aliases[alias].Glyph;
            unicode.SetIfEmpty(code, alias < 0 ? _unicode[code] : _aliases[alias].CodePoint);
            if (alias < 0 && _unicode.TextOf(code) is { } text)
                unicode.SetText(code, text);
            map[2 * code] = (byte)(glyph >> 8);
            map[2 * code + 1] = (byte)glyph;
        }
        WriteToUnicode(cmap, used, unicode);
        w.WriteStream(toUnicodeRef, cmap.WrittenSpan);
        w.WriteStream(glyphMapRef, map);
    }

    /// <summary>/W array: consecutive used glyphs are grouped: <c>g [w1 w2 w3]</c>.</summary>
    private static void WriteWidths(ByteBuffer b, FontFace face, ulong[] used, List<(ushort Glyph, int CodePoint)>? aliases)
    {
        var scale = 1000.0 / face.UnitsPerEm;
        b.Write("/W["u8);
        var previous = -2;
        for (var w = 0; w < used.Length; w++)
        {
            for (var word = used[w]; word != 0; word &= word - 1)
            {
                var g = (w << 6) + System.Numerics.BitOperations.TrailingZeroCount(word);
                if (g == previous + 1)
                {
                    b.Write((byte)' ');
                }
                else
                {
                    if (previous >= 0)
                        b.Write((byte)']');
                    b.WriteInt(g);
                    b.Write((byte)'[');
                }
                b.WriteReal(face.GetAdvance((ushort)g) * scale);
                previous = g;
            }
        }
        if (previous >= 0)
            b.Write((byte)']');
        if (aliases is not null)
        {
            b.WriteInt(face.NumGlyphs);
            b.Write((byte)'[');
            foreach (var (glyph, _) in aliases)
            {
                b.WriteReal(face.GetAdvance(glyph) * scale);
                b.Write((byte)' ');
            }
            b.Write((byte)']');
        }
        b.Write((byte)']');
    }

    internal static void WriteToUnicode(ByteBuffer b, bool[] used, GlyphUnicodeMap unicode)
    {
        b.Write("/CIDInit/ProcSet findresource begin\n12 dict begin\nbegincmap\n"u8);
        b.Write("/CIDSystemInfo<</Registry(Adobe)/Ordering(UCS)/Supplement 0>>def\n"u8);
        b.Write("/CMapName/Adobe-Identity-UCS def\n/CMapType 2 def\n"u8);
        b.Write("1 begincodespacerange\n<0000><FFFF>\nendcodespacerange\n"u8);

        Span<char> utf16 = stackalloc char[2];
        var g = 0;
        while (g < used.Length)
        {
            // At most 100 entries per block (CMap format limit).
            var blockStart = g;
            var count = 0;
            for (var k = g; k < used.Length && count < 100; k++)
                if (used[k] && unicode[k] != 0)
                    count++;
            if (count == 0)
                break;

            b.WriteInt(count);
            b.Write(" beginbfchar\n"u8);
            var written = 0;
            for (g = blockStart; g < used.Length && written < count; g++)
            {
                if (!used[g] || unicode[g] == 0)
                    continue;
                b.Write((byte)'<');
                b.WriteHexByte((byte)(g >> 8));
                b.WriteHexByte((byte)g);
                b.Write("><"u8);
                if (unicode.TextOf(g) is { } text)
                {
                    foreach (var unit in text)
                    {
                        b.WriteHexByte((byte)(unit >> 8));
                        b.WriteHexByte((byte)unit);
                    }
                }
                else
                {
                    var chars = new Rune(unicode[g]).EncodeToUtf16(utf16);
                    for (var c = 0; c < chars; c++)
                    {
                        b.WriteHexByte((byte)(utf16[c] >> 8));
                        b.WriteHexByte((byte)utf16[c]);
                    }
                }
                b.Write(">\n"u8);
                written++;
            }
            b.Write("endbfchar\n"u8);
        }

        b.Write("endcmap\nCMapName currentdict/CMap defineresource pop\nend\nend\n"u8);
    }

    /// <summary>
    /// Six uppercase letters before the name (ISO 32000-1, 9.6.4); deterministic from the glyph set,
    /// so different subsets of the same font in different documents get different names.
    /// </summary>
    private string SubsetTag()
    {
        var hash = 2166136261u;
        foreach (var c in Face.PostScriptName)
            hash = (hash ^ c) * 16777619u;
        for (var w = 0; w < _usedBits.Length; w++)
            for (var word = _usedBits[w]; word != 0; word &= word - 1)
                hash = (hash ^ (uint)((w << 6) + System.Numerics.BitOperations.TrailingZeroCount(word))) * 16777619u;

        Span<char> tag = stackalloc char[6];
        for (var i = 0; i < 6; i++)
        {
            tag[i] = (char)('A' + hash % 26);
            hash /= 26;
            if (hash == 0)
                hash = 0x9E3779B9u * (uint)(i + 1);
        }
        return new string(tag);
    }

    private static int Flags(FontFace face)
    {
        var flags = 4; // Symbolic: CID fonts do not use the standard Latin set
        if (face.IsFixedPitch) flags |= 1;
        if (face.IsItalic) flags |= 64;
        return flags;
    }

    /// <summary>Estimate of the vertical stem width from the font weight (PDF does not use it to render embedded fonts).</summary>
    private static double StemV(FontFace face) => 10 + 220 * Math.Pow((face.Weight - 50) / 900.0, 2);

    public override string ToString() => $"{Name} → {Face.PostScriptName} ({UsedGlyphCount} glyphs)";
}

/// <summary>
/// glyph ID → code point, in pages of 256 glyphs that are allocated only on first write:
/// a document uses a small part of the font (Lato has ~2,900 glyphs), and a map exists per font per document.
/// </summary>
internal sealed class GlyphUnicodeMap(int glyphCount)
{
    private const int PageBits = 8;
    private const int PageMask = (1 << PageBits) - 1;
    private readonly int[]?[] _pages = new int[]?[(glyphCount + PageMask) >> PageBits];

    public int this[int glyph] => _pages[glyph >> PageBits] is { } page ? page[glyph & PageMask] : 0;

    private Dictionary<int, string>? _texts;

    /// <summary>Some glyph maps to several characters (the shared font program cache does not cover that).</summary>
    public bool HasTexts => _texts is not null;

    public string? TextOf(int glyph) => _texts is not null && _texts.TryGetValue(glyph, out var text) ? text : null;

    /// <summary>The characters of a glyph that stands for several (the first use wins).</summary>
    public void SetText(int glyph, string text) => (_texts ??= []).TryAdd(glyph, text);

    public void SetIfEmpty(int glyph, int codePoint)
    {
        ref var page = ref _pages[glyph >> PageBits];
        page ??= new int[1 << PageBits];
        ref var slot = ref page[glyph & PageMask];
        if (slot == 0)
            slot = codePoint;
    }
}
