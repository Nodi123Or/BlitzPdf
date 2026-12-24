using System.Buffers.Text;
using System.Globalization;

namespace BlitzPdf.Operations;

/// <summary>
/// Output buffer of the file writer. With a target stream the buffer is flushed in blocks and large stream data goes
/// straight to the target, so memory does not grow with the file.
/// </summary>
internal sealed class PdfOut(Stream? target = null, int capacity = 64 * 1024)
{
    private const int FlushThreshold = 256 * 1024;

    private byte[] _buffer = new byte[capacity];
    private int _length;
    private long _flushed;

    /// <summary>Bytes written so far, including what went to the target.</summary>
    public long Position => _flushed + _length;

    public int Length => _length;

    public ReadOnlySpan<byte> Span => _buffer.AsSpan(0, _length);

    public byte[] ToArray() => _buffer.AsSpan(0, _length).ToArray();

    public void Clear() => _length = 0;

    private void Grow(int needed)
    {
        var size = Math.Max(_buffer.Length * 2, _length + needed);
        Array.Resize(ref _buffer, size);
    }

    public void Write(byte value)
    {
        if (_length == _buffer.Length)
            Grow(1);
        _buffer[_length++] = value;
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > _buffer.Length - _length)
            Grow(bytes.Length);
        bytes.CopyTo(_buffer.AsSpan(_length));
        _length += bytes.Length;
    }

    /// <summary>Stream data: large blocks bypass the buffer when there is a target.</summary>
    public void WriteData(ReadOnlySpan<byte> bytes)
    {
        if (target is not null && bytes.Length >= 32 * 1024)
        {
            Flush();
            target.Write(bytes);
            _flushed += bytes.Length;
        }
        else
            Write(bytes);
    }

    public void WriteAscii(string text)
    {
        if (text.Length > _buffer.Length - _length)
            Grow(text.Length);
        var span = _buffer.AsSpan(_length);
        for (var i = 0; i < text.Length; i++)
            span[i] = (byte)text[i];
        _length += text.Length;
    }

    public void WriteInt(long value)
    {
        if (_buffer.Length - _length < 20)
            Grow(20);
        Utf8Formatter.TryFormat(value, _buffer.AsSpan(_length), out var written);
        _length += written;
    }

    /// <summary>The number with exactly <paramref name="width"/> digits (leading zeros).</summary>
    public void WritePadded(long value, int width)
    {
        if (_buffer.Length - _length < width)
            Grow(width);
        var span = _buffer.AsSpan(_length, width);
        for (var i = width - 1; i >= 0; i--)
        {
            span[i] = (byte)('0' + value % 10);
            value /= 10;
        }
        _length += width;
    }

    public void WriteReal(double value)
    {
        if (!double.IsFinite(value))
            value = 0;
        if (value == Math.Floor(value) && Math.Abs(value) < 1e15)
        {
            WriteInt((long)value);
            return;
        }
        if (_buffer.Length - _length < 40)
            Grow(40);
        if (Math.Abs(value) >= 1e15 || !value.TryFormat(_buffer.AsSpan(_length, 40), out var written, "0.######", CultureInfo.InvariantCulture))
        {
            WriteInt((long)Math.Clamp(value, long.MinValue / 2, long.MaxValue / 2));
            return;
        }
        // "-0" for tiny negative numbers is not a problem; an empty fraction cannot occur with this format.
        _length += written;
    }

    public void WriteHex(ReadOnlySpan<byte> bytes)
    {
        if (_buffer.Length - _length < bytes.Length * 2)
            Grow(bytes.Length * 2);
        var span = _buffer.AsSpan(_length);
        const string digits = "0123456789ABCDEF";
        for (var i = 0; i < bytes.Length; i++)
        {
            span[i * 2] = (byte)digits[bytes[i] >> 4];
            span[i * 2 + 1] = (byte)digits[bytes[i] & 15];
        }
        _length += bytes.Length * 2;
    }

    /// <summary>A space when the next token would otherwise join the previous one.</summary>
    public void Separate()
    {
        if (_length > 0 && PdfParser.IsRegular(_buffer[_length - 1]))
            Write((byte)' ');
    }

    /// <summary>Sends the buffer to the target once it is large (call between objects).</summary>
    public void FlushIfLarge()
    {
        if (target is not null && _length >= FlushThreshold)
            Flush();
    }

    public void Flush()
    {
        if (target is null || _length == 0)
            return;
        target.Write(_buffer, 0, _length);
        _flushed += _length;
        _length = 0;
    }
}

/// <summary>Writes objects in PDF syntax, compactly (no optional whitespace).</summary>
internal static class PdfSerializer
{
    /// <param name="crypt">Encrypts strings with the key of object <paramref name="number"/>; null = plain.</param>
    public static void Write(PdfOut w, PdfObj obj, PdfCrypt? crypt, int number)
    {
        switch (obj)
        {
            case PdfIndirect reference:
                w.Separate();
                if (reference.OutNumber <= 0)
                    w.Write("null"u8);
                else
                {
                    w.WriteInt(reference.OutNumber);
                    w.Write(" 0 R"u8);
                }
                break;
            case PdfName name:
                WriteName(w, name.Value);
                break;
            case PdfInt i:
                w.Separate();
                w.WriteInt(i.Value);
                break;
            case PdfReal r:
                w.Separate();
                if (r.Raw is { } raw)
                    w.Write(raw);
                else
                    w.WriteReal(r.Value);
                break;
            case PdfStr s:
                WriteString(w, crypt is null || s.Value.Length == 0 ? s.Value : crypt.Encrypt(crypt.StringMethod, number, s.Value));
                break;
            case PdfDict dict:
                WriteDict(w, dict, crypt, number, null);
                break;
            case PdfArr array:
                w.Write((byte)'[');
                foreach (var item in array.Items)
                    Write(w, item, crypt, number);
                w.Write((byte)']');
                break;
            case PdfBool b:
                w.Separate();
                w.Write(b.Value ? "true"u8 : "false"u8);
                break;
            case PdfStm stream:
                // A stream is always indirect; as a direct value only its dictionary can be kept.
                WriteDict(w, stream.Dict, crypt, number, null);
                break;
            default:
                w.Separate();
                w.Write("null"u8);
                break;
        }
    }

    /// <summary>Writes the dictionary; with <paramref name="streamLength"/> as a stream dictionary (its own /Length is replaced).</summary>
    public static void WriteDict(PdfOut w, PdfDict dict, PdfCrypt? crypt, int number, int? streamLength)
    {
        w.Write("<<"u8);
        for (var i = 0; i < dict.Count; i++)
        {
            var key = dict.KeyAt(i);
            if (streamLength is not null && key == "Length")
                continue;
            WriteName(w, key);
            Write(w, dict.ValueAt(i), crypt, number);
        }
        if (streamLength is { } length)
        {
            w.Write("/Length "u8);
            w.WriteInt(length);
        }
        w.Write(">>"u8);
    }

    public static void WriteName(PdfOut w, string name)
    {
        w.Write((byte)'/');
        var clean = true;
        foreach (var c in name)
        {
            if (c is < '!' or > '~' or '#' || PdfParser.IsDelimiter((byte)c))
            {
                clean = false;
                break;
            }
        }
        if (clean)
        {
            w.WriteAscii(name);
            return;
        }
        Span<byte> one = stackalloc byte[1];
        foreach (var c in name)
        {
            var b = (byte)c;
            if (c is < '!' or > '~' or '#' || PdfParser.IsDelimiter(b))
            {
                w.Write((byte)'#');
                one[0] = b;
                w.WriteHex(one);
            }
            else
                w.Write(b);
        }
    }

    public static void WriteString(PdfOut w, ReadOnlySpan<byte> bytes)
    {
        var printable = true;
        foreach (var b in bytes)
        {
            if (b is < 32 or > 126)
            {
                printable = false;
                break;
            }
        }
        if (!printable)
        {
            w.Write((byte)'<');
            w.WriteHex(bytes);
            w.Write((byte)'>');
            return;
        }
        w.Write((byte)'(');
        foreach (var b in bytes)
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\')
                w.Write((byte)'\\');
            w.Write(b);
        }
        w.Write((byte)')');
    }
}
