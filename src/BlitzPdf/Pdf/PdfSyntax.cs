using System.Text;

namespace BlitzPdf.Pdf;

/// <summary>Reference to an indirect PDF object (<c>N 0 R</c>). The generation is always 0.</summary>
internal readonly record struct PdfRef(int Number)
{
    public bool IsNull => Number == 0;
}

/// <summary>Writing of basic PDF types (ISO 32000-1, chapter 7.3) into a <see cref="ByteBuffer"/>.</summary>
internal static class PdfSyntax
{
    public static void WriteRef(this ByteBuffer b, PdfRef reference)
    {
        b.WriteInt(reference.Number);
        b.Write(" 0 R"u8);
    }

    /// <summary>
    /// Name (<c>/Name</c>). Characters outside the range 0x21–0x7E and delimiters are written as <c>#xx</c>
    /// (UTF-8 bytes for non-ASCII characters).
    /// </summary>
    public static void WriteName(this ByteBuffer b, ReadOnlySpan<char> name)
    {
        b.Write((byte)'/');
        Span<byte> utf8 = stackalloc byte[4];
        foreach (var c in name)
        {
            if (c < 0x80)
            {
                WriteNameByte(b, (byte)c);
                continue;
            }

            var count = Encoding.UTF8.GetBytes([c], utf8);
            for (var i = 0; i < count; i++)
                WriteNameByte(b, utf8[i]);
        }
    }

    private static void WriteNameByte(ByteBuffer b, byte value)
    {
        if (value is < 0x21 or > 0x7E or (byte)'#' || IsDelimiter(value))
        {
            b.Write((byte)'#');
            b.WriteHexByte(value);
        }
        else
        {
            b.Write(value);
        }
    }

    private static bool IsDelimiter(byte c) =>
        c is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']'
            or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    /// <summary>Literal string <c>(...)</c>: escapes <c>( ) \</c> and CR/LF.</summary>
    public static void WriteLiteralString(this ByteBuffer b, ReadOnlySpan<byte> bytes)
    {
        b.Write((byte)'(');
        WriteEscapedStringBody(b, bytes);
        b.Write((byte)')');
    }

    internal static void WriteEscapedStringBody(ByteBuffer b, ReadOnlySpan<byte> bytes)
    {
        foreach (var c in bytes)
        {
            switch (c)
            {
                case (byte)'(':
                case (byte)')':
                case (byte)'\\':
                    b.Write((byte)'\\');
                    b.Write(c);
                    break;
                case (byte)'\r':
                    b.Write("\\r"u8);
                    break;
                case (byte)'\n':
                    b.Write("\\n"u8);
                    break;
                default:
                    b.Write(c);
                    break;
            }
        }
    }

    public static void WriteHexString(this ByteBuffer b, ReadOnlySpan<byte> bytes)
    {
        b.Write((byte)'<');
        foreach (var c in bytes)
            b.WriteHexByte(c);
        b.Write((byte)'>');
    }

    /// <summary>
    /// Text string (metadata, bookmarks): printable ASCII as a literal, everything else as
    /// UTF-16BE with a BOM (<c>&lt;FEFF…&gt;</c>), as ISO 32000 prescribes for a "text string".
    /// </summary>
    public static void WriteTextString(this ByteBuffer b, string text)
    {
        var ascii = true;
        foreach (var c in text)
        {
            if (c is < ' ' or > '~')
            {
                ascii = false;
                break;
            }
        }

        if (ascii)
        {
            b.Write((byte)'(');
            foreach (var c in text)
            {
                if (c is '(' or ')' or '\\')
                    b.Write((byte)'\\');
                b.Write((byte)c);
            }
            b.Write((byte)')');
            return;
        }

        b.Write("<FEFF"u8);
        foreach (var c in text)
        {
            b.WriteHexByte((byte)(c >> 8));
            b.WriteHexByte((byte)c);
        }
        b.Write((byte)'>');
    }

    /// <summary>Date <c>(D:YYYYMMDDHHmmSS+HH'mm')</c>.</summary>
    public static void WriteDate(this ByteBuffer b, DateTimeOffset date)
    {
        b.Write("(D:"u8);
        b.WritePadded(date.Year, 4);
        b.WritePadded(date.Month, 2);
        b.WritePadded(date.Day, 2);
        b.WritePadded(date.Hour, 2);
        b.WritePadded(date.Minute, 2);
        b.WritePadded(date.Second, 2);

        var offset = date.Offset;
        if (offset == TimeSpan.Zero)
        {
            b.Write((byte)'Z');
        }
        else
        {
            b.Write(offset < TimeSpan.Zero ? (byte)'-' : (byte)'+');
            offset = offset.Duration();
            b.WritePadded(offset.Hours, 2);
            b.Write((byte)'\'');
            b.WritePadded(offset.Minutes, 2);
            b.Write((byte)'\'');
        }
        b.Write((byte)')');
    }

    /// <summary>
    /// URI for a <c>/URI</c> action: must be 7-bit ASCII, so non-ASCII characters are
    /// percent-encoded as UTF-8 (RFC 3986).
    /// </summary>
    public static void WriteUriString(this ByteBuffer b, string uri)
    {
        b.Write((byte)'(');
        Span<byte> utf8 = stackalloc byte[4];
        for (var i = 0; i < uri.Length; i++)
        {
            var c = uri[i];
            if (c is >= '!' and <= '~')
            {
                if (c is '(' or ')' or '\\')
                    b.Write((byte)'\\');
                b.Write((byte)c);
                continue;
            }

            var count = char.IsHighSurrogate(c) && i + 1 < uri.Length
                ? Encoding.UTF8.GetBytes(uri.AsSpan(i++, 2), utf8)
                : Encoding.UTF8.GetBytes([c], utf8);
            for (var k = 0; k < count; k++)
            {
                b.Write((byte)'%');
                b.WriteHexByte(utf8[k]);
            }
        }
        b.Write((byte)')');
    }
}
