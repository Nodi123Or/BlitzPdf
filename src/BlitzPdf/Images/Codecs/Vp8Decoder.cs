using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace BlitzPdf.Images.Codecs;

/// <summary>The boolean (arithmetic) decoder of VP8 (RFC 6386, section 7). The data is passed to every call so the reader can live in an array.</summary>
internal struct Vp8BoolReader
{
    private int _pos;
    private readonly int _end;
    private ulong _value;
    private uint _range;
    private int _bits;

    /// <summary>Set once the reader has run past the end of its partition.</summary>
    public bool Eof;

    public Vp8BoolReader(int start, int length)
    {
        _pos = start;
        _end = start + length;
        _range = 254;
        _value = 0;
        _bits = -8;
        Eof = false;
    }

    private void Load(ReadOnlySpan<byte> data)
    {
        if (_pos + 8 <= _end)
        {
            var bits = BinaryPrimitives.ReadUInt64BigEndian(data.Slice(_pos, 8)) >> 8;
            _pos += 7;
            _value = bits | (_value << 56);
            _bits += 56;
        }
        else if (_pos < _end)
        {
            _bits += 8;
            _value = data[_pos++] | (_value << 8);
        }
        else if (!Eof)
        {
            _value <<= 8;
            _bits += 8;
            Eof = true;
        }
        else
        {
            _bits = 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetBit(ReadOnlySpan<byte> data, int probability)
    {
        var range = _range;
        if (_bits < 0)
            Load(data);
        var pos = _bits;
        var split = (range * (uint)probability) >> 8;
        var value = (uint)(_value >> pos);
        int bit;
        if (value > split)
        {
            range -= split;
            _value -= (ulong)(split + 1) << pos;
            bit = 1;
        }
        else
        {
            range = split + 1;
            bit = 0;
        }
        var shift = 7 ^ BitOperations.Log2(range);
        range <<= shift;
        _bits -= shift;
        _range = range - 1;
        return bit;
    }

    /// <summary>Reads a sign bit (probability one half) and applies it to <paramref name="v"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetSigned(ReadOnlySpan<byte> data, int v)
    {
        if (_bits < 0)
            Load(data);
        var pos = _bits;
        var split = _range >> 1;
        var value = (uint)(_value >> pos);
        var mask = (int)(split - value) >> 31;
        _bits -= 1;
        _range += (uint)mask;
        _range |= 1;
        _value -= (ulong)((split + 1) & (uint)mask) << pos;
        return (v ^ mask) - mask;
    }

    public int GetValue(ReadOnlySpan<byte> data, int bits)
    {
        var v = 0;
        while (bits-- > 0)
            v |= GetBit(data, 0x80) << bits;
        return v;
    }

    public int GetSignedValue(ReadOnlySpan<byte> data, int bits)
    {
        var value = GetValue(data, bits);
        return GetBit(data, 0x80) != 0 ? -value : value;
    }
}

/// <summary>
/// Decoder for VP8 key frames (the lossy WebP format, RFC 6386): boolean decoder, segmentation, intra prediction
/// (16×16, 4×4 and chroma), inverse DCT/WHT, the simple and the normal loop filter, and conversion of YUV 4:2:0
/// to RGB with the bilinear ("fancy") chroma upsampling that libwebp uses, so the result matches it bit for bit.
/// </summary>
internal ref struct Vp8Decoder
{
    private const int Bps = 32;
    private const int YOff = Bps * 1 + 8;
    private const int UOff = YOff + Bps * 16 + Bps;
    private const int VOff = UOff + 16;
    private const int WorkSize = Bps * 17 + Bps * 9;

    private const int BDcPred = 0, BTmPred = 1, BVePred = 2, BHePred = 3, BRdPred = 4, BVrPred = 5, BLdPred = 6, BVlPred = 7, BHdPred = 8, BHuPred = 9;
    private const int DcPred = BDcPred, VPred = BVePred, HPred = BHePred, TmPred = BTmPred;

    private static ReadOnlySpan<byte> Bands => [0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0];
    private static ReadOnlySpan<byte> Zigzag => [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];
    private static ReadOnlySpan<byte> Cat3 => [173, 148, 140, 0];
    private static ReadOnlySpan<byte> Cat4 => [176, 155, 140, 135, 0];
    private static ReadOnlySpan<byte> Cat5 => [180, 157, 141, 134, 130, 0];
    private static ReadOnlySpan<byte> Cat6 => [254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129, 0];

    /// <summary>Tree of the 4×4 prediction modes (RFC 6386, 11.2): a positive entry is the next node, others are minus the mode.</summary>
    private static ReadOnlySpan<sbyte> SubBlockModeTree =>
    [
        -BDcPred, 1, -BTmPred, 2, -BVePred, 3, 4, 6, -BHePred, 5, -BRdPred, -BVrPred, -BLdPred, 7, -BVlPred, 8, -BHdPred, -BHuPred,
    ];

    private struct QuantMatrix
    {
        public int Y1Dc, Y1Ac, Y2Dc, Y2Ac, UvDc, UvAc;
    }

    private struct FilterInfo
    {
        public byte Limit, InnerLevel, HevThreshold;
        public bool Inner;
    }

    private readonly ReadOnlySpan<byte> _data;
    private Vp8BoolReader _br;
    private readonly Vp8BoolReader[] _parts = new Vp8BoolReader[8];
    private int _partMask;

    private int _width, _height, _mbW, _mbH;

    // Segment header.
    private bool _useSegment, _updateMap, _absoluteDelta;
    private readonly int[] _segmentQuantizer = new int[4];
    private readonly int[] _segmentFilter = new int[4];
    private readonly byte[] _segmentProbs = [255, 255, 255];

    // Filter header.
    private int _filterType, _filterLevel, _sharpness;
    private bool _useLfDelta;
    private readonly int[] _refLfDelta = new int[4];
    private readonly int[] _modeLfDelta = new int[4];

    private readonly QuantMatrix[] _quant = new QuantMatrix[4];
    private readonly FilterInfo[] _strengths = new FilterInfo[8];
    private readonly byte[] _probs = new byte[4 * 8 * 3 * 11];
    private bool _useSkipProb;
    private int _skipProb;

    private Vp8Decoder(ReadOnlySpan<byte> data)
    {
        _data = data;
    }

    /// <summary>Reads the frame size from a VP8 key-frame header; false when the data is not a VP8 key frame.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = height = 0;
        if (data.Length < 10 || (data[0] & 1) != 0 || data[3] != 0x9D || data[4] != 0x01 || data[5] != 0x2A)
            return false;
        width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3FFF;
        height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3FFF;
        return width > 0 && height > 0;
    }

    /// <summary>Decodes a key frame into RGBA (alpha 255). <paramref name="rgba"/> must hold width × height × 4 bytes.</summary>
    public static void Decode(ReadOnlySpan<byte> data, Span<byte> rgba, int width, int height)
    {
        var decoder = new Vp8Decoder(data);
        decoder.Run(rgba, width, height);
    }

    private static ImageFormatException Error(string message) => new("WebP (VP8): " + message);

    private void Run(Span<byte> rgba, int width, int height)
    {
        ParseHeaders();
        if (_width != width || _height != height)
            throw Error("the frame size differs from the container.");

        var yStride = _mbW * 16;
        var uvStride = _mbW * 8;
        var pool = ArrayPool<byte>.Shared;
        var yPlane = pool.Rent(yStride * _mbH * 16);
        var uPlane = pool.Rent(uvStride * _mbH * 8);
        var vPlane = pool.Rent(uvStride * _mbH * 8);
        var filterInfo = new FilterInfo[_mbW * _mbH];
        try
        {
            DecodeMacroblocks(yPlane, uPlane, vPlane, yStride, uvStride, filterInfo);
            if (_filterType > 0)
                FilterFrame(yPlane, uPlane, vPlane, yStride, uvStride, filterInfo);
            Vp8Yuv.ToRgba(yPlane, yStride, uPlane, vPlane, uvStride, rgba, width, height);
        }
        finally
        {
            pool.Return(yPlane);
            pool.Return(uPlane);
            pool.Return(vPlane);
        }
    }

    // ---- Headers ---------------------------------------------------------------------------

    private void ParseHeaders()
    {
        var data = _data;
        if (data.Length < 10)
            throw Error("truncated header.");
        var bits = data[0] | (data[1] << 8) | (data[2] << 16);
        var keyFrame = (bits & 1) == 0;
        var profile = (bits >> 1) & 7;
        var partitionLength = bits >> 5;
        if (!keyFrame)
            throw Error("not a key frame.");
        if (profile > 3)
            throw Error("unknown profile.");
        if (data[3] != 0x9D || data[4] != 0x01 || data[5] != 0x2A)
            throw Error("invalid signature.");
        _width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3FFF;
        _height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3FFF;
        if (_width == 0 || _height == 0)
            throw Error("invalid dimensions.");
        _mbW = (_width + 15) >> 4;
        _mbH = (_height + 15) >> 4;

        const int start = 10;
        if (partitionLength > data.Length - start)
            throw Error("the first partition extends beyond the data.");
        _br = new Vp8BoolReader(start, partitionLength);

        _br.GetValue(data, 1); // color space
        _br.GetValue(data, 1); // clamping type

        // Segment header.
        _useSegment = _br.GetValue(data, 1) != 0;
        if (_useSegment)
        {
            _updateMap = _br.GetValue(data, 1) != 0;
            if (_br.GetValue(data, 1) != 0)
            {
                _absoluteDelta = _br.GetValue(data, 1) != 0;
                for (var s = 0; s < 4; s++)
                    _segmentQuantizer[s] = _br.GetValue(data, 1) != 0 ? _br.GetSignedValue(data, 7) : 0;
                for (var s = 0; s < 4; s++)
                    _segmentFilter[s] = _br.GetValue(data, 1) != 0 ? _br.GetSignedValue(data, 6) : 0;
            }
            if (_updateMap)
            {
                for (var s = 0; s < 3; s++)
                    _segmentProbs[s] = _br.GetValue(data, 1) != 0 ? (byte)_br.GetValue(data, 8) : (byte)255;
            }
        }

        // Filter header.
        var simple = _br.GetValue(data, 1) != 0;
        _filterLevel = _br.GetValue(data, 6);
        _sharpness = _br.GetValue(data, 3);
        _useLfDelta = _br.GetValue(data, 1) != 0;
        if (_useLfDelta && _br.GetValue(data, 1) != 0)
        {
            for (var i = 0; i < 4; i++)
                if (_br.GetValue(data, 1) != 0)
                    _refLfDelta[i] = _br.GetSignedValue(data, 6);
            for (var i = 0; i < 4; i++)
                if (_br.GetValue(data, 1) != 0)
                    _modeLfDelta[i] = _br.GetSignedValue(data, 6);
        }
        _filterType = _filterLevel == 0 ? 0 : simple ? 1 : 2;

        // Token partitions.
        var partitionsStart = start + partitionLength;
        var size = data.Length - partitionsStart;
        var lastPart = (1 << _br.GetValue(data, 2)) - 1;
        _partMask = lastPart;
        if (size < 3 * lastPart)
            throw Error("truncated partition table.");
        var partStart = partitionsStart + lastPart * 3;
        var sizeLeft = size - lastPart * 3;
        for (var p = 0; p < lastPart; p++)
        {
            var sz = partitionsStart + 3 * p;
            var psize = data[sz] | (data[sz + 1] << 8) | (data[sz + 2] << 16);
            if (psize > sizeLeft)
                psize = sizeLeft;
            _parts[p] = new Vp8BoolReader(partStart, psize);
            partStart += psize;
            sizeLeft -= psize;
        }
        _parts[lastPart] = new Vp8BoolReader(partStart, sizeLeft);
        if (partStart >= data.Length)
            throw Error("truncated data.");

        ParseQuantizers();
        _br.GetValue(data, 1); // refresh entropy probabilities: ignored for a single key frame
        ParseProbabilities();
        if (_br.Eof)
            throw Error("truncated header.");
        PrecomputeFilterStrengths();
    }

    private void ParseQuantizers()
    {
        var data = _data;
        var baseQ = _br.GetValue(data, 7);
        var dqy1Dc = _br.GetValue(data, 1) != 0 ? _br.GetSignedValue(data, 4) : 0;
        var dqy2Dc = _br.GetValue(data, 1) != 0 ? _br.GetSignedValue(data, 4) : 0;
        var dqy2Ac = _br.GetValue(data, 1) != 0 ? _br.GetSignedValue(data, 4) : 0;
        var dquvDc = _br.GetValue(data, 1) != 0 ? _br.GetSignedValue(data, 4) : 0;
        var dquvAc = _br.GetValue(data, 1) != 0 ? _br.GetSignedValue(data, 4) : 0;
        var dc = Vp8Tables.DcQuantizer;
        var ac = Vp8Tables.AcQuantizer;
        for (var i = 0; i < 4; i++)
        {
            int q;
            if (_useSegment)
            {
                q = _segmentQuantizer[i];
                if (!_absoluteDelta)
                    q += baseQ;
            }
            else if (i > 0)
            {
                _quant[i] = _quant[0];
                continue;
            }
            else
            {
                q = baseQ;
            }
            ref var m = ref _quant[i];
            m.Y1Dc = dc[Math.Clamp(q + dqy1Dc, 0, 127)];
            m.Y1Ac = ac[Math.Clamp(q, 0, 127)];
            m.Y2Dc = dc[Math.Clamp(q + dqy2Dc, 0, 127)] * 2;
            m.Y2Ac = (ac[Math.Clamp(q + dqy2Ac, 0, 127)] * 101581) >> 16;
            if (m.Y2Ac < 8)
                m.Y2Ac = 8;
            m.UvDc = dc[Math.Clamp(q + dquvDc, 0, 117)];
            m.UvAc = ac[Math.Clamp(q + dquvAc, 0, 127)];
        }
    }

    private void ParseProbabilities()
    {
        var data = _data;
        var update = Vp8Tables.CoefficientUpdateProbabilities;
        var defaults = Vp8Tables.DefaultCoefficientProbabilities;
        for (var i = 0; i < _probs.Length; i++)
            _probs[i] = _br.GetBit(data, update[i]) != 0 ? (byte)_br.GetValue(data, 8) : defaults[i];
        _useSkipProb = _br.GetValue(data, 1) != 0;
        if (_useSkipProb)
            _skipProb = _br.GetValue(data, 8);
    }

    private void PrecomputeFilterStrengths()
    {
        if (_filterType == 0)
            return;
        for (var s = 0; s < 4; s++)
        {
            int baseLevel;
            if (_useSegment)
            {
                baseLevel = _segmentFilter[s];
                if (!_absoluteDelta)
                    baseLevel += _filterLevel;
            }
            else
            {
                baseLevel = _filterLevel;
            }
            for (var i4x4 = 0; i4x4 <= 1; i4x4++)
            {
                ref var info = ref _strengths[s * 2 + i4x4];
                var level = baseLevel;
                if (_useLfDelta)
                {
                    level += _refLfDelta[0];
                    if (i4x4 != 0)
                        level += _modeLfDelta[0];
                }
                level = Math.Clamp(level, 0, 63);
                if (level > 0)
                {
                    var ilevel = level;
                    if (_sharpness > 0)
                    {
                        ilevel >>= _sharpness > 4 ? 2 : 1;
                        if (ilevel > 9 - _sharpness)
                            ilevel = 9 - _sharpness;
                    }
                    if (ilevel < 1)
                        ilevel = 1;
                    info.InnerLevel = (byte)ilevel;
                    info.Limit = (byte)(2 * level + ilevel);
                    info.HevThreshold = (byte)(level >= 40 ? 2 : level >= 15 ? 1 : 0);
                }
                else
                {
                    info.Limit = 0;
                }
                info.Inner = i4x4 != 0;
            }
        }
    }

    // ---- Macroblocks -----------------------------------------------------------------------

    private void DecodeMacroblocks(byte[] yPlane, byte[] uPlane, byte[] vPlane, int yStride, int uvStride, FilterInfo[] filterInfo)
    {
        var data = _data;
        var mbW = _mbW;
        var mbH = _mbH;

        Span<byte> work = stackalloc byte[WorkSize];
        Span<short> coeffs = stackalloc short[384];
        Span<byte> modes = stackalloc byte[16];
        Span<byte> intraLeft = stackalloc byte[4];
        var intraTop = new byte[4 * mbW];
        var topNz = new byte[mbW];   // bits 0-3 luma, 4-5 U, 6-7 V
        var topNzDc = new byte[mbW];
        var topY = new byte[16 * mbW];
        var topU = new byte[8 * mbW];
        var topV = new byte[8 * mbW];
        var subModeProbs = Vp8Tables.SubBlockModeProbabilities;
        var tree = SubBlockModeTree;

        for (var mbY = 0; mbY < mbH; mbY++)
        {
            ref var tokens = ref _parts[mbY & _partMask];
            intraLeft.Clear(); // B_DC_PRED
            uint leftNz = 0;
            var leftNzDc = 0;

            // Borders of the work area: 129 to the left, 127 above the first row.
            for (var j = 0; j < 16; j++)
                work[YOff + j * Bps - 1] = 129;
            for (var j = 0; j < 8; j++)
            {
                work[UOff + j * Bps - 1] = 129;
                work[VOff + j * Bps - 1] = 129;
            }
            if (mbY > 0)
            {
                work[YOff - 1 - Bps] = work[UOff - 1 - Bps] = work[VOff - 1 - Bps] = 129;
            }
            else
            {
                work.Slice(YOff - Bps - 1, 16 + 4 + 1).Fill(127);
                work.Slice(UOff - Bps - 1, 8 + 1).Fill(127);
                work.Slice(VOff - Bps - 1, 8 + 1).Fill(127);
            }

            for (var mbX = 0; mbX < mbW; mbX++)
            {
                // ---- Intra modes (first partition) ----
                var segment = 0;
                if (_updateMap)
                {
                    segment = _br.GetBit(data, _segmentProbs[0]) == 0
                        ? _br.GetBit(data, _segmentProbs[1])
                        : _br.GetBit(data, _segmentProbs[2]) + 2;
                }
                var skip = _useSkipProb && _br.GetBit(data, _skipProb) != 0;
                var isI4x4 = _br.GetBit(data, 145) == 0;
                var top = intraTop.AsSpan(4 * mbX, 4);
                if (!isI4x4)
                {
                    var ymode = _br.GetBit(data, 156) != 0
                        ? (_br.GetBit(data, 128) != 0 ? TmPred : HPred)
                        : (_br.GetBit(data, 163) != 0 ? VPred : DcPred);
                    modes[0] = (byte)ymode;
                    top.Fill((byte)ymode);
                    intraLeft.Fill((byte)ymode);
                }
                else
                {
                    for (var y = 0; y < 4; y++)
                    {
                        int ymode = intraLeft[y];
                        for (var x = 0; x < 4; x++)
                        {
                            var prob = subModeProbs.Slice((top[x] * 10 + ymode) * 9, 9);
                            int i = tree[_br.GetBit(data, prob[0])];
                            while (i > 0)
                                i = tree[2 * i + _br.GetBit(data, prob[i])];
                            ymode = -i;
                            top[x] = (byte)ymode;
                        }
                        top.CopyTo(modes.Slice(y * 4, 4));
                        intraLeft[y] = (byte)ymode;
                    }
                }
                var uvMode = _br.GetBit(data, 142) == 0 ? DcPred
                    : _br.GetBit(data, 114) == 0 ? VPred
                    : _br.GetBit(data, 183) != 0 ? TmPred : HPred;

                // ---- Residuals (token partition) ----
                uint nonZeroY = 0, nonZeroUv = 0;
                if (!skip)
                {
                    skip = ParseResiduals(ref tokens, coeffs, isI4x4, in _quant[segment], ref topNz[mbX], ref leftNz, ref topNzDc[mbX], ref leftNzDc, out nonZeroY, out nonZeroUv);
                }
                else
                {
                    leftNz = 0;
                    topNz[mbX] = 0;
                    if (!isI4x4)
                    {
                        leftNzDc = 0;
                        topNzDc[mbX] = 0;
                    }
                }
                if (_filterType > 0)
                {
                    var info = _strengths[segment * 2 + (isI4x4 ? 1 : 0)];
                    info.Inner |= !skip;
                    filterInfo[mbY * mbW + mbX] = info;
                }

                // ---- Reconstruction ----
                if (mbX > 0)
                {
                    for (var j = -1; j < 16; j++)
                        work.Slice(YOff + j * Bps + 12, 4).CopyTo(work.Slice(YOff + j * Bps - 4, 4));
                    for (var j = -1; j < 8; j++)
                    {
                        work.Slice(UOff + j * Bps + 4, 4).CopyTo(work.Slice(UOff + j * Bps - 4, 4));
                        work.Slice(VOff + j * Bps + 4, 4).CopyTo(work.Slice(VOff + j * Bps - 4, 4));
                    }
                }
                if (mbY > 0)
                {
                    topY.AsSpan(16 * mbX, 16).CopyTo(work.Slice(YOff - Bps, 16));
                    topU.AsSpan(8 * mbX, 8).CopyTo(work.Slice(UOff - Bps, 8));
                    topV.AsSpan(8 * mbX, 8).CopyTo(work.Slice(VOff - Bps, 8));
                }

                if (isI4x4)
                {
                    var topRight = work.Slice(YOff - Bps + 16, 4);
                    if (mbY > 0)
                    {
                        if (mbX >= mbW - 1)
                            topRight.Fill(topY[16 * mbX + 15]);
                        else
                            topY.AsSpan(16 * (mbX + 1), 4).CopyTo(topRight);
                    }
                    // The same four samples serve the sub-blocks of the right column in every row.
                    topRight.CopyTo(work.Slice(YOff - Bps + 16 + 4 * Bps, 4));
                    topRight.CopyTo(work.Slice(YOff - Bps + 16 + 8 * Bps, 4));
                    topRight.CopyTo(work.Slice(YOff - Bps + 16 + 12 * Bps, 4));

                    var bits = nonZeroY;
                    for (var n = 0; n < 16; n++, bits <<= 2)
                    {
                        var dst = YOff + (n & 3) * 4 + (n >> 2) * 4 * Bps;
                        PredictLuma4(work, dst, modes[n]);
                        DoTransform(bits, coeffs.Slice(n * 16, 16), work, dst);
                    }
                }
                else
                {
                    PredictBlock(work, YOff, 16, CheckMode(mbX, mbY, modes[0]));
                    var bits = nonZeroY;
                    if (bits != 0)
                    {
                        for (var n = 0; n < 16; n++, bits <<= 2)
                            DoTransform(bits, coeffs.Slice(n * 16, 16), work, YOff + (n & 3) * 4 + (n >> 2) * 4 * Bps);
                    }
                }

                var uvPred = CheckMode(mbX, mbY, uvMode);
                PredictBlock(work, UOff, 8, uvPred);
                PredictBlock(work, VOff, 8, uvPred);
                if (nonZeroUv != 0)
                {
                    DoUvTransform(nonZeroUv, coeffs.Slice(16 * 16, 64), work, UOff);
                    DoUvTransform(nonZeroUv >> 8, coeffs.Slice(20 * 16, 64), work, VOff);
                }

                if (mbY < mbH - 1)
                {
                    work.Slice(YOff + 15 * Bps, 16).CopyTo(topY.AsSpan(16 * mbX));
                    work.Slice(UOff + 7 * Bps, 8).CopyTo(topU.AsSpan(8 * mbX));
                    work.Slice(VOff + 7 * Bps, 8).CopyTo(topV.AsSpan(8 * mbX));
                }

                var yOut = mbY * 16 * yStride + mbX * 16;
                for (var j = 0; j < 16; j++)
                    work.Slice(YOff + j * Bps, 16).CopyTo(yPlane.AsSpan(yOut + j * yStride));
                var uvOut = mbY * 8 * uvStride + mbX * 8;
                for (var j = 0; j < 8; j++)
                {
                    work.Slice(UOff + j * Bps, 8).CopyTo(uPlane.AsSpan(uvOut + j * uvStride));
                    work.Slice(VOff + j * Bps, 8).CopyTo(vPlane.AsSpan(uvOut + j * uvStride));
                }
            }

            if (_br.Eof || tokens.Eof)
                throw Error("premature end of data.");
        }
    }

    private static int CheckMode(int mbX, int mbY, int mode)
    {
        if (mode == BDcPred)
        {
            if (mbX == 0)
                return mbY == 0 ? 6 : 5; // no top and left / no left
            return mbY == 0 ? 4 : BDcPred; // no top
        }
        return mode;
    }

    private bool ParseResiduals(ref Vp8BoolReader tokens, scoped Span<short> dst, bool isI4x4, in QuantMatrix q,
        ref byte topNzRef, ref uint leftNzRef, ref byte topNzDc, ref int leftNzDc, out uint nonZeroY, out uint nonZeroUv)
    {
        nonZeroY = 0;
        nonZeroUv = 0;
        dst.Clear();
        int first, acType;
        if (!isI4x4)
        {
            Span<short> dc = stackalloc short[16];
            dc.Clear();
            var ctx = topNzDc + leftNzDc;
            var nz = GetCoeffs(ref tokens, 1, ctx, q.Y2Dc, q.Y2Ac, 0, dc);
            topNzDc = (byte)(nz > 0 ? 1 : 0);
            leftNzDc = nz > 0 ? 1 : 0;
            if (nz > 1)
            {
                TransformWht(dc, dst);
            }
            else
            {
                var dc0 = (short)((dc[0] + 3) >> 3);
                for (var i = 0; i < 16 * 16; i += 16)
                    dst[i] = dc0;
            }
            first = 1;
            acType = 0;
        }
        else
        {
            first = 0;
            acType = 3;
        }

        uint tnz = (uint)(topNzRef & 0x0F);
        uint lnz = leftNzRef & 0x0F;
        var offset = 0;
        for (var y = 0; y < 4; y++)
        {
            var l = (int)(lnz & 1);
            uint nzCoeffs = 0;
            for (var x = 0; x < 4; x++)
            {
                var ctx = l + (int)(tnz & 1);
                var block = dst.Slice(offset, 16);
                var nz = GetCoeffs(ref tokens, acType, ctx, q.Y1Dc, q.Y1Ac, first, block);
                l = nz > first ? 1 : 0;
                tnz = (tnz >> 1) | ((uint)l << 7);
                nzCoeffs = (nzCoeffs << 2) | (uint)(nz > 3 ? 3 : nz > 1 ? 2 : block[0] != 0 ? 1 : 0);
                offset += 16;
            }
            tnz >>= 4;
            lnz = (lnz >> 1) | ((uint)l << 7);
            nonZeroY = (nonZeroY << 8) | nzCoeffs;
        }
        var outTopNz = tnz;
        var outLeftNz = lnz >> 4;

        for (var ch = 0; ch < 4; ch += 2)
        {
            uint nzCoeffs = 0;
            tnz = (uint)topNzRef >> (4 + ch);
            lnz = leftNzRef >> (4 + ch);
            for (var y = 0; y < 2; y++)
            {
                var l = (int)(lnz & 1);
                for (var x = 0; x < 2; x++)
                {
                    var ctx = l + (int)(tnz & 1);
                    var block = dst.Slice(offset, 16);
                    var nz = GetCoeffs(ref tokens, 2, ctx, q.UvDc, q.UvAc, 0, block);
                    l = nz > 0 ? 1 : 0;
                    tnz = (tnz >> 1) | ((uint)l << 3);
                    nzCoeffs = (nzCoeffs << 2) | (uint)(nz > 3 ? 3 : nz > 1 ? 2 : block[0] != 0 ? 1 : 0);
                    offset += 16;
                }
                tnz >>= 2;
                lnz = (lnz >> 1) | ((uint)l << 5);
            }
            nonZeroUv |= nzCoeffs << (4 * ch);
            outTopNz |= (tnz << 4) << ch;
            outLeftNz |= (lnz & 0xF0) << ch;
        }
        topNzRef = (byte)outTopNz;
        leftNzRef = outLeftNz;
        return (nonZeroY | nonZeroUv) == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ProbIndex(int type, int band, int ctx) => ((type * 8 + band) * 3 + ctx) * 11;

    private int GetCoeffs(ref Vp8BoolReader br, int type, int ctx, int dqDc, int dqAc, int n, scoped Span<short> output)
    {
        var data = _data;
        ReadOnlySpan<byte> probs = _probs;
        var bands = Bands;
        var p = ProbIndex(type, bands[n], ctx);
        for (; n < 16; n++)
        {
            if (br.GetBit(data, probs[p]) == 0)
                return n;
            while (br.GetBit(data, probs[p + 1]) == 0)
            {
                p = ProbIndex(type, bands[++n], 0);
                if (n == 16)
                    return 16;
            }
            var next = ProbIndex(type, bands[n + 1], 0);
            int v;
            if (br.GetBit(data, probs[p + 2]) == 0)
            {
                v = 1;
                p = next + 11;
            }
            else
            {
                v = GetLargeValue(ref br, probs.Slice(p, 11));
                p = next + 22;
            }
            output[Zigzag[n]] = (short)(br.GetSigned(data, v) * (n > 0 ? dqAc : dqDc));
        }
        return 16;
    }

    private int GetLargeValue(ref Vp8BoolReader br, scoped ReadOnlySpan<byte> p)
    {
        var data = _data;
        int v;
        if (br.GetBit(data, p[3]) == 0)
        {
            v = br.GetBit(data, p[4]) == 0 ? 2 : 3 + br.GetBit(data, p[5]);
        }
        else if (br.GetBit(data, p[6]) == 0)
        {
            if (br.GetBit(data, p[7]) == 0)
            {
                v = 5 + br.GetBit(data, 159);
            }
            else
            {
                v = 7 + 2 * br.GetBit(data, 165);
                v += br.GetBit(data, 145);
            }
        }
        else
        {
            var bit1 = br.GetBit(data, p[8]);
            var bit0 = br.GetBit(data, p[9 + bit1]);
            var cat = 2 * bit1 + bit0;
            var tab = cat switch { 0 => Cat3, 1 => Cat4, 2 => Cat5, _ => Cat6 };
            v = 0;
            for (var i = 0; tab[i] != 0; i++)
                v += v + br.GetBit(data, tab[i]);
            v += 3 + (8 << cat);
        }
        return v;
    }

    // ---- Inverse transforms ----------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Mul1(int a) => ((a * 20091) >> 16) + a;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Mul2(int a) => (a * 35468) >> 16;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clip8(int v) => (uint)v <= 255 ? (byte)v : v < 0 ? (byte)0 : (byte)255;

    private static void DoTransform(uint bits, ReadOnlySpan<short> src, Span<byte> work, int dst)
    {
        switch (bits >> 30)
        {
            case 3:
            case 2:
                TransformOne(src, work, dst);
                break;
            case 1:
                TransformDc(src[0], work, dst);
                break;
        }
    }

    private static void DoUvTransform(uint bits, ReadOnlySpan<short> src, Span<byte> work, int dst)
    {
        if ((bits & 0xFF) == 0)
            return;
        // Blocks in the order top-left, top-right, bottom-left, bottom-right; two bits each, the first in the top bits.
        for (var n = 0; n < 4; n++)
        {
            var code = (bits >> (6 - 2 * n)) & 3;
            var at = dst + (n & 1) * 4 + (n >> 1) * 4 * Bps;
            if (code >= 2)
                TransformOne(src.Slice(n * 16, 16), work, at);
            else if (src[n * 16] != 0)
                TransformDc(src[n * 16], work, at);
        }
    }

    private static void TransformOne(ReadOnlySpan<short> input, Span<byte> work, int dst)
    {
        Span<int> tmp = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var a = input[i] + input[8 + i];
            var b = input[i] - input[8 + i];
            var c = Mul2(input[4 + i]) - Mul1(input[12 + i]);
            var d = Mul1(input[4 + i]) + Mul2(input[12 + i]);
            tmp[4 * i] = a + d;
            tmp[4 * i + 1] = b + c;
            tmp[4 * i + 2] = b - c;
            tmp[4 * i + 3] = a - d;
        }
        for (var i = 0; i < 4; i++)
        {
            var dc = tmp[i] + 4;
            var a = dc + tmp[8 + i];
            var b = dc - tmp[8 + i];
            var c = Mul2(tmp[4 + i]) - Mul1(tmp[12 + i]);
            var d = Mul1(tmp[4 + i]) + Mul2(tmp[12 + i]);
            var row = work.Slice(dst + i * Bps, 4);
            row[0] = Clip8(row[0] + ((a + d) >> 3));
            row[1] = Clip8(row[1] + ((b + c) >> 3));
            row[2] = Clip8(row[2] + ((b - c) >> 3));
            row[3] = Clip8(row[3] + ((a - d) >> 3));
        }
    }

    private static void TransformDc(int dcValue, Span<byte> work, int dst)
    {
        var dc = (dcValue + 4) >> 3;
        for (var j = 0; j < 4; j++)
        {
            var row = work.Slice(dst + j * Bps, 4);
            row[0] = Clip8(row[0] + dc);
            row[1] = Clip8(row[1] + dc);
            row[2] = Clip8(row[2] + dc);
            row[3] = Clip8(row[3] + dc);
        }
    }

    private static void TransformWht(ReadOnlySpan<short> input, Span<short> output)
    {
        Span<int> tmp = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var a0 = input[i] + input[12 + i];
            var a1 = input[4 + i] + input[8 + i];
            var a2 = input[4 + i] - input[8 + i];
            var a3 = input[i] - input[12 + i];
            tmp[i] = a0 + a1;
            tmp[8 + i] = a0 - a1;
            tmp[4 + i] = a3 + a2;
            tmp[12 + i] = a3 - a2;
        }
        for (var i = 0; i < 4; i++)
        {
            var dc = tmp[i * 4] + 3;
            var a0 = dc + tmp[3 + i * 4];
            var a1 = tmp[1 + i * 4] + tmp[2 + i * 4];
            var a2 = tmp[1 + i * 4] - tmp[2 + i * 4];
            var a3 = dc - tmp[3 + i * 4];
            var o = i * 64;
            output[o] = (short)((a0 + a1) >> 3);
            output[o + 16] = (short)((a3 + a2) >> 3);
            output[o + 32] = (short)((a0 - a1) >> 3);
            output[o + 48] = (short)((a3 - a2) >> 3);
        }
    }

    // ---- Intra prediction ------------------------------------------------------------------

    /// <summary>16×16 luma and 8×8 chroma prediction; modes 4–6 are DC without top, without left and without both.</summary>
    private static void PredictBlock(Span<byte> work, int dst, int size, int mode)
    {
        var shift = size == 16 ? 4 : 3;
        switch (mode)
        {
            case TmPred:
                TrueMotion(work, dst, size);
                return;
            case VPred:
            {
                var top = work.Slice(dst - Bps, size);
                for (var j = 0; j < size; j++)
                    top.CopyTo(work.Slice(dst + j * Bps, size));
                return;
            }
            case HPred:
                for (var j = 0; j < size; j++)
                    work.Slice(dst + j * Bps, size).Fill(work[dst + j * Bps - 1]);
                return;
        }

        int value;
        switch (mode)
        {
            case DcPred:
            {
                var dc = size;
                for (var j = 0; j < size; j++)
                    dc += work[dst - 1 + j * Bps] + work[dst + j - Bps];
                value = dc >> (shift + 1);
                break;
            }
            case 4: // no top
            {
                var dc = size >> 1;
                for (var j = 0; j < size; j++)
                    dc += work[dst - 1 + j * Bps];
                value = dc >> shift;
                break;
            }
            case 5: // no left
            {
                var dc = size >> 1;
                for (var j = 0; j < size; j++)
                    dc += work[dst + j - Bps];
                value = dc >> shift;
                break;
            }
            default:
                value = 0x80;
                break;
        }
        for (var j = 0; j < size; j++)
            work.Slice(dst + j * Bps, size).Fill((byte)value);
    }

    private static void TrueMotion(Span<byte> work, int dst, int size)
    {
        var top = work.Slice(dst - Bps, size);
        int topLeft = work[dst - Bps - 1];
        for (var y = 0; y < size; y++)
        {
            var row = work.Slice(dst + y * Bps, size);
            var delta = work[dst + y * Bps - 1] - topLeft;
            for (var x = 0; x < size; x++)
                row[x] = Clip8(top[x] + delta);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Avg2(int a, int b) => (byte)((a + b + 1) >> 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Avg3(int a, int b, int c) => (byte)((a + 2 * b + c + 2) >> 2);

    private static void PredictLuma4(Span<byte> w, int dst, int mode)
    {
        // Naming follows the specification: X is the top-left sample, A–H the row above, I–L the column to the left.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int At(int d, int x, int y) => d + x + y * Bps;

        int top = dst - Bps;
        switch (mode)
        {
            case BDcPred:
            {
                var dc = 4;
                for (var i = 0; i < 4; i++)
                    dc += w[top + i] + w[dst - 1 + i * Bps];
                dc >>= 3;
                for (var i = 0; i < 4; i++)
                    w.Slice(dst + i * Bps, 4).Fill((byte)dc);
                break;
            }
            case BTmPred:
                TrueMotion(w, dst, 4);
                break;
            case BVePred:
            {
                var v0 = Avg3(w[top - 1], w[top], w[top + 1]);
                var v1 = Avg3(w[top], w[top + 1], w[top + 2]);
                var v2 = Avg3(w[top + 1], w[top + 2], w[top + 3]);
                var v3 = Avg3(w[top + 2], w[top + 3], w[top + 4]);
                for (var i = 0; i < 4; i++)
                {
                    var row = w.Slice(dst + i * Bps, 4);
                    row[0] = v0;
                    row[1] = v1;
                    row[2] = v2;
                    row[3] = v3;
                }
                break;
            }
            case BHePred:
            {
                int a = w[dst - 1 - Bps], b = w[dst - 1], c = w[dst - 1 + Bps], d = w[dst - 1 + 2 * Bps], e = w[dst - 1 + 3 * Bps];
                w.Slice(dst, 4).Fill(Avg3(a, b, c));
                w.Slice(dst + Bps, 4).Fill(Avg3(b, c, d));
                w.Slice(dst + 2 * Bps, 4).Fill(Avg3(c, d, e));
                w.Slice(dst + 3 * Bps, 4).Fill(Avg3(d, e, e));
                break;
            }
            case BRdPred:
            {
                int I = w[dst - 1], J = w[dst - 1 + Bps], K = w[dst - 1 + 2 * Bps], L = w[dst - 1 + 3 * Bps];
                int X = w[top - 1], A = w[top], B = w[top + 1], C = w[top + 2], D = w[top + 3];
                w[At(dst, 0, 3)] = Avg3(J, K, L);
                w[At(dst, 1, 3)] = w[At(dst, 0, 2)] = Avg3(I, J, K);
                w[At(dst, 2, 3)] = w[At(dst, 1, 2)] = w[At(dst, 0, 1)] = Avg3(X, I, J);
                w[At(dst, 3, 3)] = w[At(dst, 2, 2)] = w[At(dst, 1, 1)] = w[At(dst, 0, 0)] = Avg3(A, X, I);
                w[At(dst, 3, 2)] = w[At(dst, 2, 1)] = w[At(dst, 1, 0)] = Avg3(B, A, X);
                w[At(dst, 3, 1)] = w[At(dst, 2, 0)] = Avg3(C, B, A);
                w[At(dst, 3, 0)] = Avg3(D, C, B);
                break;
            }
            case BLdPred:
            {
                int A = w[top], B = w[top + 1], C = w[top + 2], D = w[top + 3], E = w[top + 4], F = w[top + 5], G = w[top + 6], H = w[top + 7];
                w[At(dst, 0, 0)] = Avg3(A, B, C);
                w[At(dst, 1, 0)] = w[At(dst, 0, 1)] = Avg3(B, C, D);
                w[At(dst, 2, 0)] = w[At(dst, 1, 1)] = w[At(dst, 0, 2)] = Avg3(C, D, E);
                w[At(dst, 3, 0)] = w[At(dst, 2, 1)] = w[At(dst, 1, 2)] = w[At(dst, 0, 3)] = Avg3(D, E, F);
                w[At(dst, 3, 1)] = w[At(dst, 2, 2)] = w[At(dst, 1, 3)] = Avg3(E, F, G);
                w[At(dst, 3, 2)] = w[At(dst, 2, 3)] = Avg3(F, G, H);
                w[At(dst, 3, 3)] = Avg3(G, H, H);
                break;
            }
            case BVrPred:
            {
                int I = w[dst - 1], J = w[dst - 1 + Bps], K = w[dst - 1 + 2 * Bps];
                int X = w[top - 1], A = w[top], B = w[top + 1], C = w[top + 2], D = w[top + 3];
                w[At(dst, 0, 0)] = w[At(dst, 1, 2)] = Avg2(X, A);
                w[At(dst, 1, 0)] = w[At(dst, 2, 2)] = Avg2(A, B);
                w[At(dst, 2, 0)] = w[At(dst, 3, 2)] = Avg2(B, C);
                w[At(dst, 3, 0)] = Avg2(C, D);
                w[At(dst, 0, 3)] = Avg3(K, J, I);
                w[At(dst, 0, 2)] = Avg3(J, I, X);
                w[At(dst, 0, 1)] = w[At(dst, 1, 3)] = Avg3(I, X, A);
                w[At(dst, 1, 1)] = w[At(dst, 2, 3)] = Avg3(X, A, B);
                w[At(dst, 2, 1)] = w[At(dst, 3, 3)] = Avg3(A, B, C);
                w[At(dst, 3, 1)] = Avg3(B, C, D);
                break;
            }
            case BVlPred:
            {
                int A = w[top], B = w[top + 1], C = w[top + 2], D = w[top + 3], E = w[top + 4], F = w[top + 5], G = w[top + 6], H = w[top + 7];
                w[At(dst, 0, 0)] = Avg2(A, B);
                w[At(dst, 1, 0)] = w[At(dst, 0, 2)] = Avg2(B, C);
                w[At(dst, 2, 0)] = w[At(dst, 1, 2)] = Avg2(C, D);
                w[At(dst, 3, 0)] = w[At(dst, 2, 2)] = Avg2(D, E);
                w[At(dst, 0, 1)] = Avg3(A, B, C);
                w[At(dst, 1, 1)] = w[At(dst, 0, 3)] = Avg3(B, C, D);
                w[At(dst, 2, 1)] = w[At(dst, 1, 3)] = Avg3(C, D, E);
                w[At(dst, 3, 1)] = w[At(dst, 2, 3)] = Avg3(D, E, F);
                w[At(dst, 3, 2)] = Avg3(E, F, G);
                w[At(dst, 3, 3)] = Avg3(F, G, H);
                break;
            }
            case BHuPred:
            {
                int I = w[dst - 1], J = w[dst - 1 + Bps], K = w[dst - 1 + 2 * Bps], L = w[dst - 1 + 3 * Bps];
                w[At(dst, 0, 0)] = Avg2(I, J);
                w[At(dst, 2, 0)] = w[At(dst, 0, 1)] = Avg2(J, K);
                w[At(dst, 2, 1)] = w[At(dst, 0, 2)] = Avg2(K, L);
                w[At(dst, 1, 0)] = Avg3(I, J, K);
                w[At(dst, 3, 0)] = w[At(dst, 1, 1)] = Avg3(J, K, L);
                w[At(dst, 3, 1)] = w[At(dst, 1, 2)] = Avg3(K, L, L);
                w[At(dst, 3, 2)] = w[At(dst, 2, 2)] = w[At(dst, 0, 3)] = w[At(dst, 1, 3)] = w[At(dst, 2, 3)] = w[At(dst, 3, 3)] = (byte)L;
                break;
            }
            case BHdPred:
            {
                int I = w[dst - 1], J = w[dst - 1 + Bps], K = w[dst - 1 + 2 * Bps], L = w[dst - 1 + 3 * Bps];
                int X = w[top - 1], A = w[top], B = w[top + 1], C = w[top + 2];
                w[At(dst, 0, 0)] = w[At(dst, 2, 1)] = Avg2(I, X);
                w[At(dst, 0, 1)] = w[At(dst, 2, 2)] = Avg2(J, I);
                w[At(dst, 0, 2)] = w[At(dst, 2, 3)] = Avg2(K, J);
                w[At(dst, 0, 3)] = Avg2(L, K);
                w[At(dst, 3, 0)] = Avg3(A, B, C);
                w[At(dst, 2, 0)] = Avg3(X, A, B);
                w[At(dst, 1, 0)] = w[At(dst, 3, 1)] = Avg3(I, X, A);
                w[At(dst, 1, 1)] = w[At(dst, 3, 2)] = Avg3(J, I, X);
                w[At(dst, 1, 2)] = w[At(dst, 3, 3)] = Avg3(K, J, I);
                w[At(dst, 1, 3)] = Avg3(L, K, J);
                break;
            }
        }
    }

    // ---- Loop filter -----------------------------------------------------------------------

    private void FilterFrame(byte[] yPlane, byte[] uPlane, byte[] vPlane, int yStride, int uvStride, FilterInfo[] filterInfo)
    {
        for (var mbY = 0; mbY < _mbH; mbY++)
        {
            for (var mbX = 0; mbX < _mbW; mbX++)
            {
                var info = filterInfo[mbY * _mbW + mbX];
                int limit = info.Limit;
                if (limit == 0)
                    continue;
                int ilevel = info.InnerLevel;
                var y = mbY * 16 * yStride + mbX * 16;
                if (_filterType == 1)
                {
                    if (mbX > 0)
                        SimpleFilter(yPlane, y, 1, yStride, limit + 4);
                    if (info.Inner)
                    {
                        for (var k = 1; k < 4; k++)
                            SimpleFilter(yPlane, y + 4 * k, 1, yStride, limit);
                    }
                    if (mbY > 0)
                        SimpleFilter(yPlane, y, yStride, 1, limit + 4);
                    if (info.Inner)
                    {
                        for (var k = 1; k < 4; k++)
                            SimpleFilter(yPlane, y + 4 * k * yStride, yStride, 1, limit);
                    }
                }
                else
                {
                    int hev = info.HevThreshold;
                    var uv = mbY * 8 * uvStride + mbX * 8;
                    if (mbX > 0)
                    {
                        FilterLoop(yPlane, y, 1, yStride, 16, limit + 4, ilevel, hev, true);
                        FilterLoop(uPlane, uv, 1, uvStride, 8, limit + 4, ilevel, hev, true);
                        FilterLoop(vPlane, uv, 1, uvStride, 8, limit + 4, ilevel, hev, true);
                    }
                    if (info.Inner)
                    {
                        for (var k = 1; k < 4; k++)
                            FilterLoop(yPlane, y + 4 * k, 1, yStride, 16, limit, ilevel, hev, false);
                        FilterLoop(uPlane, uv + 4, 1, uvStride, 8, limit, ilevel, hev, false);
                        FilterLoop(vPlane, uv + 4, 1, uvStride, 8, limit, ilevel, hev, false);
                    }
                    if (mbY > 0)
                    {
                        FilterLoop(yPlane, y, yStride, 1, 16, limit + 4, ilevel, hev, true);
                        FilterLoop(uPlane, uv, uvStride, 1, 8, limit + 4, ilevel, hev, true);
                        FilterLoop(vPlane, uv, uvStride, 1, 8, limit + 4, ilevel, hev, true);
                    }
                    if (info.Inner)
                    {
                        for (var k = 1; k < 4; k++)
                            FilterLoop(yPlane, y + 4 * k * yStride, yStride, 1, 16, limit, ilevel, hev, false);
                        FilterLoop(uPlane, uv + 4 * uvStride, uvStride, 1, 8, limit, ilevel, hev, false);
                        FilterLoop(vPlane, uv + 4 * uvStride, uvStride, 1, 8, limit, ilevel, hev, false);
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SClip1(int v) => Math.Clamp(v, -128, 127);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SClip2(int v) => Math.Clamp(v, -16, 15);

    /// <summary>Simple filter over 16 positions of one edge: <paramref name="step"/> crosses the edge, <paramref name="along"/> runs along it.</summary>
    private static void SimpleFilter(byte[] plane, int p, int step, int along, int thresh)
    {
        var thresh2 = 2 * thresh + 1;
        for (var i = 0; i < 16; i++, p += along)
        {
            int p1 = plane[p - 2 * step], p0 = plane[p - step], q0 = plane[p], q1 = plane[p + step];
            if (4 * Math.Abs(p0 - q0) + Math.Abs(p1 - q1) <= thresh2)
                DoFilter2(plane, p, step);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DoFilter2(byte[] plane, int p, int step)
    {
        int p1 = plane[p - 2 * step], p0 = plane[p - step], q0 = plane[p], q1 = plane[p + step];
        var a = 3 * (q0 - p0) + SClip1(p1 - q1);
        var a1 = SClip2((a + 4) >> 3);
        var a2 = SClip2((a + 3) >> 3);
        plane[p - step] = Clip8(p0 + a2);
        plane[p] = Clip8(q0 - a1);
    }

    /// <summary>Normal filter: macroblock edges (<paramref name="edge"/>) change three samples on each side, inner edges two.</summary>
    private static void FilterLoop(byte[] plane, int p, int step, int along, int size, int thresh, int ithresh, int hevThresh, bool edge)
    {
        var thresh2 = 2 * thresh + 1;
        for (; size > 0; size--, p += along)
        {
            int p3 = plane[p - 4 * step], p2 = plane[p - 3 * step], p1 = plane[p - 2 * step], p0 = plane[p - step];
            int q0 = plane[p], q1 = plane[p + step], q2 = plane[p + 2 * step], q3 = plane[p + 3 * step];
            if (4 * Math.Abs(p0 - q0) + Math.Abs(p1 - q1) > thresh2)
                continue;
            if (Math.Abs(p3 - p2) > ithresh || Math.Abs(p2 - p1) > ithresh || Math.Abs(p1 - p0) > ithresh ||
                Math.Abs(q3 - q2) > ithresh || Math.Abs(q2 - q1) > ithresh || Math.Abs(q1 - q0) > ithresh)
                continue;

            if (Math.Abs(p1 - p0) > hevThresh || Math.Abs(q1 - q0) > hevThresh)
            {
                DoFilter2(plane, p, step);
            }
            else if (edge)
            {
                var a = SClip1(3 * (q0 - p0) + SClip1(p1 - q1));
                var a1 = (27 * a + 63) >> 7;
                var a2 = (18 * a + 63) >> 7;
                var a3 = (9 * a + 63) >> 7;
                plane[p - 3 * step] = Clip8(p2 + a3);
                plane[p - 2 * step] = Clip8(p1 + a2);
                plane[p - step] = Clip8(p0 + a1);
                plane[p] = Clip8(q0 - a1);
                plane[p + step] = Clip8(q1 - a2);
                plane[p + 2 * step] = Clip8(q2 - a3);
            }
            else
            {
                var a = 3 * (q0 - p0);
                var a1 = SClip2((a + 4) >> 3);
                var a2 = SClip2((a + 3) >> 3);
                var a3 = (a1 + 1) >> 1;
                plane[p - 2 * step] = Clip8(p1 + a3);
                plane[p - step] = Clip8(p0 + a2);
                plane[p] = Clip8(q0 - a1);
                plane[p + step] = Clip8(q1 - a3);
            }
        }
    }
}

/// <summary>YUV 4:2:0 (BT.601, limited range) → RGBA with the 9-3-3-1 bilinear chroma upsampling of libwebp.</summary>
internal static class Vp8Yuv
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int MultHi(int v, int coeff) => (v * coeff) >> 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte Clip(int v) => (v & ~16383) == 0 ? (byte)(v >> 6) : v < 0 ? (byte)0 : (byte)255;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(int y, int u, int v, Span<byte> dst, int at)
    {
        var luma = MultHi(y, 19077);
        dst[at + 3] = 255;
        dst[at] = Clip(luma + MultHi(v, 26149) - 14234);
        dst[at + 1] = Clip(luma - MultHi(u, 6419) - MultHi(v, 13320) + 8708);
        dst[at + 2] = Clip(luma + MultHi(u, 33050) - 17685);
    }

    public static void ToRgba(ReadOnlySpan<byte> yPlane, int yStride, ReadOnlySpan<byte> uPlane, ReadOnlySpan<byte> vPlane, int uvStride,
        Span<byte> rgba, int width, int height)
    {
        var uvWidth = (width + 1) >> 1;
        var stride = width * 4;

        // First row: its chroma row serves as both neighbours.
        LinePair(yPlane[..width], default, uPlane[..uvWidth], vPlane[..uvWidth], uPlane[..uvWidth], vPlane[..uvWidth],
            rgba[..stride], default, width);

        // Rows 2k-1 and 2k lie between the chroma rows k-1 and k.
        var y = 1;
        for (; y + 1 < height; y += 2)
        {
            var k = (y + 1) >> 1;
            LinePair(yPlane.Slice(y * yStride, width), yPlane.Slice((y + 1) * yStride, width),
                uPlane.Slice((k - 1) * uvStride, uvWidth), vPlane.Slice((k - 1) * uvStride, uvWidth),
                uPlane.Slice(k * uvStride, uvWidth), vPlane.Slice(k * uvStride, uvWidth),
                rgba.Slice(y * stride, stride), rgba.Slice((y + 1) * stride, stride), width);
        }

        // Last row of an image with an even height.
        if (y < height)
        {
            var k = y >> 1;
            var u = uPlane.Slice(k * uvStride, uvWidth);
            var v = vPlane.Slice(k * uvStride, uvWidth);
            LinePair(yPlane.Slice(y * yStride, width), default, u, v, u, v, rgba.Slice(y * stride, stride), default, width);
        }
    }

    private static void LinePair(ReadOnlySpan<byte> topY, ReadOnlySpan<byte> bottomY, ReadOnlySpan<byte> topU, ReadOnlySpan<byte> topV,
        ReadOnlySpan<byte> curU, ReadOnlySpan<byte> curV, Span<byte> topDst, Span<byte> bottomDst, int len)
    {
        // U and V are packed into one integer (U in bits 0-15, V in bits 16-31) and filtered together.
        var hasBottom = !bottomY.IsEmpty;
        var lastPixelPair = (len - 1) >> 1;
        var tlUv = topU[0] | ((uint)topV[0] << 16);
        var lUv = curU[0] | ((uint)curV[0] << 16);
        {
            var uv0 = (3 * tlUv + lUv + 0x00020002u) >> 2;
            Store(topY[0], (int)(uv0 & 0xFF), (int)(uv0 >> 16), topDst, 0);
        }
        if (hasBottom)
        {
            var uv0 = (3 * lUv + tlUv + 0x00020002u) >> 2;
            Store(bottomY[0], (int)(uv0 & 0xFF), (int)(uv0 >> 16), bottomDst, 0);
        }
        for (var x = 1; x <= lastPixelPair; x++)
        {
            var tUv = topU[x] | ((uint)topV[x] << 16);
            var uv = curU[x] | ((uint)curV[x] << 16);
            var avg = tlUv + tUv + lUv + uv + 0x00080008u;
            var diag12 = (avg + 2 * (tUv + lUv)) >> 3;
            var diag03 = (avg + 2 * (tlUv + uv)) >> 3;
            {
                var uv0 = (diag12 + tlUv) >> 1;
                var uv1 = (diag03 + tUv) >> 1;
                Store(topY[2 * x - 1], (int)(uv0 & 0xFF), (int)((uv0 >> 16) & 0xFF), topDst, (2 * x - 1) * 4);
                Store(topY[2 * x], (int)(uv1 & 0xFF), (int)((uv1 >> 16) & 0xFF), topDst, 2 * x * 4);
            }
            if (hasBottom)
            {
                var uv0 = (diag03 + lUv) >> 1;
                var uv1 = (diag12 + uv) >> 1;
                Store(bottomY[2 * x - 1], (int)(uv0 & 0xFF), (int)((uv0 >> 16) & 0xFF), bottomDst, (2 * x - 1) * 4);
                Store(bottomY[2 * x], (int)(uv1 & 0xFF), (int)((uv1 >> 16) & 0xFF), bottomDst, 2 * x * 4);
            }
            tlUv = tUv;
            lUv = uv;
        }
        if ((len & 1) == 0)
        {
            {
                var uv0 = (3 * tlUv + lUv + 0x00020002u) >> 2;
                Store(topY[len - 1], (int)(uv0 & 0xFF), (int)(uv0 >> 16), topDst, (len - 1) * 4);
            }
            if (hasBottom)
            {
                var uv0 = (3 * lUv + tlUv + 0x00020002u) >> 2;
                Store(bottomY[len - 1], (int)(uv0 & 0xFF), (int)(uv0 >> 16), bottomDst, (len - 1) * 4);
            }
        }
    }
}
