using System.Buffers.Binary;

namespace BlitzPdf.Fonts;

/// <summary>
/// Unicode → glyph ID. The BMP is split into pages of 256 characters that are allocated only if
/// the font has a character in them (Latin + Cyrillic ≈ a couple of pages, not 128 KB per font).
/// </summary>
internal sealed class GlyphMap
{
    private readonly ushort[]?[] _pages = new ushort[]?[256];
    private Dictionary<int, ushort>? _supplementary;

    public void Set(int codePoint, ushort glyphId)
    {
        if (glyphId == 0)
            return;
        if (codePoint <= 0xFFFF)
        {
            var page = _pages[codePoint >> 8] ??= new ushort[256];
            page[codePoint & 0xFF] = glyphId;
        }
        else
        {
            (_supplementary ??= [])[codePoint] = glyphId;
        }
    }

    public ushort Get(int codePoint)
    {
        if ((uint)codePoint <= 0xFFFF)
        {
            var page = _pages[codePoint >> 8];
            return page is null ? (ushort)0 : page[codePoint & 0xFF];
        }
        return _supplementary is not null && _supplementary.TryGetValue(codePoint, out var g) ? g : (ushort)0;
    }
}

/// <summary>Reads the 'cmap' table: format 4 (BMP) and 12 (full Unicode).</summary>
internal static class CmapReader
{
    public static GlyphMap Read(ReadOnlySpan<byte> cmap)
    {
        var numTables = BinaryPrimitives.ReadUInt16BigEndian(cmap[2..]);

        // Priority: Windows full Unicode (3,10) > Unicode platform (0,4/0,6) > Windows BMP (3,1) > Unicode BMP (0,x).
        var bestOffset = -1;
        var bestScore = 0;
        for (var i = 0; i < numTables; i++)
        {
            var rec = cmap.Slice(4 + 8 * i, 8);
            var platform = BinaryPrimitives.ReadUInt16BigEndian(rec);
            var encoding = BinaryPrimitives.ReadUInt16BigEndian(rec[2..]);
            var offset = BinaryPrimitives.ReadInt32BigEndian(rec[4..]);
            if (offset < 0 || offset + 2 > cmap.Length)
                continue;
            var format = BinaryPrimitives.ReadUInt16BigEndian(cmap[offset..]);

            var score = (platform, encoding, format) switch
            {
                (3, 10, 12) => 6,
                (0, 4 or 6, 12) => 5,
                (3, 1, 4) => 4,
                (0, _, 4) => 3,
                (3, 0, 4) => 1, // Symbol font
                _ => 0,
            };
            if (score > bestScore)
            {
                bestScore = score;
                bestOffset = offset;
            }
        }

        if (bestOffset < 0)
            throw new FontFormatException("The font has no supported Unicode 'cmap' table (format 4 or 12).");

        var map = new GlyphMap();
        var sub = cmap[bestOffset..];
        var subFormat = BinaryPrimitives.ReadUInt16BigEndian(sub);
        if (subFormat == 4)
            ReadFormat4(sub, map, symbol: bestScore == 1);
        else
            ReadFormat12(sub, map);
        return map;
    }

    /// <summary>The pairs of a character and a variation selector (format 14), with their glyph; 0 = the usual one of the character.</summary>
    public static Dictionary<(int, int), int> ReadVariations(ReadOnlySpan<byte> cmap)
    {
        var result = new Dictionary<(int, int), int>();
        try
        {
            for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(cmap[2..]); i++)
            {
                var offset = BinaryPrimitives.ReadInt32BigEndian(cmap[(4 + 8 * i + 4)..]);
                if (BinaryPrimitives.ReadUInt16BigEndian(cmap[offset..]) != 14)
                    continue;
                var s = cmap[offset..];
                var selectors = BinaryPrimitives.ReadInt32BigEndian(s[6..]);
                for (var r = 0; r < selectors; r++)
                {
                    var record = s[(10 + 11 * r)..];
                    var selector = U24(record);
                    if (BinaryPrimitives.ReadInt32BigEndian(record[3..]) is not 0 and var usual)
                        for (var k = 0; k < BinaryPrimitives.ReadInt32BigEndian(s[usual..]); k++)
                            for (int first = U24(s[(usual + 4 + 4 * k)..]), n = 0; n <= s[usual + 4 + 4 * k + 3]; n++)
                                result[(first + n, selector)] = 0;
                    if (BinaryPrimitives.ReadInt32BigEndian(record[7..]) is not 0 and var own)
                        for (var k = 0; k < BinaryPrimitives.ReadInt32BigEndian(s[own..]); k++)
                            result[(U24(s[(own + 4 + 5 * k)..]), selector)] = BinaryPrimitives.ReadUInt16BigEndian(s[(own + 4 + 5 * k + 3)..]);
                }
            }
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // A damaged table: what was read so far.
        }
        return result;

        static int U24(ReadOnlySpan<byte> s) => s[0] << 16 | s[1] << 8 | s[2];
    }

    private static void ReadFormat4(ReadOnlySpan<byte> s, GlyphMap map, bool symbol)
    {
        var segCount = BinaryPrimitives.ReadUInt16BigEndian(s[6..]) / 2;
        var endCodes = 14;
        var startCodes = endCodes + segCount * 2 + 2;
        var idDeltas = startCodes + segCount * 2;
        var idRangeOffsets = idDeltas + segCount * 2;

        for (var seg = 0; seg < segCount; seg++)
        {
            int end = BinaryPrimitives.ReadUInt16BigEndian(s[(endCodes + seg * 2)..]);
            int start = BinaryPrimitives.ReadUInt16BigEndian(s[(startCodes + seg * 2)..]);
            var delta = BinaryPrimitives.ReadInt16BigEndian(s[(idDeltas + seg * 2)..]);
            int rangeOffsetPos = idRangeOffsets + seg * 2;
            int rangeOffset = BinaryPrimitives.ReadUInt16BigEndian(s[rangeOffsetPos..]);

            for (var c = start; c <= end && c != 0xFFFF; c++)
            {
                int glyph;
                if (rangeOffset == 0)
                {
                    glyph = (c + delta) & 0xFFFF;
                }
                else
                {
                    var address = rangeOffsetPos + rangeOffset + (c - start) * 2;
                    if (address + 2 > s.Length)
                        break;
                    glyph = BinaryPrimitives.ReadUInt16BigEndian(s[address..]);
                    if (glyph != 0)
                        glyph = (glyph + delta) & 0xFFFF;
                }

                map.Set(c, (ushort)glyph);
                // Symbol fonts map characters into the 0xF000 range; they are also available as 0x00–0xFF.
                if (symbol && c is >= 0xF000 and <= 0xF0FF)
                    map.Set(c - 0xF000, (ushort)glyph);
            }
        }
    }

    private static void ReadFormat12(ReadOnlySpan<byte> s, GlyphMap map)
    {
        var groups = BinaryPrimitives.ReadUInt32BigEndian(s[12..]);
        for (var i = 0; i < groups; i++)
        {
            var g = s.Slice(16 + 12 * i, 12);
            var start = BinaryPrimitives.ReadUInt32BigEndian(g);
            var end = BinaryPrimitives.ReadUInt32BigEndian(g[4..]);
            var glyph = BinaryPrimitives.ReadUInt32BigEndian(g[8..]);
            if (end > 0x10FFFF || end < start)
                continue;
            for (var c = start; c <= end; c++, glyph++)
                if (glyph <= ushort.MaxValue)
                    map.Set((int)c, (ushort)glyph);
        }
    }
}
