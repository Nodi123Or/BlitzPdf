using BlitzPdf.Text;

namespace BlitzPdf.Tests.Text;

/// <summary>Every kind of line break in text from other programs starts a new line.</summary>
public class LineSeparatorTests
{
    private static string[] Lines(Action<RichText> compose)
    {
        var trace = new List<TextTrace>();
        var document = new PdfDocument();
        document.AddPage(new PageSize(400, 400), 10, page => page.Content.Text(compose));
        document.WriteTo(Stream.Null, trace);
        return [.. trace.GroupBy(t => Math.Round(t.Baseline, 1)).OrderBy(g => g.Key).Select(g => string.Concat(g.OrderBy(t => t.X).Select(t => t.Text)).Trim())];
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]     // old Mac files
    [InlineData("\u2028")] // line separator (web pages, JavaScript)
    [InlineData("\u2029")] // paragraph separator
    [InlineData("\u0085")] // next line (mainframes)
    [InlineData("\v")]     // Shift+Enter in Word
    [InlineData("\f")]
    public void Line_breaks_of_every_kind(string separator)
    {
        Assert.Equal(["one", "two"], Lines(t => t.Span($"one{separator}two")));
        // Text that is shaped by the engine for complex scripts.
        Assert.Equal(["one", "two"], Lines(t => t.Span($"one{separator}two", s => s.EnableFontFeature("liga"))));
    }

    [Fact]
    public void Two_separators_leave_an_empty_line()
    {
        static double Distance(string text)
        {
            var trace = new List<TextTrace>();
            var document = new PdfDocument();
            document.AddPage(new PageSize(400, 400), 10, page => page.Content.Text(text));
            document.WriteTo(Stream.Null, trace);
            return trace[^1].Baseline - trace[0].Baseline;
        }
        Assert.Equal(Distance("one\n\ntwo"), Distance("one\r\rtwo"), 3);
        Assert.Equal(Distance("one\n\ntwo"), Distance("one\r\n\r\ntwo"), 3);
        Assert.Equal(Distance("one\ntwo"), Distance("one\r\ntwo"), 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Carriage_return_and_line_feed_in_two_parts_are_one_break(bool complex)
    {
        TextStyle Style(TextStyle s) => complex ? s.EnableFontFeature("liga") : s;
        var trace = new List<TextTrace>();
        var document = new PdfDocument();
        document.AddPage(new PageSize(400, 400), 10, page => page.Content.Text(t =>
        {
            t.Span("one\r", Style);
            t.Span("", Style);
            t.Span("\ntwo", Style);
        }));
        document.WriteTo(Stream.Null, trace);
        var split = trace[^1].Baseline - trace[0].Baseline;
        trace.Clear();
        document = new PdfDocument();
        document.AddPage(new PageSize(400, 400), 10, page => page.Content.Text("one\ntwo"));
        document.WriteTo(Stream.Null, trace);
        Assert.Equal(trace[^1].Baseline - trace[0].Baseline, split, 3);
    }
}
