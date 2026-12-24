using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BlitzPdf.Images.Codecs;

/// <summary>
/// WebP lossless (VP8L) encoder. Images with at most 256 colors are written with a palette (color indexing with
/// pixel packing); other images with the subtract-green and the predictor transform (the best of several predictors
/// per 16 × 16 block). The result is compressed with LZ77 backward references and Huffman codes (one code group,
/// no color cache). Fully transparent pixels keep their color, so decoding gives back the exact input.
/// </summary>
internal static class Vp8LEncoder
{
    private const int MaxLength = 4096;
    private const int MinMatch = 3;
    private const int HashBits = 16;
    private const int PredictorBits = 4;
    private const int WindowSize = (1 << 20) - 120;

    private static ReadOnlySpan<byte> CodeLengthCodeOrder => [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    /// <summary>Encodes RGBA (straight alpha) as a complete .webp file. <paramref name="effort"/> (1–100) trades speed for size.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height, int effort)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, 16383);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, 16383);
        var count = checked(width * height);
        if (rgba.Length < count * 4)
            throw new ArgumentException("The pixel buffer is smaller than width × height × 4 bytes.", nameof(rgba));
        var chainDepth = 4 + Math.Clamp(effort, 1, 100) / 3;

        var pool = ArrayPool<uint>.Shared;
        var argbArray = pool.Rent(count);
        var writer = new BitWriter(count / 2 + 1024);
        try
        {
            var argb = argbArray.AsSpan(0, count);
            var hasAlpha = false;
            for (var i = 0; i < count; i++)
            {
                var p = BinaryPrimitives.ReadUInt32LittleEndian(rgba.Slice(i * 4, 4)); // A B G R from the top byte down
                hasAlpha |= p < 0xFF000000u;
                argb[i] = (p & 0xFF00FF00u) | ((p >> 16) & 0xFF) | ((p & 0xFF) << 16);
            }

            writer.Write(0x2F, 8);
            writer.Write((uint)(width - 1), 14);
            writer.Write((uint)(height - 1), 14);
            writer.Write(hasAlpha ? 1u : 0u, 1);
            writer.Write(0, 3);

            var palette = FindPalette(argb);
            if (palette is not null)
                EncodeWithPalette(ref writer, argb, width, height, palette, chainDepth);
            else
                EncodeWithPredictor(ref writer, argb, width, height, chainDepth);

            var payload = writer.Finish();
            var padded = payload.Length + (payload.Length & 1);
            var file = new byte[20 + padded];
            "RIFF"u8.CopyTo(file);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)(12 + padded));
            "WEBPVP8L"u8.CopyTo(file.AsSpan(8));
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), (uint)payload.Length);
            payload.CopyTo(file.AsSpan(20));
            return file;
        }
        finally
        {
            pool.Return(argbArray);
            writer.Dispose();
        }
    }

    // ---- Bit writer ------------------------------------------------------------------------

    private struct BitWriter : IDisposable
    {
        private byte[] _buffer;
        private int _length;
        private ulong _bits;
        private int _used;

        public BitWriter(int capacity)
        {
            _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(capacity, 256));
        }

        /// <summary>Writes up to 32 bits, least significant first.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write(uint value, int count)
        {
            _bits |= (ulong)value << _used;
            _used += count;
            if (_used >= 32)
                Flush32();
        }

        private void Flush32()
        {
            if (_length + 8 > _buffer.Length)
            {
                var bigger = ArrayPool<byte>.Shared.Rent(_buffer.Length * 2);
                _buffer.AsSpan(0, _length).CopyTo(bigger);
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = bigger;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(_length), (uint)_bits);
            _length += 4;
            _bits >>= 32;
            _used -= 32;
        }

        public ReadOnlySpan<byte> Finish()
        {
            if (_length + 8 > _buffer.Length)
                Flush32Grow();
            while (_used > 0)
            {
                _buffer[_length++] = (byte)_bits;
                _bits >>= 8;
                _used -= 8;
            }
            _used = 0;
            return _buffer.AsSpan(0, _length);
        }

        private void Flush32Grow()
        {
            var bigger = ArrayPool<byte>.Shared.Rent(_buffer.Length + 16);
            _buffer.AsSpan(0, _length).CopyTo(bigger);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = bigger;
        }

        public void Dispose()
        {
            if (_buffer is not null)
                ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = null!;
        }
    }

    // ---- Palette ---------------------------------------------------------------------------

    /// <summary>The sorted colors of the image, or null when there are more than 256.</summary>
    private static uint[]? FindPalette(ReadOnlySpan<uint> argb)
    {
        var set = new HashSet<uint>();
        uint last = ~argb[0];
        foreach (var p in argb)
        {
            if (p == last)
                continue;
            last = p;
            if (set.Add(p) && set.Count > 256)
                return null;
        }
        var colors = new uint[set.Count];
        set.CopyTo(colors);
        Array.Sort(colors);
        return colors;
    }

    private static void EncodeWithPalette(ref BitWriter writer, ReadOnlySpan<uint> argb, int width, int height, uint[] palette, int chainDepth)
    {
        var numColors = palette.Length;
        var bits = numColors > 16 ? 0 : numColors > 4 ? 1 : numColors > 2 ? 2 : 3;

        // Transform: color indexing; the palette is an image of numColors × 1 pixels, delta-coded.
        writer.Write(1, 1);
        writer.Write(3, 2);
        writer.Write((uint)(numColors - 1), 8);
        var deltas = new uint[numColors];
        deltas[0] = palette[0];
        for (var i = 1; i < numColors; i++)
            deltas[i] = SubPixels(palette[i], palette[i - 1]);
        EncodeImage(ref writer, deltas, numColors, 1, false, chainDepth);
        writer.Write(0, 1); // no more transforms

        // Index image: several indices are packed into the green channel of one pixel.
        var lookup = new Dictionary<uint, uint>(numColors);
        for (var i = 0; i < numColors; i++)
            lookup[palette[i]] = (uint)i;
        var packedWidth = (width + (1 << bits) - 1) >> bits;
        var bitsPerPixel = 8 >> bits;
        var packed = new uint[packedWidth * height];
        uint lastColor = ~argb[0], lastIndex = 0;
        for (var y = 0; y < height; y++)
        {
            var row = argb.Slice(y * width, width);
            var o = y * packedWidth;
            uint acc = 0;
            for (var x = 0; x < width; x++)
            {
                var p = row[x];
                if (p != lastColor)
                {
                    lastColor = p;
                    lastIndex = lookup[p];
                }
                var shift = (x & ((1 << bits) - 1)) * bitsPerPixel;
                acc |= lastIndex << shift;
                if (shift + bitsPerPixel == 8 || x == width - 1)
                {
                    packed[o++] = 0xFF000000u | (acc << 8);
                    acc = 0;
                }
            }
        }
        EncodeImage(ref writer, packed, packedWidth, height, true, chainDepth);
    }

    // ---- Predictor -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint SubPixels(uint a, uint b)
    {
        var alphaGreen = 0x00FF00FFu + (a & 0xFF00FF00u) - (b & 0xFF00FF00u);
        var redBlue = 0xFF00FF00u + (a & 0x00FF00FFu) - (b & 0x00FF00FFu);
        return (alphaGreen & 0xFF00FF00u) | (redBlue & 0x00FF00FFu);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Average2(uint a, uint b) => (((a ^ b) & 0xFEFEFEFEu) >> 1) + (a & b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Clip255(uint a) => a < 256 ? a : ~a >> 24;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Predict(int mode, ReadOnlySpan<uint> p, int i, int w)
    {
        switch (mode)
        {
            case 1:
                return p[i - 1];
            case 2:
                return p[i - w];
            case 7:
                return Average2(p[i - 1], p[i - w]);
            case 11:
            {
                uint a = p[i - w], b = p[i - 1], c = p[i - w - 1];
                var d =
                    Math.Abs((int)(b >> 24) - (int)(c >> 24)) - Math.Abs((int)(a >> 24) - (int)(c >> 24)) +
                    Math.Abs((int)((b >> 16) & 0xFF) - (int)((c >> 16) & 0xFF)) - Math.Abs((int)((a >> 16) & 0xFF) - (int)((c >> 16) & 0xFF)) +
                    Math.Abs((int)((b >> 8) & 0xFF) - (int)((c >> 8) & 0xFF)) - Math.Abs((int)((a >> 8) & 0xFF) - (int)((c >> 8) & 0xFF)) +
                    Math.Abs((int)(b & 0xFF) - (int)(c & 0xFF)) - Math.Abs((int)(a & 0xFF) - (int)(c & 0xFF));
                return d <= 0 ? a : b;
            }
            case 12:
            {
                uint c0 = p[i - 1], c1 = p[i - w], c2 = p[i - w - 1];
                var a = Clip255((c0 >> 24) + (c1 >> 24) - (c2 >> 24));
                var r = Clip255(((c0 >> 16) & 0xFF) + ((c1 >> 16) & 0xFF) - ((c2 >> 16) & 0xFF));
                var g = Clip255(((c0 >> 8) & 0xFF) + ((c1 >> 8) & 0xFF) - ((c2 >> 8) & 0xFF));
                var b = Clip255((c0 & 0xFF) + (c1 & 0xFF) - (c2 & 0xFF));
                return (a << 24) | (r << 16) | (g << 8) | b;
            }
            default: // 13
            {
                var ave = Average2(p[i - 1], p[i - w]);
                var c2 = p[i - w - 1];
                var a = Half((int)(ave >> 24), (int)(c2 >> 24));
                var r = Half((int)((ave >> 16) & 0xFF), (int)((c2 >> 16) & 0xFF));
                var g = Half((int)((ave >> 8) & 0xFF), (int)((c2 >> 8) & 0xFF));
                var b = Half((int)(ave & 0xFF), (int)(c2 & 0xFF));
                return (a << 24) | (r << 16) | (g << 8) | b;
            }
        }

        static uint Half(int a, int b) => Clip255((uint)(a + (a - b) / 2));
    }

    /// <summary>Whether red and blue change less from pixel to pixel after green is subtracted (measured on every third pixel).</summary>
    private static bool SubtractGreenHelps(ReadOnlySpan<uint> argb)
    {
        long plain = 0, subtracted = 0;
        for (var i = 1; i < argb.Length; i += 3)
        {
            uint a = argb[i - 1], b = argb[i];
            var dr = (int)((b >> 16) & 0xFF) - (int)((a >> 16) & 0xFF);
            var dg = (int)((b >> 8) & 0xFF) - (int)((a >> 8) & 0xFF);
            var db = (int)(b & 0xFF) - (int)(a & 0xFF);
            plain += Math.Abs(dr) + Math.Abs(db);
            subtracted += Math.Abs(dr - dg) + Math.Abs(db - dg);
        }
        return subtracted <= plain;
    }

    /// <summary>Sum over the four channels of the residual magnitudes (a residual near 0 or near 256 is cheap).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Cost(uint residual)
    {
        // |sbyte| of each byte.
        var a = (int)(sbyte)(residual >> 24);
        var r = (int)(sbyte)(residual >> 16);
        var g = (int)(sbyte)(residual >> 8);
        var b = (int)(sbyte)residual;
        return Math.Abs(a) + Math.Abs(r) + Math.Abs(g) + Math.Abs(b);
    }

    private static ReadOnlySpan<byte> CandidateModes => [11, 12, 1, 2, 13, 7];

    private static void EncodeWithPredictor(ref BitWriter writer, Span<uint> argb, int width, int height, int chainDepth)
    {
        // Subtract green: red and blue usually follow green. Not always (noise in green alone would be copied
        // into the other channels), so compare how smooth red and blue are with and without it.
        if (SubtractGreenHelps(argb))
        {
            writer.Write(1, 1);
            writer.Write(2, 2);
            for (var i = 0; i < argb.Length; i++)
            {
                var p = argb[i];
                var green = (p >> 8) & 0xFF;
                var redBlue = ((p & 0x00FF00FFu) + 0x01000100u - ((green << 16) | green)) & 0x00FF00FFu;
                argb[i] = (p & 0xFF00FF00u) | redBlue;
            }
        }

        const int blockSize = 1 << PredictorBits;
        var tilesX = (width + blockSize - 1) >> PredictorBits;
        var tilesY = (height + blockSize - 1) >> PredictorBits;
        var modes = new uint[tilesX * tilesY];
        var residualArray = ArrayPool<uint>.Shared.Rent(argb.Length);
        try
        {
            var residuals = residualArray.AsSpan(0, argb.Length);
            ReadOnlySpan<uint> src = argb;
            var candidates = CandidateModes;

            for (var ty = 0; ty < tilesY; ty++)
            {
                var y0 = ty << PredictorBits;
                var y1 = Math.Min(y0 + blockSize, height);
                for (var tx = 0; tx < tilesX; tx++)
                {
                    var x0 = tx << PredictorBits;
                    var x1 = Math.Min(x0 + blockSize, width);
                    // The first row and the first column have fixed predictors.
                    var fx = Math.Max(x0, 1);
                    var fy = Math.Max(y0, 1);

                    var bestMode = 11;
                    var bestCost = int.MaxValue;
                    foreach (var mode in candidates)
                    {
                        var cost = 0;
                        for (var y = fy; y < y1 && cost < bestCost; y++)
                        {
                            var row = y * width;
                            for (var x = fx; x < x1; x++)
                                cost += Cost(SubPixels(src[row + x], Predict(mode, src, row + x, width)));
                        }
                        if (cost < bestCost)
                        {
                            bestCost = cost;
                            bestMode = mode;
                        }
                    }
                    modes[ty * tilesX + tx] = 0xFF000000u | ((uint)bestMode << 8);

                    for (var y = fy; y < y1; y++)
                    {
                        var row = y * width;
                        for (var x = fx; x < x1; x++)
                            residuals[row + x] = SubPixels(src[row + x], Predict(bestMode, src, row + x, width));
                    }
                }
            }

            residuals[0] = SubPixels(src[0], 0xFF000000u);
            for (var x = 1; x < width; x++)
                residuals[x] = SubPixels(src[x], src[x - 1]);
            for (var y = 1; y < height; y++)
                residuals[y * width] = SubPixels(src[y * width], src[(y - 1) * width]);

            writer.Write(1, 1);
            writer.Write(0, 2);
            writer.Write(PredictorBits - 2, 3);
            EncodeImage(ref writer, modes, tilesX, tilesY, false, chainDepth);
            writer.Write(0, 1); // no more transforms

            EncodeImage(ref writer, residuals, width, height, true, chainDepth);
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(residualArray);
        }
    }

    // ---- Entropy coding --------------------------------------------------------------------

    /// <summary>A literal pixel (Length 0) or a backward reference.</summary>
    private readonly struct Token(uint value, int length)
    {
        /// <summary>The pixel, or the distance code (already mapped to the plane codes).</summary>
        public readonly uint Value = value;
        public readonly int Length = length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PrefixEncode(int value, out int code, out int extraBits, out uint extraValue)
    {
        if (value <= 2)
        {
            code = value - 1;
            extraBits = 0;
            extraValue = 0;
            return;
        }
        value--;
        var highest = BitOperations.Log2((uint)value);
        var second = (value >> (highest - 1)) & 1;
        extraBits = highest - 1;
        extraValue = (uint)(value & ((1 << extraBits) - 1));
        code = 2 * highest + second;
    }

    /// <summary>Plane code (dy &lt;&lt; 4 | 8 - dx) → distance code 1–120, 0 when there is none.</summary>
    private static readonly byte[] s_planeToCode = BuildPlaneToCode();

    private static byte[] BuildPlaneToCode()
    {
        ReadOnlySpan<byte> codeToPlane =
        [
            0x18, 0x07, 0x17, 0x19, 0x28, 0x06, 0x27, 0x29, 0x16, 0x1a,
            0x26, 0x2a, 0x38, 0x05, 0x37, 0x39, 0x15, 0x1b, 0x36, 0x3a,
            0x25, 0x2b, 0x48, 0x04, 0x47, 0x49, 0x14, 0x1c, 0x35, 0x3b,
            0x46, 0x4a, 0x24, 0x2c, 0x58, 0x45, 0x4b, 0x34, 0x3c, 0x03,
            0x57, 0x59, 0x13, 0x1d, 0x56, 0x5a, 0x23, 0x2d, 0x44, 0x4c,
            0x55, 0x5b, 0x33, 0x3d, 0x68, 0x02, 0x67, 0x69, 0x12, 0x1e,
            0x66, 0x6a, 0x22, 0x2e, 0x54, 0x5c, 0x43, 0x4d, 0x65, 0x6b,
            0x32, 0x3e, 0x78, 0x01, 0x77, 0x79, 0x53, 0x5d, 0x11, 0x1f,
            0x64, 0x6c, 0x42, 0x4e, 0x76, 0x7a, 0x21, 0x2f, 0x75, 0x7b,
            0x31, 0x3f, 0x63, 0x6d, 0x52, 0x5e, 0x00, 0x74, 0x7c, 0x41,
            0x4f, 0x10, 0x20, 0x62, 0x6e, 0x30, 0x73, 0x7d, 0x51, 0x5f,
            0x40, 0x72, 0x7e, 0x61, 0x6f, 0x50, 0x71, 0x7f, 0x60, 0x70,
        ];
        var table = new byte[128];
        for (var i = 0; i < codeToPlane.Length; i++)
            table[codeToPlane[i]] = (byte)(i + 1);
        return table;
    }

    /// <summary>Distance in pixels → distance code: nearby pixels (in two dimensions) get the short codes 1–120.</summary>
    private static int DistanceToCode(int distance, int width)
    {
        var dy = distance / width;
        var dx = distance - dy * width;
        int plane;
        if (dx <= 8 && dy < 8)
            plane = (dy << 4) | (8 - dx);
        else if (dx > width - 8 && dy < 7)
            plane = ((dy + 1) << 4) | (8 + (width - dx));
        else
            return distance + 120;
        int code = s_planeToCode[plane];
        // The decoder computes dy * width + dx; for very narrow images make sure it is the same pixel.
        if (code == 0 || (plane >> 4) * width + (8 - (plane & 0xF)) != distance)
            return distance + 120;
        return code;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int MatchLength(ReadOnlySpan<uint> pixels, int a, int b, int max)
    {
        return pixels.Slice(a, max).CommonPrefixLength(pixels.Slice(b, max));
    }

    /// <summary>
    /// One image of the stream: (for the main image) the flag "no meta prefix codes", no color cache, five prefix
    /// codes and the pixels as literals and backward references.
    /// </summary>
    private static void EncodeImage(ref BitWriter writer, ReadOnlySpan<uint> pixels, int width, int height, bool isMain, int chainDepth)
    {
        var count = width * height;
        pixels = pixels[..count];

        // ---- LZ77 ----
        var tokenArray = ArrayPool<Token>.Shared.Rent(count);
        var head = ArrayPool<int>.Shared.Rent(1 << HashBits);
        var chain = ArrayPool<int>.Shared.Rent(count);
        var histogram = new int[256 + 24 + 256 + 256 + 256 + 40];
        var green = histogram.AsSpan(0, 280);
        var red = histogram.AsSpan(280, 256);
        var blue = histogram.AsSpan(536, 256);
        var alpha = histogram.AsSpan(792, 256);
        var dist = histogram.AsSpan(1048, 40);
        var tokenCount = 0;
        try
        {
            head.AsSpan(0, 1 << HashBits).Fill(-1);
            var tokens = tokenArray.AsSpan(0, count);
            var pos = 0;
            while (pos < count)
            {
                var maxLen = Math.Min(MaxLength, count - pos);
                var bestLen = 0;
                var bestDist = 0;
                if (maxLen >= MinMatch)
                {
                    // The pixel to the left (a run) and the pixel above are the most likely and the cheapest references.
                    if (pos >= 1 && pixels[pos - 1] == pixels[pos])
                    {
                        bestLen = MatchLength(pixels, pos - 1, pos, maxLen);
                        bestDist = 1;
                    }
                    if (pos >= width && bestLen < maxLen && pixels[pos - width] == pixels[pos])
                    {
                        var len = MatchLength(pixels, pos - width, pos, maxLen);
                        if (len > bestLen)
                        {
                            bestLen = len;
                            bestDist = width;
                        }
                    }
                    if (bestLen < 64 && bestLen < maxLen)
                    {
                        var candidate = head[Hash(pixels, pos)];
                        var limit = pos - WindowSize;
                        for (var depth = chainDepth; candidate >= 0 && candidate > limit && depth > 0; depth--)
                        {
                            if (bestLen == 0 || pixels[candidate + bestLen] == pixels[pos + bestLen])
                            {
                                var len = MatchLength(pixels, candidate, pos, maxLen);
                                if (len > bestLen)
                                {
                                    bestLen = len;
                                    bestDist = pos - candidate;
                                    if (len >= maxLen)
                                        break;
                                }
                            }
                            candidate = chain[candidate];
                        }
                    }
                }

                if (bestLen >= MinMatch)
                {
                    var code = DistanceToCode(bestDist, width);
                    tokens[tokenCount++] = new Token((uint)code, bestLen);
                    PrefixEncode(bestLen, out var lengthCode, out _, out _);
                    green[256 + lengthCode]++;
                    PrefixEncode(code, out var distCode, out _, out _);
                    dist[distCode]++;
                    // Only the start of a long match is entered into the hash chains: runs would fill them with useless entries.
                    var insertEnd = Math.Min(pos + Math.Min(bestLen, 32), count - 2);
                    for (var i = pos; i < insertEnd; i++)
                    {
                        var h = Hash(pixels, i);
                        chain[i] = head[h];
                        head[h] = i;
                    }
                    pos += bestLen;
                }
                else
                {
                    var p = pixels[pos];
                    tokens[tokenCount++] = new Token(p, 0);
                    green[(int)((p >> 8) & 0xFF)]++;
                    red[(int)((p >> 16) & 0xFF)]++;
                    blue[(int)(p & 0xFF)]++;
                    alpha[(int)(p >> 24)]++;
                    if (pos < count - 2)
                    {
                        var h = Hash(pixels, pos);
                        chain[pos] = head[h];
                        head[h] = pos;
                    }
                    pos++;
                }
            }

            // ---- Prefix codes ----
            writer.Write(0, 1); // no color cache
            if (isMain)
                writer.Write(0, 1); // one prefix code group for the whole image

            var lengths = new byte[histogram.Length];
            var codes = new ushort[histogram.Length];
            Span<bool> single = stackalloc bool[5];
            ReadOnlySpan<int> offsets = [0, 280, 536, 792, 1048, 1088];
            for (var k = 0; k < 5; k++)
            {
                var from = offsets[k];
                var size = offsets[k + 1] - from;
                var l = lengths.AsSpan(from, size);
                HuffmanBuilder.BuildLengths(histogram.AsSpan(from, size), l, 15);
                WriteCode(ref writer, l, out single[k]);
                var c = codes.AsSpan(from, size);
                HuffmanBuilder.AssignCodes(l, c, 15);
                for (var i = 0; i < size; i++)
                    c[i] = HuffmanBuilder.Reverse(c[i], l[i]);
                if (single[k])
                    l.Clear(); // a code with one symbol takes no bits
            }

            // ---- Pixels ----
            for (var t = 0; t < tokenCount; t++)
            {
                var token = tokens[t];
                if (token.Length == 0)
                {
                    var p = token.Value;
                    var g = (int)((p >> 8) & 0xFF);
                    var r = 280 + (int)((p >> 16) & 0xFF);
                    var b = 536 + (int)(p & 0xFF);
                    var a = 792 + (int)(p >> 24);
                    writer.Write(codes[g], lengths[g]);
                    writer.Write(codes[r], lengths[r]);
                    writer.Write(codes[b], lengths[b]);
                    writer.Write(codes[a], lengths[a]);
                }
                else
                {
                    PrefixEncode(token.Length, out var lengthCode, out var extraBits, out var extraValue);
                    writer.Write(codes[256 + lengthCode], lengths[256 + lengthCode]);
                    writer.Write(extraValue, extraBits);
                    PrefixEncode((int)token.Value, out var distCode, out extraBits, out extraValue);
                    writer.Write(codes[1048 + distCode], lengths[1048 + distCode]);
                    writer.Write(extraValue, extraBits);
                }
            }
        }
        finally
        {
            ArrayPool<Token>.Shared.Return(tokenArray);
            ArrayPool<int>.Shared.Return(head);
            ArrayPool<int>.Shared.Return(chain);
        }
    }

    /// <summary>Hash of three consecutive pixels (the caller guarantees pos + 2 is inside the image).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Hash(ReadOnlySpan<uint> pixels, int pos)
    {
        var h = pixels[pos] * 0x9E3779B1u;
        h = (h ^ pixels[pos + 1]) * 0x85EBCA6Bu;
        h = (h ^ pixels[pos + 2]) * 0xC2B2AE35u;
        return (int)(h >> (32 - HashBits));
    }

    /// <summary>Writes one prefix code; <paramref name="single"/> is set when it has at most one symbol (zero bits per symbol).</summary>
    private static void WriteCode(ref BitWriter writer, Span<byte> lengths, out bool single)
    {
        var used = 0;
        int first = -1, second = -1;
        for (var i = 0; i < lengths.Length; i++)
        {
            if (lengths[i] == 0)
                continue;
            if (used == 0)
                first = i;
            else if (used == 1)
                second = i;
            used++;
        }
        single = used <= 1;

        if (used == 0)
        {
            writer.Write(1, 1); // simple code
            writer.Write(0, 1); // one symbol
            writer.Write(0, 1); // of one bit
            writer.Write(0, 1); // symbol 0
            return;
        }
        if (used <= 2 && first < 256 && second < 256)
        {
            writer.Write(1, 1);
            writer.Write((uint)(used - 1), 1);
            if (first <= 1)
            {
                writer.Write(0, 1);
                writer.Write((uint)first, 1);
            }
            else
            {
                writer.Write(1, 1);
                writer.Write((uint)first, 8);
            }
            if (used == 2)
                writer.Write((uint)second, 8);
            // Both symbols of a simple code have length 1, which is what the Huffman builder gave them.
            return;
        }

        // Normal code: the code lengths are themselves run-length and Huffman coded.
        writer.Write(0, 1);
        var tokenBuffer = ArrayPool<ushort>.Shared.Rent(lengths.Length);
        try
        {
            var tokens = tokenBuffer.AsSpan(0, lengths.Length);
            var tokenCount = 0;
            Span<int> frequency = stackalloc int[19];
            frequency.Clear();
            var previous = 8;
            for (var i = 0; i < lengths.Length;)
            {
                int value = lengths[i];
                var run = 1;
                while (i + run < lengths.Length && lengths[i + run] == value)
                    run++;
                i += run;
                if (value == 0)
                {
                    while (run > 0)
                    {
                        if (run < 3)
                        {
                            tokens[tokenCount++] = 0;
                            frequency[0]++;
                            run--;
                        }
                        else if (run < 11)
                        {
                            tokens[tokenCount++] = (ushort)(17 | ((run - 3) << 8));
                            frequency[17]++;
                            run = 0;
                        }
                        else
                        {
                            var n = Math.Min(run, 138);
                            tokens[tokenCount++] = (ushort)(18 | ((n - 11) << 8));
                            frequency[18]++;
                            run -= n;
                        }
                    }
                }
                else
                {
                    if (value != previous)
                    {
                        tokens[tokenCount++] = (ushort)value;
                        frequency[value]++;
                        run--;
                        previous = value;
                    }
                    while (run > 0)
                    {
                        if (run < 3)
                        {
                            tokens[tokenCount++] = (ushort)value;
                            frequency[value]++;
                            run--;
                        }
                        else
                        {
                            var n = Math.Min(run, 6);
                            tokens[tokenCount++] = (ushort)(16 | ((n - 3) << 8));
                            frequency[16]++;
                            run -= n;
                        }
                    }
                }
            }

            Span<byte> codeLengths = stackalloc byte[19];
            Span<ushort> codeCodes = stackalloc ushort[19];
            HuffmanBuilder.BuildLengths(frequency, codeLengths, 7);
            HuffmanBuilder.AssignCodes(codeLengths, codeCodes, 7);
            var usedCodes = 0;
            for (var i = 0; i < 19; i++)
            {
                codeCodes[i] = HuffmanBuilder.Reverse(codeCodes[i], codeLengths[i]);
                if (codeLengths[i] != 0)
                    usedCodes++;
            }

            var order = CodeLengthCodeOrder;
            var numCodes = 19;
            while (numCodes > 4 && codeLengths[order[numCodes - 1]] == 0)
                numCodes--;
            writer.Write((uint)(numCodes - 4), 4);
            for (var i = 0; i < numCodes; i++)
                writer.Write(codeLengths[order[i]], 3);
            writer.Write(0, 1); // all symbols follow

            for (var t = 0; t < tokenCount; t++)
            {
                var token = tokens[t];
                var symbol = token & 0xFF;
                if (usedCodes > 1)
                    writer.Write(codeCodes[symbol], codeLengths[symbol]);
                switch (symbol)
                {
                    case 16:
                        writer.Write((uint)(token >> 8), 2);
                        break;
                    case 17:
                        writer.Write((uint)(token >> 8), 3);
                        break;
                    case 18:
                        writer.Write((uint)(token >> 8), 7);
                        break;
                }
            }
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(tokenBuffer);
        }
    }
}
