using System.Text;
using System.Text.Json;
using BlitzPdf.Fonts;
using BlitzPdf.Pdf;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Text;

internal static class TextTestHelpers
{
    public static readonly TextStyle Base = new() { FontSize = 9 };

    public static string LineText(TextLayout layout, TextLine line)
    {
        var sb = new StringBuilder();
        for (var i = line.Start; i < line.VisibleEnd; i++)
            sb.Append(char.ConvertFromUtf32(layout.Paragraph.Glyphs[i].CodePoint));
        return sb.ToString();
    }

    public static string[] Lines(TextLayout layout) => layout.Lines.Select(l => LineText(layout, l)).ToArray();

    public static string[] Break(string text, TextStyle style, double width) =>
        Lines(new TextBlock(text, style).Layout(width));

    /// <summary>A single A4 landscape page with paragraphs (y downward, like the layout engine).</summary>
    public static byte[] Render(params (TextBlock Block, double X, double Y, double Width)[] blocks)
    {
        var ms = new MemoryStream();
        using (var doc = new PdfDocumentWriter(ms))
        {
            var page = PageSize.A4.Landscape();
            using var cs = new ContentStream();
            cs.Transform(1, 0, 0, -1, 0, page.Height);
            foreach (var (block, x, y, width) in blocks)
                block.Draw(cs, doc, block.Layout(width), x, y, width);
            doc.AddPage(page.Width, page.Height, cs);
            doc.Close();
        }
        return ms.ToArray();
    }
}

public class LineBreakerTests
{
    private static readonly TextStyle S = TextTestHelpers.Base;

    private static double W(string text) => new TextBlock(text, S).Layout(10_000).Width;

    [Fact]
    public void Breaks_at_spaces_and_trailing_space_does_not_count()
    {
        var width = W("aaa aaa");
        Assert.Equal(["aaa aaa", "aaa"], TextTestHelpers.Break("aaa aaa aaa", S, width + 0.01));
        Assert.Equal(["aaa", "aaa", "aaa"], TextTestHelpers.Break("aaa aaa aaa", S, width - 0.01));
        Assert.Equal(W("aaa"), new TextBlock("aaa   ", S).Layout(1000).Width, 9);
    }

    [Fact]
    public void Newlines_force_breaks()
    {
        Assert.Equal(["a", "b"], TextTestHelpers.Break("a\nb", S, 1000));
        Assert.Equal(["a", "", "b"], TextTestHelpers.Break("a\n\nb", S, 1000));
        Assert.Equal(["a", ""], TextTestHelpers.Break("a\n", S, 1000));
        Assert.Equal(["a", "b"], TextTestHelpers.Break("a\r\nb", S, 1000));
    }

    [Fact]
    public void Breaks_after_hyphen_between_letters_but_not_in_numbers()
    {
        var narrow = W("drugstore") + 1;
        Assert.Equal(["dm-", "drugstore"], TextTestHelpers.Break("dm-drugstore", S, narrow));
        // "10-20": a hyphen before a digit is not a break opportunity, so the whole number moves to the next line.
        Assert.Equal(["a", "10-20"], TextTestHelpers.Break("a 10-20", S, W("a 10-2")));
    }

    [Fact]
    public void Long_word_is_split_by_characters()
    {
        var lines = TextTestHelpers.Break("Supercalifragilistic", S, W("Super") + 0.1);
        Assert.True(lines.Length > 2);
        Assert.Equal("Supercalifragilistic", string.Concat(lines));
        Assert.Equal("Super", lines[0]);
    }

    [Fact]
    public void Every_line_has_at_least_one_glyph_even_when_too_narrow()
        => Assert.Equal(["a", "b", "c"], TextTestHelpers.Break("abc", S, 0.1));

    [Fact]
    public void Lines_never_exceed_width()
    {
        var text = string.Join(' ', ShopRow.Load().Select(s => s.Products));
        foreach (var width in new[] { 40.0, 100, 250.5, 400 })
        {
            var layout = new TextBlock(text, S).Layout(width);
            // The check includes kerning towards the glyph on the NEXT line (at most ~0.1 pt at 9 pt)
            // and rounds the width down to 2 decimals, so a visible line may be slightly wider.
            Assert.All(layout.Lines, l => Assert.True(l.Width < width + 0.1, $"Line {l.Width} > {width}"));
        }
    }

    [Fact]
    public void Line_metrics_follow_font_and_line_height()
    {
        var natural = new TextBlock("Abc", S).Layout(100).Lines.Single();
        Assert.Equal(10.8, natural.Height, 9);           // (1974 + 426) / 2000 × 9
        Assert.Equal(8.883, natural.Baseline, 9);        // 1974 / 2000 × 9

        var tall = new TextBlock("Abc", S with { LineHeight = 1.5 }).Layout(100).Lines.Single();
        Assert.Equal(13.5, tall.Height, 9);
        Assert.Equal(8.883 + (13.5 - 10.8) / 2, tall.Baseline, 9);

        var empty = new TextBlock("", S).Layout(100);
        Assert.Single(empty.Lines);
        Assert.Equal(10.8, empty.Height, 9);
    }

    [Fact]
    public void Mixed_sizes_use_largest_metrics_per_line()
    {
        var block = new TextBlock([new TextSpan("Large ", S with { FontSize = 20 }), new TextSpan("small", S)]);
        var line = block.Layout(1000).Lines.Single();
        Assert.Equal(24, line.Height, 9);
        Assert.Equal(19.74, line.Baseline, 9);
    }

    [Fact]
    public void Width_includes_gpos_kerning()
    {
        var face = FontLibrary.Default.Get("Lato");
        var withoutKerning = face.MeasureText("To", 9);
        var kern = face.GetKerning(face.GetGlyphId('T'), face.GetGlyphId('o')) * 9.0 / face.UnitsPerEm;
        Assert.True(kern < 0);
        Assert.Equal(withoutKerning + kern, W("To"), 9);
    }

    [Fact]
    public void No_kerning_across_spans()
    {
        var face = FontLibrary.Default.Get("Lato");
        var split = new TextBlock([new TextSpan("T", S), new TextSpan("o", S)]).Layout(100).Width;
        Assert.Equal(face.MeasureText("To", 9), split, 9);
    }

    [Fact]
    public void Letter_spacing_adds_to_every_glyph()
    {
        var spaced = new TextBlock("abc", S with { LetterSpacing = 0.1 }).Layout(1000).Width;
        Assert.Equal(W("abc") + 3 * 0.9, spaced, 9);
    }
}

public class TextRenderingTests
{
    private static readonly TextStyle S = TextTestHelpers.Base with { FontSize = 12 };

    [Fact]
    public void Rendered_paragraph_extracts_with_styles_and_diacritics()
    {
        var block = new TextBlock(
        [
            new TextSpan("Online shops ", S with { FontWeight = 700 }),
            new TextSpan("for everyone – ", S),
            new TextSpan("čćžšđ ČĆŽŠĐ", S with { Italic = true, Color = Color.FromHex("#9C2A5C") }),
        ]);
        var text = PdfRasterizer.PageText(TextTestHelpers.Render((block, 40, 40, 500)), 0);
        Assert.Contains("Online shops for everyone – čćžšđ ČĆŽŠĐ", text);
    }

    [Fact]
    public void Wrapped_paragraph_keeps_words_in_order()
    {
        var text = string.Join(' ', ShopRow.Load().Take(10).Select(s => s.Products));
        var pdf = TextTestHelpers.Render((new TextBlock(text, S), 40, 40, 300));
        var extracted = PdfRasterizer.PageText(pdf, 0).ReplaceLineEndings(" ");
        Assert.Equal(Normalize(text), Normalize(extracted));

        static string Normalize(string s) => string.Join(' ', s.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData(TextAlignment.Left)]
    [InlineData(TextAlignment.Center)]
    [InlineData(TextAlignment.Right)]
    [InlineData(TextAlignment.Justify)]
    public void Alignment_positions_ink_inside_box(TextAlignment alignment)
    {
        const double x = 100, width = 400;
        var text = "Makeup, skincare, perfumes, Korean cosmetics and much more for every day and every occasion";
        var pdf = TextTestHelpers.Render((new TextBlock(text, S, alignment), x, 100, width));
        var page = PdfRasterizer.Render(pdf, 0, scale: 1.0);

        var (left, right) = InkSpan(page, rowFrom: 100, rowTo: 112);
        Assert.True(left >= x - 1 && right <= x + width + 1, $"Ink {left}–{right} outside the box");

        switch (alignment)
        {
            case TextAlignment.Left: Assert.InRange(left, x - 1, x + 3); Assert.True(right < x + width - 10); break;
            case TextAlignment.Right: Assert.InRange(right, x + width - 3, x + width + 1); Assert.True(left > x + 10); break;
            case TextAlignment.Center: Assert.True(Math.Abs((left - x) - (x + width - right)) < 3); break;
            case TextAlignment.Justify: Assert.InRange(left, x - 1, x + 3); Assert.InRange(right, x + width - 3, x + width + 1); break;
        }
    }

    [Fact]
    public void Underline_is_drawn_below_baseline_across_text()
    {
        var block = new TextBlock("www.velvet-store.example", S with { Underline = true, Color = Color.FromHex("#1976D2") });
        var layout = block.Layout(500);
        var pdf = TextTestHelpers.Render((block, 40, 40, 500));
        var page = PdfRasterizer.Render(pdf, 0, scale: 4.0);

        // Lato: underlinePosition −466, thickness 89 (of 2000) → line from 2.796 to 3.33 pt below the baseline (12 pt).
        var y = (int)Math.Round((40 + layout.Lines[0].Baseline + 3.0) * 4);
        var (left, right) = InkSpan(page, y, y + 1);
        Assert.InRange(left, 40 * 4 - 2, 40 * 4 + 2);
        Assert.InRange(right, (40 + layout.Width) * 4 - 3, (40 + layout.Width) * 4 + 3);
    }

    [Fact]
    public void Fallback_family_renders_missing_characters()
    {
        var library = new FontLibrary();
        var lato = library.Register(TestFiles.Font("Lato-Regular.ttf"));
        var armenian = library.Register(TestFiles.TestFont("NotoSansArmenian-Regular.ttf"));
        library.SetFallbackFamilies(armenian.FamilyName);
        Assert.False(lato.HasGlyph('Բ'));

        var block = new TextBlock("Lato and Բարև together", S, library: library);
        Assert.Equal(["Lato", armenian.FamilyName, "Lato"], block.Paragraph.Runs.Select(r => r.Face.FamilyName).ToArray());

        var pdf = TextTestHelpers.Render((block, 40, 40, 500));
        Assert.Contains("Lato and Բարև together", PdfRasterizer.PageText(pdf, 0));
    }

    [Fact]
    public void Output_uses_kerning_adjustments_in_tj()
    {
        var s = PdfStructure.Parse(TextTestHelpers.Render((new TextBlock("To Va", S), 40, 40, 500)));
        var page = s.FindObjects("/Type/Page/").Single();
        var contents = int.Parse(System.Text.RegularExpressions.Regex.Match(s.DictionaryOf(page), @"/Contents (\d+)").Groups[1].Value);
        // A literal string of two bytes per glyph (a byte may be escaped), the adjustment, the next string.
        Assert.Matches(@"\[\([\s\S]{2,4}\)\d+(\.\d+)?\(", s.StreamText(contents));
    }

    /// <summary>Left and right bounds of dark pixels in rows [rowFrom, rowTo).</summary>
    private static (double Left, double Right) InkSpan(RasterPage page, double rowFrom, double rowTo)
    {
        int left = int.MaxValue, right = -1;
        for (var y = (int)rowFrom; y < (int)Math.Ceiling(rowTo); y++)
        {
            for (var x = 0; x < page.Width; x++)
            {
                var i = (y * page.Width + x) * 4;
                var alpha = page.Bgra[i + 3];
                var lum = (page.Bgra[i] + page.Bgra[i + 1] + page.Bgra[i + 2]) / 3 * alpha / 255 + (255 - alpha);
                if (lum < 160)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }
            }
        }
        return (left, right + 1);
    }
}
