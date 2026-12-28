using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace BlitzPdf.Images.Codecs;

/// <summary>
/// JPEG decoder: baseline, extended sequential and progressive DCT with Huffman coding (8-bit samples), any sampling
/// factors, restart intervals, grayscale / YCbCr / RGB / CMYK / YCCK (Adobe marker) and the EXIF orientation.
/// The inverse DCT is the accurate integer one of libjpeg ("islow") and 2:1 chroma is upsampled with its triangle
/// filter, so the pixels agree with libjpeg-based decoders.
/// </summary>
internal ref struct JpegDecoder
{
    private static ReadOnlySpan<byte> ZigZag =>
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
        // Padding: a corrupted run may point past the block.
        63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63, 63,
    ];

    private sealed class HuffmanTable
    {
        /// <summary>For 9 bits of lookahead: (length &lt;&lt; 8) | symbol, 0 when the code is longer.</summary>
        public readonly ushort[] Lookup = new ushort[512];
        public readonly int[] MaxCode = new int[18];
        public readonly int[] ValueOffset = new int[17];
        public readonly byte[] Values = new byte[256];
    }

    private sealed class Component
    {
        public int Id, H, V, QuantIndex;
        public int DcTable, AcTable;
        public int DcPredictor;

        /// <summary>The scans with data of this component so far.</summary>
        public int Scans;

        /// <summary>Size in samples that belongs to the image, and the allocated size in blocks (whole MCUs).</summary>
        public int Width, Height, BlocksPerLine, BlocksPerColumn, AllocBlocksW, AllocBlocksH;

        public int Stride;
        public byte[] Plane = [];
        public short[]? Coefficients;
    }

    /// <summary>
    /// The most scans of one component. Every scan goes through the whole image, however little data it has. A baseline
    /// image needs one; a progressive one has about 10, and no more than some dozens with the most elaborate scripts.
    /// </summary>
    private const int MaxScans = 4, MaxProgressiveScans = 100;

    private readonly ReadOnlySpan<byte> _data;
    private int _pos;

    // Bit reader.
    private ulong _acc;
    private int _bitCount;
    private bool _markerHit;

    private readonly ushort[]?[] _quant = new ushort[4][];
    private readonly HuffmanTable?[] _dc = new HuffmanTable?[4];
    private readonly HuffmanTable?[] _ac = new HuffmanTable?[4];
    private Component[] _components = [];
    private int _width, _height, _maxH, _maxV, _mcusPerLine, _mcusPerColumn;
    private bool _progressive;
    private int _restartInterval;
    private bool _jfif, _adobe;
    private int _adobeTransform;
    private int _eobRun;

    private JpegDecoder(ReadOnlySpan<byte> data)
    {
        _data = data;
    }

    private static ImageFormatException Error(string message) => new("JPEG: " + message);

    /// <summary>Decodes to RGBA (alpha 255), without applying the EXIF orientation.</summary>
    public static byte[] Decode(ReadOnlySpan<byte> data, out int width, out int height)
    {
        var decoder = new JpegDecoder(data);
        return decoder.Run(out width, out height);
    }

    /// <summary>
    /// EXIF orientation (1–8) of a JPEG file, 1 when there is none. 1 = as stored, 2 = mirrored, 3 = rotated by 180°,
    /// 4 = flipped, 5 = transposed, 6 = to be rotated 90° clockwise, 7 = transverse, 8 = to be rotated 90° counter-clockwise.
    /// </summary>
    public static int ReadOrientation(ReadOnlySpan<byte> data)
    {
        var pos = 2;
        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF)
                return 1;
            var marker = data[pos + 1];
            if (marker == 0xFF)
            {
                pos++;
                continue;
            }
            pos += 2;
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
                continue;
            if (marker is 0xD9 or 0xDA)
                return 1;
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            if (length < 2 || pos + length > data.Length)
                return 1;
            if (marker == 0xE1)
            {
                var segment = data.Slice(pos + 2, length - 2);
                if (segment.Length >= 14 && segment[..6].SequenceEqual("Exif\0\0"u8))
                {
                    var orientation = ReadTiffOrientation(segment[6..]);
                    if (orientation != 0)
                        return orientation;
                }
            }
            pos += length;
        }
        return 1;
    }

    private static int ReadTiffOrientation(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8)
            return 0;
        bool little;
        if (tiff[0] == (byte)'I' && tiff[1] == (byte)'I')
            little = true;
        else if (tiff[0] == (byte)'M' && tiff[1] == (byte)'M')
            little = false;
        else
            return 0;
        var ifd = little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (ifd > (uint)tiff.Length - 2)
            return 0;
        var at = (int)ifd;
        int count = little ? BinaryPrimitives.ReadUInt16LittleEndian(tiff[at..]) : BinaryPrimitives.ReadUInt16BigEndian(tiff[at..]);
        at += 2;
        for (var i = 0; i < count && at + 12 <= tiff.Length; i++, at += 12)
        {
            var entry = tiff.Slice(at, 12);
            var tag = little ? BinaryPrimitives.ReadUInt16LittleEndian(entry) : BinaryPrimitives.ReadUInt16BigEndian(entry);
            if (tag != 0x0112)
                continue;
            int value = little ? BinaryPrimitives.ReadUInt16LittleEndian(entry[8..]) : BinaryPrimitives.ReadUInt16BigEndian(entry[8..]);
            return value is >= 1 and <= 8 ? value : 0;
        }
        return 0;
    }

    // ---- Markers ---------------------------------------------------------------------------

    private byte[] Run(out int width, out int height)
    {
        var data = _data;
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
            throw Error("not a JPEG file.");
        _pos = 2;
        var sawFrame = false;
        var sawScan = false;
        var done = false;

        while (!done)
        {
            // Find the next marker (fill bytes and stray data are skipped).
            while (_pos < data.Length && data[_pos] != 0xFF)
                _pos++;
            while (_pos < data.Length && data[_pos] == 0xFF)
                _pos++;
            if (_pos >= data.Length)
                break;
            var marker = data[_pos++];
            if (marker is 0x00 or 0x01 or (>= 0xD0 and <= 0xD8))
                continue;
            if (marker == 0xD9)
                break;

            if (_pos + 2 > data.Length)
                break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[_pos..]);
            if (length < 2 || _pos + length > data.Length)
            {
                if (sawScan)
                    break; // garbage after the image data
                throw Error("invalid segment length.");
            }
            var segment = data.Slice(_pos + 2, length - 2);
            _pos += length;

            switch (marker)
            {
                case 0xC0 or 0xC1 or 0xC2:
                    if (sawFrame)
                        throw Error("more than one frame.");
                    _progressive = marker == 0xC2;
                    ReadFrame(segment);
                    sawFrame = true;
                    break;
                case 0xC4:
                    ReadHuffmanTables(segment);
                    break;
                case 0xDB:
                    ReadQuantTables(segment);
                    break;
                case 0xDD:
                    if (segment.Length < 2)
                        throw Error("invalid DRI segment.");
                    _restartInterval = BinaryPrimitives.ReadUInt16BigEndian(segment);
                    break;
                case 0xDA:
                    if (!sawFrame)
                        throw Error("scan before the frame header.");
                    ReadScan(segment);
                    sawScan = true;
                    break;
                case 0xE0:
                    if (segment.Length >= 5 && segment[..5].SequenceEqual("JFIF\0"u8))
                        _jfif = true;
                    break;
                case 0xEE:
                    if (segment.Length >= 12 && segment[..5].SequenceEqual("Adobe"u8))
                    {
                        _adobe = true;
                        _adobeTransform = segment[11];
                    }
                    break;
                case >= 0xC3 and <= 0xCF when marker is not (0xC4 or 0xC8 or 0xCC):
                    throw Error(marker is 0xC3 or 0xC7 or 0xCB or 0xCF
                        ? "lossless JPEG is not supported."
                        : "arithmetic coding and hierarchical JPEG are not supported.");
            }
        }

        if (!sawFrame || !sawScan)
            throw Error("no image data.");
        if (_progressive)
            ReconstructProgressive();

        width = _width;
        height = _height;
        return ToRgba();
    }

    private void ReadFrame(ReadOnlySpan<byte> s)
    {
        if (s.Length < 6)
            throw Error("invalid SOF segment.");
        if (s[0] != 8)
            throw Error($"{s[0]}-bit samples are not supported.");
        _height = BinaryPrimitives.ReadUInt16BigEndian(s[1..]);
        _width = BinaryPrimitives.ReadUInt16BigEndian(s[3..]);
        int count = s[5];
        if (_width == 0 || _height == 0)
            throw Error("dimensions not found (DNL is not supported).");
        ResourceLimits.CheckImage("JPEG", _width, _height);
        if (count is not (1 or 3 or 4))
            throw Error($"{count} components are not supported.");
        if (s.Length < 6 + 3 * count)
            throw Error("invalid SOF segment.");

        _components = new Component[count];
        for (var i = 0; i < count; i++)
        {
            var c = new Component
            {
                Id = s[6 + 3 * i],
                H = s[7 + 3 * i] >> 4,
                V = s[7 + 3 * i] & 15,
                QuantIndex = s[8 + 3 * i],
            };
            if (c.H is < 1 or > 4 || c.V is < 1 or > 4 || c.QuantIndex > 3)
                throw Error("invalid component parameters.");
            _components[i] = c;
            _maxH = Math.Max(_maxH, c.H);
            _maxV = Math.Max(_maxV, c.V);
        }
        if (count == 1)
        {
            // A single component is never interleaved: its sampling factors mean nothing.
            _components[0].H = _components[0].V = 1;
            _maxH = _maxV = 1;
        }

        _mcusPerLine = (_width + 8 * _maxH - 1) / (8 * _maxH);
        _mcusPerColumn = (_height + 8 * _maxV - 1) / (8 * _maxV);
        foreach (var c in _components)
        {
            c.Width = (_width * c.H + _maxH - 1) / _maxH;
            c.Height = (_height * c.V + _maxV - 1) / _maxV;
            c.BlocksPerLine = (c.Width + 7) >> 3;
            c.BlocksPerColumn = (c.Height + 7) >> 3;
            c.AllocBlocksW = _mcusPerLine * c.H;
            c.AllocBlocksH = _mcusPerColumn * c.V;
            c.Stride = c.AllocBlocksW * 8;
            c.Plane = new byte[c.Stride * c.AllocBlocksH * 8];
            if (_progressive)
                c.Coefficients = new short[c.AllocBlocksW * c.AllocBlocksH * 64];
        }
    }

    private void ReadQuantTables(ReadOnlySpan<byte> s)
    {
        var zigzag = ZigZag;
        while (s.Length > 0)
        {
            var precision = s[0] >> 4;
            var index = s[0] & 15;
            var size = precision == 0 ? 64 : 128;
            if (index > 3 || precision > 1 || s.Length < 1 + size)
                throw Error("invalid DQT segment.");
            var table = new ushort[64];
            for (var i = 0; i < 64; i++)
                table[zigzag[i]] = precision == 0 ? s[1 + i] : BinaryPrimitives.ReadUInt16BigEndian(s[(1 + 2 * i)..]);
            _quant[index] = table;
            s = s[(1 + size)..];
        }
    }

    private void ReadHuffmanTables(ReadOnlySpan<byte> s)
    {
        while (s.Length > 0)
        {
            if (s.Length < 17)
                throw Error("invalid DHT segment.");
            var tableClass = s[0] >> 4;
            var index = s[0] & 15;
            if (tableClass > 1 || index > 3)
                throw Error("invalid DHT segment.");
            var counts = s.Slice(1, 16);
            var total = 0;
            foreach (var c in counts)
                total += c;
            if (total > 256 || s.Length < 17 + total)
                throw Error("invalid DHT segment.");

            var table = new HuffmanTable();
            s.Slice(17, total).CopyTo(table.Values);
            var code = 0;
            var k = 0;
            for (var length = 1; length <= 16; length++)
            {
                table.ValueOffset[length] = k - code;
                int n = counts[length - 1];
                if (code + n > 1 << length)
                    throw Error("invalid Huffman table.");
                if (length <= 9)
                {
                    for (var i = 0; i < n; i++)
                    {
                        var first = (code + i) << (9 - length);
                        table.Lookup.AsSpan(first, 1 << (9 - length)).Fill((ushort)((length << 8) | table.Values[k + i]));
                    }
                }
                code += n;
                k += n;
                table.MaxCode[length] = n > 0 ? code - 1 : -1;
                code <<= 1;
            }
            table.MaxCode[17] = int.MaxValue;
            (tableClass == 0 ? _dc : _ac)[index] = table;
            s = s[(17 + total)..];
        }
    }

    // ---- Bit reader ------------------------------------------------------------------------

    private void ResetBits()
    {
        _acc = 0;
        _bitCount = 0;
        _markerHit = false;
    }

    private void Fill()
    {
        var data = _data;
        while (_bitCount <= 56)
        {
            uint b = 0;
            if (!_markerHit)
            {
                if (_pos < data.Length)
                {
                    b = data[_pos++];
                    if (b == 0xFF)
                    {
                        if (_pos < data.Length && data[_pos] == 0)
                        {
                            _pos++; // stuffed zero
                        }
                        else
                        {
                            // A marker: the entropy-coded segment ends here; zeros are fed from now on.
                            _pos--;
                            _markerHit = true;
                            b = 0;
                        }
                    }
                }
                else
                {
                    _markerHit = true;
                }
            }
            _acc = (_acc << 8) | b;
            _bitCount += 8;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetBits(int count)
    {
        if (_bitCount < count)
            Fill();
        _bitCount -= count;
        return (int)((_acc >> _bitCount) & ((1u << count) - 1));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetBit()
    {
        if (_bitCount < 1)
            Fill();
        _bitCount--;
        return (int)((_acc >> _bitCount) & 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Extend(int value, int bits) => value < 1 << (bits - 1) ? value - (1 << bits) + 1 : value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int DecodeSymbol(HuffmanTable table)
    {
        if (_bitCount < 16)
            Fill();
        var look = (int)((_acc >> (_bitCount - 9)) & 0x1FF);
        int entry = table.Lookup[look];
        if (entry != 0)
        {
            _bitCount -= entry >> 8;
            return entry & 0xFF;
        }
        return DecodeSymbolSlow(table);
    }

    private int DecodeSymbolSlow(HuffmanTable table)
    {
        var length = 10;
        var code = (int)((_acc >> (_bitCount - 10)) & 0x3FF);
        while (code > table.MaxCode[length])
        {
            length++;
            if (length > 16)
                throw Error("invalid Huffman code.");
            code = (int)((_acc >> (_bitCount - length)) & ((1u << length) - 1));
        }
        _bitCount -= length;
        return table.Values[(code + table.ValueOffset[length]) & 0xFF];
    }

    // ---- Scans -----------------------------------------------------------------------------

    private void ReadScan(ReadOnlySpan<byte> s)
    {
        if (s.Length < 1)
            throw Error("invalid SOS segment.");
        int count = s[0];
        if (count is < 1 or > 4 || s.Length < 1 + 2 * count + 3)
            throw Error("invalid SOS segment.");
        Span<int> order = stackalloc int[4];
        for (var i = 0; i < count; i++)
        {
            int id = s[1 + 2 * i];
            var index = -1;
            for (var j = 0; j < _components.Length; j++)
            {
                if (_components[j].Id == id)
                {
                    index = j;
                    break;
                }
            }
            if (index < 0)
                throw Error("the scan refers to an unknown component.");
            _components[index].DcTable = s[2 + 2 * i] >> 4;
            _components[index].AcTable = s[2 + 2 * i] & 15;
            if (_components[index].DcTable > 3 || _components[index].AcTable > 3)
                throw Error("invalid table selector.");
            order[i] = index;
            if (++_components[index].Scans > (_progressive ? MaxProgressiveScans : MaxScans))
                throw Error("too many scans.");
        }
        int spectralStart = s[1 + 2 * count];
        int spectralEnd = s[2 + 2 * count];
        var successiveHigh = s[3 + 2 * count] >> 4;
        var successiveLow = s[3 + 2 * count] & 15;
        if (_progressive)
        {
            if (spectralStart > 63 || spectralEnd > 63 || spectralStart > spectralEnd || successiveHigh > 13 || successiveLow > 13 ||
                (spectralStart == 0 && spectralEnd != 0) || (spectralStart != 0 && count != 1))
                throw Error("invalid progressive scan parameters.");
        }
        else
        {
            spectralStart = 0;
            spectralEnd = 63;
            successiveHigh = successiveLow = 0;
        }

        ResetBits();
        var scanStart = _pos;
        _eobRun = 0;
        foreach (var c in _components)
            c.DcPredictor = 0;

        Span<int> block = stackalloc int[64];
        var restart = _restartInterval;
        var untilRestart = restart;

        if (count == 1)
        {
            // Not interleaved: the blocks of the component in raster order, without MCU padding.
            var c = _components[order[0]];
            var total = c.BlocksPerLine * c.BlocksPerColumn;
            for (var n = 0; n < total; n++)
            {
                var bx = n % c.BlocksPerLine;
                var by = n / c.BlocksPerLine;
                DecodeBlock(c, bx, by, block, spectralStart, spectralEnd, successiveHigh, successiveLow);
                if (restart != 0 && --untilRestart == 0 && n + 1 < total)
                {
                    ProcessRestart();
                    untilRestart = restart;
                }
            }
        }
        else
        {
            var total = _mcusPerLine * _mcusPerColumn;
            for (var n = 0; n < total; n++)
            {
                var mx = n % _mcusPerLine;
                var my = n / _mcusPerLine;
                for (var i = 0; i < count; i++)
                {
                    var c = _components[order[i]];
                    for (var v = 0; v < c.V; v++)
                    {
                        for (var h = 0; h < c.H; h++)
                            DecodeBlock(c, mx * c.H + h, my * c.V + v, block, spectralStart, spectralEnd, successiveHigh, successiveLow);
                    }
                }
                if (restart != 0 && --untilRestart == 0 && n + 1 < total)
                {
                    ProcessRestart();
                    untilRestart = restart;
                }
            }
        }

        // Unread whole bytes stay in the bit buffer only as zeros after a marker; the marker itself is found again by the caller.
        if (!_markerHit)
        {
            // Give back the bytes that were read ahead (stuffed zeros count as two bytes, so search for the marker instead).
            _pos = Math.Max(scanStart, _pos - (_bitCount >> 3) * 2);
            var data = _data;
            while (_pos + 1 < data.Length && !(data[_pos] == 0xFF && data[_pos + 1] != 0 && data[_pos + 1] is not (>= 0xD0 and <= 0xD7)))
                _pos++;
        }
    }

    private void ProcessRestart()
    {
        var data = _data;
        // Skip to the restart marker: the bit reader stops in front of it.
        if (!_markerHit)
        {
            _bitCount = 0;
            while (_pos + 1 < data.Length && !(data[_pos] == 0xFF && data[_pos + 1] is >= 0xD0 and <= 0xD7))
            {
                if (data[_pos] == 0xFF && data[_pos + 1] != 0 && data[_pos + 1] != 0xFF)
                    break;
                _pos++;
            }
        }
        while (_pos + 1 < data.Length && data[_pos] == 0xFF && data[_pos + 1] == 0xFF)
            _pos++;
        if (_pos + 1 < data.Length && data[_pos] == 0xFF && data[_pos + 1] is >= 0xD0 and <= 0xD7)
            _pos += 2;
        ResetBits();
        _eobRun = 0;
        foreach (var c in _components)
            c.DcPredictor = 0;
    }

    private void DecodeBlock(Component c, int bx, int by, scoped Span<int> block, int ss, int se, int ah, int al)
    {
        if (!_progressive)
        {
            var q = _quant[c.QuantIndex] ?? throw Error("missing quantization table.");
            var dc = _dc[c.DcTable] ?? throw Error("missing Huffman table.");
            var ac = _ac[c.AcTable] ?? throw Error("missing Huffman table.");
            block.Clear();
            var zigzag = ZigZag;

            var t = DecodeSymbol(dc);
            if (t > 16)
                throw Error("invalid DC coefficient.");
            var diff = t == 0 ? 0 : Extend(GetBits(t), t);
            c.DcPredictor += diff;
            block[0] = c.DcPredictor * q[0];

            var last = 0;
            for (var k = 1; k < 64;)
            {
                var rs = DecodeSymbol(ac);
                var r = rs >> 4;
                var s = rs & 15;
                if (s == 0)
                {
                    if (r != 15)
                        break;
                    k += 16;
                    continue;
                }
                k += r;
                int z = zigzag[k];
                block[z] = Extend(GetBits(s), s) * q[z];
                last = k;
                k++;
            }

            var dst = c.Plane.AsSpan((by * 8) * c.Stride + bx * 8);
            if (last == 0)
                JpegIdct.DcOnly(block[0], dst, c.Stride);
            else
                JpegIdct.Inverse(block, dst, c.Stride);
            return;
        }

        var coefficients = c.Coefficients.AsSpan((by * c.AllocBlocksW + bx) * 64, 64);
        if (ss == 0)
        {
            if (ah == 0)
            {
                var dc = _dc[c.DcTable] ?? throw Error("missing Huffman table.");
                var t = DecodeSymbol(dc);
                if (t > 16)
                    throw Error("invalid DC coefficient.");
                var diff = t == 0 ? 0 : Extend(GetBits(t), t);
                c.DcPredictor += diff;
                coefficients[0] = (short)(c.DcPredictor << al);
            }
            else if (GetBit() != 0)
            {
                coefficients[0] |= (short)(1 << al);
            }
            return;
        }

        var table = _ac[c.AcTable] ?? throw Error("missing Huffman table.");
        if (ah == 0)
            DecodeAcFirst(table, coefficients, ss, se, al);
        else
            DecodeAcRefine(table, coefficients, ss, se, al);
    }

    private void DecodeAcFirst(HuffmanTable table, scoped Span<short> data, int ss, int se, int al)
    {
        if (_eobRun != 0)
        {
            _eobRun--;
            return;
        }
        var zigzag = ZigZag;
        var k = ss;
        do
        {
            var rs = DecodeSymbol(table);
            var s = rs & 15;
            var r = rs >> 4;
            if (s == 0)
            {
                if (r < 15)
                {
                    _eobRun = 1 << r;
                    if (r != 0)
                        _eobRun += GetBits(r);
                    _eobRun--;
                    break;
                }
                k += 16;
            }
            else
            {
                k += r;
                data[zigzag[k++]] = (short)(Extend(GetBits(s), s) * (1 << al));
            }
        } while (k <= se);
    }

    private void DecodeAcRefine(HuffmanTable table, scoped Span<short> data, int ss, int se, int al)
    {
        var bit = (short)(1 << al);
        var zigzag = ZigZag;
        if (_eobRun != 0)
        {
            _eobRun--;
            for (var k = ss; k <= se; k++)
            {
                ref var p = ref data[zigzag[k]];
                if (p != 0 && GetBit() != 0 && (p & bit) == 0)
                    p = (short)(p > 0 ? p + bit : p - bit);
            }
            return;
        }

        var pos = ss;
        do
        {
            var rs = DecodeSymbol(table);
            var s = rs & 15;
            var r = rs >> 4;
            if (s == 0)
            {
                if (r < 15)
                {
                    _eobRun = (1 << r) - 1;
                    if (r != 0)
                        _eobRun += GetBits(r);
                    r = 64; // to the end of the band
                }
                // r == 15: a run of sixteen zeros.
            }
            else
            {
                if (s != 1)
                    throw Error("invalid coefficient in a refinement scan.");
                s = GetBit() != 0 ? bit : -bit;
            }

            while (pos <= se)
            {
                ref var p = ref data[zigzag[pos++]];
                if (p != 0)
                {
                    if (GetBit() != 0 && (p & bit) == 0)
                        p = (short)(p > 0 ? p + bit : p - bit);
                }
                else
                {
                    if (r == 0)
                    {
                        p = (short)s;
                        break;
                    }
                    r--;
                }
            }
        } while (pos <= se);
    }

    private void ReconstructProgressive()
    {
        Span<int> block = stackalloc int[64];
        foreach (var c in _components)
        {
            var q = _quant[c.QuantIndex] ?? throw Error("missing quantization table.");
            var coefficients = c.Coefficients!;
            for (var by = 0; by < c.BlocksPerColumn; by++)
            {
                for (var bx = 0; bx < c.BlocksPerLine; bx++)
                {
                    var source = coefficients.AsSpan((by * c.AllocBlocksW + bx) * 64, 64);
                    for (var i = 0; i < 64; i++)
                        block[i] = source[i] * q[i];
                    JpegIdct.Inverse(block, c.Plane.AsSpan((by * 8) * c.Stride + bx * 8), c.Stride);
                }
            }
            c.Coefficients = null;
        }
    }

    // ---- Output ----------------------------------------------------------------------------

    private byte[] ToRgba()
    {
        var width = _width;
        var height = _height;
        var rgba = new byte[checked(width * height * 4)];
        var count = _components.Length;

        // 0 gray, 1 YCbCr, 2 RGB, 3 CMYK, 4 YCCK
        int colorModel;
        if (count == 1)
        {
            colorModel = 0;
        }
        else if (count == 3)
        {
            if (_jfif)
                colorModel = 1;
            else if (_adobe)
                colorModel = _adobeTransform == 0 ? 2 : 1;
            else
                colorModel = _components[0].Id == 'R' && _components[1].Id == 'G' && _components[2].Id == 'B' ? 2 : 1;
        }
        else
        {
            colorModel = _adobe && _adobeTransform == 2 ? 4 : 3;
        }

        var pool = ArrayPool<byte>.Shared;
        var lines = new byte[count][];
        for (var i = 0; i < count; i++)
            lines[i] = pool.Rent(width + 2 * _maxH + 8);
        try
        {
            for (var y = 0; y < height; y++)
            {
                var dst = rgba.AsSpan(y * width * 4, width * 4);
                var c0 = UpsampleRow(_components[0], y, lines[0]);
                if (colorModel == 0)
                {
                    for (int x = 0, d = 0; x < width; x++, d += 4)
                    {
                        var v = c0[x];
                        dst[d] = v;
                        dst[d + 1] = v;
                        dst[d + 2] = v;
                        dst[d + 3] = 255;
                    }
                    continue;
                }

                var c1 = UpsampleRow(_components[1], y, lines[1]);
                var c2 = UpsampleRow(_components[2], y, lines[2]);
                switch (colorModel)
                {
                    case 1:
                        JpegColor.YccToRgba(c0, c1, c2, dst, width);
                        break;
                    case 2:
                        for (int x = 0, d = 0; x < width; x++, d += 4)
                        {
                            dst[d] = c0[x];
                            dst[d + 1] = c1[x];
                            dst[d + 2] = c2[x];
                            dst[d + 3] = 255;
                        }
                        break;
                    default:
                    {
                        var c3 = UpsampleRow(_components[3], y, lines[3]);
                        if (colorModel == 4)
                        {
                            // YCCK: YCbCr gives the complemented CMY values.
                            JpegColor.YccToRgba(c0, c1, c2, dst, width);
                            for (int x = 0, d = 0; x < width; x++, d += 4)
                            {
                                dst[d] = (byte)(255 - dst[d]);
                                dst[d + 1] = (byte)(255 - dst[d + 1]);
                                dst[d + 2] = (byte)(255 - dst[d + 2]);
                            }
                        }
                        else
                        {
                            for (int x = 0, d = 0; x < width; x++, d += 4)
                            {
                                dst[d] = c0[x];
                                dst[d + 1] = c1[x];
                                dst[d + 2] = c2[x];
                            }
                        }
                        // Adobe writes CMYK inverted (255 = no ink); plain CMYK is taken as ink amounts.
                        for (int x = 0, d = 0; x < width; x++, d += 4)
                        {
                            int k = c3[x];
                            int cc = dst[d], mm = dst[d + 1], yy = dst[d + 2];
                            if (!_adobe)
                            {
                                k = 255 - k;
                                cc = 255 - cc;
                                mm = 255 - mm;
                                yy = 255 - yy;
                            }
                            dst[d] = (byte)((cc * k + 127) / 255);
                            dst[d + 1] = (byte)((mm * k + 127) / 255);
                            dst[d + 2] = (byte)((yy * k + 127) / 255);
                            dst[d + 3] = 255;
                        }
                        break;
                    }
                }
            }
        }
        finally
        {
            foreach (var line in lines)
                pool.Return(line);
        }
        return rgba;
    }

    /// <summary>One row of a component at full resolution (libjpeg's "fancy" upsampling for 2:1 ratios).</summary>
    private ReadOnlySpan<byte> UpsampleRow(Component c, int y, byte[] buffer)
    {
        var width = _width;
        var plane = c.Plane;
        var stride = c.Stride;
        var hFactor = _maxH / c.H;
        var vFactor = _maxV / c.V;
        var exactH = c.H * hFactor == _maxH;
        var exactV = c.V * vFactor == _maxV;

        if (exactH && exactV && hFactor == 1 && vFactor == 1)
            return plane.AsSpan(y * stride, width);

        var output = buffer.AsSpan();
        var cw = c.Width;
        if (exactH && exactV && hFactor == 2 && vFactor == 1 && cw > 2)
        {
            var row = plane.AsSpan(y * stride, cw);
            output[0] = row[0];
            output[1] = (byte)((row[0] * 3 + row[1] + 2) >> 2);
            for (var i = 1; i < cw - 1; i++)
            {
                var v = row[i] * 3;
                output[2 * i] = (byte)((v + row[i - 1] + 1) >> 2);
                output[2 * i + 1] = (byte)((v + row[i + 1] + 2) >> 2);
            }
            output[2 * cw - 2] = (byte)((row[cw - 1] * 3 + row[cw - 2] + 1) >> 2);
            output[2 * cw - 1] = row[cw - 1];
            return output[..width];
        }

        if (exactH && exactV && hFactor == 2 && vFactor == 2 && cw > 2)
        {
            var near = y >> 1;
            var far = Math.Clamp((y & 1) == 0 ? near - 1 : near + 1, 0, c.Height - 1);
            var row0 = plane.AsSpan(near * stride, cw);
            var row1 = plane.AsSpan(far * stride, cw);
            var thisSum = row0[0] * 3 + row1[0];
            var nextSum = row0[1] * 3 + row1[1];
            output[0] = (byte)((thisSum * 4 + 8) >> 4);
            output[1] = (byte)((thisSum * 3 + nextSum + 7) >> 4);
            var lastSum = thisSum;
            thisSum = nextSum;
            for (var i = 1; i < cw - 1; i++)
            {
                nextSum = row0[i + 1] * 3 + row1[i + 1];
                output[2 * i] = (byte)((thisSum * 3 + lastSum + 8) >> 4);
                output[2 * i + 1] = (byte)((thisSum * 3 + nextSum + 7) >> 4);
                lastSum = thisSum;
                thisSum = nextSum;
            }
            output[2 * cw - 2] = (byte)((thisSum * 3 + lastSum + 8) >> 4);
            output[2 * cw - 1] = (byte)((thisSum * 4 + 7) >> 4);
            return output[..width];
        }

        if (exactH && exactV && hFactor == 1 && vFactor == 2)
        {
            var near = y >> 1;
            var upper = (y & 1) == 0;
            var far = Math.Clamp(upper ? near - 1 : near + 1, 0, c.Height - 1);
            var row0 = plane.AsSpan(near * stride, width);
            var row1 = plane.AsSpan(far * stride, width);
            var bias = upper ? 1 : 2;
            for (var x = 0; x < width; x++)
                output[x] = (byte)((row0[x] * 3 + row1[x] + bias) >> 2);
            return output[..width];
        }

        // Any other ratio: replication.
        {
            var sy = Math.Min(y * c.V / _maxV, c.Height - 1);
            var row = plane.AsSpan(sy * stride, stride);
            if (exactH && hFactor == 2)
            {
                for (var x = 0; x < width; x++)
                    output[x] = row[x >> 1];
            }
            else
            {
                for (var x = 0; x < width; x++)
                    output[x] = row[Math.Min(x * c.H / _maxH, cw - 1)];
            }
            return output[..width];
        }
    }
}

/// <summary>The accurate integer inverse DCT of libjpeg (jidctint.c, "islow").</summary>
internal static class JpegIdct
{
    private const int ConstBits = 13;
    private const int Pass1Bits = 2;
    private const int F0298 = 2446, F0390 = 3196, F0541 = 4433, F0765 = 6270, F0899 = 7373, F1175 = 9633;
    private const int F1501 = 12299, F1847 = 15137, F1961 = 16069, F2053 = 16819, F2562 = 20995, F3072 = 25172;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clamp(int v) => (uint)v <= 255 ? (byte)v : v < 0 ? (byte)0 : (byte)255;

    /// <summary>A block with only the DC coefficient (already dequantized).</summary>
    public static void DcOnly(int dc, Span<byte> dst, int stride)
    {
        var value = Clamp((((dc << Pass1Bits) + (1 << (Pass1Bits + 2))) >> (Pass1Bits + 3)) + 128);
        for (var y = 0; y < 8; y++)
            dst.Slice(y * stride, 8).Fill(value);
    }

    /// <summary>Inverse DCT of dequantized coefficients (natural order) into 8 × 8 samples.</summary>
    public static void Inverse(ReadOnlySpan<int> block, Span<byte> dst, int stride)
    {
        Span<int> ws = stackalloc int[64];

        // Pass 1: columns.
        for (var col = 0; col < 8; col++)
        {
            if ((block[8 + col] | block[16 + col] | block[24 + col] | block[32 + col] | block[40 + col] | block[48 + col] | block[56 + col]) == 0)
            {
                var dc = block[col] << Pass1Bits;
                ws[col] = dc;
                ws[8 + col] = dc;
                ws[16 + col] = dc;
                ws[24 + col] = dc;
                ws[32 + col] = dc;
                ws[40 + col] = dc;
                ws[48 + col] = dc;
                ws[56 + col] = dc;
                continue;
            }

            var z2 = block[16 + col];
            var z3 = block[48 + col];
            var z1 = (z2 + z3) * F0541;
            var tmp2 = z1 + z3 * -F1847;
            var tmp3 = z1 + z2 * F0765;
            z2 = block[col];
            z3 = block[32 + col];
            var tmp0 = (z2 + z3) << ConstBits;
            var tmp1 = (z2 - z3) << ConstBits;
            var tmp10 = tmp0 + tmp3;
            var tmp13 = tmp0 - tmp3;
            var tmp11 = tmp1 + tmp2;
            var tmp12 = tmp1 - tmp2;

            tmp0 = block[56 + col];
            tmp1 = block[40 + col];
            tmp2 = block[24 + col];
            tmp3 = block[8 + col];
            z1 = tmp0 + tmp3;
            z2 = tmp1 + tmp2;
            z3 = tmp0 + tmp2;
            var z4 = tmp1 + tmp3;
            var z5 = (z3 + z4) * F1175;
            tmp0 *= F0298;
            tmp1 *= F2053;
            tmp2 *= F3072;
            tmp3 *= F1501;
            z1 *= -F0899;
            z2 *= -F2562;
            z3 *= -F1961;
            z4 *= -F0390;
            z3 += z5;
            z4 += z5;
            tmp0 += z1 + z3;
            tmp1 += z2 + z4;
            tmp2 += z2 + z3;
            tmp3 += z1 + z4;

            const int shift = ConstBits - Pass1Bits;
            const int round = 1 << (shift - 1);
            ws[col] = (tmp10 + tmp3 + round) >> shift;
            ws[56 + col] = (tmp10 - tmp3 + round) >> shift;
            ws[8 + col] = (tmp11 + tmp2 + round) >> shift;
            ws[48 + col] = (tmp11 - tmp2 + round) >> shift;
            ws[16 + col] = (tmp12 + tmp1 + round) >> shift;
            ws[40 + col] = (tmp12 - tmp1 + round) >> shift;
            ws[24 + col] = (tmp13 + tmp0 + round) >> shift;
            ws[32 + col] = (tmp13 - tmp0 + round) >> shift;
        }

        // Pass 2: rows.
        for (var row = 0; row < 8; row++)
        {
            var w = ws.Slice(row * 8, 8);
            var o = dst.Slice(row * stride, 8);

            var z2 = w[2];
            var z3 = w[6];
            var z1 = (z2 + z3) * F0541;
            var tmp2 = z1 + z3 * -F1847;
            var tmp3 = z1 + z2 * F0765;
            var tmp0 = (w[0] + w[4]) << ConstBits;
            var tmp1 = (w[0] - w[4]) << ConstBits;
            var tmp10 = tmp0 + tmp3;
            var tmp13 = tmp0 - tmp3;
            var tmp11 = tmp1 + tmp2;
            var tmp12 = tmp1 - tmp2;

            tmp0 = w[7];
            tmp1 = w[5];
            tmp2 = w[3];
            tmp3 = w[1];
            z1 = tmp0 + tmp3;
            z2 = tmp1 + tmp2;
            z3 = tmp0 + tmp2;
            var z4 = tmp1 + tmp3;
            var z5 = (z3 + z4) * F1175;
            tmp0 *= F0298;
            tmp1 *= F2053;
            tmp2 *= F3072;
            tmp3 *= F1501;
            z1 *= -F0899;
            z2 *= -F2562;
            z3 *= -F1961;
            z4 *= -F0390;
            z3 += z5;
            z4 += z5;
            tmp0 += z1 + z3;
            tmp1 += z2 + z4;
            tmp2 += z2 + z3;
            tmp3 += z1 + z4;

            const int shift = ConstBits + Pass1Bits + 3;
            const int round = 1 << (shift - 1);
            o[0] = Clamp(((tmp10 + tmp3 + round) >> shift) + 128);
            o[7] = Clamp(((tmp10 - tmp3 + round) >> shift) + 128);
            o[1] = Clamp(((tmp11 + tmp2 + round) >> shift) + 128);
            o[6] = Clamp(((tmp11 - tmp2 + round) >> shift) + 128);
            o[2] = Clamp(((tmp12 + tmp1 + round) >> shift) + 128);
            o[5] = Clamp(((tmp12 - tmp1 + round) >> shift) + 128);
            o[3] = Clamp(((tmp13 + tmp0 + round) >> shift) + 128);
            o[4] = Clamp(((tmp13 - tmp0 + round) >> shift) + 128);
        }
    }
}

/// <summary>YCbCr (JFIF, full range) → RGB with the fixed-point tables of libjpeg.</summary>
internal static class JpegColor
{
    private static readonly int[] s_crR = new int[256];
    private static readonly int[] s_cbB = new int[256];
    private static readonly int[] s_crG = new int[256];
    private static readonly int[] s_cbG = new int[256];

    static JpegColor()
    {
        for (var i = 0; i < 256; i++)
        {
            var x = i - 128;
            s_crR[i] = (91881 * x + 32768) >> 16;
            s_cbB[i] = (116130 * x + 32768) >> 16;
            s_crG[i] = -46802 * x;
            s_cbG[i] = -22554 * x + 32768;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clamp(int v) => (uint)v <= 255 ? (byte)v : v < 0 ? (byte)0 : (byte)255;

    public static void YccToRgba(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, Span<byte> dst, int width)
    {
        int[] crR = s_crR, cbB = s_cbB, crG = s_crG, cbG = s_cbG;
        y = y[..width];
        cb = cb[..width];
        cr = cr[..width];
        dst = dst[..(width * 4)];
        for (int x = 0, d = 0; x < y.Length; x++, d += 4)
        {
            int luma = y[x], b = cb[x], r = cr[x];
            dst[d + 3] = 255;
            dst[d] = Clamp(luma + crR[r]);
            dst[d + 1] = Clamp(luma + ((cbG[b] + crG[r]) >> 16));
            dst[d + 2] = Clamp(luma + cbB[b]);
        }
    }
}
