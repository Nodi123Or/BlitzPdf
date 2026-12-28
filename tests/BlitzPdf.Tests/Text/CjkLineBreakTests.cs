using BlitzPdf.Text;

namespace BlitzPdf.Tests.Text;

/// <summary>Line breaks in Chinese and Japanese text (UAX #14, strict).</summary>
public class CjkLineBreakTests
{
    /// <summary>The text with '|' at every place where a line may break.</summary>
    private static string Breaks(string text)
    {
        var glyphs = text.EnumerateRunes().Select(r => new ShapedGlyph(r.Value, r.Value is ' ' or 0x3000 ? GlyphFlags.Space : GlyphFlags.None, 1)).ToArray();
        TextShaper.MarkBreakOpportunities(glyphs, glyphs.Length);
        return string.Concat(glyphs.Select(g => char.ConvertFromUtf32(g.CodePoint) + ((g.Flags & GlyphFlags.BreakAfter) != 0 ? "|" : "")));
    }

    [Theory]
    [InlineData("中文字", "中|文|字")]
    [InlineData("你好，世界。", "你|好，|世|界。")]
    [InlineData("（上海）公司", "（上|海）|公|司")]
    [InlineData("「はい」と言う", "「は|い」|と|言|う")]
    [InlineData("『「中」』、", "『「中」』、")]
    [InlineData("キャッシュ", "キャッ|シュ")]                 // small kana stay with the character before them
    [InlineData("ラーメン", "ラー|メ|ン")]
    [InlineData("人々の", "人々|の")]
    [InlineData("か\u3099く", "か\u3099|く")]                   // a combining voicing mark
    [InlineData("中文Fairwhale中文", "中|文|Fairwhale|中|文")]
    [InlineData("2024年10月", "2024|年|10|月")]
    [InlineData("约50%的", "约|50%|的")]
    [InlineData("￥100元", "￥100|元")]
    [InlineData("他说“好”吗", "他|说|“好”|吗")]
    [InlineData("他——我", "他|——|我")]
    [InlineData("等……好", "等……|好")]
    [InlineData("中(A)文", "中|(A)|文")]
    [InlineData("中文.net", "中|文.net")]
    [InlineData("中 文", "中 |文")]
    [InlineData("中\u00A0文", "中\u00A0文")]
    [InlineData("𠮷野家", "𠮷|野|家")]                         // an ideograph outside the basic plane
    [InlineData("葛\U000E0100城", "葛\U000E0100|城")]           // with a variation selector
    [InlineData("한국어 문장은", "한국어 |문장은")]              // Korean breaks at its spaces
    [InlineData("大韓民國은", "大|韓|民|國은")]
    [InlineData("Plain text, (as) before—yes", "Plain |text, |(as) |before—|yes")]
    [InlineData("a--b — c", "a-|-b |— |c")]
    public void Break_opportunities(string text, string expected) => Assert.Equal(expected, Breaks(text));

    [Fact]
    public void No_line_starts_or_ends_with_the_wrong_punctuation()
    {
        const string text = "这是关于（上海）公司的，说明。文字内容Fairwhale很长，「请看」第２章！请问：可以吗？东京カップラーメンを食べた、という話。";
        for (var width = 60; width < 260; width += 7)
        {
            var trace = new List<TextTrace>();
            var document = new PdfDocument { TextStyle = TextStyle.Default.WithSize(12) };
            document.AddPage(new PageSize(width, 2000), 0, page => page.Content.Text(text));
            document.WriteTo(Stream.Null, trace);
            var lines = trace.GroupBy(t => Math.Round(t.Baseline, 1)).OrderBy(g => g.Key).Select(g => string.Concat(g.OrderBy(t => t.X).Select(t => t.Text))).ToArray();
            Assert.Equal(text, string.Concat(lines));
            Assert.All(lines, line =>
            {
                Assert.DoesNotContain(line[0], "，。）、！：？」ッーョ");
                Assert.DoesNotContain(line[^1], "（「");
            });
            if (width > 80)
                Assert.Contains(lines, line => line.Contains("Fairwhale", StringComparison.Ordinal));
        }
    }
}
