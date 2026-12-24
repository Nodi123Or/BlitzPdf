using System.Globalization;
using System.Text;
using System.Text.Json;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Text;

/// <summary>
/// Line breaks and line widths of many texts in 5 widths and 3 styles, compared with TestData/line-breaks.txt.
/// A change in shaping, kerning or line breaking moves text in existing documents, so it must be deliberate: after
/// reviewing the difference, run the tests once with the environment variable BLITZPDF_UPDATE_BASELINES=1.
/// </summary>
public sealed class LineBreakBaselineTests
{
    private static readonly double[] Widths = [50, 80, 120, 170, 240];

    private static readonly (string Name, TextStyle Style)[] Styles =
    [
        ("Regular", TextTestHelpers.Base),
        ("SemiBold", TextTestHelpers.Base.SemiBold()),
        ("Italic", TextTestHelpers.Base.Italicized()),
    ];

    [Fact]
    public void Line_breaks_and_widths_match_the_baseline()
    {
        var texts = JsonSerializer.Deserialize<string[]>(File.ReadAllText(TestFiles.Data("line-break-texts.json")))!;
        var actual = new StringBuilder();
        foreach (var (name, style) in Styles)
        {
            foreach (var width in Widths)
            {
                actual.Append(CultureInfo.InvariantCulture, $"# {name} {width}\n");
                foreach (var text in texts)
                {
                    var layout = new TextBlock(text, style).Layout(width);
                    actual.AppendJoin(" | ", layout.Lines.Select(l =>
                        string.Create(CultureInfo.InvariantCulture, $"{TextTestHelpers.LineText(layout, l)} [{l.Width:0.00}]"))).Append('\n');
                }
            }
        }

        if (Environment.GetEnvironmentVariable("BLITZPDF_UPDATE_BASELINES") == "1")
        {
            File.WriteAllText(TestFiles.Source("TestData", "line-breaks.txt"), actual.ToString());
            return;
        }

        var expected = File.ReadAllText(TestFiles.Data("line-breaks.txt")).ReplaceLineEndings("\n").Split('\n');
        var lines = actual.ToString().Split('\n');
        Assert.Equal(expected.Length, lines.Length);
        for (var i = 0; i < lines.Length; i++)
            Assert.True(expected[i] == lines[i], $"Line {i + 1}:\n  baseline: {expected[i]}\n  now:      {lines[i]}");
    }
}
