using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

namespace BlitzPdf.Images.Codecs;

/// <summary>
/// PNG encoder for 8-bit images: grayscale, grayscale + alpha, RGB or RGBA is chosen from the pixels, every row gets
/// the filter with the smallest sum of absolute differences, and the data is compressed with zlib (fastest level by
/// default: speed comes first, and filtered image rows compress well at any level).
/// </summary>
internal static class PngEncoder
{
    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    public static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height, CompressionLevel level = CompressionLevel.Fastest)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        var count = checked(width * height);
        if (rgba.Length < (long)count * 4)
            throw new ArgumentException("The pixel buffer is smaller than width × height × 4 bytes.", nameof(rgba));
        rgba = rgba[..(count * 4)];

        ImageOps.Analyze(rgba, out var opaque, out var gray);
        var channels = (gray ? 1 : 3) + (opaque ? 0 : 1);
        var colorType = gray ? (opaque ? 0 : 4) : (opaque ? 2 : 6);
        var rowBytes = width * channels;

        using var output = new Pdf.ByteBuffer(count * channels / 3 + 256);
        output.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = (byte)colorType;
        header[10] = header[11] = header[12] = 0;
        WriteChunk(output, "IHDR"u8, header);

        using var compressed = new Pdf.ByteBuffer(count * channels / 3 + 256);
        var pool = ArrayPool<byte>.Shared;
        var current = pool.Rent(rowBytes);
        var previous = pool.Rent(rowBytes);
        var candidate = pool.Rent(rowBytes + 1);
        var best = pool.Rent(rowBytes + 1);
        try
        {
            previous.AsSpan(0, rowBytes).Clear();
            using (var zlib = new ZLibStream(new Pdf.ByteBufferStream(compressed), level, leaveOpen: true))
            {
                for (var y = 0; y < height; y++)
                {
                    var source = rgba.Slice(y * width * 4, width * 4);
                    var row = current.AsSpan(0, rowBytes);
                    ImageOps.Pack(source, row, channels);
                    ChooseFilter(row, previous.AsSpan(0, rowBytes), channels, ref candidate, ref best);
                    zlib.Write(best, 0, rowBytes + 1);
                    (current, previous) = (previous, current);
                }
            }
        }
        finally
        {
            pool.Return(current);
            pool.Return(previous);
            pool.Return(candidate);
            pool.Return(best);
        }
        WriteChunk(output, "IDAT"u8, compressed.WrittenSpan);
        WriteChunk(output, "IEND"u8, default);
        return output.ToArray();
    }

    private static void WriteChunk(Pdf.ByteBuffer output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        output.Write(word);
        var start = output.Length;
        output.Write(type);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(word, Crc32.Compute(output.WrittenSpan[start..]));
        output.Write(word);
    }

    /// <summary>
    /// Filters the row with all five PNG filters and leaves the best one (filter byte + data) in <paramref name="best"/>;
    /// the two scratch buffers (row length + 1 bytes each) are swapped instead of copied.
    /// </summary>
    internal static int ChooseFilter(ReadOnlySpan<byte> row, ReadOnlySpan<byte> prior, int bpp, ref byte[] candidate, ref byte[] best)
    {
        var n = row.Length;
        prior = prior[..n];
        var bestSum = long.MaxValue;
        var bestFilter = 0;
        for (var filter = 0; filter < 5; filter++)
        {
            var target = candidate.AsSpan(1, n);
            long sum = 0;
            switch (filter)
            {
                case 0:
                    for (var i = 0; i < n; i++)
                    {
                        var v = row[i];
                        target[i] = v;
                        sum += Math.Abs((int)(sbyte)v);
                    }
                    break;
                case 1:
                    for (var i = 0; i < bpp && i < n; i++)
                    {
                        var v = row[i];
                        target[i] = v;
                        sum += Math.Abs((int)(sbyte)v);
                    }
                    for (var i = bpp; i < n; i++)
                    {
                        var v = (byte)(row[i] - row[i - bpp]);
                        target[i] = v;
                        sum += Math.Abs((int)(sbyte)v);
                    }
                    break;
                case 2:
                    for (var i = 0; i < n; i++)
                    {
                        var v = (byte)(row[i] - prior[i]);
                        target[i] = v;
                        sum += Math.Abs((int)(sbyte)v);
                    }
                    break;
                case 3:
                    for (var i = 0; i < bpp && i < n; i++)
                    {
                        var v = (byte)(row[i] - (prior[i] >> 1));
                        target[i] = v;
                        sum += Math.Abs((int)(sbyte)v);
                    }
                    for (var i = bpp; i < n; i++)
                    {
                        var v = (byte)(row[i] - ((row[i - bpp] + prior[i]) >> 1));
                        target[i] = v;
                        sum += Math.Abs((int)(sbyte)v);
                    }
                    break;
                default:
                    for (var i = 0; i < bpp && i < n; i++)
                    {
                        var v = (byte)(row[i] - prior[i]);
                        target[i] = v;
                        sum += Math.Abs((int)(sbyte)v);
                    }
                    for (var i = bpp; i < n && sum < bestSum; i++)
                    {
                        int a = row[i - bpp], b = prior[i], c = prior[i - bpp];
                        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                        var v = (byte)(row[i] - (pa <= pb && pa <= pc ? a : pb <= pc ? b : c));
                        target[i] = v;
                        sum += Math.Abs((int)(sbyte)v);
                    }
                    break;
            }
            if (sum < bestSum)
            {
                bestSum = sum;
                bestFilter = filter;
                candidate[0] = (byte)filter;
                (candidate, best) = (best, candidate);
                if (sum == 0)
                    break; // nothing can be better (blank rows are common in rendered pages)
            }
        }
        return bestFilter;
    }
}

/// <summary>
/// PNG decoder to RGBA: all color types and bit depths (16-bit samples are reduced to 8), palettes, transparency
/// (tRNS) and Adam7 interlacing.
/// </summary>
internal static class PngRgbaDecoder
{
    public static byte[] Decode(ReadOnlySpan<byte> data, out int width, out int height)
    {
        if (!PngDecoder.IsPng(data))
            throw new ImageFormatException("Not a PNG.");

        int bitDepth = 0, colorType = 0, interlace = 0;
        width = height = 0;
        ReadOnlySpan<byte> palette = default, transparency = default;
        var sawHeader = false;
        var sawEnd = false;
        using var idat = new MemoryStream(data.Length);
        var pos = 8;
        while (pos + 12 <= data.Length && !sawEnd)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(data[pos..]);
            if (length < 0 || pos + 12L + length > data.Length)
                throw new ImageFormatException("PNG: chunk extends beyond the file.");
            var type = data.Slice(pos + 4, 4);
            var body = data.Slice(pos + 8, length);
            if (Crc32.Compute(data.Slice(pos + 4, 4 + length)) != BinaryPrimitives.ReadUInt32BigEndian(data[(pos + 8 + length)..]))
                throw new ImageFormatException($"PNG: invalid CRC in chunk {System.Text.Encoding.ASCII.GetString(type)}.");

            if (type.SequenceEqual("IHDR"u8))
            {
                if (length < 13)
                    throw new ImageFormatException("PNG: invalid IHDR.");
                width = BinaryPrimitives.ReadInt32BigEndian(body);
                height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                bitDepth = body[8];
                colorType = body[9];
                if (body[10] != 0 || body[11] != 0)
                    throw new ImageFormatException("PNG: unknown compression/filter method.");
                interlace = body[12];
                sawHeader = true;
            }
            else if (type.SequenceEqual("PLTE"u8))
                palette = body;
            else if (type.SequenceEqual("tRNS"u8))
                transparency = body;
            else if (type.SequenceEqual("IDAT"u8))
                idat.Write(body);
            else if (type.SequenceEqual("IEND"u8))
                sawEnd = true;
            else if ((type[0] & 0x20) == 0)
                throw new ImageFormatException($"PNG: critical chunk {System.Text.Encoding.ASCII.GetString(type)} is not supported.");
            pos += 12 + length;
        }

        if (!sawHeader)
            throw new ImageFormatException("PNG: IHDR is missing.");
        if (width <= 0 || height <= 0 || (long)width * height > 1L << 28)
            throw new ImageFormatException($"PNG: unsupported dimensions {width} × {height}.");
        var valid = colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            2 or 4 or 6 => bitDepth is 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            _ => false,
        };
        if (!valid)
            throw new ImageFormatException($"PNG: color type {colorType} with {bitDepth} bits is not valid.");
        if (interlace > 1)
            throw new ImageFormatException("PNG: unknown interlace method.");
        if (colorType == 3 && (palette.IsEmpty || palette.Length % 3 != 0))
            throw new ImageFormatException("PNG: indexed image without a valid palette.");
        if (idat.Length == 0)
            throw new ImageFormatException("PNG: no IDAT data.");

        var channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };
        var bitsPerPixel = channels * bitDepth;
        var bpp = Math.Max(1, bitsPerPixel / 8);

        ReadOnlySpan<(int X0, int Y0, int Dx, int Dy)> passes = interlace == 1
            ? [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)]
            : [(0, 0, 1, 1)];
        long rawSize = 0;
        foreach (var (x0, y0, dx, dy) in passes)
        {
            var pw = (width - x0 + dx - 1) / dx;
            var ph = (height - y0 + dy - 1) / dy;
            if (pw > 0 && ph > 0)
                rawSize += ph * (1 + ((long)pw * bitsPerPixel + 7) / 8);
        }
        ResourceLimits.CheckImage("PNG", width, height);
        ResourceLimits.CheckPngData(rawSize, idat.Length);
        if (rawSize > Array.MaxLength)
            throw new ImageFormatException("PNG: the image is too large.");

        var raw = ArrayPool<byte>.Shared.Rent((int)rawSize);
        var maxRow = (int)(((long)width * bitsPerPixel + 7) / 8);
        var previous = ArrayPool<byte>.Shared.Rent(maxRow);
        try
        {
            try
            {
                idat.Position = 0;
                using var input = new ZLibStream(idat, CompressionMode.Decompress);
                var read = input.ReadAtLeast(raw.AsSpan(0, (int)rawSize), (int)rawSize, throwOnEndOfStream: false);
                if (read < rawSize)
                    throw new ImageFormatException("PNG: too little data in IDAT.");
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
                throw new ImageFormatException("PNG: corrupted IDAT data.", e);
            }

            // Transparent color (color key) of grayscale and RGB images.
            int keyR = -1, keyG = -1, keyB = -1;
            if (colorType == 0 && transparency.Length >= 2)
                keyR = BinaryPrimitives.ReadUInt16BigEndian(transparency);
            else if (colorType == 2 && transparency.Length >= 6)
            {
                keyR = BinaryPrimitives.ReadUInt16BigEndian(transparency);
                keyG = BinaryPrimitives.ReadUInt16BigEndian(transparency[2..]);
                keyB = BinaryPrimitives.ReadUInt16BigEndian(transparency[4..]);
            }

            var rgba = new byte[checked(width * height * 4)];
            var offset = 0;
            foreach (var (x0, y0, dx, dy) in passes)
            {
                var passWidth = (width - x0 + dx - 1) / dx;
                var passHeight = (height - y0 + dy - 1) / dy;
                if (passWidth <= 0 || passHeight <= 0)
                    continue;
                var rowBytes = (int)(((long)passWidth * bitsPerPixel + 7) / 8);
                var prior = previous.AsSpan(0, rowBytes);
                prior.Clear();
                for (var py = 0; py < passHeight; py++)
                {
                    var filter = raw[offset];
                    var row = raw.AsSpan(offset + 1, rowBytes);
                    offset += 1 + rowBytes;
                    Unfilter(filter, row, prior, bpp);
                    row.CopyTo(prior);

                    var y = y0 + py * dy;
                    var target = rgba.AsSpan(y * width * 4);
                    if (interlace == 0 && bitDepth == 8 && colorType == 6)
                    {
                        row.CopyTo(target);
                        continue;
                    }
                    if (interlace == 0 && bitDepth == 8 && colorType == 2 && keyR < 0)
                    {
                        for (int px = 0, s = 0, d = 0; px < passWidth; px++, s += 3, d += 4)
                        {
                            target[d + 3] = 255;
                            target[d] = row[s];
                            target[d + 1] = row[s + 1];
                            target[d + 2] = row[s + 2];
                        }
                        continue;
                    }
                    for (var px = 0; px < passWidth; px++)
                    {
                        var d = (x0 + px * dx) * 4;
                        byte r, g, b, a = 255;
                        switch (colorType)
                        {
                            case 0:
                            {
                                var v = Sample(row, px, bitDepth);
                                r = g = b = To8(v, bitDepth);
                                if (v == keyR)
                                    a = 0;
                                break;
                            }
                            case 3:
                            {
                                var index = Sample(row, px, bitDepth);
                                if (index * 3 + 2 < palette.Length)
                                {
                                    r = palette[index * 3];
                                    g = palette[index * 3 + 1];
                                    b = palette[index * 3 + 2];
                                }
                                else
                                {
                                    r = g = b = 0;
                                }
                                if (index < transparency.Length)
                                    a = transparency[index];
                                break;
                            }
                            case 4:
                                r = g = b = To8(Sample(row, px * 2, bitDepth), bitDepth);
                                a = To8(Sample(row, px * 2 + 1, bitDepth), bitDepth);
                                break;
                            default:
                            {
                                var rv = Sample(row, px * channels, bitDepth);
                                var gv = Sample(row, px * channels + 1, bitDepth);
                                var bv = Sample(row, px * channels + 2, bitDepth);
                                r = To8(rv, bitDepth);
                                g = To8(gv, bitDepth);
                                b = To8(bv, bitDepth);
                                if (colorType == 6)
                                    a = To8(Sample(row, px * channels + 3, bitDepth), bitDepth);
                                else if (rv == keyR && gv == keyG && bv == keyB)
                                    a = 0;
                                break;
                            }
                        }
                        target[d] = r;
                        target[d + 1] = g;
                        target[d + 2] = b;
                        target[d + 3] = a;
                    }
                }
            }
            return rgba;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
            ArrayPool<byte>.Shared.Return(previous);
        }
    }

    /// <summary>The sample with the given index in the row (a 16-bit sample is returned in full).</summary>
    private static int Sample(ReadOnlySpan<byte> row, int index, int bitDepth)
    {
        switch (bitDepth)
        {
            case 8:
                return row[index];
            case 16:
                return (row[index * 2] << 8) | row[index * 2 + 1];
            default:
                var bit = index * bitDepth;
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
            case 1:
                for (var i = bpp; i < row.Length; i++)
                    row[i] += row[i - bpp];
                break;
            case 2:
                for (var i = 0; i < row.Length; i++)
                    row[i] += prior[i];
                break;
            case 3:
                for (var i = 0; i < bpp && i < row.Length; i++)
                    row[i] += (byte)(prior[i] >> 1);
                for (var i = bpp; i < row.Length; i++)
                    row[i] += (byte)((row[i - bpp] + prior[i]) >> 1);
                break;
            case 4:
                for (var i = 0; i < bpp && i < row.Length; i++)
                    row[i] += prior[i];
                for (var i = bpp; i < row.Length; i++)
                {
                    int a = row[i - bpp], b = prior[i], c = prior[i - bpp];
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    row[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                }
                break;
            default:
                throw new ImageFormatException($"PNG: unknown filter {filter}.");
        }
    }
}
