using System.Buffers.Binary;
using System.Numerics;

namespace BlitzPdf.Images.Codecs;

/// <summary>
/// Decoder for Windows and OS/2 bitmaps: BITMAPCOREHEADER, BITMAPINFOHEADER and its V2–V5 extensions; 1, 4, 8, 16, 24
/// and 32 bits per pixel; palettes; uncompressed (BI_RGB), bit masks (BI_BITFIELDS, BI_ALPHABITFIELDS) and run-length
/// encoded (BI_RLE8, BI_RLE4) data; bottom-up and top-down rows.
/// </summary>
internal static class BmpDecoder
{
    private const int Rgb = 0, Rle8 = 1, Rle4 = 2, BitFields = 3, AlphaBitFields = 6;

    public static bool IsBmp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 26 || data[0] != (byte)'B' || data[1] != (byte)'M')
            return false;
        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
        return headerSize is 12 or 40 or 52 or 56 or 64 or 108 or 124;
    }

    private static ImageFormatException Error(string message) => new("BMP: " + message);

    private struct Header
    {
        public int Width, Height, BitCount, Compression, HeaderSize, PaletteEntrySize, PaletteOffset, PaletteCount, DataOffset;
        public bool TopDown;
        public uint RedMask, GreenMask, BlueMask, AlphaMask;
        public double DpiX, DpiY;
    }

    private static Header ReadHeader(ReadOnlySpan<byte> data)
    {
        if (!IsBmp(data))
            throw Error("not a BMP file.");
        var h = new Header
        {
            DataOffset = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[10..]), int.MaxValue),
            HeaderSize = BinaryPrimitives.ReadInt32LittleEndian(data[14..]),
        };
        if (data.Length < 14 + h.HeaderSize)
            throw Error("truncated header.");
        var dib = data.Slice(14, h.HeaderSize);

        if (h.HeaderSize == 12)
        {
            h.Width = BinaryPrimitives.ReadUInt16LittleEndian(dib[4..]);
            h.Height = BinaryPrimitives.ReadUInt16LittleEndian(dib[6..]);
            h.BitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib[10..]);
            h.PaletteEntrySize = 3;
        }
        else
        {
            h.Width = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
            var height = BinaryPrimitives.ReadInt32LittleEndian(dib[8..]);
            h.TopDown = height < 0;
            h.Height = height == int.MinValue ? 0 : Math.Abs(height);
            h.BitCount = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
            h.Compression = BinaryPrimitives.ReadInt32LittleEndian(dib[16..]);
            h.DpiX = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(dib[24..])) * 0.0254;
            h.DpiY = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(dib[28..])) * 0.0254;
            h.PaletteCount = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(dib[32..]), 256);
            h.PaletteEntrySize = 4;
        }

        if (h.Width <= 0 || h.Height <= 0 || (long)h.Width * h.Height > 1L << 28)
            throw Error($"unsupported dimensions {h.Width} × {h.Height}.");
        if (h.BitCount is not (1 or 4 or 8 or 16 or 24 or 32))
            throw Error($"{h.BitCount} bits per pixel are not supported.");
        var compressionOk = h.Compression switch
        {
            Rgb => true,
            Rle8 => h.BitCount == 8,
            Rle4 => h.BitCount == 4,
            BitFields or AlphaBitFields => h.BitCount is 16 or 32,
            _ => false,
        };
        if (!compressionOk)
            throw Error($"compression {h.Compression} with {h.BitCount} bits per pixel is not supported.");

        h.PaletteOffset = 14 + h.HeaderSize;
        if (h.BitCount >= 16)
        {
            if (h.Compression is BitFields or AlphaBitFields)
            {
                // The masks are part of the V2+ headers; after a 40-byte header they follow as three (four) extra values.
                var masks = data[(14 + 40)..];
                var maskCount = h.HeaderSize >= 56 || h.Compression == AlphaBitFields ? 4 : 3;
                if (masks.Length < maskCount * 4)
                    throw Error("truncated bit masks.");
                h.RedMask = BinaryPrimitives.ReadUInt32LittleEndian(masks);
                h.GreenMask = BinaryPrimitives.ReadUInt32LittleEndian(masks[4..]);
                h.BlueMask = BinaryPrimitives.ReadUInt32LittleEndian(masks[8..]);
                if (maskCount == 4)
                    h.AlphaMask = BinaryPrimitives.ReadUInt32LittleEndian(masks[12..]);
                if (h.HeaderSize == 40)
                    h.PaletteOffset += maskCount * 4;
            }
            else if (h.BitCount == 16)
            {
                (h.RedMask, h.GreenMask, h.BlueMask) = (0x7C00, 0x03E0, 0x001F);
            }
            else if (h.BitCount == 32)
            {
                (h.RedMask, h.GreenMask, h.BlueMask) = (0x00FF0000, 0x0000FF00, 0x000000FF);
                // The alpha channel of an uncompressed 32-bit bitmap counts only when a V3+ header declares it.
                if (h.HeaderSize >= 56 && BinaryPrimitives.ReadUInt32LittleEndian(data[(14 + 52)..]) == 0xFF000000u)
                    h.AlphaMask = 0xFF000000u;
            }
            h.PaletteCount = 0;
        }
        else
        {
            if (h.PaletteCount == 0)
                h.PaletteCount = 1 << h.BitCount;
            h.PaletteCount = Math.Min(h.PaletteCount, 1 << h.BitCount);
        }

        // A data offset inside the headers is wrong: the data then follows the palette.
        var minimum = h.PaletteOffset + h.PaletteCount * h.PaletteEntrySize;
        if (h.DataOffset < h.PaletteOffset)
            h.DataOffset = minimum;
        else if (h.DataOffset < minimum)
            h.PaletteCount = (h.DataOffset - h.PaletteOffset) / h.PaletteEntrySize; // short palette
        if (h.DataOffset > data.Length)
            throw Error("the pixel data lies outside the file.");
        return h;
    }

    /// <summary>Dimensions and resolution from the header, without decoding.</summary>
    public static (int Width, int Height, double DpiX, double DpiY) ReadInfo(ReadOnlySpan<byte> data)
    {
        var h = ReadHeader(data);
        return (h.Width, h.Height, h.DpiX, h.DpiY);
    }

    /// <summary>Decodes to RGBA with straight alpha (255 when the bitmap has no alpha channel).</summary>
    public static byte[] Decode(ReadOnlySpan<byte> data, out int width, out int height)
    {
        var h = ReadHeader(data);
        width = h.Width;
        height = h.Height;
        ResourceLimits.CheckImage("BMP", width, height);
        var rgba = new byte[checked(width * height * 4)];
        var pixels = data[h.DataOffset..];

        if (h.BitCount <= 8)
        {
            // Palette as RGBA values in memory order.
            Span<uint> palette = stackalloc uint[256];
            palette.Fill(BitConverter.IsLittleEndian ? 0xFF000000u : 0x000000FFu);
            var source = data.Slice(h.PaletteOffset, Math.Min(h.PaletteCount * h.PaletteEntrySize, data.Length - h.PaletteOffset));
            Span<byte> entry = stackalloc byte[4];
            for (var i = 0; i < h.PaletteCount && (i + 1) * h.PaletteEntrySize <= source.Length; i++)
            {
                var e = source.Slice(i * h.PaletteEntrySize, 3);
                entry[0] = e[2];
                entry[1] = e[1];
                entry[2] = e[0];
                entry[3] = 255;
                palette[i] = System.Runtime.InteropServices.MemoryMarshal.Read<uint>(entry);
            }
            var output = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(rgba.AsSpan());

            if (h.Compression is Rle8 or Rle4)
            {
                output.Fill(palette[0]);
                DecodeRle(pixels, output, palette, in h);
            }
            else
            {
                var stride = ((width * h.BitCount + 31) >> 5) << 2;
                var rowBytes = (width * h.BitCount + 7) >> 3;
                for (var y = 0; y < height; y++)
                {
                    var offset = (long)y * stride;
                    if (offset + rowBytes > pixels.Length)
                        throw Error("truncated pixel data.");
                    var row = pixels.Slice((int)offset, rowBytes);
                    var dst = output.Slice((h.TopDown ? y : height - 1 - y) * width, width);
                    switch (h.BitCount)
                    {
                        case 8:
                            for (var x = 0; x < width; x++)
                                dst[x] = palette[row[x]];
                            break;
                        case 4:
                            for (var x = 0; x < width; x++)
                                dst[x] = palette[(row[x >> 1] >> ((x & 1) == 0 ? 4 : 0)) & 0xF];
                            break;
                        default:
                            for (var x = 0; x < width; x++)
                                dst[x] = palette[(row[x >> 3] >> (7 - (x & 7))) & 1];
                            break;
                    }
                }
            }
            return rgba;
        }

        DecodeDirect(pixels, rgba, in h);
        return rgba;
    }

    private static void DecodeDirect(ReadOnlySpan<byte> pixels, byte[] rgba, in Header h)
    {
        var width = h.Width;
        var height = h.Height;
        var bytesPerPixel = h.BitCount >> 3;
        var stride = ((width * h.BitCount + 31) >> 5) << 2;
        if ((long)(height - 1) * stride + (long)width * bytesPerPixel > pixels.Length)
            throw Error("truncated pixel data.");

        var simple24 = h.BitCount == 24;
        var simple32 = h.BitCount == 32 && h.RedMask == 0x00FF0000 && h.GreenMask == 0x0000FF00 && h.BlueMask == 0x000000FF &&
                       h.AlphaMask is 0 or 0xFF000000u;
        var hasAlpha = h.AlphaMask != 0;
        var red = new Channel(h.RedMask);
        var green = new Channel(h.GreenMask);
        var blue = new Channel(h.BlueMask);
        var alpha = new Channel(h.AlphaMask);
        byte alphaOr = 0;

        for (var y = 0; y < height; y++)
        {
            var row = pixels.Slice(y * stride, width * bytesPerPixel);
            var dst = rgba.AsSpan((h.TopDown ? y : height - 1 - y) * width * 4, width * 4);
            if (simple24)
            {
                for (int x = 0, s = 0, d = 0; x < width; x++, s += 3, d += 4)
                {
                    dst[d] = row[s + 2];
                    dst[d + 1] = row[s + 1];
                    dst[d + 2] = row[s];
                    dst[d + 3] = 255;
                }
            }
            else if (simple32)
            {
                for (int x = 0, s = 0; x < width; x++, s += 4)
                {
                    dst[s] = row[s + 2];
                    dst[s + 1] = row[s + 1];
                    dst[s + 2] = row[s];
                    var a = hasAlpha ? row[s + 3] : (byte)255;
                    dst[s + 3] = a;
                    alphaOr |= a;
                }
            }
            else
            {
                for (int x = 0, d = 0; x < width; x++, d += 4)
                {
                    var value = bytesPerPixel == 2
                        ? BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..])
                        : BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]);
                    dst[d] = red.Extract(value);
                    dst[d + 1] = green.Extract(value);
                    dst[d + 2] = blue.Extract(value);
                    var a = hasAlpha ? alpha.Extract(value) : (byte)255;
                    dst[d + 3] = a;
                    alphaOr |= a;
                }
            }
        }

        // An alpha channel that is zero everywhere is an unused channel, not an invisible image.
        if (hasAlpha && alphaOr == 0)
        {
            for (var i = 3; i < rgba.Length; i += 4)
                rgba[i] = 255;
        }
    }

    /// <summary>One color channel of a bit-mask format: shift and scale to 8 bits.</summary>
    private readonly struct Channel
    {
        private readonly uint _mask;
        private readonly int _shift;
        private readonly uint _max;

        public Channel(uint mask)
        {
            _mask = mask;
            if (mask == 0)
                return;
            _shift = BitOperations.TrailingZeroCount(mask);
            _max = mask >> _shift;
        }

        public byte Extract(uint value)
        {
            if (_mask == 0)
                return 0;
            var v = (value & _mask) >> _shift;
            return _max == 255 ? (byte)v : (byte)((v * 255 + _max / 2) / _max);
        }
    }

    private static void DecodeRle(ReadOnlySpan<byte> data, Span<uint> output, ReadOnlySpan<uint> palette, in Header h)
    {
        var width = h.Width;
        var height = h.Height;
        var rle4 = h.Compression == Rle4;
        int x = 0, y = 0, pos = 0;

        while (pos + 1 < data.Length && y < height)
        {
            int count = data[pos++];
            int value = data[pos++];
            var rowStart = (h.TopDown ? y : height - 1 - y) * width;
            if (count > 0)
            {
                // Encoded run.
                if (rle4)
                {
                    var c0 = palette[value >> 4];
                    var c1 = palette[value & 0xF];
                    for (var i = 0; i < count && x < width; i++, x++)
                        output[rowStart + x] = (i & 1) == 0 ? c0 : c1;
                }
                else
                {
                    var n = Math.Min(count, width - x);
                    if (n > 0)
                        output.Slice(rowStart + x, n).Fill(palette[value]);
                    x += count;
                }
                continue;
            }

            switch (value)
            {
                case 0: // end of line
                    x = 0;
                    y++;
                    break;
                case 1: // end of bitmap
                    return;
                case 2: // delta
                    if (pos + 1 >= data.Length)
                        return;
                    x += data[pos++];
                    y += data[pos++];
                    break;
                default: // absolute run of `value` pixels, padded to a 16-bit boundary
                {
                    var bytes = rle4 ? (value + 1) >> 1 : value;
                    if (pos + bytes > data.Length)
                        throw Error("truncated run-length data.");
                    var run = data.Slice(pos, bytes);
                    for (var i = 0; i < value && x < width; i++, x++)
                    {
                        var index = rle4 ? (run[i >> 1] >> ((i & 1) == 0 ? 4 : 0)) & 0xF : run[i];
                        output[rowStart + x] = palette[index];
                    }
                    pos += bytes + (bytes & 1);
                    break;
                }
            }
        }
    }
}
