using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace BlitzPdf.Images.Codecs;

/// <summary>
/// Decoder for VP8L, the lossless WebP format: prefix (Huffman) codes with meta code groups, LZ77 backward
/// references with the two-dimensional distance codes, the color cache and all four transforms
/// (predictor, cross-color, subtract-green, color indexing with pixel packing).
/// </summary>
internal static class Vp8LDecoder
{
    private const int RootBits = 8;
    private const int MaxCodeLength = 15;
    private const int NumLengthCodes = 24;
    private const int NumDistanceCodes = 40;
    private const uint ArgbBlack = 0xFF000000u;

    private static ReadOnlySpan<byte> CodeLengthCodeOrder => [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    /// <summary>Distance codes 1–120 → (dy &lt;&lt; 4) | (8 - dx): the neighbourhood of the current pixel.</summary>
    private static ReadOnlySpan<byte> CodeToPlane =>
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

    private static ImageFormatException Error(string message) => new("WebP (VP8L): " + message);

    /// <summary>Bit reader, least significant bit first.</summary>
    private ref struct BitReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _pos;
        private ulong _value;
        private int _bits;

        public BitReader(ReadOnlySpan<byte> data)
        {
            _data = data;
        }

        /// <summary>Makes at least 56 bits available (fewer only at the end of the data, where zeros follow).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Fill()
        {
            if (_pos + 8 <= _data.Length)
            {
                _value |= BinaryPrimitives.ReadUInt64LittleEndian(_data.Slice(_pos, 8)) << _bits;
                _pos += (63 - _bits) >> 3;
                _bits |= 56;
            }
            else
            {
                FillSlow();
            }
        }

        private void FillSlow()
        {
            while (_bits <= 56 && _pos < _data.Length)
            {
                _value |= (ulong)_data[_pos++] << _bits;
                _bits += 8;
            }
        }

        /// <summary>The next bits without consuming them; valid after <see cref="Fill"/>.</summary>
        public readonly uint Peek => (uint)_value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Drop(int count)
        {
            if (count > _bits)
                throw Error("unexpected end of data.");
            _value >>= count;
            _bits -= count;
        }

        /// <summary>Reads up to 32 bits.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint ReadBits(int count)
        {
            if (count == 0)
                return 0;
            Fill();
            var v = (uint)(_value & ((1UL << count) - 1));
            Drop(count);
            return v;
        }
    }

    /// <summary>
    /// Prefix code tables: a root table of 2^8 entries per code followed by second-level tables for longer codes.
    /// An entry holds the code length in the low 8 bits and the symbol (or the offset of the second-level table) above.
    /// </summary>
    private sealed class HuffmanTables
    {
        public uint[] Entries = new uint[4096];
        public int Count;

        public Span<uint> Allocate(int size)
        {
            if (Count + size > Entries.Length)
                Array.Resize(ref Entries, Math.Max(Entries.Length * 2, Count + size));
            var span = Entries.AsSpan(Count, size);
            Count += size;
            return span;
        }

        /// <summary>Builds the table for the code lengths; returns the offset of its root table.</summary>
        public int Build(ReadOnlySpan<byte> lengths)
        {
            Span<int> count = stackalloc int[MaxCodeLength + 1];
            count.Clear();
            var symbols = 0;
            var last = 0;
            for (var i = 0; i < lengths.Length; i++)
            {
                if (lengths[i] > MaxCodeLength)
                    throw Error("invalid code length.");
                if (lengths[i] != 0)
                {
                    count[lengths[i]]++;
                    symbols++;
                    last = i;
                }
            }
            if (symbols == 0)
                throw Error("empty prefix code.");

            var start = Count;
            if (symbols == 1)
            {
                // A code with a single symbol takes no bits.
                Allocate(1 << RootBits).Fill((uint)last << 8);
                return start;
            }

            // The code must be complete.
            var open = 1;
            for (var len = 1; len <= MaxCodeLength; len++)
            {
                open = (open << 1) - count[len];
                if (open < 0)
                    throw Error("over-subscribed prefix code.");
            }
            if (open != 0)
                throw Error("incomplete prefix code.");

            // Symbols sorted by code length.
            Span<int> offset = stackalloc int[MaxCodeLength + 2];
            offset[1] = 0;
            for (var len = 1; len <= MaxCodeLength; len++)
                offset[len + 1] = offset[len] + count[len];
            var sortedArray = System.Buffers.ArrayPool<ushort>.Shared.Rent(symbols);
            var sorted = sortedArray.AsSpan(0, symbols);
            for (var i = 0; i < lengths.Length; i++)
            {
                if (lengths[i] != 0)
                    sorted[offset[lengths[i]]++] = (ushort)i;
            }

            Allocate(1 << RootBits);
            var key = 0; // the code, bit-reversed
            var s = 0;
            for (var len = 1; len <= RootBits; len++)
            {
                for (; count[len] > 0; count[len]--)
                {
                    Replicate(Entries.AsSpan(start, 1 << RootBits), key, 1 << len, ((uint)sorted[s++] << 8) | (uint)len);
                    key = NextKey(key, len);
                }
            }

            const int mask = (1 << RootBits) - 1;
            var low = -1;
            var tableStart = start;
            var tableSize = 1 << RootBits;
            for (var len = RootBits + 1; len <= MaxCodeLength; len++)
            {
                for (; count[len] > 0; count[len]--)
                {
                    if ((key & mask) != low)
                    {
                        var tableBits = NextTableBitSize(count, len);
                        tableSize = 1 << tableBits;
                        tableStart = Count;
                        Allocate(tableSize);
                        low = key & mask;
                        Entries[start + low] = ((uint)(tableStart - start - low) << 8) | (uint)(tableBits + RootBits);
                    }
                    Replicate(Entries.AsSpan(tableStart, tableSize), key >> RootBits, 1 << (len - RootBits), ((uint)sorted[s++] << 8) | (uint)(len - RootBits));
                    key = NextKey(key, len);
                }
            }
            System.Buffers.ArrayPool<ushort>.Shared.Return(sortedArray);
            return start;
        }

        private static void Replicate(Span<uint> table, int key, int step, uint entry)
        {
            for (var i = key; i < table.Length; i += step)
                table[i] = entry;
        }

        private static int NextKey(int key, int len)
        {
            var step = 1 << (len - 1);
            while ((key & step) != 0)
                step >>= 1;
            return step != 0 ? (key & (step - 1)) + step : key;
        }

        private static int NextTableBitSize(ReadOnlySpan<int> count, int len)
        {
            var left = 1 << (len - RootBits);
            while (len < MaxCodeLength)
            {
                left -= count[len];
                if (left <= 0)
                    break;
                len++;
                left <<= 1;
            }
            return len - RootBits;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadSymbol(uint[] table, int root, ref BitReader br)
    {
        var peek = br.Peek;
        var index = root + (int)(peek & 0xFF);
        var entry = table[index];
        var bits = (int)(entry & 0xFF);
        if (bits > RootBits)
        {
            br.Drop(RootBits);
            peek >>= RootBits;
            entry = table[index + (int)(entry >> 8) + (int)(peek & ((1u << (bits - RootBits)) - 1))];
            bits = (int)(entry & 0xFF);
        }
        br.Drop(bits);
        return (int)(entry >> 8);
    }

    private enum TransformType
    {
        Predictor = 0,
        CrossColor = 1,
        SubtractGreen = 2,
        ColorIndexing = 3,
    }

    private struct Transform
    {
        public TransformType Type;
        public int Bits;
        public int XSize;
        public uint[]? Data;
    }

    /// <summary>Reads the 5-byte header; false when the data is not a VP8L stream.</summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> data, out int width, out int height, out bool hasAlpha)
    {
        width = height = 0;
        hasAlpha = false;
        if (data.Length < 5 || data[0] != 0x2F)
            return false;
        var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[1..]);
        width = (int)(bits & 0x3FFF) + 1;
        height = (int)((bits >> 14) & 0x3FFF) + 1;
        hasAlpha = ((bits >> 28) & 1) != 0;
        return (bits >> 29) == 0;
    }

    /// <summary>Decodes a complete VP8L stream into RGBA (straight alpha).</summary>
    public static void Decode(ReadOnlySpan<byte> data, Span<byte> rgba, int width, int height)
    {
        if (!TryReadHeader(data, out var w, out var h, out _))
            throw Error("invalid header.");
        if (w != width || h != height)
            throw Error("the image size differs from the container.");
        var br = new BitReader(data[5..]);
        var argb = DecodeImageStream(ref br, width, height, true);
        var pixels = argb.AsSpan(0, width * height);
        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            // ARGB → R, G, B, A bytes.
            BinaryPrimitives.WriteUInt32LittleEndian(rgba.Slice(i * 4, 4), (p & 0xFF00FF00u) | ((p >> 16) & 0xFF) | ((p & 0xFF) << 16));
        }
    }

    /// <summary>Decodes the headerless VP8L stream of an ALPH chunk: the alpha values are in the green channel.</summary>
    public static void DecodeAlphaPlane(ReadOnlySpan<byte> data, int width, int height, Span<byte> alpha)
    {
        var br = new BitReader(data);
        var argb = DecodeImageStream(ref br, width, height, true);
        for (var i = 0; i < width * height; i++)
            alpha[i] = (byte)(argb[i] >> 8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SubSampleSize(int size, int bits) => (size + (1 << bits) - 1) >> bits;

    private static uint[] DecodeImageStream(ref BitReader br, int xsize, int ysize, bool isLevel0)
    {
        var transformXSize = xsize;
        Span<Transform> transforms = new Transform[4];
        var transformCount = 0;
        var seen = 0;

        if (isLevel0)
        {
            while (br.ReadBits(1) != 0)
            {
                var type = (TransformType)br.ReadBits(2);
                if ((seen & (1 << (int)type)) != 0)
                    throw Error("a transform is used twice.");
                seen |= 1 << (int)type;
                ref var t = ref transforms[transformCount++];
                t.Type = type;
                t.XSize = transformXSize;
                switch (type)
                {
                    case TransformType.Predictor:
                    case TransformType.CrossColor:
                        t.Bits = (int)br.ReadBits(3) + 2;
                        t.Data = DecodeImageStream(ref br, SubSampleSize(transformXSize, t.Bits), SubSampleSize(ysize, t.Bits), false);
                        break;
                    case TransformType.ColorIndexing:
                    {
                        var numColors = (int)br.ReadBits(8) + 1;
                        var bits = numColors > 16 ? 0 : numColors > 4 ? 1 : numColors > 2 ? 2 : 3;
                        t.Bits = bits;
                        var raw = DecodeImageStream(ref br, numColors, 1, false);
                        // The palette is delta-coded; indices beyond it give transparent black.
                        var palette = new uint[1 << (8 >> bits)];
                        uint previous = 0;
                        for (var i = 0; i < numColors; i++)
                        {
                            previous = AddPixels(raw[i], previous);
                            palette[i] = previous;
                        }
                        t.Data = palette;
                        transformXSize = SubSampleSize(transformXSize, bits);
                        break;
                    }
                }
            }
        }

        // Color cache.
        var cacheBits = 0;
        if (br.ReadBits(1) != 0)
        {
            cacheBits = (int)br.ReadBits(4);
            if (cacheBits is < 1 or > 11)
                throw Error("invalid color cache size.");
        }

        // Meta prefix codes.
        uint[]? entropyImage = null;
        var entropyBits = 0;
        var entropyWidth = 0;
        var groupCount = 1;
        if (isLevel0 && br.ReadBits(1) != 0)
        {
            entropyBits = (int)br.ReadBits(3) + 2;
            entropyWidth = SubSampleSize(transformXSize, entropyBits);
            var entropyHeight = SubSampleSize(ysize, entropyBits);
            entropyImage = DecodeImageStream(ref br, entropyWidth, entropyHeight, false);
            var count = entropyWidth * entropyHeight;
            for (var i = 0; i < count; i++)
            {
                var group = (int)((entropyImage[i] >> 8) & 0xFFFF);
                entropyImage[i] = (uint)group;
                if (group >= groupCount)
                    groupCount = group + 1;
            }
        }

        // Prefix codes: five per group (green + length + cache, red, blue, alpha, distance).
        var tables = new HuffmanTables();
        var roots = new int[groupCount * 5];
        var greenSize = 256 + NumLengthCodes + (cacheBits > 0 ? 1 << cacheBits : 0);
        var lengthsArray = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Max(greenSize, 256));
        try
        {
            for (var g = 0; g < groupCount; g++)
            {
                for (var j = 0; j < 5; j++)
                {
                    var alphabet = j == 0 ? greenSize : j == 4 ? NumDistanceCodes : 256;
                    var lengths = lengthsArray.AsSpan(0, alphabet);
                    ReadCodeLengths(ref br, lengths);
                    roots[g * 5 + j] = tables.Build(lengths);
                }
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(lengthsArray);
        }

        var pixels = new uint[transformXSize * ysize + 1]; // one spare entry: the predictor reads past the last pixel
        DecodePixels(ref br, pixels, transformXSize, ysize, tables.Entries, roots, entropyImage, entropyBits, entropyWidth, cacheBits);

        for (var i = transformCount - 1; i >= 0; i--)
        {
            ref var t = ref transforms[i];
            switch (t.Type)
            {
                case TransformType.Predictor:
                    InversePredictor(pixels, t.XSize, ysize, t.Data!, t.Bits);
                    break;
                case TransformType.CrossColor:
                    InverseCrossColor(pixels, t.XSize, ysize, t.Data!, t.Bits);
                    break;
                case TransformType.SubtractGreen:
                    AddGreen(pixels.AsSpan(0, t.XSize * ysize));
                    break;
                case TransformType.ColorIndexing:
                    pixels = InverseColorIndexing(pixels, t.XSize, ysize, t.Data!, t.Bits);
                    break;
            }
        }
        return pixels;
    }

    private static void ReadCodeLengths(ref BitReader br, Span<byte> lengths)
    {
        lengths.Clear();
        if (br.ReadBits(1) != 0)
        {
            // Simple code: one or two symbols.
            var numSymbols = (int)br.ReadBits(1) + 1;
            var first = (int)br.ReadBits(br.ReadBits(1) == 0 ? 1 : 8);
            lengths[first] = 1;
            if (numSymbols == 2)
                lengths[(int)br.ReadBits(8)] = 1;
            return;
        }

        Span<byte> codeLengthLengths = stackalloc byte[19];
        codeLengthLengths.Clear();
        var numCodes = (int)br.ReadBits(4) + 4;
        var order = CodeLengthCodeOrder;
        for (var i = 0; i < numCodes; i++)
            codeLengthLengths[order[i]] = (byte)br.ReadBits(3);

        var tables = new HuffmanTables { Entries = new uint[512] };
        var root = tables.Build(codeLengthLengths);

        var maxSymbol = lengths.Length;
        if (br.ReadBits(1) != 0)
        {
            var lengthBits = 2 + 2 * (int)br.ReadBits(3);
            maxSymbol = 2 + (int)br.ReadBits(lengthBits);
            if (maxSymbol > lengths.Length)
                throw Error("invalid code length count.");
        }

        var symbol = 0;
        var previous = 8;
        while (symbol < lengths.Length)
        {
            if (maxSymbol-- == 0)
                break;
            br.Fill();
            var code = ReadSymbol(tables.Entries, root, ref br);
            if (code < 16)
            {
                lengths[symbol++] = (byte)code;
                if (code != 0)
                    previous = code;
            }
            else
            {
                int repeat;
                var value = 0;
                switch (code)
                {
                    case 16:
                        repeat = 3 + (int)br.ReadBits(2);
                        value = previous;
                        break;
                    case 17:
                        repeat = 3 + (int)br.ReadBits(3);
                        break;
                    default:
                        repeat = 11 + (int)br.ReadBits(7);
                        break;
                }
                if (symbol + repeat > lengths.Length)
                    throw Error("invalid code lengths.");
                lengths.Slice(symbol, repeat).Fill((byte)value);
                symbol += repeat;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadPrefixValue(int prefix, ref BitReader br)
    {
        if (prefix < 4)
            return prefix + 1;
        var extraBits = (prefix - 2) >> 1;
        var offset = (2 + (prefix & 1)) << extraBits;
        return offset + (int)br.ReadBits(extraBits) + 1;
    }

    private static void DecodePixels(ref BitReader br, uint[] pixels, int width, int height, uint[] table, int[] roots,
        uint[]? entropyImage, int entropyBits, int entropyWidth, int cacheBits)
    {
        var end = width * height;
        var cache = cacheBits > 0 ? new uint[1 << cacheBits] : null;
        var cacheShift = 32 - cacheBits;
        var lastCached = 0;
        var lengthLimit = 256 + NumLengthCodes;
        var mask = entropyImage is null ? -1 : (1 << entropyBits) - 1;
        var pos = 0;
        int x = 0, y = 0;
        var group = 0;
        var needGroup = true;
        var codeToPlane = CodeToPlane;

        while (pos < end)
        {
            if (needGroup || (x & mask) == 0)
            {
                group = entropyImage is null ? 0 : (int)entropyImage[(y >> entropyBits) * entropyWidth + (x >> entropyBits)] * 5;
                needGroup = false;
            }
            br.Fill();
            var code = ReadSymbol(table, roots[group], ref br);
            if (code < 256)
            {
                var red = ReadSymbol(table, roots[group + 1], ref br);
                br.Fill();
                var blue = ReadSymbol(table, roots[group + 2], ref br);
                var alpha = ReadSymbol(table, roots[group + 3], ref br);
                pixels[pos++] = ((uint)alpha << 24) | ((uint)red << 16) | ((uint)code << 8) | (uint)blue;
                if (++x >= width)
                {
                    x = 0;
                    y++;
                }
            }
            else if (code < lengthLimit)
            {
                var length = ReadPrefixValue(code - 256, ref br);
                br.Fill();
                var distSymbol = ReadSymbol(table, roots[group + 4], ref br);
                var distCode = ReadPrefixValue(distSymbol, ref br);
                int dist;
                if (distCode > 120)
                {
                    dist = distCode - 120;
                }
                else
                {
                    int plane = codeToPlane[distCode - 1];
                    dist = (plane >> 4) * width + (8 - (plane & 0xF));
                    if (dist < 1)
                        dist = 1;
                }
                if (dist > pos || length > end - pos)
                    throw Error("invalid backward reference.");
                var src = pos - dist;
                if (dist >= length)
                {
                    pixels.AsSpan(src, length).CopyTo(pixels.AsSpan(pos, length));
                }
                else
                {
                    for (var i = 0; i < length; i++)
                        pixels[pos + i] = pixels[src + i];
                }
                pos += length;
                x += length;
                while (x >= width)
                {
                    x -= width;
                    y++;
                }
                needGroup = true;
            }
            else
            {
                if (cache is null)
                    throw Error("color cache symbol without a color cache.");
                var key = code - lengthLimit;
                while (lastCached < pos)
                {
                    var p = pixels[lastCached++];
                    cache[(p * 0x1E35A7BDu) >> cacheShift] = p;
                }
                pixels[pos++] = cache[key];
                if (++x >= width)
                {
                    x = 0;
                    y++;
                }
            }
        }
    }

    // ---- Inverse transforms ----------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint AddPixels(uint a, uint b)
    {
        var alphaGreen = (a & 0xFF00FF00u) + (b & 0xFF00FF00u);
        var redBlue = (a & 0x00FF00FFu) + (b & 0x00FF00FFu);
        return (alphaGreen & 0xFF00FF00u) | (redBlue & 0x00FF00FFu);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Average2(uint a, uint b) => (((a ^ b) & 0xFEFEFEFEu) >> 1) + (a & b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Clip255(uint a) => a < 256 ? a : ~a >> 24;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Sub3(int a, int b, int c) => Math.Abs(b - c) - Math.Abs(a - c);

    private static uint Select(uint a, uint b, uint c)
    {
        var paMinusPb =
            Sub3((int)(a >> 24), (int)(b >> 24), (int)(c >> 24)) +
            Sub3((int)((a >> 16) & 0xFF), (int)((b >> 16) & 0xFF), (int)((c >> 16) & 0xFF)) +
            Sub3((int)((a >> 8) & 0xFF), (int)((b >> 8) & 0xFF), (int)((c >> 8) & 0xFF)) +
            Sub3((int)(a & 0xFF), (int)(b & 0xFF), (int)(c & 0xFF));
        return paMinusPb <= 0 ? a : b;
    }

    private static uint ClampedAddSubtractFull(uint c0, uint c1, uint c2)
    {
        var a = Clip255((c0 >> 24) + (c1 >> 24) - (c2 >> 24));
        var r = Clip255(((c0 >> 16) & 0xFF) + ((c1 >> 16) & 0xFF) - ((c2 >> 16) & 0xFF));
        var g = Clip255(((c0 >> 8) & 0xFF) + ((c1 >> 8) & 0xFF) - ((c2 >> 8) & 0xFF));
        var b = Clip255((c0 & 0xFF) + (c1 & 0xFF) - (c2 & 0xFF));
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint AddSubtractHalf(int a, int b) => Clip255((uint)(a + (a - b) / 2));

    private static uint ClampedAddSubtractHalf(uint c0, uint c1, uint c2)
    {
        var ave = Average2(c0, c1);
        var a = AddSubtractHalf((int)(ave >> 24), (int)(c2 >> 24));
        var r = AddSubtractHalf((int)((ave >> 16) & 0xFF), (int)((c2 >> 16) & 0xFF));
        var g = AddSubtractHalf((int)((ave >> 8) & 0xFF), (int)((c2 >> 8) & 0xFF));
        var b = AddSubtractHalf((int)(ave & 0xFF), (int)(c2 & 0xFF));
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    private static void InversePredictor(uint[] pixels, int width, int height, uint[] data, int bits)
    {
        // First row: black for the first pixel, then the left neighbour.
        pixels[0] = AddPixels(pixels[0], ArgbBlack);
        for (var x = 1; x < width; x++)
            pixels[x] = AddPixels(pixels[x], pixels[x - 1]);

        var blockWidth = 1 << bits;
        var tilesPerRow = SubSampleSize(width, bits);
        for (var y = 1; y < height; y++)
        {
            var row = y * width;
            // First pixel of a row: the pixel above.
            pixels[row] = AddPixels(pixels[row], pixels[row - width]);
            var modes = (y >> bits) * tilesPerRow;
            var x = 1;
            while (x < width)
            {
                var mode = (int)((data[modes + (x >> bits)] >> 8) & 0xF);
                var xEnd = Math.Min((x & ~(blockWidth - 1)) + blockWidth, width);
                PredictRun(pixels, row + x, row + xEnd, width, mode);
                x = xEnd;
            }
        }
    }

    private static void PredictRun(uint[] p, int from, int to, int w, int mode)
    {
        // p[i - 1] is the left pixel L, p[i - w] the top T, p[i - w - 1] the top-left TL and p[i - w + 1] the top-right TR.
        switch (mode)
        {
            case 1:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], p[i - 1]);
                break;
            case 2:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], p[i - w]);
                break;
            case 3:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], p[i - w + 1]);
                break;
            case 4:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], p[i - w - 1]);
                break;
            case 5:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], Average2(Average2(p[i - 1], p[i - w + 1]), p[i - w]));
                break;
            case 6:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], Average2(p[i - 1], p[i - w - 1]));
                break;
            case 7:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], Average2(p[i - 1], p[i - w]));
                break;
            case 8:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], Average2(p[i - w - 1], p[i - w]));
                break;
            case 9:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], Average2(p[i - w], p[i - w + 1]));
                break;
            case 10:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], Average2(Average2(p[i - 1], p[i - w - 1]), Average2(p[i - w], p[i - w + 1])));
                break;
            case 11:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], Select(p[i - w], p[i - 1], p[i - w - 1]));
                break;
            case 12:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], ClampedAddSubtractFull(p[i - 1], p[i - w], p[i - w - 1]));
                break;
            case 13:
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], ClampedAddSubtractHalf(p[i - 1], p[i - w], p[i - w - 1]));
                break;
            default: // 0 and the unused modes 14 and 15
                for (var i = from; i < to; i++)
                    p[i] = AddPixels(p[i], ArgbBlack);
                break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ColorDelta(sbyte transform, sbyte color) => (transform * color) >> 5;

    private static void InverseCrossColor(uint[] pixels, int width, int height, uint[] data, int bits)
    {
        var blockWidth = 1 << bits;
        var tilesPerRow = SubSampleSize(width, bits);
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var codes = (y >> bits) * tilesPerRow;
            for (var x = 0; x < width;)
            {
                var code = data[codes + (x >> bits)];
                var greenToRed = (sbyte)code;
                var greenToBlue = (sbyte)(code >> 8);
                var redToBlue = (sbyte)(code >> 16);
                var xEnd = Math.Min(x + blockWidth, width);
                for (; x < xEnd; x++)
                {
                    var argb = pixels[row + x];
                    var green = (sbyte)(argb >> 8);
                    var red = (int)(argb >> 16) & 0xFF;
                    var blue = (int)argb & 0xFF;
                    red = (red + ColorDelta(greenToRed, green)) & 0xFF;
                    blue = (blue + ColorDelta(greenToBlue, green)) & 0xFF;
                    blue = (blue + ColorDelta(redToBlue, (sbyte)red)) & 0xFF;
                    pixels[row + x] = (argb & 0xFF00FF00u) | ((uint)red << 16) | (uint)blue;
                }
            }
        }
    }

    private static void AddGreen(Span<uint> pixels)
    {
        for (var i = 0; i < pixels.Length; i++)
        {
            var argb = pixels[i];
            var green = (argb >> 8) & 0xFF;
            var redBlue = ((argb & 0x00FF00FFu) + ((green << 16) | green)) & 0x00FF00FFu;
            pixels[i] = (argb & 0xFF00FF00u) | redBlue;
        }
    }

    private static uint[] InverseColorIndexing(uint[] pixels, int width, int height, uint[] palette, int bits)
    {
        if (bits == 0)
        {
            var count = width * height;
            for (var i = 0; i < count; i++)
                pixels[i] = palette[(pixels[i] >> 8) & 0xFF];
            return pixels;
        }

        var bitsPerPixel = 8 >> bits;
        var countMask = (1 << bits) - 1;
        var bitMask = (1u << bitsPerPixel) - 1;
        var output = new uint[width * height + 1];
        var src = 0;
        var dst = 0;
        for (var y = 0; y < height; y++)
        {
            uint packed = 0;
            for (var x = 0; x < width; x++)
            {
                if ((x & countMask) == 0)
                    packed = (pixels[src++] >> 8) & 0xFF;
                output[dst++] = palette[packed & bitMask];
                packed >>= bitsPerPixel;
            }
        }
        return output;
    }
}
