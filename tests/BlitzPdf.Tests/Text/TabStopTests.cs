using BlitzPdf.Templates;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Text;

/// <summary>Tab stops, hanging indents and text shadows.</summary>
public class TabStopTests
{
    private static readonly Color Red = Color.FromHex("#FF0000");
    private const string Hebrew = "שלום";

    private static List<TextTrace> Trace(double width, Action<ColumnBuilder> compose, FontLibraryChoice fonts = FontLibraryChoice.Default)
    {
        var trace = new List<TextTrace>();
        var document = new PdfDocument();
        if (fonts == FontLibraryChoice.WithNoto)
        {
            document.Fonts = document.Fonts.Clone();
            document.Fonts.Register(TestFiles.TestFont("NotoSans-Regular.ttf"));
        }
        document.AddPage(new PageSize(width + 20, 2000), 10, page => page.Content.Column(compose));
        document.WriteTo(Stream.Null, trace);
        return trace;
    }

    private enum FontLibraryChoice { Default, WithNoto }

    private static double WidthOf(string text) => BlitzPdf.Fonts.FontLibrary.Default.Get("Lato").MeasureText(text, 12);

    private static TextTrace Find(List<TextTrace> trace, string text) => trace.First(t => t.Text.Trim() == text);

    [Fact]
    public void Tab_moves_to_the_next_stop()
    {
        var style = TextStyle.Default.WithTabStops(new TabStop(200), new TabStop(100));
        var trace = Trace(400, c => c.Item().Text("a\tb\tc\td\nlonger than the first stop is\tx", _ => style));
        Assert.Equal(10, Find(trace, "a").X, 3);
        Assert.Equal(110, Find(trace, "b").X, 3);
        Assert.Equal(210, Find(trace, "c").X, 3);
        // Behind the last stop a tab is a space.
        Assert.Equal(210 + WidthOf("c "), Find(trace, "d").X, 2);
        Assert.Equal(210, Find(trace, "x").X, 3);
    }

    [Fact]
    public void Right_and_centered_stops()
    {
        var style = TextStyle.Default.WithTabStops(new TabStop(150, TabAlignment.Center), TabStop.AtEnd());
        foreach (var features in new[] { style, style.EnableFontFeature("liga") })
        {
            var trace = Trace(400, c => c.Item().Text("left\tmiddle\t1234", _ => features));
            Assert.Equal(160 - WidthOf("middle") / 2, Find(trace, "middle").X, 1);
            Assert.Equal(410 - WidthOf("1234"), Find(trace, "1234").X, 1);
        }
    }

    [Fact]
    public void Leader_fills_the_gap_and_dots_are_above_each_other()
    {
        var document = new PdfDocument { TextStyle = TextStyle.Default.WithTabStops(TabStop.AtEnd(".")) };
        document.AddPage(new PageSize(300, 200), 10, page => page.Content.Column(c =>
        {
            c.Item().Text(t => t.Span("Introduction\t").BeginPageNumberOfSection("a"));
            c.Item().Text(t => t.Span("A much longer title\t").BeginPageNumberOfSection("a"));
            c.Item().Section("a").Text("end\t");
        }));
        var lines = PdfRasterizer.PageText(document.ToArray(), 0).Split('\n').Select(l => l.Trim()).ToArray();
        Assert.Matches(@"^Introduction ?\.{20,} ?1$", lines[0]);
        Assert.Matches(@"^A much longer title ?\.{10,} ?1$", lines[1]);

        // The dots are at the same places in both lines: the columns of pixels right of the longer title are equal.
        var page = PdfRasterizer.Render(document.ToArray(), 0, 3);
        int[] Dark(int top, int bottom) => [.. Enumerable.Range(450, 380).Where(x => Enumerable.Range(top, bottom - top).Any(y => page.Pixel(x, y).R < 100))];
        Assert.Equal(Dark(30, 73), Dark(74, 116));
    }

    [Fact]
    public void Without_stops_a_tab_is_a_space()
    {
        var with = Trace(400, c => c.Item().Text("a\tb"));
        Assert.Equal("a b", Assert.Single(with).Text);
    }

    [Fact]
    public void Text_after_a_tab_wraps_and_a_tab_can_start_a_line()
    {
        var style = TextStyle.Default.WithTabStops(new TabStop(80));
        var trace = Trace(150, c => c.Item().Text("one\ttwo three four five six seven\tx", _ => style));
        Assert.All(trace, t => Assert.True(t.X >= 9.9 && t.X + WidthOf(t.Text.TrimEnd()) <= 160.1, $"{t}"));
        Assert.Equal(90, trace[1].X, 3);
        Assert.Equal("onetwothreefourfivesixsevenx", string.Concat(trace.Select(t => t.Text)).Replace(" ", "", StringComparison.Ordinal));
        // (WidthOf does not know kerning, so it can be a little too large.)
        // Random texts: nothing is lost, everything stays inside, every layout ends.
        var random = new Random(3);
        for (var round = 0; round < 300; round++)
        {
            var words = string.Concat(Enumerable.Range(0, 30).Select(_ => new string((char)random.Next('g', 'z'), random.Next(1, 9)) + (random.Next(4) switch { 0 => "\t", 1 => "\n", _ => " " })));
            var stops = Enumerable.Range(0, random.Next(1, 4)).Select(_ => new TabStop(random.Next(1, 300), (TabAlignment)random.Next(3), random.Next(2) == 0 ? "." : null)).ToArray();
            var s = TextStyle.Default.WithTabStops(stops).WithFirstLineIndent(random.Next(-30, 30));
            if (random.Next(2) == 0)
                s = s.EnableFontFeature("liga");
            var width = random.Next(120, 260);
            var pieces = Trace(width, c => c.Item().Text(words, _ => s));
            Assert.Equal(string.Concat(words.Where(char.IsLetter)), string.Concat(pieces.SelectMany(p => p.Text).Where(char.IsLetter)));
            Assert.All(pieces, t => Assert.True(t.X >= 9.9 && t.X + WidthOf(t.Text.TrimEnd()) <= width + 15, $"round {round}: {t} in {width}"));
        }
    }

    [Fact]
    public void Hanging_indent()
    {
        var style = TextStyle.Default.WithFirstLineIndent(-20);
        foreach (var features in new[] { style, style.EnableFontFeature("liga") })
        {
            var trace = Trace(100, c => c.Item().Text("1.\tone two three four five six\n10.\tseven", _ => features));
            var lines = trace.GroupBy(t => Math.Round(t.Baseline)).OrderBy(g => g.Key).ToArray();
            Assert.Equal(10, lines[0].Min(t => t.X), 3);
            Assert.Equal(30, lines[0].Max(t => t.X), 3);
            Assert.All(lines[1..^1], l => Assert.Equal(30, l.Min(t => t.X), 3));
            Assert.Equal([10, 30], lines[^1].Select(t => Math.Round(t.X, 3)).Order());
        }
        // The measured width has the indentation in it.
        var box = Trace(300, c => c.Item().AlignRight().Text("aaa\nbbb", _ => TextStyle.Default.WithFirstLineIndent(-50)));
        Assert.All(box, t => Assert.Equal(310 - WidthOf(t.Text), t.X, 2));
    }

    [Fact]
    public void Hanging_indent_continues_on_the_next_page()
    {
        var document = new PdfDocument();
        document.AddPage(new PageSize(120, 50), 10, page => page.Content.Text("1.\tone two three four five six seven", s => s.WithFirstLineIndent(-20)));
        var trace = new List<TextTrace>();
        document.WriteTo(Stream.Null, trace);
        Assert.All(trace.Where(t => t.Page > 1), t => Assert.Equal(30, t.X, 3));
    }

    [Fact]
    public void Justified_lines_keep_text_at_its_stop()
    {
        var style = TextStyle.Default.WithTabStops(new TabStop(40));
        var trace = Trace(150, c => c.Item().Text("a\tone two three four five six", _ => style, TextAlignment.Justify));
        Assert.Equal(50, trace[1].X, 3);
    }

    [Fact]
    public void Right_to_left_text_with_a_leader()
    {
        var trace = Trace(300, c => c.Item().Text(Hebrew + "\t12", _ => TextStyle.Default.WithTabStops(TabStop.AtEnd("."))));
        var number = Find(trace, "12");
        Assert.Equal(10, number.X, 0);
        Assert.True(trace.First(t => t.Text.Contains('ש')).X > 250);
    }

    [Fact]
    public void Clamped_text_with_tabs()
    {
        var style = TextStyle.Default.WithTabStops(new TabStop(60)).ClampLines(1);
        var trace = Trace(120, c => c.Item().Text("a\tone two three four", _ => style));
        Assert.Equal("…", trace[^1].Text);
        Assert.True(trace[^1].X < 130);
    }

    [Fact]
    public void Shadow_is_drawn_behind_and_is_not_text()
    {
        byte[] Pdf(TextStyle style)
        {
            var document = new PdfDocument();
            document.AddPage(new PageSize(200, 60), 10, page => page.Content.Text("Shadow", _ => style));
            return document.ToArray();
        }
        foreach (var style in new[] { TextStyle.Default.WithSize(30), TextStyle.Default.WithSize(30).EnableFontFeature("liga"), TextStyle.Default.WithSize(30).Underlined() })
        {
            var plain = PdfRasterizer.Render(Pdf(style), 0, 2);
            var pdf = Pdf(style.WithShadow(2, 3, Red));
            Assert.Equal("Shadow", PdfRasterizer.PageText(pdf, 0).Trim());
            var page = PdfRasterizer.Render(pdf, 0, 2);
            var (same, moved) = (0, 0);
            for (var y = 0; y < page.Height - 6; y++)
            {
                for (var x = 0; x < page.Width - 4; x++)
                {
                    if (plain.Pixel(x, y).G == 0)
                    {
                        // The text itself is on top, and its shadow is 4 × 6 pixels away.
                        Assert.Equal(plain.Pixel(x, y), page.Pixel(x, y));
                        same++;
                        if (plain.Pixel(x + 4, y + 6).G > 250)
                        {
                            Assert.True(page.Pixel(x + 4, y + 6) is { R: > 200, G: < 60 }, $"{x},{y}: {page.Pixel(x + 4, y + 6)}");
                            moved++;
                        }
                    }
                }
            }
            Assert.True(same > 1000 && moved > 300, $"{same} {moved}");
        }
    }

    [Fact]
    public void Invalid_values()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TabStop(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TabStop(double.NaN));
        Assert.Throws<ArgumentNullException>(() => TextStyle.Default.WithTabStops(null!));
        Assert.Null(TextStyle.Default.WithTabStops().TabStops);
        Assert.ThrowsAny<ArgumentException>(() => TextStyle.Default.WithShadow(double.NaN, 0, Red));
    }

    [Fact]
    public void Attributes_of_templates()
    {
        byte[] Template(string attributes) => PdfTemplate.Parse($"<document><page size=\"300 100\" margin=\"10\"><content><text {attributes}>a\\tb</text></content></page></document>".Replace("\\t", "&#9;", StringComparison.Ordinal)).CreateDocument().ToArray();
        byte[] Code(Func<TextStyle, TextStyle> style)
        {
            var document = new PdfDocument();
            document.AddPage(new PageSize(300, 100), 10, page => page.Content.Text("a\tb", style));
            return document.ToArray();
        }
        Assert.Equal(PdfRasterizer.Render(Code(s => s.WithTabStops(new TabStop(50), TabStop.AtEnd("."))), 0).Bgra, PdfRasterizer.Render(Template("tab-stops=\"50, right end .\""), 0).Bgra);
        Assert.Equal(PdfRasterizer.Render(Code(s => s.WithTabStops(new TabStop(80, TabAlignment.Center, "-"))), 0).Bgra, PdfRasterizer.Render(Template("tab-stops=\"center 80 -\""), 0).Bgra);
        Assert.Equal(PdfRasterizer.Render(Code(s => s.WithFirstLineIndent(-40).WithShadow(1, 1, Red)), 0).Bgra, PdfRasterizer.Render(Template("first-line-indent=\"-40\" text-shadow=\"1 1 #FF0000\""), 0).Bgra);
        Assert.Throws<TemplateException>(() => Template("tab-stops=\"center\""));
        Assert.Throws<TemplateException>(() => Template("text-shadow=\"1 #FF0000\""));
    }
}
