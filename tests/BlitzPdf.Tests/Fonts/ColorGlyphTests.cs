using System.Text;
using BlitzPdf.Fonts;
using BlitzPdf.Operations;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Fonts;

/// <summary>Color emoji (COLR and CPAL) and emoji of several characters. The font is Lato with color tables made here.</summary>
public class ColorGlyphTests
{
    private const string Smile = "\U0001F600", Thumb = "\U0001F44D", Dark = "\U0001F3FF", Woman = "\U0001F469", Laptop = "\U0001F4BB", Joiner = "\u200D", Heart = "\u2764", Emoji = "\uFE0F";

    private static readonly FontFace Lato = FontFace.Load(TestFontBuilder.Regular);

    private static int G(char c) => Lato.GetGlyphId(c);

    /// <summary>
    /// 😀 = O in the text color over a red H (glyph A); 👍, 👍🏿 (B, C), 👩💻 (D, E), 👩‍💻 (F), ❤ (K) and ❤ with a selector (L).
    /// </summary>
    private static byte[] Font(byte[]? colr = null, bool colors = true)
    {
        (int, int)[] characters =
        [
            (' ', G(' ')), ('1', G('1')), (0x1F600, G('A')), (0x1F44D, G('B')), (0x1F3FF, G('G')), (0x1F469, G('D')), (0x1F4BB, G('E')), (0x200D, G('J')),
            (0x20E3, G('M')), (0x2764, G('K')), (0x1F1E7, G('P')), (0x1F1E6, G('Q')),
        ];
        return TestFontBuilder.With(TestFontBuilder.Regular,
            ("cmap", CmapWithSelectors(characters)), ("GPOS", null), ("GDEF", null), ("GSUB", Ligatures()),
            ("COLR", colors ? colr ?? Layers() : null), ("CPAL", colors ? Palette() : null));
    }

    private static byte[] Layers()
    {
        char[] glyphs = ['A', 'B', 'C', 'D', 'E', 'F', 'K', 'L'];
        var sorted = glyphs.OrderBy(G).ToArray();
        var w = new BigEndian().U16(0).U16(sorted.Length).U32(14).U32(14 + 6 * sorted.Length).U16(2 * sorted.Length);
        for (var i = 0; i < sorted.Length; i++)
            w.U16(G(sorted[i])).U16(2 * i).U16(2);
        foreach (var _ in sorted)
            w.U16(G('H')).U16(0).U16(G('O')).U16(0xFFFF);
        return w.ToArray();
    }

    /// <summary>Red, green, blue, and half transparent black.</summary>
    private static byte[] Palette() => new BigEndian().U16(0).U16(4).U16(1).U16(4).U32(14).U16(0)
        .Raw([0, 0, 255, 255, 0, 255, 0, 255, 255, 0, 0, 255, 0, 0, 0, 128]).ToArray();

    /// <summary>'ccmp' with the ligatures of the font.</summary>
    private static byte[] Ligatures()
    {
        (int First, int[] Others, int Result)[] all =
        [
            (G('B'), [G('G')], G('C')), (G('D'), [G('J'), G('E')], G('F')), (G('1'), [G('M')], G('N')), (G('P'), [G('Q')], G('R')),
        ];
        all = [.. all.OrderBy(l => l.First)];
        var w = new BigEndian().U16(1).U16(0).U16(10).U16(30).U16(44);
        w.U16(1).Raw("DFLT"u8.ToArray()).U16(8).U16(4).U16(0).U16(0).U16(0xFFFF).U16(1).U16(0); // scripts, at 10: 20 bytes
        w.U16(1).Raw("ccmp"u8.ToArray()).U16(8).U16(0).U16(1).U16(0); // features, at 30: 14 bytes
        w.U16(1).U16(4).U16(4).U16(0).U16(1).U16(8); // lookups, at 44; the subtable follows
        var sets = 6 + 2 * all.Length;
        var coverage = sets + all.Sum(l => 8 + 2 * l.Others.Length);
        w.U16(1).U16(coverage).U16(all.Length);
        foreach (var l in all)
        {
            w.U16(sets);
            sets += 8 + 2 * l.Others.Length;
        }
        foreach (var l in all)
        {
            w.U16(1).U16(4).U16(l.Result).U16(l.Others.Length + 1);
            foreach (var glyph in l.Others)
                w.U16(glyph);
        }
        w.U16(1).U16(all.Length);
        foreach (var l in all)
            w.U16(l.First);
        return w.ToArray();
    }

    /// <summary>The characters, and ❤ + U+FE0F with a glyph of its own (L); 👍 + U+FE0F is the usual 👍.</summary>
    private static byte[] CmapWithSelectors(IEnumerable<(int CodePoint, int Glyph)> characters)
    {
        var plain = TestFontBuilder.Cmap(characters)[12..];
        var w = new BigEndian().U16(0).U16(2).U16(0).U16(5).U32(20 + plain.Length).U16(3).U16(10).U32(20).Raw(plain);
        w.U16(14).U32(21 + 8 + 9).U32(1).Raw([0, 0xFE, 0x0F]).U32(21).U32(29);
        w.U32(1).Raw([1, 0xF4, 0x4D, 0]);
        w.U32(1).Raw([0, 0x27, 0x64]).U16(G('L'));
        return w.ToArray();
    }

    private static FontLibrary Library(byte[]? font = null)
    {
        var library = FontLibrary.Default.Clone();
        library.Register(FontFace.Load(font ?? Font()), "Emoji");
        library.SetFallbackFamilies("Emoji");
        return library;
    }

    private static PdfDocument Document(string text, FontLibrary? library = null, double size = 100, TextStyle? style = null, double width = 400) =>
        new PdfDocument { Fonts = library ?? Library() }.AddPage(page =>
        {
            page.Size = new PageSize(width, 200);
            page.Margin = 0;
            page.Content.Text(text, _ => (style ?? TextStyle.Default.WithColor(Color.FromHex("#0000FF"))).WithSize(size));
        });

    private static ShapedParagraph Shape(string text, FontLibrary? library = null) =>
        TextShaper.Shape([new TextSpan(text, TextStyle.Default)], library ?? Library());

    private static string Visible(ShapedParagraph p) => string.Concat(Enumerable.Range(0, p.Count)
        .Where(i => (p.Glyphs[i].Flags & GlyphFlags.Invisible) == 0)
        .Select(i => "ABCDEFGJKLMNPQR1 ".FirstOrDefault(c => G(c) == p.Glyphs[i].Glyph, '?')));

    /// <summary>Number of pixels with (about) this color.</summary>
    private static int Count(RasterPage page, int r, int g, int b)
    {
        var count = 0;
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
                if (page.Pixel(x, y) is var p && Math.Abs(p.R - r) + Math.Abs(p.G - g) + Math.Abs(p.B - b) < 24)
                    count++;
        return count;
    }

    private static RasterPage Own(PdfDocument document)
    {
        var png = new DecodedPng(document.ToImages(new ImageExportOptions { Dpi = 72 })[0]);
        const int width = 400, height = 200; // the page of Document
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var (r, g, b) = png.Pixel(i % width, i / width);
            (pixels[4 * i], pixels[4 * i + 1], pixels[4 * i + 2], pixels[4 * i + 3]) = ((byte)b, (byte)g, (byte)r, 255);
        }
        return new RasterPage(width, height, pixels);
    }

    // ---- Layers ----------------------------------------------------------------------------------------------

    [Fact]
    public void Layers_are_drawn_in_their_colors_and_the_text_stays()
    {
        var pdf = Document(Smile + " a").ToArray();
        var page = PdfRasterizer.Render(pdf, 0, 1);
        Assert.InRange(Count(page, 255, 0, 0), 300, 3000);  // the H from the palette
        Assert.InRange(Count(page, 0, 0, 255), 300, 6000);  // the O in the color of the text
        Assert.Equal(Smile + " a", PdfRasterizer.PageText(pdf, 0).Trim());
        // The glyph alone is a piece of text too (viewers skip text without a size).
        Assert.Equal(Smile, PdfRasterizer.PageText(Document(Smile).ToArray(), 0).Trim());
    }

    [Fact]
    public void Own_renderers_draw_the_same()
    {
        var document = Document(Smile + Heart);
        var viewer = PdfRasterizer.Render(document.ToArray(), 0, 1);
        Assert.True(viewer.DiffRatio(Own(Document(Smile + Heart)), 64) < 0.01);
        var svg = Document(Smile).ToSvg()[0];
        Assert.Contains("#ff0000", svg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Drawing_is_in_the_file_once_and_the_plain_outline_is_not()
    {
        var reader = new PdfReader(Document(string.Concat(Enumerable.Repeat(Smile, 3)), size: 30).ToArray(), null);
        var page = (PdfDict)reader.Pages[0].Resolve();
        Assert.Equal(1, page.GetDict("Resources")!.GetDict("XObject")!.Count);

        var face = FontFace.Load(Font());
        var used = new bool[face.NumGlyphs];
        used[G('A')] = used[G('1')] = true;
        var subset = FontFace.Load(FontSubsetter.Subset(face, used));
        Assert.True(subset.GlyphData((ushort)G('A')).Length <= 28);
        Assert.True(subset.GlyphData((ushort)G('1')).Length > 28);
        Assert.Equal(face.GetAdvance((ushort)G('A')), subset.GetAdvance((ushort)G('A')));
    }

    [Fact]
    public void Shadow_of_an_emoji_has_its_shape()
    {
        var style = TextStyle.Default with { Shadow = new TextShadow(200, 0, Color.FromHex("#00FF00")) };
        var page = PdfRasterizer.Render(Document(Smile, style: style).ToArray(), 0, 1);
        Assert.InRange(Count(page, 0, 255, 0), 500, 9000);
    }

    [Fact]
    public void Damaged_color_tables_give_a_font_without_colors_or_an_empty_glyph()
    {
        var layers = Layers();
        for (var length = 0; length < layers.Length; length += 3)
            _ = Document(Smile + "x", Library(Font(layers[..length]))).ToArray();
        var painted = Painted(Glyph('H', Solid(0)));
        var random = new Random(5);
        for (var i = 0; i < 200; i++)
        {
            var copy = (byte[])painted.Clone();
            for (var k = 0; k < 4; k++)
                copy[random.Next(copy.Length)] = (byte)random.Next(256);
            _ = Document(Smile + "x", Library(Font(copy))).ToArray();
        }
    }

    // ---- Paints (version 1) -----------------------------------------------------------------------------------

    /// <summary>A COLR table of version 1 where glyph A has the paint.</summary>
    private static byte[] Painted(byte[] paint, params byte[][] layers)
    {
        var list = 34 + 10 + paint.Length;
        var w = new BigEndian().U16(1).U16(0).U32(0).U32(0).U16(0).U32(34).U32(layers.Length == 0 ? 0 : list).U32(0).U32(0).U32(0);
        w.U32(1).U16(G('A')).U32(10).Raw(paint);
        if (layers.Length > 0)
        {
            w.U32(layers.Length);
            var offset = 4 + 4 * layers.Length;
            foreach (var layer in layers)
            {
                w.U32(offset);
                offset += layer.Length;
            }
            foreach (var layer in layers)
                w.Raw(layer);
        }
        return w.ToArray();
    }

    private static byte[] Offset24(int value) => [(byte)(value >> 16), (byte)(value >> 8), (byte)value];
    private static int F2Dot14(double value) => (int)Math.Round(value * 16384) & 0xFFFF;
    private static byte[] Solid(int color, double alpha = 1) => new BigEndian().Raw([2]).U16(color).U16(F2Dot14(alpha)).ToArray();
    private static byte[] Glyph(char glyph, byte[] fill) => new BigEndian().Raw([10]).Raw(Offset24(6)).U16(G(glyph)).Raw(fill).ToArray();
    private static byte[] Translate(int dx, int dy, byte[] paint) => new BigEndian().Raw([14]).Raw(Offset24(8)).U16(dx & 0xFFFF).U16(dy & 0xFFFF).Raw(paint).ToArray();
    private static byte[] ScaleBy(double factor, byte[] paint) => new BigEndian().Raw([20]).Raw(Offset24(6)).U16(F2Dot14(factor)).Raw(paint).ToArray();
    private static byte[] Composite(byte[] source, int mode, byte[] backdrop) =>
        new BigEndian().Raw([32]).Raw(Offset24(8)).Raw([(byte)mode]).Raw(Offset24(8 + source.Length)).Raw(source).Raw(backdrop).ToArray();

    /// <summary>From one color to another; the points in font units (Lato has 2000 per em).</summary>
    private static byte[] Linear(int x0, int y0, int x1, int y1, int x2, int y2, params (double Offset, int Color)[] stops)
    {
        var w = new BigEndian().Raw([4]).Raw(Offset24(16)).U16(x0 & 0xFFFF).U16(y0 & 0xFFFF).U16(x1 & 0xFFFF).U16(y1 & 0xFFFF).U16(x2 & 0xFFFF).U16(y2 & 0xFFFF);
        return Line(w, stops);
    }

    private static byte[] Radial(int x0, int y0, int r0, int x1, int y1, int r1, params (double Offset, int Color)[] stops) =>
        Line(new BigEndian().Raw([6]).Raw(Offset24(16)).U16(x0).U16(y0).U16(r0).U16(x1).U16(y1).U16(r1), stops);

    private static byte[] Line(BigEndian w, (double Offset, int Color)[] stops)
    {
        w.Raw([0]).U16(stops.Length);
        foreach (var (offset, color) in stops)
            w.U16(F2Dot14(offset)).U16(color).U16(F2Dot14(1));
        return w.ToArray();
    }

    private static RasterPage Draw(byte[] colr)
    {
        var library = Library(Font(colr));
        var page = PdfRasterizer.Render(Document(Smile, library, 150).ToArray(), 0, 1);
        Assert.True(page.DiffRatio(Own(Document(Smile, library, 150)), 64) < 0.012, "The own renderer draws something else.");
        return page;
    }

    [Fact]
    public void Solid_paint_is_moved_and_scaled()
    {
        var plain = Count(Draw(Painted(Glyph('H', Solid(1)))), 0, 255, 0);
        Assert.InRange(plain, 1000, 9000);
        Assert.InRange(Count(Draw(Painted(ScaleBy(0.5, Glyph('H', Solid(1))))), 0, 255, 0), plain * 0.15, plain * 0.3);
        var layers = Draw(Painted([1, 2, 0, 0, 0, 0], Glyph('H', Solid(1)), Translate(1600, 0, Glyph('H', Solid(2)))));
        Assert.InRange(Count(layers, 0, 255, 0), plain * 0.95, plain * 1.05);
        Assert.InRange(Count(layers, 0, 0, 255), plain * 0.95, plain * 1.05);
    }

    [Fact]
    public void Linear_gradient_follows_its_points()
    {
        // From left to right; the third point lies above the first, so lines of equal color are vertical.
        var page = Draw(Painted(Glyph('H', Linear(200, 0, 1300, 700, 200, 1000, (0, 0), (0.5, 0), (0.5, 2), (1, 2)))));
        var (red, blue) = (Count(page, 255, 0, 0), Count(page, 0, 0, 255));
        Assert.InRange(red / (double)blue, 0.8, 1.25);
        // Every blue pixel is to the right of every red one.
        int lastRed = 0, firstBlue = int.MaxValue;
        for (var y = 0; y < page.Height; y++)
        {
            for (var x = 0; x < page.Width; x++)
            {
                if (page.Pixel(x, y) == (255, 0, 0))
                    lastRed = Math.Max(lastRed, x);
                if (page.Pixel(x, y) == (0, 0, 255))
                    firstBlue = Math.Min(firstBlue, x);
            }
        }
        Assert.True(lastRed < firstBlue);
    }

    [Fact]
    public void Radial_gradient_goes_from_one_circle_to_the_other()
    {
        var page = Draw(Painted(Glyph('H', Radial(750, 700, 300, 750, 700, 900, (0, 1), (0.5, 1), (0.5, 2), (1, 2)))));
        Assert.True(Count(page, 0, 255, 0) > 300); // within 600 units of the center, also inside the first circle
        Assert.True(Count(page, 0, 0, 255) > 300);
    }

    [Fact]
    public void One_layer_cuts_another()
    {
        var all = Count(Draw(Painted(Glyph('H', Solid(1)))), 0, 255, 0);
        const int sourceIn = 5, sourceOut = 7;
        var inside = Count(Draw(Painted(Composite(Glyph('H', Solid(1)), sourceIn, Glyph('O', Solid(0))))), 0, 255, 0);
        var outside = Count(Draw(Painted(Composite(Glyph('H', Solid(1)), sourceOut, Glyph('O', Solid(0))))), 0, 255, 0);
        Assert.True(inside > 100 && outside > 100);
        Assert.InRange(inside + outside, all * 0.85, all * 1.02);
        // A transparent paint without a shape is only an opacity.
        Assert.InRange(Count(Draw(Painted(Composite(Glyph('H', Solid(2)), sourceIn, Solid(0, 0.5)))), 127, 127, 255), all * 0.9, all * 1.1);
    }

    [Fact]
    public void Paint_that_contains_itself_ends()
    {
        var self = new BigEndian().Raw([11]).U16(G('A')).ToArray();
        _ = Document(Smile, Library(Font(Painted(self)))).ToArray();
        var layers = Painted([1, 2, 0, 0, 0, 0], [1, 2, 0, 0, 0, 0], [1, 2, 0, 0, 0, 0]);
        _ = Document(Smile, Library(Font(layers))).ToArray();
    }

    // ---- Emoji of several characters ----------------------------------------------------------------------------

    [Theory]
    [InlineData(Thumb + Dark, "C")]
    [InlineData(Woman + Joiner + Laptop, "F")]
    [InlineData("1" + Emoji + "\u20E3", "N")]
    [InlineData("1\u20E3", "N")]
    [InlineData("\U0001F1E7\U0001F1E6", "R")]
    [InlineData(Heart, "K")]
    [InlineData(Heart + Emoji, "L")]
    [InlineData(Thumb + Emoji, "B")]
    [InlineData(Thumb + Woman, "BD")]
    public void Sequence_is_one_glyph(string text, string glyphs)
    {
        var paragraph = Shape(text);
        Assert.Equal(glyphs, Visible(paragraph));
        Assert.NotNull(Assert.Single(paragraph.Runs).Face.Colors);
        Assert.Equal(text, PdfRasterizer.PageText(Document(text, size: 30).ToArray(), 0).Trim());
    }

    [Fact]
    public void Text_around_an_emoji_keeps_its_font()
    {
        var paragraph = Shape($"1 {Thumb}{Dark} 1 {Heart}{Emoji} a");
        Assert.Equal([false, true, false, true, false], paragraph.Runs.Select(r => r.Face.Colors is not null));
        // Nothing is missing, although no font has a glyph for the selector.
        var document = Document($"a{Emoji} {Heart}{Emoji} b\uFE0E", size: 20);
        _ = document.ToArray();
        Assert.Empty(document.MissingCharacters);
    }

    [Fact]
    public void Lines_break_between_emoji_and_not_inside_one()
    {
        var one = Shape(Thumb + Dark);
        var width = one.Advance(0);
        var text = string.Concat(Enumerable.Repeat(Thumb + Dark, 5));
        var trace = new List<TextTrace>();
        Document(text, size: TextStyle.Default.FontSize, width: width * 2.5).WriteTo(Stream.Null, trace);
        Assert.Equal([Thumb + Dark + Thumb + Dark, Thumb + Dark + Thumb + Dark, Thumb + Dark], trace.Select(t => t.Text));
    }

    [Fact]
    public void Font_without_colors_works_as_before()
    {
        var library = Library(Font(colors: false));
        Assert.Null(library.Find("Emoji")!.Colors);
        var pdf = Document(Smile + Thumb + Dark, library).ToArray();
        Assert.Equal(Smile + Thumb + Dark, PdfRasterizer.PageText(pdf, 0).Trim());
        Assert.True(Count(PdfRasterizer.Render(pdf, 0, 1), 0, 0, 255) > 500);
    }
}
