using System.Text;
using BlitzPdf.Operations;

namespace BlitzPdf.Tests.Operations;

/// <summary>The stream decoders of the reader.</summary>
public sealed class StreamFilterTests
{
    private static PdfDict Dict(string inside)
    {
        var parser = new PdfParser(Encoding.Latin1.GetBytes($"<<{inside}>>"), 0, int.MaxValue, null);
        return (PdfDict)parser.ParseObject();
    }

    private static string Decode(string filter, byte[] data) => Encoding.Latin1.GetString(StreamFilters.Decode(data, Dict(filter)));

    [Fact]
    public void No_filter_returns_the_data()
    {
        Assert.Equal("plain", Decode("", "plain"u8.ToArray()));
    }

    [Fact]
    public void AsciiHex()
    {
        Assert.Equal("Hello", Decode("/Filter/ASCIIHexDecode", "48 65 6c\n6C 6F>"u8.ToArray()));
        Assert.Equal("Hp", Decode("/Filter/AHx", "487>"u8.ToArray())); // odd digit count: padded with 0
    }

    [Fact]
    public void Ascii85()
    {
        Assert.Equal("Hello World!", Decode("/Filter/ASCII85Decode", "87cURD]i,\"Ebo80~>"u8.ToArray()));
        Assert.Equal("Hello World!", Decode("/Filter/A85", "<~87cUR D]i,\"\nEbo80~>"u8.ToArray()));
        Assert.Equal("\0\0\0\0ab", Decode("/Filter/ASCII85Decode", "z@:B~>"u8.ToArray()));
        // Damaged data is an error (for cross-reference streams the sign to rebuild them), not silently skipped.
        Assert.Throws<PdfOperationException>(() => Decode("/Filter/ASCII85Decode", "87cUR\u00B1D]i~>"u8.ToArray()));
        var data = Enumerable.Range(0, 1000).Select(i => (byte)(i * 7)).ToArray();
        Assert.Equal(data, StreamFilters.Decode(Encoding.ASCII.GetBytes(PdfOperationLayerTests.Ascii85(data)), Dict("/Filter/ASCII85Decode")));
    }

    [Fact]
    public void RunLength()
    {
        // 3 literal bytes, 4 × 'x', end of data, ignored rest.
        Assert.Equal("abcxxxx", Decode("/Filter/RunLengthDecode", [2, (byte)'a', (byte)'b', (byte)'c', 253, (byte)'x', 128, 9, 9]));
    }

    [Fact]
    public void Lzw()
    {
        // The example of ISO 32000-1, 7.4.4.2.
        Assert.Equal("-----A---B", Decode("/Filter/LZWDecode", [0x80, 0x0B, 0x60, 0x50, 0x22, 0x0C, 0x0C, 0x85, 0x01]));
        // Longer data, encoded here with both conventions for the code width change.
        var text = string.Concat(Enumerable.Range(0, 4000).Select(i => "abcabd"[i * i % 6].ToString() + (char)('a' + i % 23)));
        foreach (var early in (bool[])[true, false])
        {
            var encoded = LzwEncode(Encoding.ASCII.GetBytes(text), early);
            Assert.Equal(text, Decode(early ? "/Filter/LZWDecode" : "/Filter/LZWDecode/DecodeParms<</EarlyChange 0>>", encoded));
        }
    }

    private static byte[] LzwEncode(byte[] data, bool earlyChange)
    {
        var output = new MemoryStream();
        long buffer = 0;
        var bits = 0;
        var width = 9;
        void Emit(int code)
        {
            buffer = buffer << width | (uint)code;
            bits += width;
            while (bits >= 8)
            {
                output.WriteByte((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        var table = new Dictionary<(int, byte), int>();
        var next = 258;
        Emit(256);
        var current = -1;
        foreach (var b in data)
        {
            if (current < 0)
            {
                current = b;
                continue;
            }
            if (table.TryGetValue((current, b), out var found))
            {
                current = found;
                continue;
            }
            Emit(current);
            table[(current, b)] = next++;
            if (next + (earlyChange ? 1 : 0) > 1 << width && width < 12)
                width++;
            if (next == 4094)
            {
                Emit(256);
                table.Clear();
                next = 258;
                width = 9;
            }
            current = b;
        }
        if (current >= 0)
            Emit(current);
        Emit(257);
        if (bits > 0)
            output.WriteByte((byte)(buffer << (8 - bits)));
        return output.ToArray();
    }

    [Fact]
    public void Flate_with_and_without_predictors()
    {
        var plain = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("The quick brown fox. ", 50)));
        Assert.Equal(plain, StreamFilters.Decode(PdfOperationLayerTests.Zlib(plain), Dict("/Filter/FlateDecode")));
        Assert.Equal(plain, StreamFilters.Decode(PdfOperationLayerTests.Zlib(plain), Dict("/Filter[/FlateDecode]/DecodeParms[null]")));
        Assert.Equal(plain, StreamFilters.Inflate(StreamFilters.Deflate(plain)));

        // PNG predictors: each row uses another filter type (none, sub, up, average, paeth).
        const int columns = 7, rows = 10;
        var image = Enumerable.Range(0, columns * rows).Select(i => (byte)(i * 37 + i / 3)).ToArray();
        var filtered = new MemoryStream();
        for (var r = 0; r < rows; r++)
        {
            var type = r % 5;
            filtered.WriteByte((byte)type);
            for (var c = 0; c < columns; c++)
            {
                int a = c > 0 ? image[r * columns + c - 1] : 0;
                int b = r > 0 ? image[(r - 1) * columns + c] : 0;
                int cc = c > 0 && r > 0 ? image[(r - 1) * columns + c - 1] : 0;
                var p = a + b - cc;
                var paeth = Math.Abs(p - a) <= Math.Abs(p - b) && Math.Abs(p - a) <= Math.Abs(p - cc) ? a : Math.Abs(p - b) <= Math.Abs(p - cc) ? b : cc;
                var prediction = type switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, _ => paeth };
                filtered.WriteByte((byte)(image[r * columns + c] - prediction));
            }
        }
        Assert.Equal(image, StreamFilters.Decode(PdfOperationLayerTests.Zlib(filtered.ToArray()), Dict($"/Filter/FlateDecode/DecodeParms<</Predictor 15/Columns {columns}>>")));

        // TIFF predictor: differences to the byte on the left.
        var tiff = (byte[])image.Clone();
        for (var r = 0; r < rows; r++)
            for (var c = columns - 1; c > 0; c--)
                tiff[r * columns + c] -= tiff[r * columns + c - 1];
        Assert.Equal(image, StreamFilters.Decode(PdfOperationLayerTests.Zlib(tiff), Dict($"/Filter/FlateDecode/DecodeParms<</Predictor 2/Columns {columns}>>")));
    }

    [Fact]
    public void Damaged_flate_data_gives_what_can_be_read()
    {
        var plain = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 2000).Select(i => i.ToString())));
        var packed = PdfOperationLayerTests.Zlib(plain);
        var truncated = StreamFilters.Inflate(packed.AsSpan(0, packed.Length / 2));
        Assert.InRange(truncated.Length, 1, plain.Length - 1);
        Assert.Equal(plain.AsSpan(0, truncated.Length).ToArray(), truncated);
        // A wrong checksum at the end still gives all the data.
        var wrongChecksum = (byte[])packed.Clone();
        wrongChecksum[^1] ^= 0xFF;
        Assert.Equal(plain, StreamFilters.Inflate(wrongChecksum));
        Assert.Empty(StreamFilters.Inflate([]));
    }

    [Fact]
    public void Image_filters_are_not_decoded()
    {
        var error = Assert.Throws<PdfOperationException>(() => Decode("/Filter/DCTDecode", [1, 2, 3]));
        Assert.Contains("DCTDecode", error.Message);
    }
}
