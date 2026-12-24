using System.IO.Compression;
using BlitzPdf.Fonts;

namespace BlitzPdf.Pdf;

/// <summary>A compressed font subset and its compressed ToUnicode map.</summary>
internal sealed class FontProgram(ulong[] used, int[] codePoints, CompressionLevel level, int length, byte[] compressed, byte[] toUnicode)
{
    public int Length { get; } = length;
    public byte[] Compressed { get; } = compressed;
    public byte[] ToUnicode { get; } = toUnicode;

    public bool Matches(ReadOnlySpan<ulong> glyphs, ReadOnlySpan<int> map, CompressionLevel requested) =>
        level == requested && glyphs.SequenceEqual(used) && map.SequenceEqual(codePoints);
}

/// <summary>
/// The last few subsets of one font. Documents of the same kind (invoices, labels) mostly use exactly the same
/// characters, and subsetting + compression is the largest fixed cost of a small document. Keys are compared
/// in full, so the output is byte-identical to a fresh subset.
/// </summary>
internal sealed class FontProgramCache
{
    private const int Capacity = 8;
    private readonly FontProgram?[] _items = new FontProgram?[Capacity];
    private int _next;

    /// <param name="used">The used glyphs, one flag per glyph.</param>
    /// <param name="usedBits">The same glyphs as bits (64 per element); the caller may change it after the call.</param>
    /// <param name="count">Number of used glyphs.</param>
    public FontProgram Get(FontFace face, bool[] used, ulong[] usedBits, int count, GlyphUnicodeMap unicode, PdfWriter w)
    {
        // Code points of the used glyphs in glyph order, in a per-thread buffer (it is kept only on a miss).
        var buffer = t_map is { } b && b.Length >= count ? b : t_map = new int[Math.Max(count, 256)];
        var n = 0;
        for (var i = 0; i < usedBits.Length; i++)
            for (var word = usedBits[i]; word != 0; word &= word - 1)
                buffer[n++] = unicode[(i << 6) + System.Numerics.BitOperations.TrailingZeroCount(word)];
        var codePoints = buffer.AsSpan(0, n);

        foreach (ref var slot in _items.AsSpan())
            if (Volatile.Read(ref slot) is { } item && item.Matches(usedBits, codePoints, w.Level))
                return item;

        var glyphs = (ulong[])usedBits.Clone();
        var map = codePoints.ToArray();

        using var subset = new ByteBuffer(64 * 1024);
        var all = (bool[])used.Clone();
        FontSubsetter.AddCompositeComponents(face, all);
        FontSubsetter.Subset(face, all, subset);
        var program = w.Compress(subset.WrittenSpan).ToArray();
        using var cmap = new ByteBuffer(4096);
        EmbeddedFont.WriteToUnicode(cmap, used, unicode);
        var created = new FontProgram(glyphs, map, w.Level, subset.Length, program, w.Compress(cmap.WrittenSpan).ToArray());
        Volatile.Write(ref _items[(uint)Interlocked.Increment(ref _next) % Capacity], created);
        return created;
    }

    [ThreadStatic]
    private static int[]? t_map;
}
