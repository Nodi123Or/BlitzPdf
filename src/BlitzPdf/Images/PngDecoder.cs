using System.Buffers.Binary;
using System.IO.Compression;

namespace BlitzPdf.Images;

/// <summary>
/// PNG → PDF image. The most common case (no alpha, no interlacing: grayscale, RGB, palette) goes
/// <b>without decoding</b>: the IDAT data is already zlib, and PDF reads it with <c>/Predictor 15</c>
/// (the same PNG filters). Images with alpha, a palette with transparency or Adam7 interlacing are
/// decoded; color and alpha (<c>/SMask</c>) are compressed separately.
/// </summary>
internal static class PngDecoder
{
    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool IsPng(ReadOnlySpan<byte> data) => data.StartsWith(Signature);

    private sealed class Header
    {
        public int Width, Height, BitDepth, ColorType, Interlace;
        public byte[]? Palette;
        public byte[]? Transparency;
        public double DpiX, DpiY;
        public byte[]? ColorProfile;

        public int Channels => ColorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        public bool HasAlphaChannel => ColorType is 4 or 6;
        public int ColorChannels => ColorType is 2 or 6 ? 3 : 1;
    }

    public static PdfImageData Read(byte[] data, CompressionLevel compression)
    {
        if (!IsPng(data))
            throw new ImageFormatException("Not a PNG.");

        var h = new Header();
        using var idat = new MemoryStream();
        var pos = 8;
        var sawHeader = false;
        var sawEnd = false;
        while (pos + 12 <= data.Length && !sawEnd)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(pos));
            if (length < 0 || pos + 12L + length > data.Length)
                throw new ImageFormatException("PNG: chunk extends beyond the file.");
            var type = data.AsSpan(pos + 4, 4);
            var body = data.AsSpan(pos + 8, length);
            var crc = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 8 + length));
            if (Crc32.Compute(data.AsSpan(pos + 4, 4 + length)) != crc)
                throw new ImageFormatException($"PNG: invalid CRC in chunk {System.Text.Encoding.ASCII.GetString(type)}.");

            if (type.SequenceEqual("IHDR"u8))
            {
                if (length < 13)
                    throw new ImageFormatException("PNG: invalid IHDR.");
                h.Width = BinaryPrimitives.ReadInt32BigEndian(body);
                h.Height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                h.BitDepth = body[8];
                h.ColorType = body[9];
                if (body[10] != 0 || body[11] != 0)
                    throw new ImageFormatException("PNG: unknown compression/filter method.");
                h.Interlace = body[12];
                sawHeader = true;
            }
            else if (type.SequenceEqual("PLTE"u8))
                h.Palette = body.ToArray();
            else if (type.SequenceEqual("tRNS"u8))
                h.Transparency = body.ToArray();
            else if (type.SequenceEqual("IDAT"u8))
                idat.Write(body);
            else if (type.SequenceEqual("pHYs"u8) && length >= 9 && body[8] == 1)
            {
                h.DpiX = BinaryPrimitives.ReadUInt32BigEndian(body) * 0.0254;
                h.DpiY = BinaryPrimitives.ReadUInt32BigEndian(body[4..]) * 0.0254;
            }
            else if (type.SequenceEqual("iCCP"u8))
                h.ColorProfile = ReadProfile(body);
            else if (type.SequenceEqual("IEND"u8))
                sawEnd = true;
            else if ((type[0] & 0x20) == 0)
                throw new ImageFormatException($"PNG: critical chunk {System.Text.Encoding.ASCII.GetString(type)} is not supported.");

            pos += 12 + length;
        }

        Validate(h, sawHeader, idat.Length);
        h.ColorProfile = IccProfile.Check(h.ColorProfile, h.ColorType is 0 or 4 ? 1 : 3);
        var compressed = idat.ToArray();

        // Fast path: the data goes through directly (FlateDecode + PNG predictor).
        var paletteAlpha = h.ColorType == 3 && h.Transparency is not null;
        if (h.Interlace == 0 && !h.HasAlphaChannel && !paletteAlpha)
        {
            var entries = new PdfDictionaryBuilder().Raw("/Filter/FlateDecode/ColorSpace");
            WriteColorSpace(entries, h);
            entries.Raw("/BitsPerComponent ").Int(h.BitDepth)
                .Raw("/DecodeParms<</Predictor 15/Colors ").Int(h.Channels)
                .Raw("/BitsPerComponent ").Int(h.BitDepth)
                .Raw("/Columns ").Int(h.Width).Raw(">>");
            if (h.Transparency is { } key && h.ColorType is 0 or 2)
            {
                // Transparent color (color key) → /Mask [min max ...] in sample bits.
                entries.Raw("/Mask[");
                for (var c = 0; c < h.ColorChannels && 2 * c + 1 < key.Length; c++)
                {
                    var v = BinaryPrimitives.ReadUInt16BigEndian(key.AsSpan(2 * c)) & ((1 << h.BitDepth) - 1);
                    entries.Int(v).Raw(" ").Int(v).Raw(" ");
                }
                entries.Raw("]");
            }
            return new PdfImageData
            {
                Format = ImageFormat.Png,
                Width = h.Width,
                Height = h.Height,
                DpiX = h.DpiX,
                DpiY = h.DpiY,
                Data = compressed,
                Entries = entries.ToArray(),
                ColorProfile = h.ColorProfile,
            };
        }

        return Decode(h, compressed, compression);
    }

    /// <summary>The iCCP chunk: a name, the compression method and the compressed profile. A damaged one is left out.</summary>
    private static byte[]? ReadProfile(ReadOnlySpan<byte> body)
    {
        var name = body.IndexOf((byte)0);
        if (name < 0 || name + 2 >= body.Length || body[name + 1] != 0)
            return null;
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(body[(name + 2)..].ToArray()), CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[16 * 1024];
            for (int read; (read = zlib.Read(buffer)) > 0;)
            {
                output.Write(buffer, 0, read);
                if (output.Length > MaxProfileLength)
                    return null;
            }
            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Real profiles have up to about 3 MB (print profiles); a small chunk must not expand without a limit.</summary>
    private const int MaxProfileLength = 16 * 1024 * 1024;

    private static void Validate(Header h, bool sawHeader, long idatLength)
    {
        if (!sawHeader)
            throw new ImageFormatException("PNG: IHDR is missing.");
        if (h.Width <= 0 || h.Height <= 0 || (long)h.Width * h.Height > 1L << 28)
            throw new ImageFormatException($"PNG: unsupported dimensions {h.Width} × {h.Height}.");
        var ok = h.ColorType switch
        {
            0 => h.BitDepth is 1 or 2 or 4 or 8 or 16,
            2 or 4 or 6 => h.BitDepth is 8 or 16,
            3 => h.BitDepth is 1 or 2 or 4 or 8,
            _ => false,
        };
        if (!ok)
            throw new ImageFormatException($"PNG: color type {h.ColorType} with {h.BitDepth} bits is not valid.");
        if (h.Interlace > 1)
            throw new ImageFormatException("PNG: unknown interlace method.");
        if (h.ColorType == 3 && (h.Palette is null || h.Palette.Length % 3 != 0 || h.Palette.Length == 0))
            throw new ImageFormatException("PNG: indexed image without a valid palette.");
        if (idatLength == 0)
            throw new ImageFormatException("PNG: no IDAT data.");
    }

    private static void WriteColorSpace(PdfDictionaryBuilder entries, Header h)
    {
        if (h.ColorType == 3)
        {
            var palette = h.Palette!;
            entries.Raw("[/Indexed/DeviceRGB ").Int(palette.Length / 3 - 1).Raw("<");
            entries.Hex(palette);
            entries.Raw(">]");
        }
        else
        {
            entries.Raw(h.ColorChannels == 3 ? "/DeviceRGB" : "/DeviceGray");
        }
    }

    /// <summary>Full decoding into 8-bit color samples (or indices) + an alpha channel.</summary>
    private static PdfImageData Decode(Header h, byte[] compressed, CompressionLevel compression)
    {
        var colorChannels = h.ColorChannels;
        ResourceLimits.CheckImage("PNG", h.Width, h.Height);
        var bitsPerPixel = h.Channels * h.BitDepth;
        var bpp = Math.Max(1, bitsPerPixel / 8);

        byte[]? paletteAlpha = h.ColorType == 3 ? h.Transparency : null;
        int keyR = -1, keyG = -1, keyB = -1;
        if (h.Transparency is { } t && h.ColorType == 0 && t.Length >= 2)
            keyR = BinaryPrimitives.ReadUInt16BigEndian(t);
        else if (h.Transparency is { } t2 && h.ColorType == 2 && t2.Length >= 6)
        {
            keyR = BinaryPrimitives.ReadUInt16BigEndian(t2);
            keyG = BinaryPrimitives.ReadUInt16BigEndian(t2.AsSpan(2));
            keyB = BinaryPrimitives.ReadUInt16BigEndian(t2.AsSpan(4));
        }

        // Adam7: (x0, y0, dx, dy); without interlacing a single "pass" over the whole image.
        ReadOnlySpan<(int X0, int Y0, int Dx, int Dy)> passes = h.Interlace == 1
            ? [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)]
            : [(0, 0, 1, 1)];

        // The size of the inflated data is known in advance: it is inflated directly into an exact-size array.
        long rawSize = 0;
        foreach (var (x0, y0, dx, dy) in passes)
        {
            var pw = (h.Width - x0 + dx - 1) / dx;
            var ph = (h.Height - y0 + dy - 1) / dy;
            if (pw > 0 && ph > 0)
                rawSize += ph * (1 + ((long)pw * bitsPerPixel + 7) / 8);
        }
        ResourceLimits.CheckPngData(rawSize, compressed.Length);
        var color = new byte[(long)h.Width * h.Height * colorChannels];
        var alpha = new byte[(long)h.Width * h.Height];
        var raw = Inflate(compressed, rawSize);

        var offset = 0;
        byte[] previous = [];
        foreach (var (x0, y0, dx, dy) in passes)
        {
            var passWidth = (h.Width - x0 + dx - 1) / dx;
            var passHeight = (h.Height - y0 + dy - 1) / dy;
            if (passWidth <= 0 || passHeight <= 0)
                continue;

            var rowBytes = (int)(((long)passWidth * bitsPerPixel + 7) / 8);
            if (previous.Length < rowBytes)
                previous = new byte[rowBytes];
            Array.Clear(previous, 0, rowBytes);
            var current = new byte[rowBytes];

            for (var py = 0; py < passHeight; py++)
            {
                if (offset + 1 + rowBytes > raw.Length)
                    throw new ImageFormatException("PNG: too little data in IDAT.");
                var filter = raw[offset];
                raw.AsSpan(offset + 1, rowBytes).CopyTo(current);
                offset += 1 + rowBytes;
                Unfilter(filter, current.AsSpan(0, rowBytes), previous.AsSpan(0, rowBytes), bpp);

                var y = y0 + py * dy;
                for (var px = 0; px < passWidth; px++)
                {
                    var x = x0 + px * dx;
                    var pixel = (long)y * h.Width + x;
                    var a = 255;
                    switch (h.ColorType)
                    {
                        case 0:
                        {
                            var v = Sample(current, px, 0, 1, h.BitDepth);
                            color[pixel] = To8(v, h.BitDepth);
                            if (v == keyR) a = 0;
                            break;
                        }
                        case 3:
                        {
                            var index = Sample(current, px, 0, 1, h.BitDepth);
                            color[pixel] = (byte)index;
                            if (paletteAlpha is not null && index < paletteAlpha.Length)
                                a = paletteAlpha[index];
                            break;
                        }
                        case 4:
                            color[pixel] = To8(Sample(current, px, 0, 2, h.BitDepth), h.BitDepth);
                            a = To8(Sample(current, px, 1, 2, h.BitDepth), h.BitDepth);
                            break;
                        case 2:
                        case 6:
                        {
                            var channels = h.Channels;
                            var r = Sample(current, px, 0, channels, h.BitDepth);
                            var g = Sample(current, px, 1, channels, h.BitDepth);
                            var b = Sample(current, px, 2, channels, h.BitDepth);
                            color[pixel * 3] = To8(r, h.BitDepth);
                            color[pixel * 3 + 1] = To8(g, h.BitDepth);
                            color[pixel * 3 + 2] = To8(b, h.BitDepth);
                            if (h.ColorType == 6)
                                a = To8(Sample(current, px, 3, channels, h.BitDepth), h.BitDepth);
                            else if (r == keyR && g == keyG && b == keyB)
                                a = 0;
                            break;
                        }
                    }
                    alpha[pixel] = (byte)a;
                }

                (previous, current) = (current, previous.Length >= rowBytes ? previous : new byte[rowBytes]);
            }
        }

        var entries = new PdfDictionaryBuilder().Raw("/Filter/FlateDecode/ColorSpace");
        if (h.ColorType == 3)
            WriteColorSpace(entries, h);
        else
            entries.Raw(colorChannels == 3 ? "/DeviceRGB" : "/DeviceGray");
        entries.Raw("/BitsPerComponent 8");

        var opaque = !alpha.AsSpan().ContainsAnyExcept((byte)255);
        return new PdfImageData
        {
            Format = ImageFormat.Png,
            Width = h.Width,
            Height = h.Height,
            DpiX = h.DpiX,
            DpiY = h.DpiY,
            Data = Deflate(color, compression),
            Entries = entries.ToArray(),
            ColorProfile = h.ColorProfile,
            Alpha = opaque ? null : Deflate(alpha, compression),
        };
    }

    /// <summary>Sample <paramref name="channel"/> of pixel <paramref name="x"/> (16 bits = full value).</summary>
    private static int Sample(byte[] row, int x, int channel, int channels, int bitDepth)
    {
        switch (bitDepth)
        {
            case 8:
                return row[x * channels + channel];
            case 16:
                var i = (x * channels + channel) * 2;
                return (row[i] << 8) | row[i + 1];
            default:
                var bit = (x * channels + channel) * bitDepth;
                return (row[bit >> 3] >> (8 - bitDepth - (bit & 7))) & ((1 << bitDepth) - 1);
        }
    }

    private static byte To8(int value, int bitDepth) => bitDepth switch
    {
        8 => (byte)value,
        16 => (byte)(value >> 8),
        _ => (byte)(value * 255 / ((1 << bitDepth) - 1)),
    };

    private static void Unfilter(byte filter, Span<byte> row, ReadOnlySpan<byte> prior, int bpp)
    {
        switch (filter)
        {
            case 0:
                break;
            case 1: // Sub
                for (var i = bpp; i < row.Length; i++)
                    row[i] += row[i - bpp];
                break;
            case 2: // Up
                for (var i = 0; i < row.Length; i++)
                    row[i] += prior[i];
                break;
            case 3: // Average
                for (var i = 0; i < row.Length; i++)
                    row[i] += (byte)(((i >= bpp ? row[i - bpp] : 0) + prior[i]) >> 1);
                break;
            case 4: // Paeth
                for (var i = 0; i < row.Length; i++)
                {
                    int a = i >= bpp ? row[i - bpp] : 0, b = prior[i], c = i >= bpp ? prior[i - bpp] : 0;
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    row[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                }
                break;
            default:
                throw new ImageFormatException($"PNG: unknown filter {filter}.");
        }
    }

    private static byte[] Inflate(byte[] compressed, long size)
    {
        if (size > Array.MaxLength)
            throw new ImageFormatException("PNG: the image is too large.");
        try
        {
            using var input = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
            var output = new byte[size];
            var read = input.ReadAtLeast(output, output.Length, throwOnEndOfStream: false);
            if (read < output.Length)
                throw new ImageFormatException("PNG: too little data in IDAT.");
            return output;
        }
        catch (Exception e) when (e is InvalidDataException or IOException) // the source is a MemoryStream: IOException is a zlib error
        {
            throw new ImageFormatException("PNG: corrupted IDAT data.", e);
        }
    }

    private static byte[] Deflate(byte[] data, CompressionLevel level)
    {
        var output = new Pdf.ByteBuffer(data.Length / 4 + 64);
        try
        {
            using (var z = new ZLibStream(new Pdf.ByteBufferStream(output), level == CompressionLevel.NoCompression ? CompressionLevel.Fastest : level))
                z.Write(data);
            return output.WrittenSpan.ToArray();
        }
        finally
        {
            output.Dispose();
        }
    }
}

/// <summary>CRC-32 (ISO 3309) for verifying PNG chunks.</summary>
internal static class Crc32
{
    private static readonly uint[] Table = CreateTable();

    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
