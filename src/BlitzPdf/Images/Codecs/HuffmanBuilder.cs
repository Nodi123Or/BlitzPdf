using System.Buffers;

namespace BlitzPdf.Images.Codecs;

/// <summary>Builds length-limited Huffman codes from symbol frequencies (shared by the JPEG and the WebP encoder).</summary>
internal static class HuffmanBuilder
{
    /// <summary>
    /// Code lengths for the frequencies: zero for unused symbols, one for a single used symbol, otherwise an optimal
    /// (Huffman) code. When the longest code exceeds <paramref name="maxLength"/> the small frequencies are raised
    /// and the code is built again, which costs very little compression.
    /// </summary>
    public static void BuildLengths(ReadOnlySpan<int> frequencies, Span<byte> lengths, int maxLength)
    {
        lengths.Clear();
        var n = frequencies.Length;
        var used = 0;
        var only = -1;
        for (var i = 0; i < n; i++)
        {
            if (frequencies[i] > 0)
            {
                used++;
                only = i;
            }
        }
        if (used == 0)
            return;
        if (used == 1)
        {
            lengths[only] = 1;
            return;
        }

        var pool = ArrayPool<long>.Shared;
        var intPool = ArrayPool<int>.Shared;
        var keys = pool.Rent(used);         // frequency << 16 | symbol: sorts by frequency, ties by symbol
        var weight = pool.Rent(2 * used);
        var parent = intPool.Rent(2 * used);
        try
        {
            for (long minimum = 1; ; minimum *= 2)
            {
                var k = 0;
                for (var i = 0; i < n; i++)
                {
                    if (frequencies[i] > 0)
                        keys[k++] = (Math.Max(frequencies[i], minimum) << 16) | (uint)i;
                }
                Array.Sort(keys, 0, used);

                // Two-queue merge: leaves 0..used-1 in sorted order, internal nodes are created in increasing weight.
                for (var i = 0; i < used; i++)
                    weight[i] = keys[i] >> 16;
                var leaf = 0;
                var node = used;
                var next = used;
                while (next < 2 * used - 1)
                {
                    long sum = 0;
                    for (var j = 0; j < 2; j++)
                    {
                        int pick;
                        if (leaf < used && (node >= next || weight[leaf] <= weight[node]))
                            pick = leaf++;
                        else
                            pick = node++;
                        sum += weight[pick];
                        parent[pick] = next;
                    }
                    weight[next++] = sum;
                }

                var root = 2 * used - 2;
                var tooLong = false;
                for (var i = 0; i < used; i++)
                {
                    var depth = 0;
                    for (var p = i; p != root; p = parent[p])
                        depth++;
                    if (depth > maxLength)
                    {
                        tooLong = true;
                        break;
                    }
                    lengths[(int)(keys[i] & 0xFFFF)] = (byte)depth;
                }
                if (!tooLong)
                    return;
            }
        }
        finally
        {
            pool.Return(keys);
            pool.Return(weight);
            intPool.Return(parent);
        }
    }

    /// <summary>Canonical codes (most significant bit first) for the code lengths.</summary>
    public static void AssignCodes(ReadOnlySpan<byte> lengths, Span<ushort> codes, int maxLength)
    {
        Span<int> count = stackalloc int[maxLength + 1];
        Span<int> next = stackalloc int[maxLength + 2];
        count.Clear();
        foreach (var length in lengths)
            count[length]++;
        count[0] = 0;
        var code = 0;
        for (var length = 1; length <= maxLength; length++)
        {
            code = (code + count[length - 1]) << 1;
            next[length] = code;
        }
        for (var i = 0; i < lengths.Length; i++)
            codes[i] = lengths[i] == 0 ? (ushort)0 : (ushort)next[lengths[i]]++;
    }

    /// <summary>Reverses the lowest <paramref name="length"/> bits (for bit streams written least significant bit first).</summary>
    public static ushort Reverse(ushort code, int length)
    {
        uint v = code;
        uint r = 0;
        for (var i = 0; i < length; i++)
        {
            r = (r << 1) | (v & 1);
            v >>= 1;
        }
        return (ushort)r;
    }
}
