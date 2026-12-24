using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using BlitzPdf.Images;
using BlitzPdf.Pdf;

namespace BlitzPdf.Rendering;

/// <summary>
/// Writes PNG files: 8-bit RGB or RGBA, zlib through <see cref="ZLibStream"/>, with a row filter chosen per row.
/// </summary>
/// <remarks>
/// Pages are mostly flat color and repeated rows, so the choice is made cheaply: a row equal to the one above it is
/// written as "Up" (all zeros) without looking further; otherwise "Sub" and "Up" are both computed (vectorized) and
/// the one with the smaller sum of absolute differences wins, the usual heuristic of libpng.
/// </remarks>
internal static class PngEncoder
{
    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Encodes premultiplied pixels (red in the low byte) as they come from <see cref="RasterCanvas"/>.</summary>
    /// <param name="alpha">Write an alpha channel (RGBA); otherwise the pixels are taken as opaque (RGB).</param>
    /// <param name="dpi">Recorded in the file (pHYs) when positive.</param>
    /// <param name="threads">
    /// How many threads may compress at once. The image is cut into horizontal stripes that are filtered and
    /// deflated independently and joined into one zlib stream, so a large page encodes several times faster.
    /// </param>
    public static byte[] Encode(ReadOnlySpan<uint> pixels, int width, int height, bool alpha, double dpi = 0,
        CompressionLevel compression = CompressionLevel.Fastest, int threads = 1)
    {
        if (pixels.Length < (long)width * height)
            throw new ArgumentException("Too few pixels for the given size.", nameof(pixels));
        if (compression == CompressionLevel.NoCompression)
            compression = CompressionLevel.Fastest;

        // Stripes of at least 64 rows and a quarter of a megapixel: below that the hand-off costs more than it saves.
        var stripes = Math.Clamp(Math.Min(threads, Math.Min(height / 64, (int)((long)width * height / (256 * 1024)))), 1, 64);
        var parts = new Stripe[stripes];
        if (stripes == 1)
        {
            parts[0] = Deflate(pixels, width, 0, height, alpha, compression, last: true);
        }
        else
        {
            unsafe
            {
                fixed (uint* pointer = pixels)
                {
                    var address = (nint)pointer;
                    var length = pixels.Length;
                    Parallel.For(0, stripes, new ParallelOptions { MaxDegreeOfParallelism = threads }, i =>
                    {
                        var all = new ReadOnlySpan<uint>((void*)address, length);
                        var from = (int)((long)height * i / stripes);
                        var to = (int)((long)height * (i + 1) / stripes);
                        parts[i] = Deflate(all, width, from, to, alpha, compression, last: i == stripes - 1);
                    });
                }
            }
        }

        try
        {
            long dataLength = 2 + 4;
            foreach (var part in parts)
                dataLength += part.Length;
            if (dataLength > int.MaxValue - 1024)
                throw new InvalidOperationException("The image is too large for one PNG file.");

            var result = new byte[8 + 25 + (dpi > 0 ? 21 : 0) + 12 + (int)dataLength + 12];
            var p = 0;
            Signature.CopyTo(result);
            p += 8;
            Span<byte> header = stackalloc byte[13];
            BinaryPrimitives.WriteInt32BigEndian(header, width);
            BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
            header[8] = 8;
            header[9] = (byte)(alpha ? 6 : 2);
            p = WriteChunk(result, p, "IHDR"u8, header);
            if (dpi > 0)
            {
                Span<byte> phys = stackalloc byte[9];
                var perMeter = (uint)Math.Round(dpi / 0.0254);
                BinaryPrimitives.WriteUInt32BigEndian(phys, perMeter);
                BinaryPrimitives.WriteUInt32BigEndian(phys[4..], perMeter);
                phys[8] = 1;
                p = WriteChunk(result, p, "pHYs"u8, phys);
            }

            // IDAT: one zlib stream = header, the stripes' deflate data one after another, Adler-32 of everything.
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(p), (int)dataLength);
            var chunk = p + 4;
            "IDAT"u8.CopyTo(result.AsSpan(chunk));
            p = chunk + 4;
            result[p++] = 0x78;
            result[p++] = 0x01;
            var adler = 1u;
            foreach (var part in parts)
            {
                part.Data.WrittenSpan[..part.Length].CopyTo(result.AsSpan(p));
                p += part.Length;
                adler = Adler32.Combine(adler, part.Adler, part.RawLength);
            }
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(p), adler);
            p += 4;
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(p), Crc32.Compute(result.AsSpan(chunk, p - chunk)));
            p += 4;
            WriteChunk(result, p, "IEND"u8, default);
            return result;
        }
        finally
        {
            foreach (var part in parts)
                part.Data?.Dispose();
        }
    }

    /// <summary>The deflate data of some rows: ends on a byte boundary so that the next stripe can follow it.</summary>
    private readonly record struct Stripe(ByteBuffer Data, int Length, uint Adler, long RawLength);

    private static Stripe Deflate(ReadOnlySpan<uint> pixels, int width, int fromRow, int toRow, bool alpha, CompressionLevel compression, bool last)
    {
        var channels = alpha ? 4 : 3;
        var rowBytes = width * channels;
        var rented = ArrayPool<byte>.Shared.Rent(rowBytes * 4 + 2);
        var output = new ByteBuffer(Math.Max(16 * 1024, width * (toRow - fromRow) / 8));
        try
        {
            var current = rented.AsSpan(0, rowBytes);
            var previous = rented.AsSpan(rowBytes, rowBytes);
            var sub = rented.AsSpan(rowBytes * 2, rowBytes + 1);
            var up = rented.AsSpan(rowBytes * 3 + 1, rowBytes + 1);
            // The filters look at the row above, also across a stripe boundary.
            if (fromRow > 0)
                Extract(pixels.Slice((fromRow - 1) * width, width), previous, alpha);
            else
                previous.Clear();
            sub[0] = 1;
            up[0] = 2;
            var adler = 1u;
            int length;
            var z = new DeflateStream(new ByteBufferStream(output), compression, leaveOpen: true);
            try
            {
                var haveZeros = false;
                for (var y = fromRow; y < toRow; y++)
                {
                    Extract(pixels.Slice(y * width, width), current, alpha);
                    ReadOnlySpan<byte> row;
                    if (current.SequenceEqual(previous))
                    {
                        if (!haveZeros)
                        {
                            up[1..].Clear();
                            haveZeros = true;
                        }
                        row = up;
                    }
                    else
                    {
                        haveZeros = false;
                        var subScore = FilterSub(current, sub[1..], channels);
                        var upScore = FilterUp(current, previous, up[1..]);
                        row = subScore <= upScore ? sub : up;
                    }
                    adler = Adler32.Update(adler, row);
                    z.Write(row);
                    var swap = current;
                    current = previous;
                    previous = swap;
                }
                if (!last)
                {
                    // A sync flush ends the data on a byte boundary without ending the deflate stream; the final
                    // block that Dispose appends after it is left out.
                    z.Flush();
                    length = output.Length;
                }
                else
                {
                    z.Dispose();
                    length = output.Length;
                }
            }
            finally
            {
                z.Dispose();
            }
            return new Stripe(output, length, adler, (long)(rowBytes + 1) * (toRow - fromRow));
        }
        catch
        {
            output.Dispose();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static int WriteChunk(byte[] output, int position, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(position), data.Length);
        type.CopyTo(output.AsSpan(position + 4));
        data.CopyTo(output.AsSpan(position + 8));
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(position + 8 + data.Length), Crc32.Compute(output.AsSpan(position + 4, 4 + data.Length)));
        return position + 12 + data.Length;
    }

    /// <summary>One row of pixels as RGB or (not premultiplied) RGBA bytes.</summary>
    private static void Extract(ReadOnlySpan<uint> pixels, Span<byte> row, bool alpha)
    {
        if (!alpha)
        {
            var o = 0;
            for (var i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                row[o + 2] = (byte)(p >> 16);
                row[o + 1] = (byte)(p >> 8);
                row[o] = (byte)p;
                o += 3;
            }
            return;
        }
        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            var a = p >> 24;
            uint r = p & 0xFF, g = p >> 8 & 0xFF, b = p >> 16 & 0xFF;
            if (a is not (0 or 255))
            {
                r = Math.Min(255, (r * 255 + a / 2) / a);
                g = Math.Min(255, (g * 255 + a / 2) / a);
                b = Math.Min(255, (b * 255 + a / 2) / a);
            }
            row[i * 4] = (byte)r;
            row[i * 4 + 1] = (byte)g;
            row[i * 4 + 2] = (byte)b;
            row[i * 4 + 3] = (byte)a;
        }
    }

    /// <summary>Sub filter (each byte minus the one a pixel to its left); returns the sum of absolute differences.</summary>
    private static long FilterSub(ReadOnlySpan<byte> row, Span<byte> filtered, int bpp)
    {
        row[..bpp].CopyTo(filtered);
        long score = 0;
        for (var k = 0; k < bpp; k++)
            score += Magnitude(row[k]);
        var i = bpp;
        if (Vector.IsHardwareAccelerated)
        {
            var size = Vector<byte>.Count;
            for (; i + size <= row.Length; i += size)
            {
                var v = new Vector<byte>(row[i..]) - new Vector<byte>(row[(i - bpp)..]);
                v.CopyTo(filtered[i..]);
                score += Score(v);
            }
        }
        for (; i < row.Length; i++)
        {
            var v = (byte)(row[i] - row[i - bpp]);
            filtered[i] = v;
            score += Magnitude(v);
        }
        return score;
    }

    /// <summary>Up filter (each byte minus the one above it); returns the sum of absolute differences.</summary>
    private static long FilterUp(ReadOnlySpan<byte> row, ReadOnlySpan<byte> previous, Span<byte> filtered)
    {
        long score = 0;
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var size = Vector<byte>.Count;
            for (; i + size <= row.Length; i += size)
            {
                var v = new Vector<byte>(row[i..]) - new Vector<byte>(previous[i..]);
                v.CopyTo(filtered[i..]);
                score += Score(v);
            }
        }
        for (; i < row.Length; i++)
        {
            var v = (byte)(row[i] - previous[i]);
            filtered[i] = v;
            score += Magnitude(v);
        }
        return score;
    }

    private static int Magnitude(byte v) => v < 128 ? v : 256 - v;

    /// <summary>Sum over the vector of each byte's distance from zero as a signed value.</summary>
    private static long Score(Vector<byte> v)
    {
        var magnitude = Vector.AsVectorByte(Vector.Abs(Vector.AsVectorSByte(v))); // |−128| stays 128 as a byte
        Vector.Widen(magnitude, out var low, out var high);
        return Vector.Sum(low) + Vector.Sum(high);
    }
}

/// <summary>Adler-32 (RFC 1950), the checksum of a zlib stream.</summary>
internal static class Adler32
{
    private const uint Base = 65521;

    public static uint Update(uint adler, ReadOnlySpan<byte> data)
    {
        uint a = adler & 0xFFFF, b = adler >> 16;
        var i = 0;
        if (Avx2.IsSupported)
        {
            // 32 bytes at a time: b grows by 32·a plus the bytes weighted 32…1, a by their sum.
            var weights = Vector256.Create(
                (sbyte)32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1);
            var ones = Vector256.Create((short)1);
            ref var start = ref MemoryMarshal.GetReference(data);
            while (data.Length - i >= 32)
            {
                // Few enough blocks that no lane overflows before the sums are reduced.
                var blocks = Math.Min((data.Length - i) / 32, 128);
                var sum = Vector256<uint>.Zero;
                var prefix = Vector256<uint>.Zero;
                var weighted = Vector256<int>.Zero;
                for (var k = 0; k < blocks; k++)
                {
                    var v = Vector256.LoadUnsafe(ref start, (nuint)i);
                    prefix += sum; // the bytes of the earlier blocks count again in b, 32 times per block
                    sum += Avx2.SumAbsoluteDifferences(v, Vector256<byte>.Zero).AsUInt32();
                    weighted += Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(v, weights), ones);
                    i += 32;
                }
                var total = b + 32UL * ((ulong)blocks * a + Vector256.Sum(prefix)) + (ulong)Vector256.Sum(weighted);
                a = (a + Vector256.Sum(sum)) % Base;
                b = (uint)(total % Base);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            // 16 bytes at a time, the same way with portable operations.
            var weightsHigh = Vector128.Create((ushort)16, 15, 14, 13, 12, 11, 10, 9);
            var weightsLow = Vector128.Create((ushort)8, 7, 6, 5, 4, 3, 2, 1);
            ref var start = ref MemoryMarshal.GetReference(data);
            while (data.Length - i >= 16)
            {
                var blocks = Math.Min((data.Length - i) / 16, 170);
                var sum = Vector128<uint>.Zero;
                var prefix = Vector128<uint>.Zero;
                var weighted = Vector128<uint>.Zero;
                for (var k = 0; k < blocks; k++)
                {
                    var (low, high) = Vector128.Widen(Vector128.LoadUnsafe(ref start, (nuint)i));
                    var (w0, w1) = Vector128.Widen(low * weightsHigh);
                    var (w2, w3) = Vector128.Widen(high * weightsLow);
                    var (s0, s1) = Vector128.Widen(low + high);
                    prefix += sum;
                    sum += s0 + s1;
                    weighted += w0 + w1 + w2 + w3;
                    i += 16;
                }
                var total = b + 16UL * ((ulong)blocks * a + Vector128.Sum(prefix)) + Vector128.Sum(weighted);
                a = (a + Vector128.Sum(sum)) % Base;
                b = (uint)(total % Base);
            }
        }
        while (i < data.Length)
        {
            for (var end = i + Math.Min(data.Length - i, 5552); i < end; i++)
            {
                a += data[i];
                b += a;
            }
            a %= Base;
            b %= Base;
        }
        return b << 16 | a;
    }

    /// <summary>The checksum of two pieces of data in a row, from the checksum of each and the length of the second.</summary>
    public static uint Combine(uint first, uint second, long secondLength)
    {
        var rem = (ulong)(secondLength % Base);
        ulong sum1 = first & 0xFFFF;
        var sum2 = rem * sum1 % Base;
        sum1 += (second & 0xFFFF) + Base - 1;
        sum2 += (first >> 16) + (second >> 16) + Base - rem;
        if (sum1 >= Base) sum1 -= Base;
        if (sum1 >= Base) sum1 -= Base;
        if (sum2 >= Base << 1) sum2 -= Base << 1;
        if (sum2 >= Base) sum2 -= Base;
        return (uint)(sum1 | sum2 << 16);
    }
}
