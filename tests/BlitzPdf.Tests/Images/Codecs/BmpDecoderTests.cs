using System.Buffers.Binary;
using BlitzPdf.Images;
using BlitzPdf.Images.Codecs;

namespace BlitzPdf.Tests.Images.Codecs;

/// <summary>Bitmaps are written by hand here (there is no other BMP writer around): every header, bit depth and compression.</summary>
public class BmpDecoderTests
{
    private const int W = 14, H = 10; // not a multiple of 4 or 8: rows need padding

    /// <summary>Quadrant colors as (R, G, B): top-left red, top-right green, bottom-left blue, bottom-right white.</summary>
    private static readonly (byte R, byte G, byte B)[] Colors = [(255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 255)];

    private static int Quadrant(int x, int y) => (x >= W / 2 ? 1 : 0) + (y >= H / 2 ? 2 : 0);

    /// <summary>Palette entries in file order (B, G, R, 0), or (B, G, R) for the core header.</summary>
    private static byte[] Palette(int entries, int entrySize)
    {
        var p = new byte[entries * entrySize];
        for (var i = 0; i < entries && i < 4; i++)
        {
            p[i * entrySize] = Colors[i].B;
            p[i * entrySize + 1] = Colors[i].G;
            p[i * entrySize + 2] = Colors[i].R;
        }
        return p;
    }

    private static byte[] File(int headerSize, int bpp, int compression, bool topDown, byte[] palette, uint[] masks, byte[] pixels, int colorsUsed = 0)
    {
        // Masks follow a 40-byte header as extra values; larger headers contain them.
        var extraMasks = headerSize == 40 ? masks.Length * 4 : 0;
        var offset = 14 + headerSize + extraMasks + palette.Length;
        var file = new byte[offset + pixels.Length];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), offset);
        var dib = file.AsSpan(14);
        BinaryPrimitives.WriteInt32LittleEndian(dib, headerSize);
        if (headerSize == 12)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(dib[4..], W);
            BinaryPrimitives.WriteUInt16LittleEndian(dib[6..], H);
            BinaryPrimitives.WriteUInt16LittleEndian(dib[8..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(dib[10..], (ushort)bpp);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(dib[4..], W);
            BinaryPrimitives.WriteInt32LittleEndian(dib[8..], topDown ? -H : H);
            BinaryPrimitives.WriteUInt16LittleEndian(dib[12..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(dib[14..], (ushort)bpp);
            BinaryPrimitives.WriteInt32LittleEndian(dib[16..], compression);
            BinaryPrimitives.WriteInt32LittleEndian(dib[20..], pixels.Length);
            BinaryPrimitives.WriteInt32LittleEndian(dib[24..], 11811); // 300 DPI
            BinaryPrimitives.WriteInt32LittleEndian(dib[28..], 5906);  // 150 DPI
            BinaryPrimitives.WriteInt32LittleEndian(dib[32..], colorsUsed);
            for (var i = 0; i < masks.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(dib[(40 + 4 * i)..], masks[i]);
        }
        palette.CopyTo(file.AsSpan(14 + headerSize + extraMasks));
        pixels.CopyTo(file.AsSpan(offset));
        return file;
    }

    /// <summary>Uncompressed rows (padded to 4 bytes) in file order; <paramref name="write"/> stores pixel x of image row y.</summary>
    private static byte[] Rows(int bpp, bool topDown, Action<byte[], int, int, int> write)
    {
        var stride = (W * bpp + 31) / 32 * 4;
        var data = new byte[stride * H];
        for (var fileRow = 0; fileRow < H; fileRow++)
        {
            var y = topDown ? fileRow : H - 1 - fileRow;
            for (var x = 0; x < W; x++)
                write(data, fileRow * stride, x, y);
        }
        return data;
    }

    private static void AssertQuadrants(byte[] bmp, Func<int, (byte R, byte G, byte B, byte A)> expected)
    {
        var (rgba, width, height) = ImageCodecs.DecodeToRgba(bmp);
        Assert.Equal((W, H), (width, height));
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var i = (y * W + x) * 4;
                Assert.True(expected(Quadrant(x, y)) == (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]),
                    $"pixel ({x}, {y}): expected {expected(Quadrant(x, y))}, got {(rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3])}");
            }
        }
    }

    private static (byte, byte, byte, byte) Opaque(int q) => (Colors[q].R, Colors[q].G, Colors[q].B, 255);

    [Theory]
    [InlineData(40, false)]
    [InlineData(40, true)]
    [InlineData(12, false)]
    [InlineData(108, false)]
    [InlineData(124, true)]
    public void Palette_8_bits(int headerSize, bool topDown)
    {
        var pixels = Rows(8, topDown, (d, row, x, y) => d[row + x] = (byte)Quadrant(x, y));
        var bmp = File(headerSize, 8, 0, topDown, Palette(headerSize == 12 ? 256 : 4, headerSize == 12 ? 3 : 4), [], pixels, colorsUsed: 4);
        AssertQuadrants(bmp, Opaque);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(12)]
    public void Palette_4_bits(int headerSize)
    {
        var pixels = Rows(4, false, (d, row, x, y) => d[row + x / 2] |= (byte)(Quadrant(x, y) << (x % 2 == 0 ? 4 : 0)));
        AssertQuadrants(File(headerSize, 4, 0, false, Palette(16, headerSize == 12 ? 3 : 4), [], pixels), Opaque);
    }

    [Fact]
    public void Palette_1_bit()
    {
        // Two colors only: the left half red (index 0), the right half green (index 1).
        var pixels = Rows(1, false, (d, row, x, y) => d[row + x / 8] |= (byte)((x >= W / 2 ? 1 : 0) << (7 - x % 8)));
        AssertQuadrants(File(40, 1, 0, false, Palette(2, 4), [], pixels), q => Opaque(q % 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rgb_24_bits(bool topDown)
    {
        var pixels = Rows(24, topDown, (d, row, x, y) =>
        {
            var c = Colors[Quadrant(x, y)];
            d[row + x * 3] = c.B;
            d[row + x * 3 + 1] = c.G;
            d[row + x * 3 + 2] = c.R;
        });
        AssertQuadrants(File(40, 24, 0, topDown, [], [], pixels), Opaque);
    }

    [Fact]
    public void Rgb_16_bits_is_555()
    {
        var pixels = Rows(16, false, (d, row, x, y) =>
        {
            var c = Colors[Quadrant(x, y)];
            var v = (ushort)(((c.R >> 3) << 10) | ((c.G >> 3) << 5) | (c.B >> 3));
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(row + x * 2), v);
        });
        AssertQuadrants(File(40, 16, 0, false, [], [], pixels), Opaque);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(52)]
    [InlineData(108)]
    public void Bitfields_16_bits_565(int headerSize)
    {
        var pixels = Rows(16, false, (d, row, x, y) =>
        {
            var c = Colors[Quadrant(x, y)];
            var v = (ushort)(((c.R >> 3) << 11) | ((c.G >> 2) << 5) | (c.B >> 3));
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(row + x * 2), v);
        });
        AssertQuadrants(File(headerSize, 16, 3, false, [], [0xF800, 0x07E0, 0x001F], pixels), Opaque);
    }

    [Fact]
    public void Rgb_32_bits_ignores_the_fourth_byte()
    {
        var pixels = Rows(32, false, (d, row, x, y) =>
        {
            var c = Colors[Quadrant(x, y)];
            d[row + x * 4] = c.B;
            d[row + x * 4 + 1] = c.G;
            d[row + x * 4 + 2] = c.R;
            d[row + x * 4 + 3] = 0; // unused, not "transparent"
        });
        AssertQuadrants(File(40, 32, 0, false, [], [], pixels), Opaque);
    }

    /// <summary>Alpha per quadrant for the tests with transparency.</summary>
    private static readonly byte[] Alphas = [255, 128, 0, 255];

    private static (byte, byte, byte, byte) WithAlpha(int q) => (Colors[q].R, Colors[q].G, Colors[q].B, Alphas[q]);

    [Theory]
    [InlineData(40, 6, false)]  // BITMAPINFOHEADER + BI_ALPHABITFIELDS
    [InlineData(56, 3, false)]  // V3
    [InlineData(108, 3, true)]  // V4, top-down
    [InlineData(124, 3, false)] // V5
    public void Bitfields_32_bits_with_alpha(int headerSize, int compression, bool topDown)
    {
        // An unusual channel order (R in the lowest byte) proves that the masks are used.
        var pixels = Rows(32, topDown, (d, row, x, y) =>
        {
            var q = Quadrant(x, y);
            d[row + x * 4] = Colors[q].R;
            d[row + x * 4 + 1] = Colors[q].G;
            d[row + x * 4 + 2] = Colors[q].B;
            d[row + x * 4 + 3] = Alphas[q];
        });
        AssertQuadrants(File(headerSize, 32, compression, topDown, [], [0x000000FF, 0x0000FF00, 0x00FF0000, 0xFF000000], pixels), WithAlpha);
    }

    [Fact]
    public void V5_header_declares_alpha_of_uncompressed_32_bits()
    {
        var pixels = Rows(32, false, (d, row, x, y) =>
        {
            var q = Quadrant(x, y);
            d[row + x * 4] = Colors[q].B;
            d[row + x * 4 + 1] = Colors[q].G;
            d[row + x * 4 + 2] = Colors[q].R;
            d[row + x * 4 + 3] = Alphas[q];
        });
        AssertQuadrants(File(124, 32, 0, false, [], [0x00FF0000, 0x0000FF00, 0x000000FF, 0xFF000000], pixels), WithAlpha);
    }

    [Fact]
    public void Bitfields_with_odd_channel_widths_are_scaled_to_8_bits()
    {
        // 3 bits red, 6 bits green, 4 bits blue, 3 bits alpha in a 16-bit value.
        var pixels = Rows(16, false, (d, row, x, y) =>
        {
            var q = Quadrant(x, y);
            var v = (ushort)(((Colors[q].R >> 5) << 13) | ((Colors[q].G >> 2) << 7) | ((Colors[q].B >> 4) << 3) | (Alphas[q] >> 5));
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(row + x * 2), v);
        });
        // Alpha 128 → 3 bits: 4 → 4 * 255 / 7 = 146 (rounded).
        AssertQuadrants(File(108, 16, 3, false, [], [0xE000, 0x1F80, 0x0078, 0x0007], pixels),
            q => (Colors[q].R, Colors[q].G, Colors[q].B, (byte)((Alphas[q] >> 5) * 255 / 7.0 + 0.5)));
    }

    [Fact]
    public void Rle8_with_runs_literals_and_deltas()
    {
        using var rle = new MemoryStream();
        for (var fileRow = 0; fileRow < H; fileRow++)
        {
            var y = H - 1 - fileRow;
            if (fileRow == 0)
            {
                // Absolute mode for the whole row (14 literal bytes, an even count: no padding).
                rle.Write([0, W]);
                for (var x = 0; x < W; x++)
                    rle.WriteByte((byte)Quadrant(x, y));
            }
            else if (fileRow == 1)
            {
                // Absolute mode with an odd count (padded), then a run.
                rle.Write([0, 3, (byte)Quadrant(0, y), (byte)Quadrant(1, y), (byte)Quadrant(2, y), 0]);
                rle.Write([(byte)(W / 2 - 3), (byte)Quadrant(3, y), (byte)(W / 2), (byte)Quadrant(W / 2, y)]);
            }
            else
            {
                rle.Write([(byte)(W / 2), (byte)Quadrant(0, y), (byte)(W / 2), (byte)Quadrant(W / 2, y)]);
            }
            rle.Write(fileRow == H - 1 ? [0, 1] : [0, 0]); // end of bitmap / end of line
        }
        AssertQuadrants(File(40, 8, 1, false, Palette(4, 4), [], rle.ToArray(), colorsUsed: 4), Opaque);
    }

    [Fact]
    public void Rle8_delta_skips_pixels_that_keep_the_first_palette_color()
    {
        // Only the bottom-right quadrant is drawn, reached with a delta; everything else stays palette entry 0 (red).
        using var rle = new MemoryStream();
        rle.Write([0, 2, W / 2, 0]); // delta: right by half a row, on the first file row (the bottom image row)
        for (var fileRow = 0; fileRow < H / 2; fileRow++)
        {
            if (fileRow > 0)
                rle.Write([0, 2, W / 2, 0]);
            rle.Write([W / 2, 3, 0, 0]);
        }
        rle.Write([0, 1]);
        AssertQuadrants(File(40, 8, 1, false, Palette(4, 4), [], rle.ToArray(), colorsUsed: 4), q => Opaque(q == 3 ? 3 : 0));
    }

    [Fact]
    public void Rle4_with_runs_and_literals()
    {
        using var rle = new MemoryStream();
        for (var fileRow = 0; fileRow < H; fileRow++)
        {
            var y = H - 1 - fileRow;
            int left = Quadrant(0, y), right = Quadrant(W / 2, y);
            if (fileRow % 2 == 0)
            {
                rle.Write([W / 2, (byte)(left * 0x11), W / 2, (byte)(right * 0x11)]);
            }
            else
            {
                // Absolute mode: 5 pixels in 3 bytes (padded to 4), then alternating-nibble runs.
                rle.Write([0, 5, (byte)(left * 0x11), (byte)(left * 0x11), (byte)(left << 4), 0]);
                rle.Write([3, (byte)((left << 4) | left), (byte)(W / 2), (byte)(right * 0x11)]);
                // 5 + 3 = 8 pixels of the left color would be one too many for W / 2 = 7: the 8th pixel is overwritten below.
            }
            rle.Write(fileRow == H - 1 ? [0, 1] : [0, 0]);
        }
        // Odd file rows put 8 "left" pixels and then 7 "right" ones: the row is 15 wide, one more than W, and is clipped.
        var (rgba, _, _) = ImageCodecs.DecodeToRgba(File(40, 4, 2, false, Palette(16, 4), [], rle.ToArray()));
        for (var y = 0; y < H; y++)
        {
            var even = (H - 1 - y) % 2 == 0;
            for (var x = 0; x < W; x++)
            {
                var q = even ? Quadrant(x, y) : (x < 8 ? Quadrant(0, y) : Quadrant(W / 2, y));
                var i = (y * W + x) * 4;
                Assert.True((Colors[q].R, Colors[q].G, Colors[q].B) == (rgba[i], rgba[i + 1], rgba[i + 2]), $"pixel ({x}, {y})");
            }
        }
    }

    [Fact]
    public void Image_reads_size_and_resolution_from_the_header()
    {
        var pixels = Rows(24, false, (d, row, x, y) => d[row + x * 3] = 1);
        var image = Image.FromBytes(File(40, 24, 0, false, [], [], pixels));
        Assert.Equal(ImageFormat.Bmp, image.Format);
        Assert.Equal((W, H), (image.Width, image.Height));
        Assert.Equal(300, image.DpiX, 0.1);
        Assert.Equal(150, image.DpiY, 0.1);
    }

    [Fact]
    public void Invalid_bitmaps_are_rejected()
    {
        var pixels = Rows(24, false, (d, row, x, y) => d[row + x * 3] = 1);
        var good = File(40, 24, 0, false, [], [], pixels);

        Assert.Throws<ImageFormatException>(() => ImageCodecs.DecodeToRgba(good.AsSpan(0, good.Length - 40))); // truncated pixels
        var badDepth = (byte[])good.Clone();
        badDepth[28] = 7;
        Assert.Throws<ImageFormatException>(() => ImageCodecs.DecodeToRgba(badDepth));
        var badCompression = (byte[])good.Clone();
        badCompression[30] = 1; // RLE8 needs 8 bits per pixel
        Assert.Throws<ImageFormatException>(() => ImageCodecs.DecodeToRgba(badCompression));
        var huge = (byte[])good.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(huge.AsSpan(18), 1 << 20);
        BinaryPrimitives.WriteInt32LittleEndian(huge.AsSpan(22), 1 << 20);
        Assert.Throws<ImageFormatException>(() => ImageCodecs.DecodeToRgba(huge));
    }
}
