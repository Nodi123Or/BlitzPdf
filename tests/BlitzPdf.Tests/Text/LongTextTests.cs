using System.Diagnostics;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Text;

/// <summary>Very long text without spaces (Base64, logs) takes time in proportion to its length.</summary>
[Collection(nameof(SoloTests))]
public class LongTextTests
{
    [Theory]
    [InlineData("aBc9")]
    [InlineData("e\u0301")] // letters with combining marks
    public void Long_text_without_spaces_is_fast(string pattern)
    {
        var text = string.Concat(Enumerable.Repeat(pattern, 1_200_000 / pattern.Length));
        var watch = Stopwatch.StartNew();
        var document = new PdfDocument();
        document.AddPage(p => p.Content.Text(text));
        document.WriteTo(Stream.Null, TestContext.Current.CancellationToken);
        // Well under a second; it was more than 10 s when every line measured the rest of the text again.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(6), $"{watch.Elapsed.TotalSeconds:0.0} s");
    }
}
