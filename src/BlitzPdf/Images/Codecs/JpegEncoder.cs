using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace BlitzPdf.Images.Codecs;

/// <summary>
/// Baseline JPEG encoder (JFIF): the standard quantization tables scaled by the quality like libjpeg does, chroma
/// subsampling 4:2:0 below quality 90 and 4:4:4 from there on, Huffman tables computed for the image, and a
/// floating-point AAN forward DCT.
/// </summary>
internal static class JpegEncoder
{
    private static ReadOnlySpan<byte> ZigZag =>
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    private static ReadOnlySpan<byte> LuminanceQuant =>
    [
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77,
        24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101,
        72, 92, 95, 98, 112, 100, 103, 99,
    ];

    private static ReadOnlySpan<byte> ChrominanceQuant =>
    [
        17, 18, 24, 47, 99, 99, 99, 99,
        18, 21, 26, 66, 99, 99, 99, 99,
        24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
    ];

    private static ReadOnlySpan<float> AanScale => [1.0f, 1.387039845f, 1.306562965f, 1.175875602f, 1.0f, 0.785694958f, 0.541196100f, 0.275899379f];

    /// <summary>
    /// Encodes pixels as a JPEG file. <paramref name="channels"/>: 1 = grayscale, 3 = RGB, 4 = RGBA (alpha is ignored).
    /// <paramref name="quality"/>: 1–100.
    /// </summary>
    public static byte[] Encode(ReadOnlySpan<byte> pixels, int width, int height, int channels, int quality)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, 65535);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, 65535);
        if (channels is not (1 or 3 or 4))
            throw new ArgumentOutOfRangeException(nameof(channels));
        if (pixels.Length < (long)width * height * channels)
            throw new ArgumentException("The pixel buffer is smaller than width × height × channels bytes.", nameof(pixels));
        quality = Math.Clamp(quality, 1, 100);

        var gray = channels == 1;
        var subsample = !gray && quality < 90;
        var mcuSize = subsample ? 16 : 8;
        var mcusX = (width + mcuSize - 1) / mcuSize;
        var mcusY = (height + mcuSize - 1) / mcuSize;
        var paddedWidth = mcusX * mcuSize;
        var blocksPerMcu = gray ? 1 : subsample ? 6 : 3;

        // Quantization tables (natural order) and the divisors of the scaled DCT output.
        Span<byte> quantLuma = stackalloc byte[64];
        Span<byte> quantChroma = stackalloc byte[64];
        Span<float> divLuma = stackalloc float[64];
        Span<float> divChroma = stackalloc float[64];
        var scale = quality < 50 ? 5000 / quality : 200 - 2 * quality;
        var aan = AanScale;
        for (var i = 0; i < 64; i++)
        {
            quantLuma[i] = (byte)Math.Clamp((LuminanceQuant[i] * scale + 50) / 100, 1, 255);
            quantChroma[i] = (byte)Math.Clamp((ChrominanceQuant[i] * scale + 50) / 100, 1, 255);
            var factor = aan[i >> 3] * aan[i & 7] * 8f;
            divLuma[i] = 1f / (quantLuma[i] * factor);
            divChroma[i] = 1f / (quantChroma[i] * factor);
        }

        var totalBlocks = checked(mcusX * mcusY * blocksPerMcu);
        var coefficientArray = ArrayPool<short>.Shared.Rent(checked(totalBlocks * 64));
        var stripSize = paddedWidth * mcuSize;
        var floatPool = ArrayPool<float>.Shared;
        var yStrip = floatPool.Rent(stripSize);
        var cbStrip = gray ? null : floatPool.Rent(stripSize);
        var crStrip = gray ? null : floatPool.Rent(stripSize);
        try
        {
            var coefficients = coefficientArray.AsSpan(0, totalBlocks * 64);
            Span<float> block = stackalloc float[64];
            var at = 0;

            // ---- Pass 1: color conversion, DCT, quantization ----
            for (var my = 0; my < mcusY; my++)
            {
                for (var row = 0; row < mcuSize; row++)
                {
                    var sy = Math.Min(my * mcuSize + row, height - 1);
                    var source = pixels.Slice(sy * width * channels, width * channels);
                    var yRow = yStrip.AsSpan(row * paddedWidth, paddedWidth);
                    if (gray)
                    {
                        for (var x = 0; x < width; x++)
                            yRow[x] = source[x] - 128f;
                        yRow[width..].Fill(yRow[width - 1]);
                    }
                    else
                    {
                        var cbRow = cbStrip.AsSpan(row * paddedWidth, paddedWidth);
                        var crRow = crStrip.AsSpan(row * paddedWidth, paddedWidth);
                        for (int x = 0, s = 0; x < width; x++, s += channels)
                        {
                            float r = source[s], g = source[s + 1], b = source[s + 2];
                            yRow[x] = 0.299f * r + 0.587f * g + 0.114f * b - 128f;
                            cbRow[x] = -0.168735892f * r - 0.331264108f * g + 0.5f * b;
                            crRow[x] = 0.5f * r - 0.418687589f * g - 0.081312411f * b;
                        }
                        yRow[width..].Fill(yRow[width - 1]);
                        cbRow[width..].Fill(cbRow[width - 1]);
                        crRow[width..].Fill(crRow[width - 1]);
                    }
                }

                for (var mx = 0; mx < mcusX; mx++)
                {
                    if (subsample)
                    {
                        for (var b = 0; b < 4; b++)
                        {
                            LoadBlock(yStrip, paddedWidth, mx * 16 + (b & 1) * 8, (b >> 1) * 8, block);
                            ForwardDct(block);
                            Quantize(block, divLuma, coefficients.Slice(at, 64));
                            at += 64;
                        }
                        LoadAveraged(cbStrip!, paddedWidth, mx * 16, block);
                        ForwardDct(block);
                        Quantize(block, divChroma, coefficients.Slice(at, 64));
                        at += 64;
                        LoadAveraged(crStrip!, paddedWidth, mx * 16, block);
                        ForwardDct(block);
                        Quantize(block, divChroma, coefficients.Slice(at, 64));
                        at += 64;
                    }
                    else
                    {
                        LoadBlock(yStrip, paddedWidth, mx * 8, 0, block);
                        ForwardDct(block);
                        Quantize(block, divLuma, coefficients.Slice(at, 64));
                        at += 64;
                        if (!gray)
                        {
                            LoadBlock(cbStrip!, paddedWidth, mx * 8, 0, block);
                            ForwardDct(block);
                            Quantize(block, divChroma, coefficients.Slice(at, 64));
                            at += 64;
                            LoadBlock(crStrip!, paddedWidth, mx * 8, 0, block);
                            ForwardDct(block);
                            Quantize(block, divChroma, coefficients.Slice(at, 64));
                            at += 64;
                        }
                    }
                }
            }

            // ---- Statistics for the Huffman tables ----
            var lumaBlocks = gray ? 1 : subsample ? 4 : 1;
            Span<int> frequencies = stackalloc int[4 * 257];
            frequencies.Clear();
            var dcLumaFreq = frequencies[..257];
            var acLumaFreq = frequencies.Slice(257, 257);
            var dcChromaFreq = frequencies.Slice(514, 257);
            var acChromaFreq = frequencies.Slice(771, 257);
            Span<int> predictors = stackalloc int[3];
            predictors.Clear();
            at = 0;
            for (var m = 0; m < mcusX * mcusY; m++)
            {
                for (var b = 0; b < blocksPerMcu; b++, at += 64)
                {
                    var component = b < lumaBlocks ? 0 : b - lumaBlocks + 1;
                    if (component == 0)
                        CountBlock(coefficients.Slice(at, 64), ref predictors[0], dcLumaFreq, acLumaFreq);
                    else
                        CountBlock(coefficients.Slice(at, 64), ref predictors[component], dcChromaFreq, acChromaFreq);
                }
            }

            var dcLuma = new HuffmanTable(dcLumaFreq);
            var acLuma = new HuffmanTable(acLumaFreq);
            var dcChroma = gray ? null : new HuffmanTable(dcChromaFreq);
            var acChroma = gray ? null : new HuffmanTable(acChromaFreq);

            // ---- Headers ----
            var writer = new Writer(totalBlocks * 8 + 1024);
            try
            {
                writer.Bytes([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00]);
                WriteQuantTable(ref writer, 0, quantLuma);
                if (!gray)
                    WriteQuantTable(ref writer, 1, quantChroma);

                writer.Bytes([0xFF, 0xC0]);
                writer.UInt16(8 + 3 * (gray ? 1 : 3));
                writer.Byte(8);
                writer.UInt16(height);
                writer.UInt16(width);
                writer.Byte((byte)(gray ? 1 : 3));
                writer.Bytes([1, (byte)(subsample ? 0x22 : 0x11), 0]);
                if (!gray)
                    writer.Bytes([2, 0x11, 1, 3, 0x11, 1]);

                dcLuma.Write(ref writer, 0x00);
                acLuma.Write(ref writer, 0x10);
                dcChroma?.Write(ref writer, 0x01);
                acChroma?.Write(ref writer, 0x11);

                writer.Bytes([0xFF, 0xDA]);
                writer.UInt16(6 + 2 * (gray ? 1 : 3));
                writer.Byte((byte)(gray ? 1 : 3));
                writer.Bytes([1, 0x00]);
                if (!gray)
                    writer.Bytes([2, 0x11, 3, 0x11]);
                writer.Bytes([0, 63, 0]);

                // ---- Pass 2: entropy coding ----
                predictors.Clear();
                at = 0;
                for (var m = 0; m < mcusX * mcusY; m++)
                {
                    for (var b = 0; b < blocksPerMcu; b++, at += 64)
                    {
                        var component = b < lumaBlocks ? 0 : b - lumaBlocks + 1;
                        if (component == 0)
                            EncodeBlock(ref writer, coefficients.Slice(at, 64), ref predictors[0], dcLuma, acLuma);
                        else
                            EncodeBlock(ref writer, coefficients.Slice(at, 64), ref predictors[component], dcChroma!, acChroma!);
                    }
                }
                writer.FlushBits();
                writer.Bytes([0xFF, 0xD9]);
                return writer.ToArray();
            }
            finally
            {
                writer.Dispose();
            }
        }
        finally
        {
            ArrayPool<short>.Shared.Return(coefficientArray);
            floatPool.Return(yStrip);
            if (cbStrip is not null)
                floatPool.Return(cbStrip);
            if (crStrip is not null)
                floatPool.Return(crStrip);
        }
    }

    private static void WriteQuantTable(ref Writer writer, int index, ReadOnlySpan<byte> table)
    {
        writer.Bytes([0xFF, 0xDB, 0x00, 0x43, (byte)index]);
        Span<byte> ordered = stackalloc byte[64];
        var zigzag = ZigZag;
        for (var i = 0; i < 64; i++)
            ordered[i] = table[zigzag[i]];
        writer.Bytes(ordered);
    }

    private static void LoadBlock(float[] strip, int stride, int x, int y, Span<float> block)
    {
        for (var row = 0; row < 8; row++)
            strip.AsSpan((y + row) * stride + x, 8).CopyTo(block.Slice(row * 8, 8));
    }

    /// <summary>An 8 × 8 block that averages 2 × 2 samples of a 16 × 16 area.</summary>
    private static void LoadAveraged(float[] strip, int stride, int x, Span<float> block)
    {
        for (var row = 0; row < 8; row++)
        {
            var upper = strip.AsSpan(2 * row * stride + x, 16);
            var lower = strip.AsSpan((2 * row + 1) * stride + x, 16);
            var target = block.Slice(row * 8, 8);
            for (var i = 0; i < 8; i++)
                target[i] = (upper[2 * i] + upper[2 * i + 1] + lower[2 * i] + lower[2 * i + 1]) * 0.25f;
        }
    }

    /// <summary>AAN forward DCT in place; the output is scaled by 8 and the AAN factors (see the divisors).</summary>
    private static void ForwardDct(Span<float> d)
    {
        // Rows.
        for (var i = 0; i < 64; i += 8)
        {
            var s = d.Slice(i, 8);
            var tmp0 = s[0] + s[7];
            var tmp7 = s[0] - s[7];
            var tmp1 = s[1] + s[6];
            var tmp6 = s[1] - s[6];
            var tmp2 = s[2] + s[5];
            var tmp5 = s[2] - s[5];
            var tmp3 = s[3] + s[4];
            var tmp4 = s[3] - s[4];

            var tmp10 = tmp0 + tmp3;
            var tmp13 = tmp0 - tmp3;
            var tmp11 = tmp1 + tmp2;
            var tmp12 = tmp1 - tmp2;
            s[0] = tmp10 + tmp11;
            s[4] = tmp10 - tmp11;
            var z1 = (tmp12 + tmp13) * 0.707106781f;
            s[2] = tmp13 + z1;
            s[6] = tmp13 - z1;

            tmp10 = tmp4 + tmp5;
            tmp11 = tmp5 + tmp6;
            tmp12 = tmp6 + tmp7;
            var z5 = (tmp10 - tmp12) * 0.382683433f;
            var z2 = 0.541196100f * tmp10 + z5;
            var z4 = 1.306562965f * tmp12 + z5;
            var z3 = tmp11 * 0.707106781f;
            var z11 = tmp7 + z3;
            var z13 = tmp7 - z3;
            s[5] = z13 + z2;
            s[3] = z13 - z2;
            s[1] = z11 + z4;
            s[7] = z11 - z4;
        }

        // Columns.
        for (var i = 0; i < 8; i++)
        {
            var tmp0 = d[i] + d[56 + i];
            var tmp7 = d[i] - d[56 + i];
            var tmp1 = d[8 + i] + d[48 + i];
            var tmp6 = d[8 + i] - d[48 + i];
            var tmp2 = d[16 + i] + d[40 + i];
            var tmp5 = d[16 + i] - d[40 + i];
            var tmp3 = d[24 + i] + d[32 + i];
            var tmp4 = d[24 + i] - d[32 + i];

            var tmp10 = tmp0 + tmp3;
            var tmp13 = tmp0 - tmp3;
            var tmp11 = tmp1 + tmp2;
            var tmp12 = tmp1 - tmp2;
            d[i] = tmp10 + tmp11;
            d[32 + i] = tmp10 - tmp11;
            var z1 = (tmp12 + tmp13) * 0.707106781f;
            d[16 + i] = tmp13 + z1;
            d[48 + i] = tmp13 - z1;

            tmp10 = tmp4 + tmp5;
            tmp11 = tmp5 + tmp6;
            tmp12 = tmp6 + tmp7;
            var z5 = (tmp10 - tmp12) * 0.382683433f;
            var z2 = 0.541196100f * tmp10 + z5;
            var z4 = 1.306562965f * tmp12 + z5;
            var z3 = tmp11 * 0.707106781f;
            var z11 = tmp7 + z3;
            var z13 = tmp7 - z3;
            d[40 + i] = z13 + z2;
            d[24 + i] = z13 - z2;
            d[8 + i] = z11 + z4;
            d[56 + i] = z11 - z4;
        }
    }

    /// <summary>Divides by the quantization steps and stores the result in zigzag order.</summary>
    private static void Quantize(ReadOnlySpan<float> block, ReadOnlySpan<float> divisors, Span<short> output)
    {
        var zigzag = ZigZag;
        for (var i = 0; i < 64; i++)
        {
            int z = zigzag[i];
            var v = block[z] * divisors[z];
            // Baseline Huffman coding has no symbols for larger values (they cannot occur for 8-bit samples, rounding aside).
            output[i] = (short)Math.Clamp((int)(v + (v >= 0 ? 0.5f : -0.5f)), -1023, 1023);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int BitLength(int value) => 32 - BitOperations.LeadingZeroCount((uint)Math.Abs(value));

    private static void CountBlock(ReadOnlySpan<short> block, ref int predictor, Span<int> dcFrequency, Span<int> acFrequency)
    {
        var diff = block[0] - predictor;
        predictor = block[0];
        dcFrequency[BitLength(diff)]++;
        var run = 0;
        for (var k = 1; k < 64; k++)
        {
            int v = block[k];
            if (v == 0)
            {
                run++;
                continue;
            }
            while (run > 15)
            {
                acFrequency[0xF0]++;
                run -= 16;
            }
            acFrequency[(run << 4) | BitLength(v)]++;
            run = 0;
        }
        if (run > 0)
            acFrequency[0]++;
    }

    private static void EncodeBlock(ref Writer writer, ReadOnlySpan<short> block, ref int predictor, HuffmanTable dc, HuffmanTable ac)
    {
        var diff = block[0] - predictor;
        predictor = block[0];
        var bits = BitLength(diff);
        writer.Bits(dc.Codes[bits], dc.Sizes[bits]);
        if (bits != 0)
            writer.Bits((uint)(diff < 0 ? diff - 1 : diff) & ((1u << bits) - 1), bits);

        var run = 0;
        for (var k = 1; k < 64; k++)
        {
            int v = block[k];
            if (v == 0)
            {
                run++;
                continue;
            }
            while (run > 15)
            {
                writer.Bits(ac.Codes[0xF0], ac.Sizes[0xF0]);
                run -= 16;
            }
            bits = BitLength(v);
            var symbol = (run << 4) | bits;
            writer.Bits(ac.Codes[symbol], ac.Sizes[symbol]);
            writer.Bits((uint)(v < 0 ? v - 1 : v) & ((1u << bits) - 1), bits);
            run = 0;
        }
        if (run > 0)
            writer.Bits(ac.Codes[0], ac.Sizes[0]);
    }

    /// <summary>A Huffman table computed from the symbol frequencies (at most 16 bits, no code of all ones).</summary>
    private sealed class HuffmanTable
    {
        public readonly ushort[] Codes = new ushort[257];
        public readonly byte[] Sizes = new byte[257];
        private readonly byte[] _counts = new byte[17];
        private readonly byte[] _values;

        public HuffmanTable(ReadOnlySpan<int> frequencies)
        {
            // Symbol 256 is a placeholder that takes the code of all ones, which JPEG does not allow.
            Span<int> f = stackalloc int[257];
            frequencies[..256].CopyTo(f);
            f[256] = 1;
            var any = false;
            for (var i = 0; i < 256; i++)
                any |= f[i] != 0;
            if (!any)
                f[0] = 1;
            HuffmanBuilder.BuildLengths(f, Sizes, 16);

            var max = 0;
            for (var i = 0; i < 256; i++)
                max = Math.Max(max, Sizes[i]);
            if (Sizes[256] < max)
            {
                // The placeholder must be among the longest codes: swap with one of them (same code lengths overall).
                for (var i = 255; i >= 0; i--)
                {
                    if (Sizes[i] == max)
                    {
                        (Sizes[i], Sizes[256]) = (Sizes[256], Sizes[i]);
                        break;
                    }
                }
            }
            HuffmanBuilder.AssignCodes(Sizes, Codes, 16);

            var total = 0;
            for (var i = 0; i < 256; i++)
            {
                if (Sizes[i] != 0)
                {
                    _counts[Sizes[i]]++;
                    total++;
                }
            }
            _values = new byte[total];
            var n = 0;
            for (var length = 1; length <= 16; length++)
            {
                for (var i = 0; i < 256; i++)
                {
                    if (Sizes[i] == length)
                        _values[n++] = (byte)i;
                }
            }
        }

        public void Write(ref Writer writer, byte id)
        {
            writer.Bytes([0xFF, 0xC4]);
            writer.UInt16(2 + 1 + 16 + _values.Length);
            writer.Byte(id);
            writer.Bytes(_counts.AsSpan(1, 16));
            writer.Bytes(_values);
        }
    }

    /// <summary>Output buffer with a bit writer (most significant bit first, 0xFF bytes are followed by a zero).</summary>
    private struct Writer : IDisposable
    {
        private byte[] _buffer;
        private int _length;
        private ulong _acc;
        private int _used;

        public Writer(int capacity)
        {
            _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(capacity, 1024));
        }

        private void Ensure(int count)
        {
            if (_length + count <= _buffer.Length)
                return;
            var bigger = ArrayPool<byte>.Shared.Rent(Math.Max(_buffer.Length * 2, _length + count));
            _buffer.AsSpan(0, _length).CopyTo(bigger);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = bigger;
        }

        public void Byte(byte value)
        {
            Ensure(1);
            _buffer[_length++] = value;
        }

        public void UInt16(int value)
        {
            Ensure(2);
            BinaryPrimitives.WriteUInt16BigEndian(_buffer.AsSpan(_length), (ushort)value);
            _length += 2;
        }

        public void Bytes(ReadOnlySpan<byte> values)
        {
            Ensure(values.Length);
            values.CopyTo(_buffer.AsSpan(_length));
            _length += values.Length;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Bits(uint value, int count)
        {
            _acc = (_acc << count) | value;
            _used += count;
            if (_used >= 32)
                Emit();
        }

        private void Emit()
        {
            Ensure(16);
            var buffer = _buffer;
            while (_used >= 8)
            {
                _used -= 8;
                var b = (byte)(_acc >> _used);
                buffer[_length++] = b;
                if (b == 0xFF)
                    buffer[_length++] = 0;
            }
        }

        /// <summary>Pads the last byte with ones.</summary>
        public void FlushBits()
        {
            if ((_used & 7) != 0)
            {
                var pad = 8 - (_used & 7);
                _acc = (_acc << pad) | ((1u << pad) - 1);
                _used += pad;
            }
            Emit();
        }

        public readonly byte[] ToArray() => _buffer.AsSpan(0, _length).ToArray();

        public void Dispose()
        {
            if (_buffer is not null)
                ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = null!;
        }
    }
}
