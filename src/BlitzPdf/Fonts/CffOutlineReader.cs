using System.Buffers.Binary;

namespace BlitzPdf.Fonts;

/// <summary>
/// Reads glyph outlines from a 'CFF ' table (Adobe Technical Notes 5176 and 5177): Type 2 charstrings with local and
/// global subroutines, hints (skipped), flex operators, and CID-keyed fonts (FDArray/FDSelect). CFF2 (variable fonts)
/// is not read.
/// </summary>
internal sealed class CffOutlineReader
{
    private readonly FontFace _face;
    private readonly int _tableOffset; // position of 'CFF ' in the font data
    private readonly int _tableLength;
    private readonly Index _charStrings;
    private readonly Index _globalSubrs;
    private readonly Index[] _localSubrs; // one per font dictionary (one for a font that is not CID-keyed)
    private readonly byte[]? _fdSelect;   // glyph → font dictionary; null = always 0

    private readonly record struct Index(int Count, int OffSize, int Offsets, int Data)
    {
        public static readonly Index None = new(0, 1, 0, 0);
    }

    private CffOutlineReader(FontFace face, int tableOffset, int tableLength, Index charStrings, Index globalSubrs, Index[] localSubrs, byte[]? fdSelect)
    {
        _face = face;
        _tableOffset = tableOffset;
        _tableLength = tableLength;
        _charStrings = charStrings;
        _globalSubrs = globalSubrs;
        _localSubrs = localSubrs;
        _fdSelect = fdSelect;
    }

    public static CffOutlineReader? TryCreate(FontFace face)
    {
        try
        {
            if (!face.TryTable("CFF ", out var cff) || cff.Length < 4 || cff[0] != 1)
                return null;
            // The table's position: its span starts inside the font data.
            var all = face.Data.Span;
            var tableOffset = (int)System.Runtime.CompilerServices.Unsafe.ByteOffset(
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(all),
                ref System.Runtime.InteropServices.MemoryMarshal.GetReference(cff));

            var p = (int)cff[2]; // header size
            var names = ReadIndex(cff, p, out p);
            _ = names;
            var topDicts = ReadIndex(cff, p, out p);
            _ = ReadIndex(cff, p, out p); // strings
            var globalSubrs = ReadIndex(cff, p, out _);
            if (topDicts.Count < 1)
                return null;

            var top = ReadDict(Item(cff, topDicts, 0));
            if (top.CharStringType != 2 || top.CharStrings <= 0)
                return null;
            var charStrings = ReadIndex(cff, top.CharStrings, out _);

            Index[] localSubrs;
            byte[]? fdSelect = null;
            if (top.FdArray > 0)
            {
                var fonts = ReadIndex(cff, top.FdArray, out _);
                localSubrs = new Index[Math.Max(1, fonts.Count)];
                for (var i = 0; i < fonts.Count; i++)
                    localSubrs[i] = LocalSubrs(cff, ReadDict(Item(cff, fonts, i)));
                if (top.FdSelect > 0)
                    fdSelect = ReadFdSelect(cff, top.FdSelect, charStrings.Count);
            }
            else
            {
                localSubrs = [LocalSubrs(cff, top)];
            }
            return new CffOutlineReader(face, tableOffset, cff.Length, charStrings, globalSubrs, localSubrs, fdSelect);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static Index LocalSubrs(ReadOnlySpan<byte> cff, Dict dict)
    {
        if (dict.PrivateSize <= 0 || dict.PrivateOffset <= 0 || dict.PrivateOffset + dict.PrivateSize > cff.Length)
            return Index.None;
        var priv = ReadDict(cff.Slice(dict.PrivateOffset, dict.PrivateSize));
        return priv.Subrs > 0 ? ReadIndex(cff, dict.PrivateOffset + priv.Subrs, out _) : Index.None;
    }

    private static byte[]? ReadFdSelect(ReadOnlySpan<byte> cff, int offset, int glyphs)
    {
        var result = new byte[glyphs];
        var format = cff[offset];
        if (format == 0)
        {
            cff.Slice(offset + 1, glyphs).CopyTo(result);
        }
        else if (format == 3)
        {
            var ranges = BinaryPrimitives.ReadUInt16BigEndian(cff[(offset + 1)..]);
            var p = offset + 3;
            for (var i = 0; i < ranges; i++)
            {
                var first = BinaryPrimitives.ReadUInt16BigEndian(cff[p..]);
                var fd = cff[p + 2];
                var next = BinaryPrimitives.ReadUInt16BigEndian(cff[(p + 3)..]);
                for (var g = first; g < next && g < glyphs; g++)
                    result[g] = fd;
                p += 3;
            }
        }
        else
        {
            return null;
        }
        return result;
    }

    private static Index ReadIndex(ReadOnlySpan<byte> cff, int offset, out int end)
    {
        var count = BinaryPrimitives.ReadUInt16BigEndian(cff[offset..]);
        if (count == 0)
        {
            end = offset + 2;
            return Index.None;
        }
        var offSize = cff[offset + 2];
        if (offSize is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(offset));
        var offsets = offset + 3;
        var data = offsets + (count + 1) * offSize - 1;
        var index = new Index(count, offSize, offsets, data);
        end = data + Offset(cff, index, count);
        return index;
    }

    private static int Offset(ReadOnlySpan<byte> cff, Index index, int i)
    {
        var p = index.Offsets + i * index.OffSize;
        var value = 0;
        for (var k = 0; k < index.OffSize; k++)
            value = value << 8 | cff[p + k];
        return value;
    }

    private static ReadOnlySpan<byte> Item(ReadOnlySpan<byte> cff, Index index, int i)
    {
        if ((uint)i >= (uint)index.Count)
            return default;
        var start = Offset(cff, index, i);
        var end = Offset(cff, index, i + 1);
        return end > start ? cff.Slice(index.Data + start, end - start) : default;
    }

    private struct Dict
    {
        public int CharStrings, PrivateSize, PrivateOffset, FdArray, FdSelect, Subrs;
        public int CharStringType;
    }

    private static Dict ReadDict(ReadOnlySpan<byte> d)
    {
        var dict = new Dict { CharStringType = 2 };
        Span<double> stack = stackalloc double[48];
        var sp = 0;
        var i = 0;
        while (i < d.Length)
        {
            var b0 = d[i++];
            if (b0 >= 32 && b0 <= 246) Push(stack, ref sp, b0 - 139);
            else if (b0 >= 247 && b0 <= 250) Push(stack, ref sp, (b0 - 247) * 256 + d[i++] + 108);
            else if (b0 >= 251 && b0 <= 254) Push(stack, ref sp, -(b0 - 251) * 256 - d[i++] - 108);
            else if (b0 == 28) { Push(stack, ref sp, BinaryPrimitives.ReadInt16BigEndian(d[i..])); i += 2; }
            else if (b0 == 29) { Push(stack, ref sp, BinaryPrimitives.ReadInt32BigEndian(d[i..])); i += 4; }
            else if (b0 == 30)
            {
                // A real number in nibbles: its value is not needed, only its length.
                while (i < d.Length)
                {
                    var b = d[i++];
                    if ((b & 0x0F) == 0x0F || (b >> 4) == 0x0F)
                        break;
                }
                Push(stack, ref sp, 0);
            }
            else
            {
                var op = (int)b0;
                if (b0 == 12)
                    op = 0x0C00 | d[i++];
                switch (op)
                {
                    case 17 when sp >= 1: dict.CharStrings = (int)stack[sp - 1]; break;
                    case 18 when sp >= 2: dict.PrivateSize = (int)stack[sp - 2]; dict.PrivateOffset = (int)stack[sp - 1]; break;
                    case 19 when sp >= 1: dict.Subrs = (int)stack[sp - 1]; break;
                    case 0x0C06 when sp >= 1: dict.CharStringType = (int)stack[sp - 1]; break;
                    case 0x0C24 when sp >= 1: dict.FdArray = (int)stack[sp - 1]; break;
                    case 0x0C25 when sp >= 1: dict.FdSelect = (int)stack[sp - 1]; break;
                }
                sp = 0;
            }
        }
        return dict;

        static void Push(Span<double> stack, ref int sp, double value)
        {
            if (sp < stack.Length)
                stack[sp++] = value;
        }
    }

    // ---- Charstrings ---------------------------------------------------------------------------------

    public void Read(ushort glyphId, OutlineBuilder builder)
    {
        var cff = _face.Data.Span.Slice(_tableOffset, _tableLength);
        if (glyphId >= _charStrings.Count)
            return;
        var fd = _fdSelect is { } select && glyphId < select.Length ? select[glyphId] : 0;
        var local = fd < _localSubrs.Length ? _localSubrs[fd] : Index.None;
        var state = new Interpreter(builder);
        Span<float> stack = stackalloc float[Interpreter.StackSize];
        state.Run(cff, this, local, Item(cff, _charStrings, glyphId), stack, 0);
        builder.ClosePath();
    }

    private static int Bias(int count) => count < 1240 ? 107 : count < 33900 ? 1131 : 32768;

    private struct Interpreter(OutlineBuilder builder)
    {
        public const int StackSize = 96;

        private readonly OutlineBuilder _b = builder;
        private int _sp;
        private float _x, _y;
        private int _stems;
        private bool _widthDone;
        private bool _done;

        /// <summary>Subroutines that call subroutines can multiply a short outline without end.</summary>
        private const int MaxOperations = 1_000_000;
        private int _operations;

        private void MoveTo(float dx, float dy)
        {
            _x += dx; _y += dy;
            _b.MoveTo(_x, _y);
        }

        private void LineTo(float dx, float dy)
        {
            if (!_b.IsOpen)
                _b.MoveTo(_x, _y);
            _x += dx; _y += dy;
            _b.LineTo(_x, _y);
        }

        private void CurveTo(float dx1, float dy1, float dx2, float dy2, float dx3, float dy3)
        {
            if (!_b.IsOpen)
                _b.MoveTo(_x, _y);
            float x1 = _x + dx1, y1 = _y + dy1, x2 = x1 + dx2, y2 = y1 + dy2;
            _x = x2 + dx3; _y = y2 + dy3;
            _b.CubicTo(x1, y1, x2, y2, _x, _y);
        }

        /// <summary>The first operator that clears the stack may carry the glyph width before its own arguments.</summary>
        private int SkipWidth(bool present)
        {
            var skip = !_widthDone && present ? 1 : 0;
            _widthDone = true;
            return skip;
        }

        public void Run(ReadOnlySpan<byte> cff, CffOutlineReader font, Index local, ReadOnlySpan<byte> cs, Span<float> s, int depth)
        {
            var i = 0;
            while (i < cs.Length && !_done)
            {
                if (++_operations > MaxOperations)
                    throw new FontFormatException("The outline of a glyph has too many operations.");
                var b0 = cs[i++];
                if (b0 >= 32 || b0 == 28)
                {
                    float value;
                    if (b0 == 28) { value = BinaryPrimitives.ReadInt16BigEndian(cs[i..]); i += 2; }
                    else if (b0 <= 246) value = b0 - 139;
                    else if (b0 <= 250) value = (b0 - 247) * 256 + cs[i++] + 108;
                    else if (b0 <= 254) value = -(b0 - 251) * 256 - cs[i++] - 108;
                    else { value = BinaryPrimitives.ReadInt32BigEndian(cs[i..]) / 65536f; i += 4; }
                    if (_sp < s.Length)
                        s[_sp++] = value;
                    continue;
                }

                switch (b0)
                {
                    case 1 or 3 or 18 or 23: // hstem, vstem, hstemhm, vstemhm
                        SkipWidth((_sp & 1) != 0);
                        _stems += _sp / 2;
                        _sp = 0;
                        break;
                    case 19 or 20: // hintmask, cntrmask (stems left on the stack are vertical stems)
                        SkipWidth((_sp & 1) != 0);
                        _stems += _sp / 2;
                        _sp = 0;
                        i += (_stems + 7) / 8;
                        break;
                    case 21: // rmoveto
                    {
                        var k = SkipWidth(_sp > 2);
                        if (_sp - k >= 2)
                            MoveTo(s[k], s[k + 1]);
                        _sp = 0;
                        break;
                    }
                    case 22: // hmoveto
                    {
                        var k = SkipWidth(_sp > 1);
                        if (_sp - k >= 1)
                            MoveTo(s[k], 0);
                        _sp = 0;
                        break;
                    }
                    case 4: // vmoveto
                    {
                        var k = SkipWidth(_sp > 1);
                        if (_sp - k >= 1)
                            MoveTo(0, s[k]);
                        _sp = 0;
                        break;
                    }
                    case 5: // rlineto
                        for (var k = 0; k + 2 <= _sp; k += 2)
                            LineTo(s[k], s[k + 1]);
                        _sp = 0;
                        break;
                    case 6 or 7: // hlineto, vlineto
                    {
                        var horizontal = b0 == 6;
                        for (var k = 0; k < _sp; k++)
                        {
                            if (horizontal) LineTo(s[k], 0);
                            else LineTo(0, s[k]);
                            horizontal = !horizontal;
                        }
                        _sp = 0;
                        break;
                    }
                    case 8: // rrcurveto
                        for (var k = 0; k + 6 <= _sp; k += 6)
                            CurveTo(s[k], s[k + 1], s[k + 2], s[k + 3], s[k + 4], s[k + 5]);
                        _sp = 0;
                        break;
                    case 24: // rcurveline
                    {
                        var k = 0;
                        for (; k + 6 <= _sp - 2; k += 6)
                            CurveTo(s[k], s[k + 1], s[k + 2], s[k + 3], s[k + 4], s[k + 5]);
                        if (k + 2 <= _sp)
                            LineTo(s[k], s[k + 1]);
                        _sp = 0;
                        break;
                    }
                    case 25: // rlinecurve
                    {
                        var k = 0;
                        for (; k + 2 <= _sp - 6; k += 2)
                            LineTo(s[k], s[k + 1]);
                        if (k + 6 <= _sp)
                            CurveTo(s[k], s[k + 1], s[k + 2], s[k + 3], s[k + 4], s[k + 5]);
                        _sp = 0;
                        break;
                    }
                    case 26: // vvcurveto
                    {
                        var k = 0;
                        float dx1 = 0;
                        if ((_sp & 1) != 0)
                            dx1 = s[k++];
                        for (; k + 4 <= _sp; k += 4)
                        {
                            CurveTo(dx1, s[k], s[k + 1], s[k + 2], 0, s[k + 3]);
                            dx1 = 0;
                        }
                        _sp = 0;
                        break;
                    }
                    case 27: // hhcurveto
                    {
                        var k = 0;
                        float dy1 = 0;
                        if ((_sp & 1) != 0)
                            dy1 = s[k++];
                        for (; k + 4 <= _sp; k += 4)
                        {
                            CurveTo(s[k], dy1, s[k + 1], s[k + 2], s[k + 3], 0);
                            dy1 = 0;
                        }
                        _sp = 0;
                        break;
                    }
                    case 30 or 31: // vhcurveto, hvcurveto
                    {
                        var horizontal = b0 == 31;
                        var k = 0;
                        while (k + 4 <= _sp)
                        {
                            var last = _sp - k == 5 ? s[k + 4] : 0;
                            if (horizontal)
                                CurveTo(s[k], 0, s[k + 1], s[k + 2], last, s[k + 3]);
                            else
                                CurveTo(0, s[k], s[k + 1], s[k + 2], s[k + 3], last);
                            horizontal = !horizontal;
                            k += 4;
                        }
                        _sp = 0;
                        break;
                    }
                    case 10 or 29: // callsubr, callgsubr
                    {
                        if (_sp < 1 || depth >= 10)
                        {
                            _sp = 0;
                            break;
                        }
                        var index = b0 == 10 ? local : font._globalSubrs;
                        var number = (int)s[--_sp] + Bias(index.Count);
                        var subr = Item(cff, index, number);
                        if (!subr.IsEmpty)
                            Run(cff, font, local, subr, s, depth + 1);
                        break;
                    }
                    case 11: // return
                        return;
                    case 14: // endchar
                        _b.ClosePath();
                        _done = true;
                        return;
                    case 12:
                        Escape(cs[i++], s);
                        break;
                    default:
                        _sp = 0;
                        break;
                }
            }
        }

        private void Escape(byte op, Span<float> s)
        {
            switch (op)
            {
                case 34 when _sp >= 7: // hflex
                {
                    CurveTo(s[0], 0, s[1], s[2], s[3], 0);
                    CurveTo(s[4], 0, s[5], -s[2], s[6], 0);
                    _sp = 0;
                    break;
                }
                case 35 when _sp >= 12: // flex
                    CurveTo(s[0], s[1], s[2], s[3], s[4], s[5]);
                    CurveTo(s[6], s[7], s[8], s[9], s[10], s[11]);
                    _sp = 0;
                    break;
                case 36 when _sp >= 9: // hflex1
                {
                    CurveTo(s[0], s[1], s[2], s[3], s[4], 0);
                    CurveTo(s[5], 0, s[6], s[7], s[8], -(s[1] + s[3] + s[7]));
                    _sp = 0;
                    break;
                }
                case 37 when _sp >= 11: // flex1
                {
                    var dx = s[0] + s[2] + s[4] + s[6] + s[8];
                    var dy = s[1] + s[3] + s[5] + s[7] + s[9];
                    CurveTo(s[0], s[1], s[2], s[3], s[4], s[5]);
                    if (MathF.Abs(dx) > MathF.Abs(dy))
                        CurveTo(s[6], s[7], s[8], s[9], s[10], -dy);
                    else
                        CurveTo(s[6], s[7], s[8], s[9], -dx, s[10]);
                    _sp = 0;
                    break;
                }
                // Arithmetic operators: enough for the fonts that use them in outlines.
                case 9 when _sp >= 1: s[_sp - 1] = MathF.Abs(s[_sp - 1]); break;
                case 10 when _sp >= 2: s[_sp - 2] += s[_sp - 1]; _sp--; break;
                case 11 when _sp >= 2: s[_sp - 2] -= s[_sp - 1]; _sp--; break;
                case 12 when _sp >= 2: s[_sp - 2] = s[_sp - 1] != 0 ? s[_sp - 2] / s[_sp - 1] : 0; _sp--; break;
                case 14 when _sp >= 1: s[_sp - 1] = -s[_sp - 1]; break;
                case 18 when _sp >= 1: _sp--; break; // drop
                case 24 when _sp >= 2: s[_sp - 2] *= s[_sp - 1]; _sp--; break;
                case 26 when _sp >= 1: s[_sp - 1] = MathF.Sqrt(MathF.Max(0, s[_sp - 1])); break;
                case 27 when _sp >= 1 && _sp < s.Length: s[_sp] = s[_sp - 1]; _sp++; break; // dup
                case 28 when _sp >= 2: (s[_sp - 1], s[_sp - 2]) = (s[_sp - 2], s[_sp - 1]); break; // exch
                default:
                    _sp = 0;
                    break;
            }
        }
    }
}
