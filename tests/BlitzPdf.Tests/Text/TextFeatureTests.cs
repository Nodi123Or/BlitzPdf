using BlitzPdf.Fonts;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Text;

/// <summary>Text features: decorations, positions, spacing, clamping, soft hyphens, inline elements, links.</summary>
public class TextFeatureTests
{
    private static (byte[] Pdf, List<TextTrace> Trace) Render(Action<Box> compose, double width = 200)
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        doc.AddPage(new PageSize(width, 200), 10, page => compose(page.Content));
        var trace = new List<TextTrace>();
        using var ms = new MemoryStream();
        doc.WriteTo(ms, trace);
        return (ms.ToArray(), trace);
    }

    private static readonly Color Red = new(255, 0, 0);

    private static int RedPixels(byte[] pdf)
    {
        var page = PdfRasterizer.Render(pdf, 0, 2.0);
        var count = 0;
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
            {
                var p = page.Pixel(x, y);
                if (p.R > 180 && p.G < 90 && p.B < 90)
                    count++;
            }
        return count;
    }

    [Theory]
    [InlineData(TextDecorationStyle.Solid)]
    [InlineData(TextDecorationStyle.Double)]
    [InlineData(TextDecorationStyle.Dotted)]
    [InlineData(TextDecorationStyle.Dashed)]
    [InlineData(TextDecorationStyle.Wavy)]
    public void Decoration_styles_draw_in_the_decoration_color(TextDecorationStyle style)
    {
        var (pdf, _) = Render(b => b.Text("decorated text", s => s.Underlined().WithDecoration(Red, 1.5, style)));
        Assert.True(RedPixels(pdf) > 20, $"{style}: {RedPixels(pdf)} red pixels");
    }

    [Fact]
    public void Overline_is_above_and_underline_below_the_text()
    {
        static (int Min, int Max) Rows(byte[] pdf)
        {
            var page = PdfRasterizer.Render(pdf, 0, 2.0);
            int min = int.MaxValue, max = -1;
            for (var y = 0; y < page.Height; y++)
                for (var x = 0; x < page.Width; x++)
                {
                    var p = page.Pixel(x, y);
                    if (p.R > 180 && p.G < 90 && p.B < 90)
                    {
                        min = Math.Min(min, y);
                        max = Math.Max(max, y);
                    }
                }
            return (min, max);
        }
        var over = Rows(Render(b => b.Text("xxxx", s => s.Overlined().WithDecoration(Red))).Pdf);
        var under = Rows(Render(b => b.Text("xxxx", s => s.Underlined().WithDecoration(Red))).Pdf);
        Assert.True(over.Max < under.Min, $"overline {over}, underline {under}");
    }

    [Fact]
    public void Superscript_and_subscript_are_smaller_and_shifted()
    {
        var (_, trace) = Render(b => b.Text(t =>
        {
            t.Span("E=mc");
            t.Span("2", s => s.Superscript());
            t.Span(" H");
            t.Span("2", s => s.Subscript());
        }));
        var normal = trace[0];
        var super = trace[1];
        var sub = trace[3];
        Assert.True(super.FontSize < normal.FontSize);
        Assert.True(super.Baseline < normal.Baseline);
        Assert.True(sub.Baseline > normal.Baseline);
    }

    [Fact]
    public void Text_background_is_painted_behind_the_span()
    {
        var (pdf, _) = Render(b => b.Text(t =>
        {
            t.Span("plain ");
            t.Span("marked", s => s.WithBackground(Red));
        }));
        Assert.True(RedPixels(pdf) > 200);
    }

    [Fact]
    public void Word_spacing_widens_gaps_between_words()
    {
        static double XOfLast(Func<TextStyle, TextStyle>? style) => Render(b => b.Text(t =>
        {
            t.Span("aa bb ", style);
            t.Span("cc");
        })).Trace.Single(t => t.Text == "cc").X;

        // Two spaces, each 1 em (10 pt) wider.
        Assert.Equal(20, XOfLast(s => s.WithWordSpacing(1)) - XOfLast(null), 1);
    }

    [Fact]
    public void Paragraph_spacing_and_first_line_indent()
    {
        var (_, plain) = Render(b => b.Text("one\ntwo"));
        var (_, styled) = Render(b => b.Text("one\ntwo", s => s.WithParagraphSpacing(15).WithFirstLineIndent(20)));
        Assert.Equal(plain[1].Baseline - plain[0].Baseline + 15, styled[1].Baseline - styled[0].Baseline, 3);
        Assert.Equal(plain[0].X + 20, styled[0].X, 3);
        Assert.Equal(plain[1].X + 20, styled[1].X, 3);

        // Only the first line of a wrapped paragraph is indented.
        var (_, wrapped) = Render(b => b.Text("aaaa bbbb cccc dddd eeee ffff gggg hhhh iiii jjjj kkkk llll mmmm", s => s.WithFirstLineIndent(20)));
        var lines = wrapped.OrderBy(t => t.Baseline).ToList();
        Assert.True(lines.Count >= 2);
        Assert.Equal(30, lines[0].X, 3);
        Assert.Equal(10, lines[1].X, 3);
    }

    [Fact]
    public void Clamp_lines_cuts_text_and_adds_ellipsis()
    {
        var text = string.Join(" ", Enumerable.Range(0, 80).Select(i => $"word{i}"));
        var (_, trace) = Render(b => b.Text(text, s => s.ClampLines(2)));
        var lines = trace.GroupBy(t => Math.Round(t.Baseline)).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Contains(trace, t => t.Text.Contains('…'));
        Assert.DoesNotContain(trace, t => t.Text.Contains("word79", StringComparison.Ordinal));

        var (_, custom) = Render(b => b.Text(text, s => s.ClampLines(1, " [more]")));
        Assert.Contains(custom, t => t.Text.Contains("[more]", StringComparison.Ordinal));
    }

    [Fact]
    public void Clamp_lines_leaves_short_text_alone()
    {
        var (_, trace) = Render(b => b.Text("short", s => s.ClampLines(3)));
        Assert.Equal("short", trace.Single().Text);
    }

    [Fact]
    public void Soft_hyphen_is_invisible_unless_the_line_breaks_there()
    {
        var (_, wide) = Render(b => b.Text("extra\u00ADordinary"), width: 400);
        Assert.Equal("extraordinary", string.Concat(wide.Select(t => t.Text)));

        var (_, narrow) = Render(b => b.Width(50).Text("an extra\u00ADordinary"));
        var lines = narrow.GroupBy(t => Math.Round(t.Baseline)).OrderBy(g => g.Key).Select(g => string.Concat(g.OrderBy(t => t.X).Select(t => t.Text))).ToList();
        Assert.Contains(lines, l => l.EndsWith("extra-", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("ordinary", StringComparison.Ordinal));
    }

    [Fact]
    public void Break_anywhere_wraps_text_without_spaces()
    {
        var (_, trace) = Render(b => b.Width(60).Text(new string('x', 60), s => s.WithBreakAnywhere()));
        Assert.True(trace.GroupBy(t => Math.Round(t.Baseline)).Count() >= 3);
        Assert.Equal(60, trace.Sum(t => t.Text.Length));
    }

    [Fact]
    public void Inline_element_sits_in_the_line_between_words()
    {
        var (pdf, trace) = Render(b => b.Text(t =>
        {
            t.Span("before ");
            t.Element(e => e.Width(30).Height(8).Background(Red));
            t.Span(" after");
        }));
        var before = trace.Single(t => t.Text.StartsWith("before", StringComparison.Ordinal));
        var after = trace.Single(t => t.Text.TrimStart() == "after");
        Assert.True(after.X - before.X > 30 + 25, "the element takes 30 pt between the words");
        Assert.Equal(before.Baseline, after.Baseline, 3);
        Assert.True(RedPixels(pdf) > 500);
    }

    [Fact]
    public void Tall_inline_element_makes_its_line_higher()
    {
        var (_, trace) = Render(b => b.Text(t =>
        {
            t.Span("first\n");
            t.Span("x");
            t.Element(e => e.Width(10).Height(40).Background(Red));
            t.Span("\nthird");
        }));
        var first = trace.Single(t => t.Text == "first");
        var second = trace.Single(t => t.Text == "x");
        Assert.True(second.Baseline - first.Baseline > 35);
    }

    [Fact]
    public void Hyperlink_span_makes_a_link_annotation_over_the_text()
    {
        var (pdf, _) = Render(b => b.Text(t =>
        {
            t.Span("see ");
            t.Hyperlink("the site", "https://example.com/x", s => s.Underlined());
        }));
        var structure = PdfStructure.Parse(pdf);
        var link = structure.DictionaryOf(Assert.Single(structure.FindObjects("/Subtype/Link")));
        Assert.Contains("https://example.com/x", link, StringComparison.Ordinal);
    }

    [Fact]
    public void Page_number_format_is_applied()
    {
        var (_, trace) = Render(b => b.Text(t =>
        {
            t.PageNumber(format: n => $"[{n:000}]");
            t.Span(" of ");
            t.TotalPages(format: n => n == 1 ? "one" : "many");
        }));
        Assert.Equal("[001] of one", string.Concat(trace.OrderBy(t => t.X).Select(t => t.Text)));
    }

    [Fact]
    public void Font_fallbacks_of_the_style_are_used_for_missing_glyphs()
    {
        var fonts = FontLibrary.Default.Clone();
        var face = fonts.Register(TestFiles.TestFont("NotoSansArmenian-Regular.ttf"));
        var style = TextStyle.Default.WithSize(10).WithFont("Lato", face.FamilyName);
        var doc = new PdfDocument { TextStyle = style, Fonts = fonts };
        doc.AddPage(new PageSize(300, 100), 10, page => page.Content.Text("ab Հայ"));
        var trace = new List<TextTrace>();
        using var ms = new MemoryStream();
        doc.WriteTo(ms, trace);
        Assert.Contains(trace, t => t.FontName.Contains("Armenian", StringComparison.Ordinal));
        Assert.Contains(trace, t => t.FontName.Contains("Lato", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_glyph_can_be_an_error()
    {
        var fonts = FontLibrary.Default.Clone();
        fonts.ThrowOnMissingGlyphs = true;
        var doc = new PdfDocument { Fonts = fonts };
        doc.AddPage(page => page.Content.Text("日本"));
        var ex = Assert.Throws<MissingGlyphException>(() => doc.ToArray());
        Assert.Equal('日', ex.CodePoint);
    }

    [Fact]
    public void Line_adds_a_line_break()
    {
        var (_, trace) = Render(b => b.Text(t =>
        {
            t.Line("one");
            t.Span("two");
        }));
        Assert.True(trace.Single(t => t.Text == "two").Baseline > trace.Single(t => t.Text == "one").Baseline);
    }
}
