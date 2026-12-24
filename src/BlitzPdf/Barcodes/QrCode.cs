using System.Text;

namespace BlitzPdf.Barcodes;

/// <summary>QR code error correction level (how much of the symbol may be damaged).</summary>
public enum QrErrorCorrection
{
    /// <summary>~7 %.</summary>
    Low,

    /// <summary>~15 % (default).</summary>
    Medium,

    /// <summary>~25 %.</summary>
    Quartile,

    /// <summary>~30 %.</summary>
    High,
}

/// <summary>
/// QR code (ISO/IEC 18004), own encoder: numeric, alphanumeric and byte (UTF-8, with ECI) modes,
/// versions 1–40, Reed–Solomon error correction, mask selection by the standard's penalty scores.
/// </summary>
public sealed class QrCode
{
    private readonly bool[] _modules;

    private QrCode(int version, QrErrorCorrection errorCorrection, int mask, bool[] modules)
    {
        Version = version;
        ErrorCorrection = errorCorrection;
        Mask = mask;
        Size = version * 4 + 17;
        _modules = modules;
    }

    /// <summary>Version (1–40); the size is <c>4 · version + 17</c> modules.</summary>
    public int Version { get; }

    /// <summary>Number of modules per side (without the quiet zone).</summary>
    public int Size { get; }

    /// <summary>Error correction level of the symbol.</summary>
    public QrErrorCorrection ErrorCorrection { get; }

    /// <summary>The selected mask (0–7).</summary>
    public int Mask { get; }

    /// <summary>Whether the module (column <paramref name="x"/>, row <paramref name="y"/>) is dark.</summary>
    public bool this[int x, int y] => x >= 0 && y >= 0 && x < Size && y < Size && _modules[y * Size + x];

    /// <summary>Encodes text into the smallest version that fits it at the given correction level.</summary>
    /// <exception cref="ArgumentException">The text is too long for QR version 40.</exception>
    public static QrCode Encode(string text, QrErrorCorrection errorCorrection = QrErrorCorrection.Medium)
    {
        ArgumentNullException.ThrowIfNull(text);
        var segment = Segment.For(text);

        var version = 1;
        int dataBits;
        while (true)
        {
            var capacity = DataCodewords(version, errorCorrection) * 8;
            dataBits = segment.BitLength(version);
            if (dataBits <= capacity)
                break;
            if (++version > 40)
                throw new ArgumentException($"The text is too long for a QR code ({text.Length} characters, level {errorCorrection}).", nameof(text));
        }

        // Data: mode + character count + content, terminator, padding to a byte and 0xEC/0x11.
        var bits = new BitWriter();
        segment.Write(bits, version);
        var capacityBits = DataCodewords(version, errorCorrection) * 8;
        bits.Append(0, Math.Min(4, capacityBits - bits.Length));
        bits.Append(0, (8 - bits.Length % 8) % 8);
        for (var pad = 0xEC; bits.Length < capacityBits; pad ^= 0xEC ^ 0x11)
            bits.Append(pad, 8);

        var codewords = AddErrorCorrectionAndInterleave(bits.ToBytes(), version, errorCorrection);
        return Build(version, errorCorrection, codewords);
    }

    // ---- Segments --------------------------------------------------------------------------------

    private const string Alphanumeric = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";

    private sealed class Segment(int mode, int count, Action<BitWriter> writeData, int dataBits, bool utf8Eci)
    {
        private const int Numeric = 1, AlphaNumeric = 2, Byte = 4;

        public static Segment For(string text)
        {
            if (text.All(char.IsAsciiDigit))
            {
                return new Segment(Numeric, text.Length, w =>
                {
                    for (var i = 0; i < text.Length; i += 3)
                    {
                        var n = Math.Min(3, text.Length - i);
                        w.Append(int.Parse(text.AsSpan(i, n), System.Globalization.CultureInfo.InvariantCulture), n * 3 + 1);
                    }
                }, text.Length / 3 * 10 + (text.Length % 3) switch { 1 => 4, 2 => 7, _ => 0 }, false);
            }
            if (text.All(c => Alphanumeric.Contains(c)))
            {
                return new Segment(AlphaNumeric, text.Length, w =>
                {
                    var i = 0;
                    for (; i + 1 < text.Length; i += 2)
                        w.Append(Alphanumeric.IndexOf(text[i]) * 45 + Alphanumeric.IndexOf(text[i + 1]), 11);
                    if (i < text.Length)
                        w.Append(Alphanumeric.IndexOf(text[i]), 6);
                }, text.Length / 2 * 11 + text.Length % 2 * 6, false);
            }
            var bytes = Encoding.UTF8.GetBytes(text);
            // ECI 26 (UTF-8) only when the text is not pure ASCII: readers then know the encoding for sure.
            var eci = bytes.Length != text.Length;
            return new Segment(Byte, bytes.Length, w =>
            {
                foreach (var b in bytes)
                    w.Append(b, 8);
            }, bytes.Length * 8, eci);
        }

        private int CountBits(int version)
        {
            var range = version <= 9 ? 0 : version <= 26 ? 1 : 2;
            return mode switch
            {
                Numeric => (int[])[10, 12, 14],
                AlphaNumeric => [9, 11, 13],
                _ => [8, 16, 16],
            } is var table ? table[range] : 0;
        }

        public int BitLength(int version)
        {
            var countBits = CountBits(version);
            return count >= 1 << countBits ? int.MaxValue / 2 : (utf8Eci ? 12 : 0) + 4 + countBits + dataBits;
        }

        public void Write(BitWriter w, int version)
        {
            if (utf8Eci)
            {
                w.Append(0b0111, 4);
                w.Append(26, 8);
            }
            w.Append(mode, 4);
            w.Append(count, CountBits(version));
            writeData(w);
        }
    }

    private sealed class BitWriter
    {
        private readonly List<bool> _bits = [];

        public int Length => _bits.Count;

        public void Append(int value, int length)
        {
            for (var i = length - 1; i >= 0; i--)
                _bits.Add((value >> i & 1) != 0);
        }

        public byte[] ToBytes()
        {
            var result = new byte[_bits.Count / 8];
            for (var i = 0; i < _bits.Count; i++)
                if (_bits[i])
                    result[i >> 3] |= (byte)(0x80 >> (i & 7));
            return result;
        }
    }

    // ---- Capacity (tables from the standard) -------------------------------------------------------

    private static readonly sbyte[][] EccCodewordsPerBlock =
    [
        // L
        [-1, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
        // M
        [-1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28],
        // Q
        [-1, 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30, 28, 30, 30, 30, 30, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
        // H
        [-1, 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28, 30, 24, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
    ];

    private static readonly sbyte[][] ErrorCorrectionBlocks =
    [
        [-1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8, 8, 9, 9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 24, 25],
        [-1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49],
        [-1, 1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20, 23, 23, 25, 27, 29, 34, 34, 35, 38, 40, 43, 45, 48, 51, 53, 56, 59, 62, 65, 68],
        [-1, 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25, 25, 34, 30, 32, 35, 37, 40, 42, 45, 48, 51, 54, 57, 60, 63, 66, 70, 74, 77, 81],
    ];

    /// <summary>Number of modules for data + error correction (everything except function patterns and format/version information).</summary>
    private static int RawDataModules(int version)
    {
        var result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var alignments = version / 7 + 2;
            result -= (25 * alignments - 10) * alignments - 55;
            if (version >= 7)
                result -= 36;
        }
        return result;
    }

    private static int DataCodewords(int version, QrErrorCorrection ecc) =>
        RawDataModules(version) / 8 - EccCodewordsPerBlock[(int)ecc][version] * ErrorCorrectionBlocks[(int)ecc][version];

    // ---- Reed–Solomon (GF(256), polynomial 0x11D) ----------------------------------------------------

    private static byte[] AddErrorCorrectionAndInterleave(byte[] data, int version, QrErrorCorrection ecc)
    {
        int blocks = ErrorCorrectionBlocks[(int)ecc][version], eccLength = EccCodewordsPerBlock[(int)ecc][version];
        var rawCodewords = RawDataModules(version) / 8;
        var shortBlocks = blocks - rawCodewords % blocks;
        var shortBlockLength = rawCodewords / blocks;

        var divisor = ReedSolomonDivisor(eccLength);
        var blockData = new byte[blocks][];
        var blockEcc = new byte[blocks][];
        for (int i = 0, k = 0; i < blocks; i++)
        {
            var length = shortBlockLength - eccLength + (i < shortBlocks ? 0 : 1);
            blockData[i] = data[k..(k + length)];
            k += length;
            blockEcc[i] = ReedSolomonRemainder(blockData[i], divisor);
        }

        // Interleaving: the i-th byte of each block in turn (short blocks lack the last data byte), then error correction.
        var result = new byte[rawCodewords];
        var n = 0;
        for (var i = 0; i < shortBlockLength - eccLength + 1; i++)
            for (var j = 0; j < blocks; j++)
                if (i < blockData[j].Length)
                    result[n++] = blockData[j][i];
        for (var i = 0; i < eccLength; i++)
            for (var j = 0; j < blocks; j++)
                result[n++] = blockEcc[j][i];
        return result;
    }

    private static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < result.Length; j++)
            {
                result[j] = Multiply(result[j], root);
                if (j + 1 < result.Length)
                    result[j] ^= result[j + 1];
            }
            root = Multiply(root, 0x02);
        }
        return result;
    }

    private static byte[] ReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++)
                result[i] ^= Multiply(divisor[i], factor);
        }
        return result;
    }

    private static byte Multiply(int x, int y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = z << 1 ^ (z >> 7) * 0x11D;
            z ^= (y >> i & 1) * x;
        }
        return (byte)z;
    }

    // ---- Matrix -------------------------------------------------------------------------------------

    private static QrCode Build(int version, QrErrorCorrection ecc, byte[] codewords)
    {
        var size = version * 4 + 17;
        var modules = new bool[size * size];
        var function = new bool[size * size];

        void Set(int x, int y, bool dark)
        {
            modules[y * size + x] = dark;
            function[y * size + x] = true;
        }

        // Timing lines, then finder patterns (with separators), then alignment patterns.
        for (var i = 0; i < size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        foreach (var (cx, cy) in new[] { (3, 3), (size - 4, 3), (3, size - 4) })
        {
            for (var dy = -4; dy <= 4; dy++)
            {
                for (var dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (x < 0 || y < 0 || x >= size || y >= size)
                        continue;
                    var distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    Set(x, y, distance != 2 && distance != 4);
                }
            }
        }
        var positions = AlignmentPositions(version, size);
        for (var i = 0; i < positions.Length; i++)
        {
            for (var j = 0; j < positions.Length; j++)
            {
                if (i == 0 && j == 0 || i == 0 && j == positions.Length - 1 || i == positions.Length - 1 && j == 0)
                    continue; // overlaps a finder
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                        Set(positions[i] + dx, positions[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        }
        DrawFormat(0, ecc, size, Set); // reserves the positions; the real value comes after the mask is chosen
        DrawVersion(version, size, Set);

        // Data zig-zags from the bottom right corner, two columns at a time, skipping the vertical timing line.
        var bit = 0;
        var totalBits = codewords.Length * 8;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;
            for (var vertical = 0; vertical < size; vertical++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = (right + 1 & 2) == 0;
                    var y = upward ? size - 1 - vertical : vertical;
                    if (function[y * size + x] || bit >= totalBits)
                        continue;
                    modules[y * size + x] = (codewords[bit >> 3] >> (7 - (bit & 7)) & 1) != 0;
                    bit++;
                }
            }
        }

        // Best mask: fewest penalty points (ISO/IEC 18004, 7.8.3).
        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            ApplyMask(mask, modules, function, size);
            DrawFormat(mask, ecc, size, Set);
            var penalty = Penalty(modules, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
            ApplyMask(mask, modules, function, size); // XOR restores the original
        }
        ApplyMask(bestMask, modules, function, size);
        DrawFormat(bestMask, ecc, size, Set);
        return new QrCode(version, ecc, bestMask, modules);
    }

    private static int[] AlignmentPositions(int version, int size)
    {
        if (version == 1)
            return [];
        var count = version / 7 + 2;
        var step = version == 32 ? 26 : (version * 4 + count * 2 + 1) / (count * 2 - 2) * 2;
        var result = new int[count];
        result[0] = 6;
        for (int i = count - 1, pos = size - 7; i >= 1; i--, pos -= step)
            result[i] = pos;
        return result;
    }

    private static void DrawFormat(int mask, QrErrorCorrection ecc, int size, Action<int, int, bool> set)
    {
        var eccBits = ecc switch { QrErrorCorrection.Low => 1, QrErrorCorrection.Medium => 0, QrErrorCorrection.Quartile => 3, _ => 2 };
        var data = eccBits << 3 | mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
            rem = rem << 1 ^ (rem >> 9) * 0x537;
        var bits = (data << 10 | rem) ^ 0x5412;
        bool Bit(int i) => (bits >> i & 1) != 0;

        for (var i = 0; i <= 5; i++)
            set(8, i, Bit(i));
        set(8, 7, Bit(6));
        set(8, 8, Bit(7));
        set(7, 8, Bit(8));
        for (var i = 9; i < 15; i++)
            set(14 - i, 8, Bit(i));

        for (var i = 0; i < 8; i++)
            set(size - 1 - i, 8, Bit(i));
        for (var i = 8; i < 15; i++)
            set(8, size - 15 + i, Bit(i));
        set(8, size - 8, true); // dark module
    }

    private static void DrawVersion(int version, int size, Action<int, int, bool> set)
    {
        if (version < 7)
            return;
        var rem = version;
        for (var i = 0; i < 12; i++)
            rem = rem << 1 ^ (rem >> 11) * 0x1F25;
        var bits = version << 12 | rem;
        for (var i = 0; i < 18; i++)
        {
            var dark = (bits >> i & 1) != 0;
            int a = size - 11 + i % 3, b = i / 3;
            set(a, b, dark);
            set(b, a, dark);
        }
    }

    private static void ApplyMask(int mask, bool[] modules, bool[] function, int size)
    {
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (function[y * size + x])
                    continue;
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                };
                if (invert)
                    modules[y * size + x] ^= true;
            }
        }
    }

    /// <summary>Penalty points: same-color runs, 2×2 blocks, finder-like patterns, ratio of dark modules.</summary>
    private static int Penalty(bool[] m, int size)
    {
        var penalty = 0;
        bool At(int x, int y) => m[y * size + x];

        for (var pass = 0; pass < 2; pass++)
        {
            for (var a = 0; a < size; a++)
            {
                var run = 1;
                for (var b = 1; b <= size; b++)
                {
                    var same = b < size && (pass == 0 ? At(b, a) == At(b - 1, a) : At(a, b) == At(a, b - 1));
                    if (same)
                    {
                        run++;
                        continue;
                    }
                    if (run >= 5)
                        penalty += 3 + run - 5;
                    run = 1;
                }

                // 1:1:3:1:1 pattern with 4 light modules on one side (outside the symbol is light).
                for (var b = -4; b < size; b++)
                {
                    bool Dark(int i)
                    {
                        var p = b + i;
                        return p >= 0 && p < size && (pass == 0 ? At(p, a) : At(a, p));
                    }
                    if (Dark(0) && !Dark(1) && Dark(2) && Dark(3) && Dark(4) && !Dark(5) && Dark(6))
                    {
                        if (!Dark(-1) && !Dark(-2) && !Dark(-3) && !Dark(-4) || !Dark(7) && !Dark(8) && !Dark(9) && !Dark(10))
                            penalty += 40;
                    }
                }
            }
        }

        for (var y = 0; y < size - 1; y++)
            for (var x = 0; x < size - 1; x++)
                if (At(x, y) == At(x + 1, y) && At(x, y) == At(x, y + 1) && At(x, y) == At(x + 1, y + 1))
                    penalty += 3;

        var dark = m.Count(v => v);
        var total = size * size;
        var k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        return penalty + k * 10;
    }
}
