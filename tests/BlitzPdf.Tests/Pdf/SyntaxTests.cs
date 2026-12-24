using System.Text;
using BlitzPdf.Pdf;

namespace BlitzPdf.Tests.Pdf;

public class ByteBufferTests
{
    private static string Text(Action<ByteBuffer> write)
    {
        using var b = new ByteBuffer(16);
        write(b);
        return Encoding.Latin1.GetString(b.WrittenSpan);
    }

    [Theory]
    [InlineData(0.0, "0")]
    [InlineData(-0.0, "0")]
    [InlineData(1.0, "1")]
    [InlineData(1.5, "1.5")]
    [InlineData(-1.25, "-1.25")]
    [InlineData(841.8897637795275, "841.89")]
    [InlineData(1.0 / 3.0, "0.333")]
    [InlineData(2.0 / 3.0, "0.667")]
    [InlineData(0.0004, "0")]
    [InlineData(0.0005, "0.001")]
    [InlineData(-0.0005, "-0.001")]
    [InlineData(0.01, "0.01")]
    [InlineData(0.1, "0.1")]
    [InlineData(1e-9, "0")]
    [InlineData(123456789.123, "123456789.123")]
    [InlineData(9.9996, "10")]
    public void WriteReal_formats_without_exponent_and_trailing_zeros(double value, string expected)
        => Assert.Equal(expected, Text(b => b.WriteReal(value)));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1e13)]
    public void WriteReal_rejects_values_pdf_cannot_represent(double value)
        => Assert.Throws<ArgumentOutOfRangeException>(() => Text(b => b.WriteReal(value)));

    [Fact]
    public void WriteInt_and_padded()
    {
        Assert.Equal("-42 0", Text(b => { b.WriteInt(-42); b.Write((byte)' '); b.WriteInt(0); }));
        Assert.Equal("0000012345", Text(b => b.WritePadded(12345, 10)));
    }

    [Fact]
    public void Grows_beyond_initial_capacity_and_preserves_content()
    {
        using var b = new ByteBuffer(16);
        for (var i = 0; i < 100_000; i++)
            b.Write((byte)('a' + i % 26));

        Assert.Equal(100_000, b.Length);
        for (var i = 0; i < 100_000; i += 997)
            Assert.Equal((byte)('a' + i % 26), b.WrittenSpan[i]);
    }

    [Fact]
    public void Implements_IBufferWriter()
    {
        using var b = new ByteBuffer(16);
        var span = b.GetSpan(1000);
        Assert.True(span.Length >= 1000);
        "abc"u8.CopyTo(span);
        b.Advance(3);
        Assert.Equal("abc", Encoding.ASCII.GetString(b.WrittenSpan));
        Assert.Throws<ArgumentOutOfRangeException>(() => b.Advance(int.MaxValue));
    }
}

public class PdfSyntaxTests
{
    private static string Text(Action<ByteBuffer> write)
    {
        using var b = new ByteBuffer(16);
        write(b);
        return Encoding.Latin1.GetString(b.WrittenSpan);
    }

    [Theory]
    [InlineData("F1", "/F1")]
    [InlineData("AAAAAA+Lato-Regular", "/AAAAAA+Lato-Regular")]
    [InlineData("A B", "/A#20B")]
    [InlineData("a#b", "/a#23b")]
    [InlineData("x(y)", "/x#28y#29")]
    [InlineData("Ž", "/#C5#BD")]
    public void Names_escape_special_characters(string name, string expected)
        => Assert.Equal(expected, Text(b => b.WriteName(name)));

    [Fact]
    public void Literal_strings_escape_parentheses_backslash_and_newlines()
        => Assert.Equal(@"(a\(b\)c\\d\re\nf)", Text(b => b.WriteLiteralString("a(b)c\\d\re\nf"u8)));

    [Fact]
    public void Ascii_text_string_is_literal()
        => Assert.Equal(@"(Online shops \(EU\))", Text(b => b.WriteTextString("Online shops (EU)")));

    [Fact]
    public void Non_ascii_text_string_is_utf16be_with_bom()
        => Assert.Equal("<FEFF00430061006600E9>", Text(b => b.WriteTextString("Café")));

    [Fact]
    public void Dates_include_timezone_offset()
    {
        Assert.Equal("(D:20260101120000+01'00')", Text(b => b.WriteDate(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(1)))));
        Assert.Equal("(D:20261222093005-05'30')", Text(b => b.WriteDate(new DateTimeOffset(2026, 12, 22, 9, 30, 5, TimeSpan.FromMinutes(-330)))));
        Assert.Equal("(D:20260101000000Z)", Text(b => b.WriteDate(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))));
    }

    [Fact]
    public void Uri_is_seven_bit_ascii()
    {
        Assert.Equal("(https://example.ba/a?b=1&c=2)", Text(b => b.WriteUriString("https://example.ba/a?b=1&c=2")));
        Assert.Equal("(https://café.ba/%20x)", Text(b => b.WriteUriString("https://café.ba/ x")).Replace("%C3%A9", "é"));
        Assert.Equal(@"(https://x.ba/\(1\))", Text(b => b.WriteUriString("https://x.ba/(1)")));
    }

    [Fact]
    public void WinAnsi_encodes_latin_extended_letters_that_exist_in_cp1252()
    {
        Assert.Equal(0x8A, WinAnsi.Encode('Š'));
        Assert.Equal(0x9A, WinAnsi.Encode('š'));
        Assert.Equal(0x8E, WinAnsi.Encode('Ž'));
        Assert.Equal(0x9E, WinAnsi.Encode('ž'));
        Assert.Equal(0x96, WinAnsi.Encode('–'));
        Assert.Equal((byte)'?', WinAnsi.Encode('č')); // not in WinAnsi; full Unicode comes with a TrueType font
    }

    [Fact]
    public void Color_parses_hex()
    {
        Assert.Equal(new Color(0x9C, 0x2A, 0x5C), Color.FromHex("#9C2A5C"));
        Assert.Equal(new Color(0xFF, 0xAA, 0x00), Color.FromHex("fa0"));
        Assert.Throws<FormatException>(() => Color.FromHex("#12345"));
        Assert.Equal("#9C2A5C", Color.FromHex("#9c2a5c").ToString());
    }
}

public class ContentStreamTests
{
    private static string Ops(Action<ContentStream> draw)
    {
        using var c = new ContentStream();
        draw(c);
        return Encoding.Latin1.GetString(c.Bytes);
    }

    [Fact]
    public void Graphics_operators()
    {
        var ops = Ops(c =>
        {
            c.SaveState();
            c.FillRectangle(28, 500.5, 785.89, 20, Color.FromHex("#9C2A5C"));
            c.StrokeLine(28, 480, 813.89, 480, 1.5, Color.Black);
            c.SetDash([3, 1.5]);
            c.CurveTo(1, 2, 3, 4, 5, 6);
            c.ClosePath();
            c.Transform(1, 0, 0, -1, 0, 595.28);
            c.RestoreState();
        });

        Assert.Equal(
            "q\n" +
            "0.612 0.165 0.361 rg\n28 500.5 785.89 20 re\nf\n" +
            "0 0 0 RG\n1.5 w\n28 480 m\n813.89 480 l\nS\n" +
            "[3 1.5] 0 d\n" +
            "1 2 3 4 5 6 c\nh\n" +
            "1 0 0 -1 0 595.28 cm\n" +
            "Q\n",
            ops);
    }

    [Fact]
    public void Text_operators()
    {
        var font = new PdfFontResource("F1"u8.ToArray(), new PdfRef(5));
        var ops = Ops(c =>
        {
            c.BeginText();
            c.SetFont(font, 9);
            c.SetTextPosition(28.5, 560);
            c.ShowTextWinAnsi("Škoda (is) it\\");
            c.EndText();
        });

        Assert.Equal("BT\n/F1 9 Tf\n1 0 0 1 28.5 560 Tm\n(\x8Akoda \\(is\\) it\\\\)Tj\nET\n", ops);
    }

    [Fact]
    public void Color_components_are_exact_for_extremes()
    {
        Assert.Equal("0 0 0 rg\n", Ops(c => c.SetFillColor(Color.Black)));
        Assert.Equal("1 1 1 rg\n", Ops(c => c.SetFillColor(Color.White)));
    }
}
