using BlitzPdf.Fonts;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Text;

/// <summary>OpenType features, right-to-left and bidirectional text, and right-to-left content.</summary>
public class ComplexTextTests
{
    private static (byte[] Pdf, List<TextTrace> Trace) Render(Action<Box> compose, double width = 200, FontLibrary? fonts = null)
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        if (fonts is not null)
            doc.Fonts = fonts;
        doc.AddPage(new PageSize(width, 200), 10, page => compose(page.Content));
        var trace = new List<TextTrace>();
        using var ms = new MemoryStream();
        doc.WriteTo(ms, trace);
        return (ms.ToArray(), trace);
    }

    /// <summary>A library with a system font that has Hebrew and Arabic letters, or null on machines without one.</summary>
    private static FontLibrary? SystemFonts(out string family)
    {
        family = "";
        foreach (var folder in FontLibrary.SystemFontFolders())
        {
            foreach (var file in new[] { "arial.ttf", "tahoma.ttf", "Arial.ttf", "DejaVuSans.ttf" })
            {
                var path = Path.Combine(folder, file);
                if (!File.Exists(path))
                    continue;
                var fonts = FontLibrary.Default.Clone();
                var face = fonts.Register(path);
                if (!face.HasGlyph(0x05D0) || !face.HasGlyph(0x0628))
                    continue;
                family = face.FamilyName;
                return fonts;
            }
        }
        return null;
    }

    private static ShapedParagraph Shape(string text, TextStyle style, FontLibrary? fonts = null) =>
        TextShaper.Shape([new TextSpan(text, style)], fonts ?? FontLibrary.Default);

    [Fact]
    public void Plain_text_keeps_the_simple_path()
    {
        Assert.Null(Shape("Plain office text, čćžšđ — ελληνικά, кириллица.", TextStyle.Default).Complex);
    }

    [Fact]
    public void Ligatures_are_applied_when_the_feature_is_on_and_copied_as_their_letters()
    {
        var plain = Shape("office fin", TextStyle.Default);
        var ligated = Shape("office fin", TextStyle.Default.EnableFontFeature(FontFeatures.StandardLigatures));
        Assert.Null(plain.Complex);
        Assert.NotNull(ligated.Complex);
        Assert.True(ligated.Count < plain.Count, $"{ligated.Count} glyphs with ligatures, {plain.Count} without");

        var (pdf, trace) = Render(b => b.Text("office fin", s => s.EnableFontFeature(FontFeatures.StandardLigatures)));
        Assert.Equal("office fin", Assert.Single(trace).Text);
        Assert.Contains("office fin", PdfRasterizer.PageText(pdf, 0), StringComparison.Ordinal);
    }

    [Fact]
    public void Switching_ligatures_off_gives_the_same_width_as_plain_text()
    {
        var plain = LineBreaker.Layout(Shape("office waffle", TextStyle.Default), 1000);
        var off = LineBreaker.Layout(Shape("office waffle", TextStyle.Default.DisableFontFeature(FontFeatures.StandardLigatures)), 1000);
        Assert.Equal(plain.Width, off.Width, 3);
    }

    [Fact]
    public void Features_change_glyphs()
    {
        var fonts = FontLibrary.Default.Clone();
        var style = TextStyle.Default.WithFont(fonts.Register(TestFiles.TestFont("SourceSans3-Regular.otf")).FamilyName);
        var normal = Shape("Text 123", style.EnableFontFeature(FontFeatures.Kerning), fonts);
        var small = Shape("Text 123", style.EnableFontFeature(FontFeatures.SmallCapitals), fonts);
        Assert.Equal(normal.Count, small.Count);
        Assert.NotEqual(normal.Glyphs[1].Glyph, small.Glyphs[1].Glyph);
    }

    [Fact]
    public void Right_to_left_text_is_drawn_from_the_right_and_reads_in_order()
    {
        var fonts = SystemFonts(out var family);
        if (fonts is null)
            return;
        const string hebrew = "שלום עולם";
        var (pdf, trace) = Render(b => b.Text(hebrew, s => s.WithFont(family)), fonts: fonts);
        var piece = Assert.Single(trace);
        Assert.Equal(hebrew, piece.Text);
        // The paragraph is right to left, so it is aligned to the right edge (page 200 wide, margin 10).
        var layout = LineBreaker.Layout(Shape(hebrew, TextStyle.Default.WithSize(10).WithFont(family), fonts), 180);
        Assert.Equal(190 - layout.Width, piece.X, 1);

        // PDFium gives the text in reading order.
        var text = PdfRasterizer.PageText(pdf, 0);
        Assert.Contains("שלום", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Mixed_directions_are_reordered_on_the_line()
    {
        var fonts = SystemFonts(out var family);
        if (fonts is null)
            return;
        var (_, trace) = Render(b => b.Text("abc אבג def", s => s.WithFont(family)), fonts: fonts);
        // Left to right paragraph: Latin, then the Hebrew word (its letters right to left), then Latin.
        var pieces = trace.OrderBy(t => t.X).Select(t => t.Text.Trim()).Where(t => t.Length > 0).ToList();
        Assert.Equal("abc אבג def", string.Join(" ", pieces));
        var shaped = Shape("abc אבג def", TextStyle.Default.WithFont(family), fonts);
        Assert.True(shaped.Complex!.AnyRightToLeft);
        Assert.False(shaped.Complex.RightToLeft);
    }

    [Fact]
    public void Arabic_letters_join()
    {
        var fonts = SystemFonts(out var family);
        if (fonts is null)
            return;
        var face = fonts.Get(family, 400, false);
        var shaped = Shape("ببب", TextStyle.Default.WithFont(family), fonts);
        Assert.Equal(3, shaped.Count);
        // Initial, medial and final forms: none of them is the isolated letter from the cmap.
        var isolated = face.GetGlyphId(0x0628);
        Assert.Contains(shaped.Span.ToArray(), g => g.Glyph != isolated);
        Assert.True(shaped.Span.ToArray().Select(g => g.Glyph).Distinct().Count() >= 2);
        Assert.True(shaped.Complex!.RightToLeft);
    }

    [Fact]
    public void Right_to_left_text_wraps_and_justifies()
    {
        var fonts = SystemFonts(out var family);
        if (fonts is null)
            return;
        var text = string.Join(" ", Enumerable.Repeat("שלום עולם טוב", 12));
        var (pdf, trace) = Render(b => b.Text(text, s => s.WithFont(family)), fonts: fonts);
        Assert.True(trace.Count > 2);
        // Every line ends at the right edge.
        var shaped = Shape(text, TextStyle.Default.WithSize(10).WithFont(family), fonts);
        var layout = LineBreaker.Layout(shaped, 180);
        Assert.Equal(layout.Lines.Length, trace.Count);
        for (var i = 0; i < trace.Count; i++)
            Assert.Equal(190 - layout.Lines[i].Width, trace[i].X, 1);
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));
    }

    [Fact]
    public void Explicit_direction_makes_a_latin_paragraph_right_to_left()
    {
        var (_, trace) = Render(b => b.Text("Hello.", s => s.WithDirection(TextDirection.RightToLeft)));
        var piece = Assert.Single(trace);
        Assert.True(piece.X > 100, $"x = {piece.X}");
    }

    [Fact]
    public void Row_items_run_from_the_right_in_right_to_left_content()
    {
        var (_, ltr) = Render(b => b.Row(r => { r.Constant(50).Text("first"); r.Constant(50).Text("second"); }));
        var (_, rtl) = Render(b => b.ContentFromRightToLeft().Row(r => { r.Constant(50).Text("first"); r.Constant(50).Text("second"); }));
        Assert.True(ltr.Single(t => t.Text == "first").X < ltr.Single(t => t.Text == "second").X);
        Assert.True(rtl.Single(t => t.Text == "first").X > rtl.Single(t => t.Text == "second").X);
        // The first item occupies the rightmost 50 pt and its text is aligned to the right in it.
        Assert.True(rtl.Single(t => t.Text == "first").X > 140);
    }

    [Fact]
    public void Table_columns_run_from_the_right_in_right_to_left_content()
    {
        var (_, trace) = Render(b => b.ContentFromRightToLeft().Table(t =>
        {
            t.Columns("40", "40", "40");
            t.Cell().Text("a");
            t.Cell().Text("b");
            t.Cell().Text("c");
        }));
        var a = trace.Single(t => t.Text == "a").X;
        var b = trace.Single(t => t.Text == "b").X;
        var c = trace.Single(t => t.Text == "c").X;
        Assert.True(a > b && b > c, $"{a} {b} {c}");
    }

    [Fact]
    public void Start_and_end_follow_the_content_direction()
    {
        var (_, ltr) = Render(b => b.Column(c => { c.Item().AlignStart().Text("s"); c.Item().AlignEnd().Text("e"); }));
        var (_, rtl) = Render(b => b.ContentFromRightToLeft().Column(c => { c.Item().AlignStart().Text("s"); c.Item().AlignEnd().Text("e"); }));
        Assert.True(ltr.Single(t => t.Text == "s").X < ltr.Single(t => t.Text == "e").X);
        Assert.True(rtl.Single(t => t.Text == "s").X > rtl.Single(t => t.Text == "e").X);

        // Inside, the direction can be turned back.
        var (_, back) = Render(b => b.ContentFromRightToLeft().Column(c => c.Item().ContentFromLeftToRight().Text("x")));
        Assert.Equal(10, back.Single().X, 1);
    }
}
