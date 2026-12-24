using BlitzPdf.Templates;

namespace BlitzPdf.Tests.Robustness;

/// <summary>Generating can be stopped, and nothing unfinished is left behind.</summary>
public class CancellationTests
{
    /// <summary>Cancels when the given page is laid out, and counts how many pages were laid out at all.</summary>
    private static PdfDocument CancelsOnPage(int page, CancellationTokenSource source, HashSet<int> seen)
    {
        var doc = new PdfDocument();
        doc.AddPage(PageSize.A4, 40, p => p.Content.Column(column =>
        {
            for (var i = 0; i < 50; i++)
            {
                column.Item().ShowIf(position =>
                {
                    lock (seen)
                        seen.Add(position.DocumentPage);
                    if (position.DocumentPage == page)
                        source.Cancel();
                    return true;
                }).Text("text");
                column.Item().PageBreak();
            }
        }));
        return doc;
    }

    [Fact]
    public void Writing_stops_after_the_current_page()
    {
        using var source = new CancellationTokenSource();
        var seen = new HashSet<int>();
        Assert.Throws<OperationCanceledException>(() => CancelsOnPage(3, source, seen).ToArray(source.Token));
        Assert.Contains(3, seen);
        Assert.DoesNotContain(5, seen);
    }

    [Fact]
    public void Image_and_svg_export_stop_too()
    {
        using var first = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => CancelsOnPage(2, first, []).ToImages(null, first.Token));
        using var second = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => CancelsOnPage(2, second, []).ToSvg(second.Token));
    }

    [Fact]
    public void Canceled_save_leaves_no_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"blitzpdf-cancel-{Guid.NewGuid():N}.pdf");
        using var source = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => CancelsOnPage(2, source, []).Save(path, source.Token));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Save_with_a_canceled_token_does_not_touch_an_existing_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"blitzpdf-cancel-{Guid.NewGuid():N}.pdf");
        File.WriteAllText(path, "existing");
        try
        {
            Assert.Throws<OperationCanceledException>(() => CancelsOnPage(99, new CancellationTokenSource(), []).Save(path, new CancellationToken(true)));
            Assert.Equal("existing", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Template_and_pdf_operation_can_be_canceled()
    {
        var canceled = new CancellationToken(true);
        var template = PdfTemplate.Parse("<document><page><content><text>x</text></content></page></document>");
        Assert.Throws<OperationCanceledException>(() => template.Render(new MemoryStream(), cancellationToken: canceled));

        var operation = PdfOperation.Load(template.CreateDocument());
        Assert.Throws<OperationCanceledException>(() => operation.ToArray(canceled));
        Assert.NotEmpty(operation.ToArray(TestContext.Current.CancellationToken)); // still usable
        operation.Linearize();
        Assert.Throws<OperationCanceledException>(() => operation.ToArray(canceled));
        Assert.NotEmpty(operation.ToArray(TestContext.Current.CancellationToken));
    }
}
