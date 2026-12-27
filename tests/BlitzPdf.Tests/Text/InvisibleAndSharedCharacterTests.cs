using BlitzPdf.Fonts;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Text;

/// <summary>What stays in the text layer: invisible characters, glyphs that stand for two letters, missing characters.</summary>
public class InvisibleAndSharedCharacterTests
{
    private static byte[] Pdf(string text, FontLibrary? fonts = null, double width = 400, TextStyle? style = null, bool objectStreams = true)
    {
        var document = new PdfDocument { TextStyle = style ?? TextStyle.Default, ObjectStreams = objectStreams };
        if (fonts is not null)
            document.Fonts = fonts;
        document.AddPage(new PageSize(width, 400), 10, page => page.Content.Text(text));
        return document.ToArray();
    }

    [Theory]
    [InlineData("supern\u200Bnali", "supernnali")]
    [InlineData("a\u2060b\u2061c", "abc")]
    [InlineData("a\u0001b\u007Fc", "abc")]
    [InlineData("a\u200Eb\u2066c\u2069", "abc")]
    public void Invisible_characters_are_not_drawn(string text, string expected)
    {
        Assert.Equal(expected, PdfRasterizer.PageText(Pdf(text), 0).Trim());
        Assert.Equal(PdfRasterizer.Render(Pdf(expected), 0).Bgra, PdfRasterizer.Render(Pdf(text), 0).Bgra);
        // The same through the engine for complex text.
        var features = TextStyle.Default.EnableFontFeature("liga");
        Assert.Equal(expected, PdfRasterizer.PageText(Pdf(text, style: features), 0).Trim());
    }

    [Fact]
    public void Zero_width_space_still_breaks_the_line()
    {
        foreach (var style in new[] { TextStyle.Default, TextStyle.Default.EnableFontFeature("liga") })
        {
            var text = PdfRasterizer.PageText(Pdf("Donaudampf\u200Bschifffahrts\u200Bgesellschaft", width: 100, style: style), 0);
            Assert.Equal(["Donaudampf", "schifffahrts", "gesellschaft"], text.Split('\n', '\r').Select(l => l.Trim()).Where(l => l.Length > 0));
        }
    }

    [Fact]
    public void Persian_joiner_control_leaves_no_space()
    {
        var text = PdfRasterizer.PageText(Pdf("می\u200Cخواهم", style: TextStyle.Default.EnableFontFeature("liga")), 0);
        Assert.DoesNotContain(' ', text.Trim());
    }

    /// <summary>A font of capitals: small letters show the same glyphs, as in many display fonts.</summary>
    private static FontLibrary Capitals()
    {
        var regular = TestFontBuilder.Regular;
        var face = FontFace.Load(regular);
        var characters = new List<(int, int)>();
        for (var c = ' '; c <= '~'; c++)
            characters.Add((c, face.GetGlyphId(char.ToUpperInvariant(c))));
        characters.Add((0xA0, face.GetGlyphId(' ')));
        characters.Add((0xD0, face.GetGlyphId(0x110)));  // Eth
        characters.Add((0x110, face.GetGlyphId(0x110))); // D with stroke
        var fonts = new FontLibrary();
        fonts.Register(TestFontBuilder.With(regular, ("cmap", TestFontBuilder.Cmap(characters))));
        return fonts;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Copied_text_keeps_its_letters_in_a_font_of_capitals(bool objectStreams)
    {
        const string text = "Aa bB HELLO hello Hello ÐĐ";
        var fonts = Capitals();
        var pdf = Pdf(text, fonts, objectStreams: objectStreams);
        Assert.Equal(text, PdfRasterizer.PageText(pdf, 0).Trim());
        Assert.Equal(text, PdfRasterizer.PageText(Pdf(text, fonts, style: TextStyle.Default.EnableFontFeature("liga")), 0).Trim());
        Assert.Equal(PdfRasterizer.Render(Pdf("AA BB HELLO HELLO HELLO ĐĐ", fonts), 0).Bgra, PdfRasterizer.Render(pdf, 0).Bgra);
    }

    [Fact]
    public void Images_of_a_font_of_capitals()
    {
        byte[] Image(string text)
        {
            var document = new PdfDocument { Fonts = Capitals() };
            document.AddPage(new PageSize(200, 60), 10, page => page.Content.Text(text));
            return document.ToImages()[0];
        }
        Assert.Equal(Image("AABBC"), Image("aAbBc"));
    }

    [Fact]
    public void No_break_space_needs_no_code_of_its_own()
    {
        var pdf = Pdf("10 km 10\u00A0km", objectStreams: false);
        Assert.Contains("/CIDToGIDMap/Identity", System.Text.Encoding.Latin1.GetString(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_characters_are_listed()
    {
        var document = new PdfDocument();
        document.AddPage(page => page.Content.Column(c =>
        {
            c.Item().Text("ok \uE123 and \U000F1234");
            c.Item().Text("\uE123\u200B\u0001");
        }));
        Assert.Empty(document.MissingCharacters);
        document.ToArray();
        Assert.Equal([0xE123, 0xF1234], document.MissingCharacters.Select(m => m.CodePoint));
        Assert.All(document.MissingCharacters, m => Assert.Equal("Lato", m.FontFamily));
        Assert.Equal("U+E123 '\uE123' (Lato)", document.MissingCharacters[0].ToString());

        var images = new PdfDocument();
        images.AddPage(page => page.Content.Text("a\uE123"));
        images.ToImages();
        Assert.Equal(0xE123, Assert.Single(images.MissingCharacters).CodePoint);

        var fine = new PdfDocument();
        fine.AddPage(page => page.Content.Text("abc"));
        fine.ToArray();
        Assert.Empty(fine.MissingCharacters);
    }
}
