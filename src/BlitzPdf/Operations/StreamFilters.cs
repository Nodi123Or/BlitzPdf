using System.IO.Compression;

namespace BlitzPdf.Operations;

/// <summary>
/// Decoders for the stream filters needed to read the structure of a file (cross-reference and object streams,
/// page content, metadata): Flate and LZW with predictors, ASCIIHex, ASCII85 and RunLength. Image filters are never
/// decoded: such streams are copied as they are.
/// </summary>
internal static class StreamFilters
{
    /// <summary>The data with every filter removed, within <see cref="ResourceLimits.MaxDecodedPdfBytes"/>.</summary>
    public static byte[] Decode(ReadOnlySpan<byte> data, PdfDict dict) => Decode(data, dict, ResourceLimits.MaxDecodedPdfBytes);

    /// <summary>The data with every filter removed; more than <paramref name="limit"/> bytes, after any filter, is an error.</summary>
    public static byte[] Decode(ReadOnlySpan<byte> data, PdfDict dict, long limit)
    {
        var filter = dict.Get("Filter") ?? dict.Get("F");
        if (filter is null)
            return data.ToArray();
        var parms = dict.Get("DecodeParms") ?? dict.Get("DP");

        if (filter is PdfName single)
            return Apply(single.Value, data, parms as PdfDict, limit);
        if (filter is not PdfArr filters)
            throw new PdfOperationException("The stream has an invalid /Filter entry.");

        byte[]? current = null;
        for (var i = 0; i < filters.Count; i++)
        {
            if (filters[i] is not PdfName name)
                throw new PdfOperationException("The stream has an invalid /Filter entry.");
            var p = parms switch
            {
                PdfArr a when i < a.Count => a[i] as PdfDict,
                PdfDict d when filters.Count == 1 => d,
                _ => null,
            };
            current = Apply(name.Value, current is null ? data : current, p, limit);
        }
        return current ?? data.ToArray();
    }

    private static byte[] Apply(string filter, ReadOnlySpan<byte> data, PdfDict? parms, long limit)
    {
        switch (filter)
        {
            case "FlateDecode" or "Fl":
                return Predict(Inflate(data, limit), parms);
            case "LZWDecode" or "LZW":
                return Predict(Lzw(data, (parms?.GetInt("EarlyChange", 1) ?? 1) != 0, limit), parms);
            case "ASCIIHexDecode" or "AHx":
                return AsciiHex(data);
            case "ASCII85Decode" or "A85":
                return Ascii85(data);
            case "RunLengthDecode" or "RL":
                return RunLength(data, limit);
            case "Crypt":
                return data.ToArray();
            default:
                throw new PdfOperationException($"The stream filter /{filter} cannot be decoded.");
        }
    }

    /// <summary>A first guess of the size: never more than the limit, whatever the size of the packed data.</summary>
    private static int Capacity(long guess, long limit) => (int)Math.Clamp(guess, 0, Math.Min(limit, 64 * 1024 * 1024));

    private static void Check(long size, long limit)
    {
        if (size > limit)
            throw new DecodedSizeException();
    }

    /// <inheritdoc cref="Inflate(ReadOnlySpan{byte}, long)"/>
    public static byte[] Inflate(ReadOnlySpan<byte> data) => Inflate(data, ResourceLimits.MaxDecodedPdfBytes);

    /// <summary>zlib data; damaged or truncated data gives what could be decoded (like viewers do).</summary>
    public static byte[] Inflate(ReadOnlySpan<byte> data, long limit)
    {
        if (data.Length == 0)
            return [];
        var copy = data.ToArray();
        var result = TryInflate(copy, zlib: true, limit, out var complete);
        if (complete)
            return result;
        // No valid zlib header or a bad checksum: try the raw deflate data after the 2 header bytes.
        if (copy.Length > 2)
        {
            var raw = TryInflate(copy.AsSpan(2).ToArray(), zlib: false, limit, out _);
            if (raw.Length > result.Length)
                return raw;
        }
        return result;
    }

    private static byte[] TryInflate(byte[] data, bool zlib, long limit, out bool complete)
    {
        var output = new MemoryStream(Capacity(data.Length * 3L, limit));
        complete = false;
        try
        {
            using var input = new MemoryStream(data, writable: false);
            using Stream inflater = zlib ? new ZLibStream(input, CompressionMode.Decompress) : new DeflateStream(input, CompressionMode.Decompress);
            var buffer = new byte[Math.Clamp(data.Length * 2, 1024, 81920)];
            int read;
            while ((read = inflater.Read(buffer, 0, buffer.Length)) > 0)
            {
                Check(output.Length + read, limit);
                output.Write(buffer, 0, read);
            }
            complete = true;
        }
        catch (InvalidDataException)
        {
        }
        return output.GetBuffer().Length == output.Length ? output.GetBuffer() : output.ToArray();
    }

    public static byte[] Deflate(ReadOnlySpan<byte> data, CompressionLevel level = CompressionLevel.Optimal)
    {
        var output = new MemoryStream(Math.Max(64, data.Length / 3));
        using (var z = new ZLibStream(output, level, leaveOpen: true))
            z.Write(data);
        return output.ToArray();
    }

    private static byte[] Predict(byte[] data, PdfDict? parms)
    {
        if (parms is null)
            return data;
        var predictor = (int)parms.GetInt("Predictor", 1);
        if (predictor <= 1)
            return data;
        var colors = (int)Math.Clamp(parms.GetInt("Colors", 1), 1, 64);
        var bits = (int)Math.Clamp(parms.GetInt("BitsPerComponent", 8), 1, 16);
        var columns = (int)Math.Clamp(parms.GetInt("Columns", 1), 1, 1 << 24);
        var bpp = Math.Max(1, (colors * bits + 7) / 8);
        var rowLength = (int)(((long)colors * bits * columns + 7) / 8);

        if (predictor == 2)
        {
            if (bits == 8)
            {
                for (var row = 0; row + rowLength <= data.Length; row += rowLength)
                    for (var i = bpp; i < rowLength; i++)
                        data[row + i] += data[row + i - bpp];
            }
            return data; // other depths of the TIFF predictor do not occur in the streams read here
        }

        // PNG predictors: each row has a leading filter-type byte.
        var rows = data.Length / (rowLength + 1);
        var result = new byte[rows * rowLength];
        for (var r = 0; r < rows; r++)
        {
            var type = data[r * (rowLength + 1)];
            var src = data.AsSpan(r * (rowLength + 1) + 1, rowLength);
            var dst = result.AsSpan(r * rowLength, rowLength);
            var prior = r == 0 ? default : result.AsSpan((r - 1) * rowLength, rowLength);
            switch (type)
            {
                case 0:
                    src.CopyTo(dst);
                    break;
                case 1:
                    for (var i = 0; i < rowLength; i++)
                        dst[i] = (byte)(src[i] + (i >= bpp ? dst[i - bpp] : 0));
                    break;
                case 2:
                    if (r == 0)
                        src.CopyTo(dst);
                    else
                        for (var i = 0; i < rowLength; i++)
                            dst[i] = (byte)(src[i] + prior[i]);
                    break;
                case 3:
                    for (var i = 0; i < rowLength; i++)
                    {
                        var left = i >= bpp ? dst[i - bpp] : 0;
                        var up = r == 0 ? 0 : prior[i];
                        dst[i] = (byte)(src[i] + (left + up) / 2);
                    }
                    break;
                case 4:
                    for (var i = 0; i < rowLength; i++)
                    {
                        int a = i >= bpp ? dst[i - bpp] : 0;
                        int b = r == 0 ? 0 : prior[i];
                        int c = i >= bpp && r > 0 ? prior[i - bpp] : 0;
                        var p = a + b - c;
                        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                        var paeth = pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
                        dst[i] = (byte)(src[i] + paeth);
                    }
                    break;
                default:
                    src.CopyTo(dst);
                    break;
            }
        }
        return result;
    }

    private static byte[] AsciiHex(ReadOnlySpan<byte> data)
    {
        var result = new byte[(data.Length + 1) / 2];
        var n = 0;
        var high = -1;
        foreach (var b in data)
        {
            if (b == '>')
                break;
            var v = b switch
            {
                >= (byte)'0' and <= (byte)'9' => b - '0',
                >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
                >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
                _ => -1,
            };
            if (v < 0)
                continue;
            if (high < 0)
                high = v;
            else
            {
                result[n++] = (byte)(high << 4 | v);
                high = -1;
            }
        }
        if (high >= 0)
            result[n++] = (byte)(high << 4);
        return n == result.Length ? result : result.AsSpan(0, n).ToArray();
    }

    private static byte[] Ascii85(ReadOnlySpan<byte> data)
    {
        var output = new MemoryStream(data.Length);
        Span<byte> four = stackalloc byte[4];
        uint tuple = 0;
        var count = 0;
        var start = data.StartsWith("<~"u8) ? 2 : 0;
        for (var i = start; i < data.Length; i++)
        {
            var b = data[i];
            if (b == '~')
                break;
            if (PdfParser.IsWhite(b))
                continue;
            if (b == 'z' && count == 0)
            {
                four.Clear();
                output.Write(four);
                continue;
            }
            if (b < '!' || b > 'u')
                throw new PdfOperationException("The stream has invalid ASCII85 data.");
            tuple = unchecked(tuple * 85 + (uint)(b - '!'));
            if (++count == 5)
            {
                four[0] = (byte)(tuple >> 24);
                four[1] = (byte)(tuple >> 16);
                four[2] = (byte)(tuple >> 8);
                four[3] = (byte)tuple;
                output.Write(four);
                tuple = 0;
                count = 0;
            }
        }
        if (count > 1)
        {
            for (var k = count; k < 5; k++)
                tuple = unchecked(tuple * 85 + 84);
            four[0] = (byte)(tuple >> 24);
            four[1] = (byte)(tuple >> 16);
            four[2] = (byte)(tuple >> 8);
            output.Write(four[..(count - 1)]);
        }
        return output.ToArray();
    }

    private static byte[] RunLength(ReadOnlySpan<byte> data, long limit)
    {
        var output = new MemoryStream(Capacity(data.Length * 2L, limit));
        var i = 0;
        while (i < data.Length)
        {
            Check(output.Length, limit);
            var length = data[i++];
            if (length == 128)
                break;
            if (length < 128)
            {
                var n = Math.Min(length + 1, data.Length - i);
                output.Write(data.Slice(i, n));
                i += n;
            }
            else if (i < data.Length)
            {
                var value = data[i++];
                for (var k = 257 - length; k > 0; k--)
                    output.WriteByte(value);
            }
        }
        return output.ToArray();
    }

    private static byte[] Lzw(ReadOnlySpan<byte> data, bool earlyChange, long limit)
    {
        var output = new MemoryStream(Capacity(data.Length * 3L, limit));
        // Table of (prefix code, last byte); a sequence is rebuilt backwards into a stack.
        var prefix = new short[4096];
        var suffix = new byte[4096];
        var stack = new byte[4097];
        var next = 258;
        var codeBits = 9;
        var previous = -1;
        uint bitBuffer = 0;
        var bitCount = 0;
        var early = earlyChange ? 1 : 0;
        byte firstOfPrevious = 0;

        foreach (var b in data)
        {
            bitBuffer = bitBuffer << 8 | b;
            bitCount += 8;
            while (bitCount >= codeBits)
            {
                var code = (int)(bitBuffer >> (bitCount - codeBits)) & ((1 << codeBits) - 1);
                bitCount -= codeBits;
                if (code == 256)
                {
                    next = 258;
                    codeBits = 9;
                    previous = -1;
                    continue;
                }
                if (code == 257)
                    return output.ToArray();

                var top = 0;
                var current = code;
                if (previous < 0)
                {
                    if (code > 255)
                        return output.ToArray(); // damaged
                }
                else if (code >= next)
                {
                    if (code > next)
                        return output.ToArray(); // damaged
                    stack[top++] = firstOfPrevious;
                    current = previous;
                }
                while (current > 255)
                {
                    stack[top++] = suffix[current];
                    current = prefix[current];
                }
                var first = (byte)current;
                stack[top++] = first;
                Check(output.Length + top, limit);
                while (top > 0)
                    output.WriteByte(stack[--top]);

                if (previous >= 0 && next < 4096)
                {
                    prefix[next] = (short)previous;
                    suffix[next] = first;
                    next++;
                }
                previous = code;
                firstOfPrevious = first;
                if (next + early >= 1 << codeBits && codeBits < 12)
                    codeBits++;
            }
        }
        return output.ToArray();
    }
}

/// <summary>
/// A stream unpacks to more than allowed. Unlike damage, which is worked around where possible, this ends the operation:
/// a result without the object would be silently incomplete, and trying another way would unpack the data again.
/// </summary>
internal sealed class DecodedSizeException(string? message = null) : PdfOperationException(
    message ?? $"The PDF unpacks to more data than allowed ({ResourceLimits.MaxDecodedPdfBytes} bytes, ResourceLimits.MaxDecodedPdfBytes).");
