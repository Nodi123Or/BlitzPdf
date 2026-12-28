using System.Buffers.Binary;
using System.Text;

namespace BlitzPdf.Tests.Infrastructure;

/// <summary>Makes fonts for tests out of an existing one: tables are replaced or added, the rest stays.</summary>
internal static class TestFontBuilder
{
    public static byte[] Regular => File.ReadAllBytes(TestFiles.Font("Lato-Regular.ttf"));

    public static byte[] Table(byte[] font, string tag)
    {
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)); i++)
        {
            var entry = font.AsSpan(12 + 16 * i, 16);
            if (Encoding.ASCII.GetString(entry[..4]) == tag)
                return font.AsSpan(BinaryPrimitives.ReadInt32BigEndian(entry[8..]), BinaryPrimitives.ReadInt32BigEndian(entry[12..])).ToArray();
        }
        throw new KeyNotFoundException(tag);
    }

    public static byte[] With(byte[] font, params (string Tag, byte[]? Data)[] changes)
    {
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)); i++)
        {
            var tag = Encoding.ASCII.GetString(font, 12 + 16 * i, 4);
            tables[tag] = Table(font, tag);
        }
        foreach (var (tag, data) in changes)
        {
            if (data is null)
                tables.Remove(tag);
            else
                tables[tag] = data;
        }

        var w = new BigEndian().U32(0x00010000).U16(tables.Count).U16(0).U16(0).U16(0);
        var offset = 12 + 16 * tables.Count;
        foreach (var (tag, data) in tables)
        {
            w.Raw(Encoding.ASCII.GetBytes(tag)).U32(0).U32(offset).U32(data.Length);
            offset += (data.Length + 3) & ~3;
        }
        foreach (var data in tables.Values)
            w.Raw(data).Raw(new byte[(4 - data.Length % 4) % 4]);
        return w.ToArray();
    }

    /// <summary>A cmap (format 12) with these characters.</summary>
    public static byte[] Cmap(IEnumerable<(int CodePoint, int Glyph)> characters)
    {
        var sorted = characters.OrderBy(c => c.CodePoint).ToArray();
        var w = new BigEndian().U16(0).U16(1).U16(3).U16(10).U32(12);
        w.U16(12).U16(0).U32(16 + 12 * sorted.Length).U32(0).U32(sorted.Length);
        foreach (var (codePoint, glyph) in sorted)
            w.U32(codePoint).U32(codePoint).U32(glyph);
        return w.ToArray();
    }
}

/// <summary>Writes big-endian numbers (the byte order of fonts and colour profiles).</summary>
internal sealed class BigEndian
{
    private readonly List<byte> _bytes = [];

    public int Length => _bytes.Count;

    public BigEndian U8(int value)
    {
        _bytes.Add((byte)value);
        return this;
    }

    public BigEndian U16(int value) => U8(value >> 8).U8(value);

    public BigEndian U32(long value) => U16((int)(value >> 16) & 0xFFFF).U16((int)value & 0xFFFF);

    public BigEndian Fixed(double value) => U32((long)Math.Round(value * 65536));

    public BigEndian F2Dot14(double value) => U16((int)Math.Round(value * 16384) & 0xFFFF);

    public BigEndian Raw(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            _bytes.Add(b);
        return this;
    }

    public byte[] ToArray() => [.. _bytes];
}
