using System.Text.Json;

namespace BlitzPdf.Tests.Preview;

/// <summary>The live preview server: pages, the list of boxes with their place and source, refresh, errors.</summary>
public class PdfPreviewTests
{
    private static readonly HttpClient Http = new();

    private static PdfDocument Sample(string title, bool fail = false)
    {
        var doc = new PdfDocument();
        doc.AddPage(new PageSize(300, 200), 20, page => page.Content.Column(c =>
        {
            c.Item().DebugPointer("title").Text(title);
            c.Item().Padding(5).Row(r =>
            {
                r.Constant(100).Text("left");
                r.Relative().Text("right");
            });
            if (fail)
                c.Item().Height(10).Text("does\nnot\nfit\nin\nthis\nheight");
        }));
        return doc;
    }

    private static async Task<JsonElement> State(PdfPreviewSession preview) =>
        JsonDocument.Parse(await Http.GetStringAsync(preview.Url + "state", TestContext.Current.CancellationToken)).RootElement;

    [Fact]
    public async Task Preview_serves_pages_boxes_and_the_pdf()
    {
        using var preview = PdfPreview.Show(() => Sample("Hello"), new PdfPreviewOptions { Port = 0, OpenBrowser = false });
        Assert.Equal(1, preview.PageCount);
        Assert.Null(preview.LastError);

        var html = await Http.GetStringAsync(preview.Url, TestContext.Current.CancellationToken);
        Assert.Contains("BlitzPdf preview", html, StringComparison.Ordinal);

        var state = await State(preview);
        Assert.Equal(1, state.GetProperty("version").GetInt32());
        var page = Assert.Single(state.GetProperty("pages").EnumerateArray());
        Assert.Equal(300, page.GetProperty("width").GetDouble());
        Assert.Equal(200, page.GetProperty("height").GetDouble());

        var boxes = state.GetProperty("boxes").EnumerateArray().ToList();
        var title = Assert.Single(boxes, b => b.GetProperty("n").GetString() == "\"title\"");
        Assert.Equal(20, title.GetProperty("x").GetDouble());
        Assert.Equal(20, title.GetProperty("y").GetDouble());
        Assert.Equal(260, title.GetProperty("w").GetDouble());
        // The constant column of the row is 100 pt wide and starts after the padding.
        var left = boxes.Where(b => b.GetProperty("n").GetString() == "Text" && b.GetProperty("w").GetDouble() == 100).ToList();
        Assert.Single(left);
        Assert.Equal(25, left[0].GetProperty("x").GetDouble());
        // A nested box is deeper than the one that holds it.
        Assert.True(left[0].GetProperty("d").GetInt32() > title.GetProperty("d").GetInt32());
        // The line of this file that created the box (debug symbols are there in tests).
        Assert.Contains(boxes, b => b.GetProperty("s").GetString() is { } s && s.Contains("PdfPreviewTests.cs:", StringComparison.Ordinal));

        var svg = await Http.GetStringAsync(preview.Url + "page/0.svg", TestContext.Current.CancellationToken);
        Assert.StartsWith("<svg", svg.TrimStart(), StringComparison.Ordinal);
        var pdf = await Http.GetByteArrayAsync(preview.Url + "document.pdf", TestContext.Current.CancellationToken);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        var missing = await Http.GetAsync(preview.Url + "page/7.svg", TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Refresh_draws_the_document_again_and_keeps_the_last_pages_on_an_error()
    {
        var title = "one";
        var fail = false;
        using var preview = PdfPreview.Show(() => Sample(title, fail), new PdfPreviewOptions { Port = 0, OpenBrowser = false, CaptureSource = false });
        var first = await Http.GetStringAsync(preview.Url + "page/0.svg", TestContext.Current.CancellationToken);

        title = "two";
        await Http.GetStringAsync(preview.Url + "refresh", TestContext.Current.CancellationToken);
        Assert.Equal("2", await Http.GetStringAsync(preview.Url + "version", TestContext.Current.CancellationToken));
        Assert.NotEqual(first, await Http.GetStringAsync(preview.Url + "page/0.svg", TestContext.Current.CancellationToken));
        var state = await State(preview);
        Assert.All(state.GetProperty("boxes").EnumerateArray(), b => Assert.Equal(JsonValueKind.Null, b.GetProperty("s").ValueKind));

        fail = true;
        preview.Refresh();
        Assert.NotNull(preview.LastError);
        Assert.Contains("fixed height", preview.LastError, StringComparison.Ordinal);
        Assert.Equal(1, preview.PageCount);
        state = await State(preview);
        Assert.Equal(3, state.GetProperty("version").GetInt32());
        Assert.Contains("fixed height", state.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_changed_watched_file_refreshes_the_preview()
    {
        var file = Path.Combine(Path.GetTempPath(), $"blitzpdf-preview-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, "before");
        try
        {
            var options = new PdfPreviewOptions { Port = 0, OpenBrowser = false, CaptureSource = false };
            options.WatchPaths.Add(file);
            var drawn = 0;
            using var preview = PdfPreview.Show(() => { Interlocked.Increment(ref drawn); return Sample(File.ReadAllText(file)); }, options);
            Assert.Equal(1, Volatile.Read(ref drawn));
            File.WriteAllText(file, "after");
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref drawn) >= 2, TimeSpan.FromSeconds(10)), "the change was not noticed");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Documents_outside_a_preview_are_not_inspected()
    {
        var plain = Sample("x").ToArray();
        using (var preview = PdfPreview.Show(() => Sample("x"), new PdfPreviewOptions { Port = 0, OpenBrowser = false }))
            Assert.Equal(1, preview.PageCount);
        Assert.Equal(plain, Sample("x").ToArray());
    }
}
