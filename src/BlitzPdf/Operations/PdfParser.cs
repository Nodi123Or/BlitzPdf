using System.Globalization;

namespace BlitzPdf.Operations;

/// <summary>
/// Tokenizer and parser for PDF objects over a byte array. It is tolerant: unknown keywords become null, a missing
/// closing bracket ends at the end of the data. Strings are decrypted while parsing when the file is encrypted.
/// </summary>
internal struct PdfParser
{
    private const int MaxDepth = 256;

    private readonly byte[] _data;
    private readonly int _end;
    private readonly PdfReader? _owner;
    private readonly PdfCrypt? _crypt;
    private readonly int _number;
    private readonly int _generation;
    public int Position;

    /// <param name="owner">The file that resolves references; null = references are not allowed (they become null).</param>
    /// <param name="crypt">Decrypts strings with the key of object <paramref name="number"/>; null = strings are plain.</param>
    public PdfParser(byte[] data, int position, int end, PdfReader? owner, PdfCrypt? crypt = null, int number = 0, int generation = 0)
    {
        _data = data;
        Position = position;
        _end = Math.Min(end, data.Length);
        _owner = owner;
        _crypt = crypt;
        _number = number;
        _generation = generation;
    }

    public readonly bool AtEnd => Position >= _end;

    // 1 = whitespace, 2 = delimiter
    private static ReadOnlySpan<byte> CharClass =>
    [
        1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        1, 0, 0, 0, 0, 2, 0, 0, 2, 2, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 2, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 2, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 2, 0, 0,
    ];

    public static bool IsWhite(byte b) => b < 128 && CharClass[b] == 1;

    public static bool IsDelimiter(byte b) => b < 128 && CharClass[b] == 2;

    public static bool IsRegular(byte b) => b >= 128 || CharClass[b] == 0;

    /// <summary>Skips whitespace and comments.</summary>
    public void SkipWhite()
    {
        var data = _data;
        var p = Position;
        while (p < _end)
        {
            var b = data[p];
            if (b < 128 && CharClass[b] == 1)
                p++;
            else if (b == '%')
            {
                while (p < _end && data[p] != '\n' && data[p] != '\r')
                    p++;
            }
            else
                break;
        }
        Position = p;
    }

    /// <summary>Reads an unsigned integer after optional whitespace; false (position unchanged) when there is none.</summary>
    public bool TryReadUInt(out long value)
    {
        var save = Position;
        SkipWhite();
        var p = Position;
        long v = 0;
        var digits = 0;
        while (p < _end && (uint)(_data[p] - '0') <= 9 && digits < 18)
        {
            v = v * 10 + (_data[p] - '0');
            p++;
            digits++;
        }
        if (digits == 0 || (p < _end && IsRegular(_data[p])))
        {
            Position = save;
            value = 0;
            return false;
        }
        Position = p;
        value = v;
        return true;
    }

    /// <summary>Consumes the keyword after optional whitespace; false (position unchanged) when something else follows.</summary>
    public bool TryKeyword(ReadOnlySpan<byte> keyword)
    {
        var save = Position;
        SkipWhite();
        if (_end - Position >= keyword.Length && _data.AsSpan(Position, keyword.Length).SequenceEqual(keyword))
        {
            var after = Position + keyword.Length;
            if (after >= _end || !IsRegular(_data[after]))
            {
                Position = after;
                return true;
            }
        }
        Position = save;
        return false;
    }

    /// <summary>Parses one object. At the end of the data the result is null.</summary>
    public PdfObj ParseObject() => ParseObject(0);

    private PdfObj ParseObject(int depth)
    {
        SkipWhite();
        if (Position >= _end)
            return PdfNull.Instance;
        var b = _data[Position];
        switch (b)
        {
            case (byte)'/':
                return ParseName();
            case (byte)'(':
                return ParseLiteralString();
            case (byte)'[':
                return ParseArray(depth);
            case (byte)'<':
                if (Position + 1 < _end && _data[Position + 1] == '<')
                    return ParseDictionary(depth);
                return ParseHexString();
            case (byte)']' or (byte)'>' or (byte)')' or (byte)'{' or (byte)'}':
                Position++; // stray delimiter
                return PdfNull.Instance;
        }
        if ((uint)(b - '0') <= 9 || b == '+' || b == '-' || b == '.')
            return ParseNumberOrReference();
        return ParseKeyword();
    }

    private PdfObj ParseKeyword()
    {
        var start = Position;
        var p = start;
        while (p < _end && IsRegular(_data[p]))
            p++;
        if (p == start)
            p++;
        Position = p;
        var word = _data.AsSpan(start, p - start);
        if (word.SequenceEqual("true"u8))
            return PdfBool.True;
        if (word.SequenceEqual("false"u8))
            return PdfBool.False;
        return PdfNull.Instance;
    }

    private PdfObj ParseNumberOrReference()
    {
        var data = _data;
        var start = Position;
        var p = start;
        var negative = false;
        if (data[p] == '+' || data[p] == '-')
        {
            negative = data[p] == '-';
            p++;
        }
        long value = 0;
        var digits = 0;
        while (p < _end && (uint)(data[p] - '0') <= 9)
        {
            if (digits < 18)
                value = value * 10 + (data[p] - '0');
            digits++;
            p++;
        }
        if (p < _end && data[p] == '.' || digits > 18 || (p < _end && IsRegular(data[p])))
        {
            // Real number (or something malformed like "1-2" / "12abc"): take the whole token.
            while (p < _end && IsRegular(data[p]))
                p++;
            Position = p;
            var token = data.AsSpan(start, p - start);
            if (IsPlainDecimal(token) && double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) && double.IsFinite(real))
                return new PdfReal(real, token.ToArray());
            return RecoverNumber(token);
        }
        Position = p;
        if (digits == 0)
            return PdfInt.Of(0);
        if (negative)
            return PdfInt.Of(-value);

        // "N G R"?
        if (p < _end && IsWhite(data[p]))
        {
            var q = p + 1;
            while (q < _end && IsWhite(data[q]))
                q++;
            var generation = 0;
            var genDigits = 0;
            while (q < _end && (uint)(data[q] - '0') <= 9 && genDigits < 6)
            {
                generation = generation * 10 + (data[q] - '0');
                q++;
                genDigits++;
            }
            if (genDigits > 0 && q < _end && IsWhite(data[q]))
            {
                q++;
                while (q < _end && IsWhite(data[q]))
                    q++;
                if (q < _end && data[q] == 'R' && (q + 1 >= _end || !IsRegular(data[q + 1])))
                {
                    Position = q + 1;
                    return _owner is null ? PdfNull.Instance : _owner.GetIndirect(value);
                }
            }
        }
        return PdfInt.Of(value);
    }

    /// <summary>[sign] digits with at most one point: the only form of a real number PDF allows (no exponent).</summary>
    private static bool IsPlainDecimal(ReadOnlySpan<byte> token)
    {
        var digits = 0;
        var points = 0;
        for (var i = 0; i < token.Length; i++)
        {
            var c = token[i];
            if ((uint)(c - '0') <= 9)
                digits++;
            else if (c == '.')
                points++;
            else if (i != 0 || (c != '+' && c != '-'))
                return false;
        }
        return digits > 0 && points <= 1;
    }

    private static PdfObj RecoverNumber(ReadOnlySpan<byte> token)
    {
        // Leading valid part of things like "0.0.1" or "12-3": what viewers do.
        var end = 0;
        var dot = false;
        for (; end < token.Length; end++)
        {
            var c = token[end];
            if ((uint)(c - '0') <= 9 || (end == 0 && (c == '+' || c == '-')))
                continue;
            if (c == '.' && !dot)
            {
                dot = true;
                continue;
            }
            break;
        }
        return double.TryParse(token[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out var real) && double.IsFinite(real)
            ? new PdfReal(real)
            : PdfInt.Of(0);
    }

    private PdfName ParseName()
    {
        var data = _data;
        var start = ++Position;
        var p = start;
        var escaped = false;
        while (p < _end && IsRegular(data[p]))
        {
            if (data[p] == '#')
                escaped = true;
            p++;
        }
        Position = p;
        var raw = data.AsSpan(start, p - start);
        if (!escaped)
            return NameCache.Get(raw);

        Span<byte> decoded = raw.Length <= 256 ? stackalloc byte[raw.Length] : new byte[raw.Length];
        var n = 0;
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '#' && i + 2 < raw.Length && HexValue(raw[i + 1]) >= 0 && HexValue(raw[i + 2]) >= 0)
            {
                decoded[n++] = (byte)(HexValue(raw[i + 1]) << 4 | HexValue(raw[i + 2]));
                i += 2;
            }
            else
                decoded[n++] = raw[i];
        }
        return NameCache.Get(decoded[..n]);
    }

    private static int HexValue(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        _ => -1,
    };

    private PdfStr ParseLiteralString()
    {
        var data = _data;
        var p = Position + 1;
        var start = p;

        // Fast path: no escapes, no nesting, no line ends.
        while (p < _end)
        {
            var b = data[p];
            if (b == ')' || b == '\\' || b == '(' || b == '\r')
                break;
            p++;
        }
        if (p < _end && data[p] == ')')
        {
            Position = p + 1;
            return new PdfStr(Decrypt(data.AsSpan(start, p - start).ToArray()));
        }

        var buffer = new byte[Math.Max(16, (p - start) * 2)];
        var n = p - start;
        data.AsSpan(start, n).CopyTo(buffer);
        var depth = 1;
        while (p < _end)
        {
            var b = data[p++];
            if (b == ')')
            {
                if (--depth == 0)
                    break;
            }
            else if (b == '(')
                depth++;
            else if (b == '\r')
            {
                if (p < _end && data[p] == '\n')
                    p++;
                b = (byte)'\n';
            }
            else if (b == '\\' && p < _end)
            {
                b = data[p++];
                switch (b)
                {
                    case (byte)'n': b = (byte)'\n'; break;
                    case (byte)'r': b = (byte)'\r'; break;
                    case (byte)'t': b = (byte)'\t'; break;
                    case (byte)'b': b = 8; break;
                    case (byte)'f': b = 12; break;
                    case (byte)'\r':
                        if (p < _end && data[p] == '\n')
                            p++;
                        continue;
                    case (byte)'\n':
                        continue;
                    default:
                        if ((uint)(b - '0') <= 7)
                        {
                            var octal = b - '0';
                            for (var k = 0; k < 2 && p < _end && (uint)(data[p] - '0') <= 7; k++)
                                octal = octal * 8 + (data[p++] - '0');
                            b = (byte)octal;
                        }
                        break;
                }
            }
            if (n == buffer.Length)
                Array.Resize(ref buffer, n * 2);
            buffer[n++] = b;
        }
        Position = p;
        return new PdfStr(Decrypt(buffer.AsSpan(0, n).ToArray()));
    }

    private PdfStr ParseHexString()
    {
        var data = _data;
        var p = Position + 1;
        var close = data.AsSpan(p, _end - p).IndexOf((byte)'>');
        var stop = close < 0 ? _end : p + close;
        var bytes = new byte[(stop - p + 1) / 2];
        var n = 0;
        var high = -1;
        for (; p < stop; p++)
        {
            var v = HexValue(data[p]);
            if (v < 0)
                continue;
            if (high < 0)
                high = v;
            else
            {
                bytes[n++] = (byte)(high << 4 | v);
                high = -1;
            }
        }
        if (high >= 0)
            bytes[n++] = (byte)(high << 4);
        Position = Math.Min(stop + 1, _end);
        if (n != bytes.Length)
            Array.Resize(ref bytes, n);
        return new PdfStr(Decrypt(bytes), hex: true);
    }

    private readonly byte[] Decrypt(byte[] bytes) =>
        _crypt is null || bytes.Length == 0 ? bytes : _crypt.DecryptString(_number, _generation, bytes);

    private PdfArr ParseArray(int depth)
    {
        if (depth > MaxDepth)
            throw new PdfOperationException("The PDF nests arrays or dictionaries too deeply.");
        Position++;
        var array = new PdfArr();
        while (true)
        {
            SkipWhite();
            if (Position >= _end)
                break;
            if (_data[Position] == ']')
            {
                Position++;
                break;
            }
            if (IsStructuralKeyword())
                break;
            array.Items.Add(ParseObject(depth + 1));
        }
        return array;
    }

    private PdfDict ParseDictionary(int depth)
    {
        if (depth > MaxDepth)
            throw new PdfOperationException("The PDF nests arrays or dictionaries too deeply.");
        Position += 2;
        var dict = new PdfDict();
        while (true)
        {
            SkipWhite();
            if (Position >= _end)
                break;
            var b = _data[Position];
            if (b == '>')
            {
                Position += Position + 1 < _end && _data[Position + 1] == '>' ? 2 : 1;
                break;
            }
            if (b != '/')
            {
                // Not a key: a broken dictionary. Stop at keywords that end the object, skip anything else.
                if (IsStructuralKeyword())
                    break;
                ParseObject(depth + 1);
                continue;
            }
            var key = ParseName();
            SkipWhite();
            if (Position < _end && _data[Position] == '>')
                continue; // key without value
            if (Position < _end && _data[Position] == '/')
            {
                dict.Append(key.Value, ParseName());
                continue;
            }
            dict.Append(key.Value, ParseObject(depth + 1));
        }
        return dict;
    }

    /// <summary>The object ended without its closing bracket: "endobj", "stream" or "endstream" follows.</summary>
    private readonly bool IsStructuralKeyword()
    {
        var rest = _data.AsSpan(Position, _end - Position);
        return rest.StartsWith("endobj"u8) || rest.StartsWith("stream"u8) || rest.StartsWith("endstream"u8);
    }
}
