using System.Buffers.Binary;

namespace BlitzPdf.Fonts;

/// <summary>
/// TrueType subsetting that KEEPS the original glyph IDs: unused glyphs stay
/// empty in 'glyf' (length 0 in 'loca'), and the font is truncated after the highest used ID.
/// That is why <c>CIDToGIDMap /Identity</c> applies in the PDF and nothing is remapped.
/// </summary>
internal static class FontSubsetter
{
    // Tables required for CIDFontType2 (ISO 32000-1, 9.9); hinting (cvt/fpgm/prep) is kept for rendering quality.
    private static readonly string[] KeptTables = ["cvt ", "fpgm", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "prep"];

    // Composite glyph flags
    private const ushort Arg1And2AreWords = 0x0001;
    private const ushort WeHaveAScale = 0x0008;
    private const ushort MoreComponents = 0x0020;
    private const ushort WeHaveAnXAndYScale = 0x0040;
    private const ushort WeHaveATwoByTwo = 0x0080;

    /// <summary>
    /// Adds the components of composite glyphs (e.g. 'č' = 'c' + 'ˇ') to the used set.
    /// </summary>
    public static void AddCompositeComponents(FontFace font, bool[] used)
    {
        // Each glyph goes on the stack at most once (used[] is set before the push), so used.Length is enough.
        var stack = System.Buffers.ArrayPool<ushort>.Shared.Rent(Math.Max(used.Length, 1));
        var top = 0;
        for (var g = 0; g < used.Length; g++)
            if (used[g])
                stack[top++] = (ushort)g;

        while (top > 0)
        {
            var glyph = Outline(font, stack[--top]);
            if (glyph.Length < 10 || BinaryPrimitives.ReadInt16BigEndian(glyph) >= 0)
                continue; // empty or simple glyph

            var pos = 10;
            ushort flags;
            do
            {
                if (pos + 4 > glyph.Length)
                    throw new FontFormatException("Truncated composite glyph.");
                flags = BinaryPrimitives.ReadUInt16BigEndian(glyph[pos..]);
                var component = BinaryPrimitives.ReadUInt16BigEndian(glyph[(pos + 2)..]);
                if (component < used.Length && !used[component])
                {
                    used[component] = true;
                    stack[top++] = component;
                }

                pos += 4 + ((flags & Arg1And2AreWords) != 0 ? 4 : 2);
                if ((flags & WeHaveAScale) != 0) pos += 2;
                else if ((flags & WeHaveAnXAndYScale) != 0) pos += 4;
                else if ((flags & WeHaveATwoByTwo) != 0) pos += 8;
            }
            while ((flags & MoreComponents) != 0);
        }
        System.Buffers.ArrayPool<ushort>.Shared.Return(stack);
    }

    /// <summary>The outline to embed: an invisible one for a glyph with colors, which is drawn above the text.</summary>
    private static ReadOnlySpan<byte> Outline(FontFace font, int glyph)
    {
        if (font.Colors is not { } colors || !colors.Contains((ushort)glyph))
            return font.GlyphData((ushort)glyph);
        // Two contours of one point each, in opposite corners: nothing is drawn, but the glyph has a size. Without one,
        // PDFium (Chrome) skips a piece of text that consists only of such glyphs, and it cannot be found or copied.
        var data = new byte[26];
        var width = (short)Math.Min(font.GetAdvance((ushort)glyph), short.MaxValue);
        var height = font.CapHeight;
        BinaryPrimitives.WriteInt16BigEndian(data, 2);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(6), width); // bounds: 0, 0, width, height
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(8), height);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(12), 1); // the last points of the contours: 0 and 1
        data[16] = data[17] = 1; // on the curve, with coordinates of two bytes
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(20), width);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(24), height);
        return data;
    }

    /// <param name="font">Source TrueType font (not CFF).</param>
    /// <param name="used">Used glyphs, including components (see <see cref="AddCompositeComponents"/>).</param>
    public static byte[] Subset(FontFace font, bool[] used)
    {
        using var output = new Pdf.ByteBuffer(64 * 1024);
        Subset(font, used, output);
        return output.ToArray();
    }

    /// <summary>
    /// Writes the subset directly into <paramref name="output"/> (single pass, no intermediate table copies):
    /// offset table, directory sorted by tag, tables aligned to 4 bytes.
    /// </summary>
    public static void Subset(FontFace font, bool[] used, Pdf.ByteBuffer output)
    {
        if (font.IsCff)
            throw new NotSupportedException("CFF fonts are embedded whole.");

        var lastUsed = 0;
        for (var g = used.Length - 1; g > 0; g--)
        {
            if (used[g])
            {
                lastUsed = g;
                break;
            }
        }
        var numGlyphs = lastUsed + 1; // glyph 0 (.notdef) is always present

        var glyfSize = 0;
        for (var g = 0; g < numGlyphs; g++)
            if (g == 0 || used[g])
                glyfSize += Align4(Outline(font, g).Length);

        // hmtx: the original layout is prefix-compatible, so it is only truncated.
        var numHMetrics = Math.Min(font.NumberOfHMetrics, numGlyphs);
        var hmtxLength = numHMetrics * 4 + (numGlyphs - numHMetrics) * 2;

        // KeptTables is already sorted by tag (ordinal), as the directory requires.
        Span<int> lengths = stackalloc int[KeptTables.Length];
        var count = 0;
        var total = 0;
        for (var i = 0; i < KeptTables.Length; i++)
        {
            var tag = KeptTables[i];
            lengths[i] = tag switch
            {
                "glyf" => glyfSize,
                "loca" => (numGlyphs + 1) * 4,
                "hmtx" => hmtxLength,
                "hhea" or "maxp" or "head" => font.Table(tag).Length,
                _ => font.TryTable(tag, out var t) ? t.Length : -1,
            };
            if (lengths[i] < 0)
                continue;
            count++;
            total += Align4(lengths[i]);
        }

        var headerSize = 12 + 16 * count;
        total += headerSize;
        var span = output.GetSpan(total)[..total];
        span.Clear(); // the buffer comes from the pool: the padding must be zero

        var entrySelector = (ushort)Math.Floor(Math.Log2(count));
        var searchRange = (ushort)((1 << entrySelector) * 16);
        BinaryPrimitives.WriteUInt32BigEndian(span, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(span[4..], (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(span[6..], searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(span[8..], entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(span[10..], (ushort)(count * 16 - searchRange));

        var offset = headerSize;
        var headOffset = -1;
        var record = 0;
        for (var i = 0; i < KeptTables.Length; i++)
        {
            var length = lengths[i];
            if (length < 0)
                continue;
            var tag = KeptTables[i];
            var data = span.Slice(offset, length);
            switch (tag)
            {
                case "glyf":
                    var glyfOffset = 0;
                    for (var g = 0; g < numGlyphs; g++)
                    {
                        if (g == 0 || used[g])
                        {
                            var glyph = Outline(font, g);
                            glyph.CopyTo(data[glyfOffset..]);
                            glyfOffset += Align4(glyph.Length);
                        }
                    }
                    break;
                case "loca":
                    var locaOffset = 0;
                    for (var g = 0; g < numGlyphs; g++)
                    {
                        BinaryPrimitives.WriteUInt32BigEndian(data[(g * 4)..], (uint)locaOffset);
                        if (g == 0 || used[g])
                            locaOffset += Align4(Outline(font, g).Length);
                    }
                    BinaryPrimitives.WriteUInt32BigEndian(data[(numGlyphs * 4)..], (uint)locaOffset);
                    break;
                case "hmtx":
                    font.Table("hmtx")[..hmtxLength].CopyTo(data);
                    break;
                case "hhea":
                    font.Table(tag).CopyTo(data);
                    BinaryPrimitives.WriteUInt16BigEndian(data[34..], (ushort)numHMetrics);
                    break;
                case "maxp":
                    font.Table(tag).CopyTo(data);
                    BinaryPrimitives.WriteUInt16BigEndian(data[4..], (ushort)numGlyphs);
                    break;
                case "head":
                    font.Table(tag).CopyTo(data);
                    BinaryPrimitives.WriteUInt32BigEndian(data[8..], 0); // checkSumAdjustment, computed at the end
                    BinaryPrimitives.WriteInt16BigEndian(data[50..], 1); // indexToLocFormat = long
                    headOffset = offset;
                    break;
                default:
                    font.Table(tag).CopyTo(data);
                    break;
            }

            var rec = span.Slice(12 + 16 * record++, 16);
            BinaryPrimitives.WriteUInt32BigEndian(rec, FontFace.Tag(tag));
            BinaryPrimitives.WriteUInt32BigEndian(rec[4..], Checksum(span.Slice(offset, Align4(length))));
            BinaryPrimitives.WriteUInt32BigEndian(rec[8..], (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(rec[12..], (uint)length);
            offset += Align4(length);
        }

        // checkSumAdjustment = 0xB1B0AFBA - sum of the whole file (OpenType spec, 'head').
        if (headOffset >= 0)
            BinaryPrimitives.WriteUInt32BigEndian(span[(headOffset + 8)..], 0xB1B0AFBA - Checksum(span));

        output.Advance(total);
    }

    internal static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        var i = 0;
        for (; i + 4 <= data.Length; i += 4)
            sum += BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
        if (i < data.Length)
        {
            Span<byte> tail = stackalloc byte[4];
            tail.Clear();
            data[i..].CopyTo(tail);
            sum += BinaryPrimitives.ReadUInt32BigEndian(tail);
        }
        return sum;
    }

    private static int Align4(int length) => (length + 3) & ~3;
}
