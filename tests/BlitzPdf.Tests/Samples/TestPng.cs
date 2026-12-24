using System.Buffers.Binary;
using System.IO.Compression;

namespace BlitzPdf.Samples;

/// <summary>
/// Independent PNG encoder for tests only: all color types and bit depths, all 5 filters (cycled per
/// row) and Adam7 interlace. The image has 4 quadrants (top left, top right, bottom left, bottom right).
/// </summary>
internal static class TestPng
{
    public sealed record Spec(int ColorType, int BitDepth, bool Interlace = false, int Size = 16)
    {
        public byte[]? Palette { get; init; }
        public byte[]? Transparency { get; init; }
        public (double X, double Y)? Dpi { get; init; }

        /// <summary>Pixel samples (in bit-depth units) per quadrant 0..3.</summary>
        public required Func<int, int[]> Pixel { get; init; }
    }

    public static int Channels(int colorType) => colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };

    public static byte[] Encode(Spec spec)
    {
        var n = spec.Size;
        var channels = Channels(spec.ColorType);
        var bitsPerPixel = channels * spec.BitDepth;
        var bpp = Math.Max(1, bitsPerPixel / 8);

        (int, int, int, int)[] passes = spec.Interlace
            ? [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)]
            : [(0, 0, 1, 1)];

        using var raw = new MemoryStream();
        var rowCounter = 0;
        foreach (var (x0, y0, dx, dy) in passes)
        {
            var pw = (n - x0 + dx - 1) / dx;
            var ph = (n - y0 + dy - 1) / dy;
            if (pw <= 0 || ph <= 0)
                continue;
            var rowBytes = (pw * bitsPerPixel + 7) / 8;
            var prior = new byte[rowBytes];
            for (var py = 0; py < ph; py++)
            {
                var row = new byte[rowBytes];
                var y = y0 + py * dy;
                for (var px = 0; px < pw; px++)
                {
                    var x = x0 + px * dx;
                    var quadrant = (y < n / 2 ? 0 : 2) + (x < n / 2 ? 0 : 1);
                    var samples = spec.Pixel(quadrant);
                    for (var c = 0; c < channels; c++)
                        Put(row, px * channels + c, spec.BitDepth, samples[c]);
                }

                var filter = (byte)(rowCounter++ % 5);
                raw.WriteByte(filter);
                raw.Write(Filter(filter, row, prior, bpp));
                prior = row;
            }
        }

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, n);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), n);
        ihdr[8] = (byte)spec.BitDepth;
        ihdr[9] = (byte)spec.ColorType;
        ihdr[12] = (byte)(spec.Interlace ? 1 : 0);
        Chunk(png, "IHDR", ihdr);
        if (spec.Dpi is { } dpi)
        {
            var phys = new byte[9];
            BinaryPrimitives.WriteUInt32BigEndian(phys, (uint)Math.Round(dpi.X / 0.0254));
            BinaryPrimitives.WriteUInt32BigEndian(phys.AsSpan(4), (uint)Math.Round(dpi.Y / 0.0254));
            phys[8] = 1;
            Chunk(png, "pHYs", phys);
        }
        if (spec.Palette is { } palette)
            Chunk(png, "PLTE", palette);
        if (spec.Transparency is { } trns)
            Chunk(png, "tRNS", trns);

        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true))
            zs.Write(raw.ToArray());
        var data = z.ToArray();
        // Two IDAT chunks: the decoder must concatenate the data.
        Chunk(png, "IDAT", data.AsSpan(0, data.Length / 2));
        Chunk(png, "IDAT", data.AsSpan(data.Length / 2));
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Put(byte[] row, int sampleIndex, int bitDepth, int value)
    {
        switch (bitDepth)
        {
            case 8:
                row[sampleIndex] = (byte)value;
                break;
            case 16:
                row[sampleIndex * 2] = (byte)(value >> 8);
                row[sampleIndex * 2 + 1] = (byte)value;
                break;
            default:
                var bit = sampleIndex * bitDepth;
                row[bit >> 3] |= (byte)(value << (8 - bitDepth - (bit & 7)));
                break;
        }
    }

    private static byte[] Filter(byte type, byte[] row, byte[] prior, int bpp)
    {
        var o = new byte[row.Length];
        for (var i = 0; i < row.Length; i++)
        {
            int a = i >= bpp ? row[i - bpp] : 0, b = prior[i], c = i >= bpp ? prior[i - bpp] : 0;
            var predictor = type switch
            {
                0 => 0,
                1 => a,
                2 => b,
                3 => (a + b) >> 1,
                _ => Paeth(a, b, c),
            };
            o[i] = (byte)(row[i] - predictor);
        }
        return o;

        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }

    private static void Chunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var typed = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type, typed);
        data.CopyTo(typed.AsSpan(4));
        s.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(len, Crc(typed));
        s.Write(len);
    }

    /// <summary>Independent (bitwise, table-free) CRC-32 implementation.</summary>
    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}
