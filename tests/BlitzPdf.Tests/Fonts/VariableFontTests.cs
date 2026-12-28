using System.Text;
using BlitzPdf.Fonts;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Fonts;

/// <summary>Weights and other axes of variable fonts.</summary>
public class VariableFontTests
{
    private static readonly int H = FontFace.Load(TestFontBuilder.Regular).GetGlyphId('H');
    private static readonly int I = FontFace.Load(TestFontBuilder.Regular).GetGlyphId('I');

    /// <summary>
    /// Lato with axes: at the highest weight the points 0 and 2 of the letter I move by 100 units and its width grows by
    /// 200; the other points follow (IUP). The slant axis moves every point by 50.
    /// </summary>
    private static byte[] Variable(double minimum = 100, double normal = 400, double maximum = 900, bool slant = false, string? avar = null)
    {
        var regular = TestFontBuilder.Regular;
        var glyphs = FontFace.Load(regular).NumGlyphs;
        var axes = slant ? 2 : 1;
        var fvar = new BigEndian().U16(1).U16(0).U16(16).U16(2).U16(axes).U16(20).U16(0).U16(0)
            .Raw("wght"u8).Fixed(minimum).Fixed(normal).Fixed(maximum).U16(0).U16(256);
        if (slant)
            fvar.Raw("slnt"u8).Fixed(-10).Fixed(0).Fixed(0).U16(0).U16(256);

        // Letter I: four points, then the phantom points 4 to 7.
        var weight = new BigEndian().U8(3).U8(2).U8(0).U8(2).U8(3)        // points 0, 2 and 5
            .U8(0x42).U16(100).U16(100).U16(200).U8(0x82).ToArray();      // x, then y (zero)
        var data = new BigEndian().U16(slant ? 2 : 1).U16(4 + (slant ? 2 : 1) * (4 + 2 * axes));
        data.U16(weight.Length).U16(0xA000).F2Dot14(1);
        if (slant)
            data.F2Dot14(0);
        byte[] slanted = [0, 7, 50, 50, 50, 50, 0, 0, 0, 0, 0x87];
        if (slant)
            data.U16(slanted.Length).U16(0xA000).F2Dot14(0).F2Dot14(-1);
        data.Raw(weight);
        if (slant)
            data.Raw(slanted);
        var body = data.ToArray();

        var gvar = new BigEndian().U16(1).U16(0).U16(axes).U16(0).U32(20 + 4 * (glyphs + 1)).U16(glyphs).U16(1).U32(20 + 4 * (glyphs + 1));
        for (var g = 0; g <= glyphs; g++)
            gvar.U32(g > I ? body.Length : 0);
        gvar.Raw(body);

        byte[]? map = null;
        if (avar is not null)
            map = new BigEndian().U16(1).U16(0).U16(0).U16(1).U16(4).F2Dot14(-1).F2Dot14(-1).F2Dot14(0).F2Dot14(0).F2Dot14(0.6).F2Dot14(0.9).F2Dot14(1).F2Dot14(1).ToArray();
        return TestFontBuilder.With(regular, ("fvar", fvar.ToArray()), ("gvar", gvar.ToArray()), ("avar", map));
    }

    private static float[] Points(FontFace face, int glyph) => GlyphOutlineCache.For(face).Get((ushort)glyph).Coords;

    [Fact]
    public void Points_and_widths_move_with_the_weight()
    {
        var face = FontFace.Load(Variable());
        Assert.Equal([new FontAxis("wght", 100, 400, 900)], face.Axes);
        var black = face.WithVariation(("wght", 900));
        var before = Points(face, I);
        var after = Points(black, I);
        Assert.Equal(before.Select((v, i) => i % 2 == 0 ? v + 100 : v), after);
        Assert.Equal(face.GetAdvance((ushort)I) + 200, black.GetAdvance((ushort)I));
        Assert.Equal(900, black.Weight);
        Assert.Equal("Lato-Black", black.PostScriptName);

        // Halfway between 400 and 900.
        var middle = face.WithVariation(("wght", 650));
        Assert.Equal(before.Select((v, i) => i % 2 == 0 ? v + 50 : v), Points(middle, I));
        Assert.Equal(face.GetAdvance((ushort)I) + 100, middle.GetAdvance((ushort)I));
        // The deltas belong to the upper half of the axis.
        Assert.Equal(before, Points(face.WithVariation(("wght", 100)), I));
        // Other letters, and accented ones made of two glyphs, stay whole.
        Assert.Equal(Points(face, H), Points(black, H));
        var accented = face.GetGlyphId('č');
        Assert.Equal(Points(face, accented), Points(black, accented));
        Assert.Equal(face.GetKerning((ushort)face.GetGlyphId('A'), (ushort)face.GetGlyphId('V')), black.GetKerning((ushort)face.GetGlyphId('A'), (ushort)face.GetGlyphId('V')));
    }

    [Fact]
    public void Avar_bends_the_axis()
    {
        var face = FontFace.Load(Variable(avar: "yes"));
        // 700 is at 0.6 of the upper half, which the font maps to 0.9.
        Assert.Equal(face.GetAdvance((ushort)I) + 180, face.WithVariation(("wght", 700)).GetAdvance((ushort)I));
    }

    [Fact]
    public void Same_place_is_the_same_font()
    {
        var face = FontFace.Load(Variable());
        Assert.Same(face, face.WithVariation(("wght", 400)));
        Assert.Same(face.WithVariation(("wght", 700)), face.WithVariation(("wght", 700)));
        Assert.Same(face.WithVariation(("wght", 900)), face.WithVariation(("wght", 5000)));
        Assert.Same(face, face.WithVariation(("wght", 700)).WithVariation(("wght", 400)));
        Assert.Equal("Font 'Lato-Regular' has no axis 'wdth'. Its axes: wght. (Parameter 'values')",
            Assert.Throws<ArgumentException>(() => face.WithVariation(("wdth", 75))).Message);
        Assert.Contains("not a variable font", Assert.Throws<ArgumentException>(() => FontFace.Load(TestFontBuilder.Regular).WithVariation(("wght", 700))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Library_gives_every_weight_and_italic()
    {
        var fonts = new FontLibrary();
        var face = fonts.Register(FontFace.Load(Variable(slant: true)), "V");
        Assert.Same(face, fonts.Get("V"));
        Assert.Equal(700, fonts.Get("V", 700).Weight);
        Assert.Equal(450, fonts.Get("V", 450).Weight);
        Assert.Equal(900, fonts.Get("V", 950).Weight);
        var italic = fonts.Get("V", 900, italic: true);
        Assert.True(italic.IsItalic);
        Assert.Equal(-10, italic.ItalicAngle);
        Assert.Equal(Points(face, I).Select((v, i) => i % 2 == 0 ? v + 150 : v), Points(italic, I));

        // A font made for the weight or the style comes first.
        var bold = fonts.Register(FontLibrary.Default.Get("Lato", 700), "V");
        Assert.Same(bold, fonts.Get("V", 700));
        Assert.Equal(650, fonts.Get("V", 650).Weight);
        var realItalic = fonts.Register(FontLibrary.Default.Get("Lato", 400, true), "V");
        Assert.Same(realItalic, fonts.Get("V", 400, true));
    }

    [Fact]
    public void Regular_text_of_a_font_whose_default_is_thin()
    {
        var fonts = new FontLibrary();
        fonts.Register(FontFace.Load(Variable(100, 100, 900)), "V");
        Assert.Equal(400, fonts.Get("V").Weight);
        Assert.Equal("Lato-Regular", fonts.Get("V").PostScriptName);
    }

    [Fact]
    public void Bold_text_in_a_document()
    {
        var fonts = FontLibrary.Default.Clone();
        fonts.Register(FontFace.Load(Variable()), "V");
        var document = new PdfDocument { Fonts = fonts, ObjectStreams = false, TextStyle = TextStyle.Default.WithFont("V") };
        document.AddPage(new PageSize(200, 100), 10, page => page.Content.Text(t => t.Span("III").Span(" III", s => s.WithWeight(700))));
        var pdf = document.ToArray();
        Assert.Equal("III III", PdfRasterizer.PageText(pdf, 0).Trim());
        var text = Encoding.Latin1.GetString(pdf);
        Assert.Contains("+Lato-Regular", text, StringComparison.Ordinal);
        Assert.Contains("+Lato-Bold", text, StringComparison.Ordinal);
        Assert.True(PdfRasterizer.Render(pdf, 0).DiffRatio(PdfRasterizer.Render(pdf, 0)) == 0);
    }

    [Fact]
    public void Damaged_variation_tables_give_a_clear_error()
    {
        var font = Variable();
        var gvar = TestFontBuilder.Table(font, "gvar");
        var random = new Random(5);
        for (var i = 0; i < 300; i++)
        {
            var damaged = (byte[])gvar.Clone();
            for (var k = 0; k < 4; k++)
                damaged[k == 0 ? random.Next(20) : gvar.Length - 1 - random.Next(30)] = (byte)random.Next(256);
            var face = FontFace.Load(TestFontBuilder.With(font, ("gvar", damaged[..random.Next(gvar.Length - 20, gvar.Length + 1)])));
            try
            {
                face.WithVariation(("wght", 700));
            }
            catch (FontFormatException)
            {
            }
        }
    }

    [Fact]
    public void Installed_variable_fonts()
    {
        const string path = @"C:\Windows\Fonts\bahnschrift.ttf";
        Assert.SkipUnless(File.Exists(path), "Bahnschrift is not installed.");
        var face = FontFace.Load(path);
        Assert.Equal(["wght", "wdth"], face.Axes.Select(a => a.Tag));
        var bold = face.WithVariation(("wght", 700));
        Assert.True(Area(bold) > 1.2 * Area(face));

        static double Area(FontFace face)
        {
            var flat = GlyphOutlineCache.For(face).Get(face.GetGlyphId('l')).Flatten(500);
            double area = 0;
            for (int i = 0, n = flat.ContourEnds[0]; i < n; i++)
                area += flat.Points[2 * i] * flat.Points[2 * ((i + 1) % n) + 1] - flat.Points[2 * ((i + 1) % n)] * flat.Points[2 * i + 1];
            return Math.Abs(area);
        }
    }
}
