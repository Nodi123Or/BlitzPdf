using System.Buffers.Binary;

namespace BlitzPdf.Fonts;

/// <summary>An axis of a variable font, e.g. the weight (<c>wght</c>) from 100 to 900.</summary>
/// <param name="Tag">Four characters: <c>wght</c> (weight), <c>wdth</c> (width in percent), <c>slnt</c> (slant in degrees), <c>ital</c>, <c>opsz</c> (optical size) or a tag of the font.</param>
/// <param name="Minimum">The lowest value.</param>
/// <param name="Default">The value of the outlines as they are stored in the file.</param>
/// <param name="Maximum">The highest value.</param>
public sealed record FontAxis(string Tag, double Minimum, double Default, double Maximum);

/// <summary>
/// Makes a font with fixed outlines out of a variable font: the outlines and widths of 'glyf' and 'hmtx' are moved by
/// the deltas of 'gvar' to a place on the axes ('fvar', 'avar'). Hinting is left out, because it belongs to the stored outlines.
/// </summary>
internal sealed class FontInstancer
{
    private const int MaxComponentDepth = 8;

    // What a font without axes does not have, and what describes the outlines that were moved.
    private static readonly string[] DroppedTables =
        ["fvar", "avar", "gvar", "cvar", "HVAR", "VVAR", "MVAR", "STAT", "fpgm", "prep", "cvt ", "DSIG", "hdmx", "VDMX", "LTSH", "gasp", "glyf", "loca", "hmtx"];

    private readonly FontFace _font;
    private readonly double[] _location; // normalized, -1…1 per axis
    private readonly byte[] _gvar;
    private readonly double[][] _sharedTuples;
    private readonly Glyph?[] _glyphs;

    private FontInstancer(FontFace font, double[] location)
    {
        _font = font;
        _location = location;
        _gvar = font.Table("gvar").ToArray();
        _glyphs = new Glyph?[font.NumGlyphs];

        if (U16(_gvar, 4) != location.Length)
            throw new FontFormatException("The 'gvar' and 'fvar' tables do not have the same axes.");
        _sharedTuples = new double[U16(_gvar, 6)][];
        var pos = (int)U32(_gvar, 8);
        for (var i = 0; i < _sharedTuples.Length; i++)
            _sharedTuples[i] = Tuple(_gvar, ref pos);
    }

    /// <summary>The axes of 'fvar'; empty for a font without them or with outlines that cannot be varied.</summary>
    public static FontAxis[] ReadAxes(FontFace font)
    {
        if (!font.TryTable("fvar", out var fvar) || !font.TryTable("gvar", out _) || fvar.Length < 16)
            return [];
        var offset = U16(fvar, 4);
        var count = U16(fvar, 8);
        var size = U16(fvar, 10);
        if (size < 20 || offset + count * size > fvar.Length)
            return [];
        var axes = new FontAxis[count];
        for (var i = 0; i < count; i++)
        {
            var axis = fvar.Slice(offset + i * size, 20);
            axes[i] = new FontAxis(System.Text.Encoding.Latin1.GetString(axis[..4]), Fixed(axis, 4), Fixed(axis, 8), Fixed(axis, 12));
        }
        return axes;
    }

    /// <summary>The bytes of the font at the given place on its axes (one value per axis, in the units of the axis).</summary>
    public static byte[] Create(FontFace font, IReadOnlyList<FontAxis> axes, double[] values)
    {
        try
        {
            return new FontInstancer(font, Normalize(font, axes, values)).Build(axes, values);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new FontFormatException($"The variation tables of font '{font.PostScriptName}' are damaged.", e);
        }
    }

    /// <summary>Axis values as positions between -1, 0 (the default) and 1, corrected by 'avar'.</summary>
    private static double[] Normalize(FontFace font, IReadOnlyList<FontAxis> axes, double[] values)
    {
        var result = new double[axes.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var axis = axes[i];
            var value = Math.Clamp(values[i], axis.Minimum, axis.Maximum);
            result[i] = value < axis.Default ? -(axis.Default - value) / (axis.Default - axis.Minimum)
                : value > axis.Default ? (value - axis.Default) / (axis.Maximum - axis.Default) : 0;
        }
        if (!font.TryTable("avar", out var avar) || avar.Length < 8 || U16(avar, 6) != result.Length)
            return result;
        var pos = 8;
        for (var i = 0; i < result.Length; i++)
        {
            var count = U16(avar, pos);
            pos += 2;
            for (var k = 1; k < count; k++)
            {
                double from = F2Dot14(avar, pos + 4 * k - 4), to = F2Dot14(avar, pos + 4 * k);
                if (result[i] < from || result[i] > to || to <= from)
                    continue;
                double mappedFrom = F2Dot14(avar, pos + 4 * k - 2), mappedTo = F2Dot14(avar, pos + 4 * k + 2);
                result[i] = mappedFrom + (mappedTo - mappedFrom) * (result[i] - from) / (to - from);
                break;
            }
            pos += 4 * count;
        }
        return result;
    }

    // ---- Glyphs ----------------------------------------------------------------------------------

    private sealed class Glyph
    {
        // Simple glyph.
        public int[] ContourEnds = [];
        public bool[] OnCurve = [];
        public bool Overlaps;

        // The points of a simple glyph; of a composite one the offsets of its components.
        public double[] X = [], Y = [];

        public List<Component>? Components;
        public double LeftSide, Advance;
    }

    private readonly record struct Component(ushort Flags, ushort Glyph, double A, double B, double C, double D);

    private byte[] Build(IReadOnlyList<FontAxis> axes, double[] values)
    {
        for (var g = 0; g < _glyphs.Length; g++)
        {
            var glyph = Read((ushort)g);
            Move(glyph, g);
            _glyphs[g] = glyph;
        }

        using var glyf = new Pdf.ByteBuffer(256 * 1024);
        var loca = new byte[4 * (_glyphs.Length + 1)];
        var hmtx = new byte[4 * _glyphs.Length];
        var widest = 0;
        double left = 0, bottom = 0, right = 0, top = 0;
        for (var g = 0; g < _glyphs.Length; g++)
        {
            var glyph = _glyphs[g]!;
            var bounds = Bounds(glyph);
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(4 * g), (uint)glyf.Length);
            if (bounds is { } box)
            {
                Write(glyf, glyph, box);
                while (glyf.Length % 4 != 0)
                    glyf.Write((byte)0);
                (left, bottom, right, top) = (Math.Min(left, box.XMin), Math.Min(bottom, box.YMin), Math.Max(right, box.XMax), Math.Max(top, box.YMax));
            }
            var advance = Math.Clamp((int)Math.Round(glyph.Advance), 0, ushort.MaxValue);
            widest = Math.Max(widest, advance);
            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(4 * g), (ushort)advance);
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan(4 * g + 2), Short((bounds?.XMin ?? glyph.LeftSide) - glyph.LeftSide));
        }
        BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(4 * _glyphs.Length), (uint)glyf.Length);

        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var tag in _font.TableTags)
            if (!DroppedTables.Contains(tag))
                tables[tag] = _font.Table(tag).ToArray();
        tables["glyf"] = glyf.ToArray();
        tables["loca"] = loca;
        tables["hmtx"] = hmtx;

        var head = tables["head"].AsSpan();
        BinaryPrimitives.WriteInt16BigEndian(head[36..], Short(left));
        BinaryPrimitives.WriteInt16BigEndian(head[38..], Short(bottom));
        BinaryPrimitives.WriteInt16BigEndian(head[40..], Short(right));
        BinaryPrimitives.WriteInt16BigEndian(head[42..], Short(top));
        BinaryPrimitives.WriteInt16BigEndian(head[50..], 1); // long offsets in 'loca'
        var hhea = tables["hhea"].AsSpan();
        BinaryPrimitives.WriteUInt16BigEndian(hhea[10..], (ushort)widest);
        BinaryPrimitives.WriteUInt16BigEndian(hhea[34..], (ushort)_glyphs.Length);
        SetStyle(tables, axes, values);
        return Assemble(tables);
    }

    /// <summary>Weight and slant of the instance, where <see cref="FontFace"/> reads them.</summary>
    private static void SetStyle(SortedDictionary<string, byte[]> tables, IReadOnlyList<FontAxis> axes, double[] values)
    {
        for (var i = 0; i < axes.Count; i++)
        {
            var value = values[i];
            if (axes[i].Tag == "wght" && tables.TryGetValue("OS/2", out var os2) && os2.Length >= 64)
            {
                BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(4), (ushort)Math.Clamp(Math.Round(value), 1, 1000));
            }
            else if (axes[i].Tag is "slnt" or "ital" && value != axes[i].Default && tables.TryGetValue("OS/2", out os2) && os2.Length >= 64)
            {
                os2[63] |= 1; // fsSelection: italic
                if (axes[i].Tag == "slnt" && tables.TryGetValue("post", out var post) && post.Length >= 8)
                    BinaryPrimitives.WriteInt32BigEndian(post.AsSpan(4), (int)Math.Round(value * 65536));
            }
        }
    }

    private static byte[] Assemble(SortedDictionary<string, byte[]> tables)
    {
        var length = 12 + 16 * tables.Count + tables.Values.Sum(t => (t.Length + 3) & ~3);
        var result = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(result, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(4), (ushort)tables.Count);
        var record = 12;
        var offset = 12 + 16 * tables.Count;
        foreach (var (tag, data) in tables)
        {
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(record), FontFace.Tag(tag));
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(record + 4), FontSubsetter.Checksum(data));
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(record + 8), offset);
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(record + 12), data.Length);
            data.CopyTo(result, offset);
            record += 16;
            offset += (data.Length + 3) & ~3;
        }
        return result;
    }

    private Glyph Read(ushort id)
    {
        var data = _font.GlyphData(id);
        var glyph = new Glyph { Advance = _font.GetAdvance(id) };
        if (data.Length < 10)
            return glyph;
        var contours = S16(data, 0);
        if (contours < 0)
        {
            ReadComponents(glyph, data);
            return glyph;
        }
        if (contours == 0)
            return glyph;

        glyph.ContourEnds = new int[contours];
        for (var i = 0; i < contours; i++)
            glyph.ContourEnds[i] = U16(data, 10 + 2 * i) + 1;
        var count = glyph.ContourEnds[^1];
        var pos = 10 + 2 * contours;
        pos += 2 + U16(data, pos); // the instructions

        var flags = new byte[count];
        for (var i = 0; i < count;)
        {
            var flag = data[pos++];
            var repeat = (flag & 8) != 0 ? data[pos++] : 0;
            for (var k = 0; k <= repeat && i < count; k++)
                flags[i++] = flag;
        }
        glyph.Overlaps = (flags[0] & 64) != 0;
        glyph.OnCurve = Array.ConvertAll(flags, f => (f & 1) != 0);
        glyph.X = Coordinates(data, flags, ref pos, 2, 16);
        glyph.Y = Coordinates(data, flags, ref pos, 4, 32);
        return glyph;

        static double[] Coordinates(ReadOnlySpan<byte> data, byte[] flags, ref int pos, int isShort, int same)
        {
            var result = new double[flags.Length];
            var value = 0;
            for (var i = 0; i < flags.Length; i++)
            {
                if ((flags[i] & isShort) != 0)
                {
                    value += (flags[i] & same) != 0 ? data[pos] : -data[pos];
                    pos++;
                }
                else if ((flags[i] & same) == 0)
                {
                    value += S16(data, pos);
                    pos += 2;
                }
                result[i] = value;
            }
            return result;
        }
    }

    private static void ReadComponents(Glyph glyph, ReadOnlySpan<byte> data)
    {
        glyph.Components = [];
        var xs = new List<double>();
        var ys = new List<double>();
        var pos = 10;
        ushort flags;
        do
        {
            flags = U16(data, pos);
            var id = U16(data, pos + 2);
            pos += 4;
            var isOffset = (flags & 2) != 0; // otherwise the numbers of two points that meet
            if ((flags & 1) != 0)
            {
                xs.Add(isOffset ? S16(data, pos) : U16(data, pos));
                ys.Add(isOffset ? S16(data, pos + 2) : U16(data, pos + 2));
                pos += 4;
            }
            else
            {
                xs.Add(isOffset ? (sbyte)data[pos] : data[pos]);
                ys.Add(isOffset ? (sbyte)data[pos + 1] : data[pos + 1]);
                pos += 2;
            }
            double a = 1, b = 0, c = 0, d = 1;
            if ((flags & 0x08) != 0)
            {
                a = d = F2Dot14(data, pos);
                pos += 2;
            }
            else if ((flags & 0x40) != 0)
            {
                (a, d) = (F2Dot14(data, pos), F2Dot14(data, pos + 2));
                pos += 4;
            }
            else if ((flags & 0x80) != 0)
            {
                (a, b, c, d) = (F2Dot14(data, pos), F2Dot14(data, pos + 2), F2Dot14(data, pos + 4), F2Dot14(data, pos + 6));
                pos += 8;
            }
            glyph.Components.Add(new Component(flags, id, a, b, c, d));
        }
        while ((flags & 0x20) != 0);
        glyph.X = [.. xs];
        glyph.Y = [.. ys];
    }

    // ---- Deltas ----------------------------------------------------------------------------------

    /// <summary>Adds the deltas of 'gvar' at the wanted place to the points and the width of a glyph.</summary>
    private void Move(Glyph glyph, int id)
    {
        if (id >= U16(_gvar, 12))
            return;
        var wide = (U16(_gvar, 14) & 1) != 0;
        var array = (int)U32(_gvar, 16);
        var start = array + (int)(wide ? U32(_gvar, 20 + 4 * id) : U16(_gvar, 20 + 2 * id) * 2u);
        var end = array + (int)(wide ? U32(_gvar, 24 + 4 * id) : U16(_gvar, 22 + 2 * id) * 2u);
        if (end - start < 4)
            return;
        ReadOnlySpan<byte> data = _gvar.AsSpan(start, end - start);

        // The points, then four "phantom" points: left side, right side, top and bottom of the glyph.
        var points = glyph.X.Length;
        var total = points + 4;
        double[] moveX = new double[total], moveY = new double[total];
        var tuples = U16(data, 0);
        var body = (int)U16(data, 2);
        var header = 4;
        int[]? shared = null;
        if ((tuples & 0x8000) != 0)
            shared = PointNumbers(data, ref body, total);
        for (var t = 0; t < (tuples & 0x0FFF); t++)
        {
            var size = U16(data, header);
            var index = U16(data, header + 2);
            header += 4;
            var peak = (index & 0x8000) != 0 ? Tuple(data, ref header) : _sharedTuples[index & 0x0FFF];
            double[]? from = null, to = null;
            if ((index & 0x4000) != 0)
            {
                from = Tuple(data, ref header);
                to = Tuple(data, ref header);
            }
            var weight = Weight(peak, from, to);
            var pos = body;
            body += size;
            if (weight == 0)
                continue;

            var numbers = (index & 0x2000) != 0 ? PointNumbers(data, ref pos, total) : shared;
            var count = numbers?.Length ?? total;
            var deltaX = Deltas(data, ref pos, count);
            var deltaY = Deltas(data, ref pos, count);
            if (numbers is not null)
                (deltaX, deltaY) = Spread(glyph, numbers, deltaX, deltaY, total);
            for (var i = 0; i < total; i++)
            {
                moveX[i] += weight * deltaX[i];
                moveY[i] += weight * deltaY[i];
            }
        }

        for (var i = 0; i < points; i++)
        {
            // The points of components are offsets only when they are given as such.
            if (glyph.Components is { } components && (components[i].Flags & 2) == 0)
                continue;
            glyph.X[i] = Math.Round(glyph.X[i] + moveX[i]);
            glyph.Y[i] = Math.Round(glyph.Y[i] + moveY[i]);
        }
        glyph.LeftSide = moveX[points];
        glyph.Advance += moveX[points + 1] - moveX[points];
    }

    /// <summary>How much of a tuple applies at the wanted place (0–1).</summary>
    private double Weight(double[] peak, double[]? from, double[]? to)
    {
        var weight = 1.0;
        for (var i = 0; i < _location.Length; i++)
        {
            var at = _location[i];
            var p = peak[i];
            if (p == 0 || at == p)
                continue;
            double low = from?[i] ?? Math.Min(p, 0), high = to?[i] ?? Math.Max(p, 0);
            if (low > p || p > high || (low < 0 && high > 0))
                continue; // the axis does not take part
            if (at <= low || at >= high)
                return 0;
            weight *= at < p ? (at - low) / (p - low) : (high - at) / (high - p);
        }
        return weight;
    }

    /// <summary>
    /// Deltas for all points when only some are given: in a contour, the points between two given ones are moved in
    /// proportion (the rule of the 'gvar' table, the same as the IUP instruction).
    /// </summary>
    private static (double[], double[]) Spread(Glyph glyph, int[] numbers, double[] givenX, double[] givenY, int total)
    {
        double[] x = new double[total], y = new double[total];
        var given = new bool[total];
        for (var i = 0; i < numbers.Length; i++)
        {
            if (numbers[i] >= total)
                continue;
            given[numbers[i]] = true;
            x[numbers[i]] = givenX[i];
            y[numbers[i]] = givenY[i];
        }
        var start = 0;
        foreach (var end in glyph.ContourEnds)
        {
            var first = Array.IndexOf(given, true, start, end - start);
            if (first >= 0)
            {
                var from = first;
                do
                {
                    // The next given point, around the end of the contour; with a single one it is the same point.
                    var to = from;
                    do
                        to = to + 1 == end ? start : to + 1;
                    while (!given[to]);
                    for (var i = from + 1 == end ? start : from + 1; i != to; i = i + 1 == end ? start : i + 1)
                    {
                        x[i] = Between(glyph.X[i], glyph.X[from], glyph.X[to], x[from], x[to]);
                        y[i] = Between(glyph.Y[i], glyph.Y[from], glyph.Y[to], y[from], y[to]);
                    }
                    from = to;
                }
                while (from != first);
            }
            start = end;
        }
        return (x, y);

        static double Between(double at, double a, double b, double moveA, double moveB)
        {
            if (a == b)
                return moveA == moveB ? moveA : 0;
            if (a > b)
                (a, b, moveA, moveB) = (b, a, moveB, moveA);
            return at <= a ? moveA : at >= b ? moveB : moveA + (at - a) / (b - a) * (moveB - moveA);
        }
    }

    /// <summary>A list of point numbers; null = all points.</summary>
    private static int[]? PointNumbers(ReadOnlySpan<byte> data, ref int pos, int total)
    {
        int count = data[pos++];
        if (count == 0)
            return null;
        if ((count & 0x80) != 0)
            count = (count & 0x7F) << 8 | data[pos++];
        if (count > total)
            throw new FontFormatException("Too many points in the 'gvar' table.");
        var numbers = new int[count];
        var number = 0;
        for (var i = 0; i < count;)
        {
            var control = data[pos++];
            for (var run = (control & 0x7F) + 1; run > 0 && i < count; run--)
            {
                if ((control & 0x80) != 0)
                {
                    number += U16(data, pos);
                    pos += 2;
                }
                else
                {
                    number += data[pos++];
                }
                numbers[i++] = number;
            }
        }
        return numbers;
    }

    private static double[] Deltas(ReadOnlySpan<byte> data, ref int pos, int count)
    {
        var deltas = new double[count];
        for (var i = 0; i < count;)
        {
            var control = data[pos++];
            for (var run = (control & 0x3F) + 1; run > 0 && i < count; run--)
            {
                if ((control & 0x80) != 0)
                {
                    i++; // zero
                }
                else if ((control & 0x40) != 0)
                {
                    deltas[i++] = S16(data, pos);
                    pos += 2;
                }
                else
                {
                    deltas[i++] = (sbyte)data[pos++];
                }
            }
        }
        return deltas;
    }

    private double[] Tuple(ReadOnlySpan<byte> data, ref int pos)
    {
        var tuple = new double[_location.Length];
        for (var i = 0; i < tuple.Length; i++, pos += 2)
            tuple[i] = F2Dot14(data, pos);
        return tuple;
    }

    // ---- Writing ---------------------------------------------------------------------------------

    /// <summary>The box around the points of a glyph, or null when it has none.</summary>
    private (double XMin, double YMin, double XMax, double YMax)? Bounds(Glyph glyph)
    {
        double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
        Add(glyph, Layout.Affine.Identity, 0);
        return left > right ? null : (left, bottom, right, top);

        void Add(Glyph from, in Layout.Affine place, int depth)
        {
            if (from.Components is null)
            {
                for (var i = 0; i < from.X.Length; i++)
                {
                    var (x, y) = place.Apply(from.X[i], from.Y[i]);
                    (left, bottom) = (Math.Min(left, x), Math.Min(bottom, y));
                    (right, top) = (Math.Max(right, x), Math.Max(top, y));
                }
                return;
            }
            for (var i = 0; i < from.Components.Count && depth < MaxComponentDepth; i++)
            {
                var part = from.Components[i];
                if (part.Glyph >= _glyphs.Length)
                    continue;
                var (dx, dy) = (part.Flags & 2) != 0 ? (from.X[i], from.Y[i]) : (0, 0);
                Add(_glyphs[part.Glyph]!, place.Then(new Layout.Affine(part.A, part.B, part.C, part.D, dx, dy)), depth + 1);
            }
        }
    }

    private static void Write(Pdf.ByteBuffer output, Glyph glyph, (double XMin, double YMin, double XMax, double YMax) box)
    {
        U16(glyph.Components is null ? glyph.ContourEnds.Length : -1);
        U16(Short(box.XMin));
        U16(Short(box.YMin));
        U16(Short(box.XMax));
        U16(Short(box.YMax));
        if (glyph.Components is { } components)
        {
            for (var i = 0; i < components.Count; i++)
            {
                var part = components[i];
                // The offsets as words; no instructions follow.
                U16(part.Flags & ~0x0100 | 1);
                U16(part.Glyph);
                U16((int)glyph.X[i]);
                U16((int)glyph.Y[i]);
                if ((part.Flags & 0x08) != 0)
                {
                    F2(part.A);
                }
                else if ((part.Flags & 0x40) != 0)
                {
                    F2(part.A);
                    F2(part.D);
                }
                else if ((part.Flags & 0x80) != 0)
                {
                    F2(part.A);
                    F2(part.B);
                    F2(part.C);
                    F2(part.D);
                }
            }
            return;
        }

        foreach (var end in glyph.ContourEnds)
            U16(end - 1);
        U16(0); // instructions
        var count = glyph.X.Length;
        var flags = new byte[count];
        int x = 0, y = 0;
        for (var i = 0; i < count; i++)
        {
            int dx = (int)glyph.X[i] - x, dy = (int)glyph.Y[i] - y;
            (x, y) = ((int)glyph.X[i], (int)glyph.Y[i]);
            flags[i] = (byte)((glyph.OnCurve[i] ? 1 : 0) | Kind(dx, 2, 16) | Kind(dy, 4, 32));
        }
        if (glyph.Overlaps)
            flags[0] |= 64;
        for (var i = 0; i < count;)
        {
            var run = 1;
            while (i + run < count && run < 256 && flags[i + run] == flags[i])
                run++;
            if (run > 2)
            {
                output.Write((byte)(flags[i] | 8));
                output.Write((byte)(run - 1));
            }
            else
            {
                run = 1;
                output.Write(flags[i]);
            }
            i += run;
        }
        Coordinates(glyph.X, 2, 16);
        Coordinates(glyph.Y, 4, 32);

        static int Kind(int delta, int isShort, int same) =>
            delta == 0 ? same : Math.Abs(delta) <= 255 ? isShort | (delta > 0 ? same : 0) : 0;

        void Coordinates(double[] values, int isShort, int same)
        {
            var previous = 0;
            for (var i = 0; i < values.Length; i++)
            {
                var delta = (int)values[i] - previous;
                previous = (int)values[i];
                if ((flags[i] & isShort) != 0)
                    output.Write((byte)Math.Abs(delta));
                else if ((flags[i] & same) == 0)
                    U16(delta);
            }
        }

        void U16(int value)
        {
            output.Write((byte)(value >> 8));
            output.Write((byte)value);
        }

        void F2(double value) => U16((int)Math.Round(value * 16384));
    }

    private static short Short(double value) => (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);

    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
    private static short S16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt16BigEndian(data[offset..]);
    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
    private static double Fixed(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data[offset..]) / 65536.0;
    private static double F2Dot14(ReadOnlySpan<byte> data, int offset) => S16(data, offset) / 16384.0;
}
