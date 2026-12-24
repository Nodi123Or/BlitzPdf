using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Operations;

/// <summary>Loading, writing, selecting and merging pages.</summary>
public sealed class PdfOperationPagesTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Round_trip_keeps_pages_and_text(bool sourceObjectStreams, bool targetObjectStreams)
    {
        var source = Ops.Pdf(5, objectStreams: sourceObjectStreams, bookmarks: true);
        var operation = PdfOperation.Load(source).UseObjectStreams(targetObjectStreams);
        Assert.Equal(5, operation.PageCount);
        Assert.False(operation.IsEncrypted);
        var result = operation.ToArray();

        Assert.Equal(Ops.Texts(source), Ops.Texts(result));
        Assert.Equal(targetObjectStreams, Ops.Latin1(result).Contains("/Type/XRef"));
        Assert.Equal(targetObjectStreams, Ops.Latin1(result).Contains("/Type/ObjStm"));
        if (!targetObjectStreams)
            Assert.NotEmpty(PdfStructure.Parse(result).Offsets); // an independent check of the xref table
        Assert.Equal(5, PdfOperation.Load(result).PageCount);
        // The pictures of the pages are the same.
        Assert.Equal(0, PdfRasterizer.Render(source, 2).DiffRatio(PdfRasterizer.Render(result, 2)), 3);
        // Outlines survive.
        Assert.Contains("/Outlines", Ops.Latin1(PdfOperation.Load(result).UseObjectStreams(false).ToArray()));
    }

    [Fact]
    public void Round_trip_does_not_grow_the_file()
    {
        var source = Ops.Pdf(30);
        var result = PdfOperation.Load(source).ToArray();
        Assert.InRange(result.Length, 1, (int)(source.Length * 1.05));
        // Writing twice works, and the operation can be continued afterwards.
        var operation = PdfOperation.Load(source);
        var first = operation.ToArray();
        var second = operation.ToArray();
        Assert.Equal(first.Length, second.Length);
        Assert.Equal(Ops.Labels("Page", 30, 1), Ops.Texts(operation.TakePages("z,1").ToArray()));
    }

    [Fact]
    public void Loads_from_document_stream_and_file()
    {
        var document = Ops.Document(2);
        Assert.Equal(Ops.Labels("Page", 1, 2), Ops.Texts(PdfOperation.Load(document).ToArray()));

        var bytes = document.ToArray();
        using var stream = new MemoryStream(bytes);
        Assert.Equal(2, PdfOperation.Load(stream).PageCount);

        var path = Path.Combine(Path.GetTempPath(), $"blitzpdf-op-{Guid.NewGuid():N}.pdf");
        var saved = path + ".out.pdf";
        try
        {
            File.WriteAllBytes(path, bytes);
            PdfOperation.LoadFile(path).TakePages("2").MergeFile(path, "1").Save(saved);
            Assert.Equal(Ops.Labels("Page", 2, 1), Ops.Texts(File.ReadAllBytes(saved)));

            // Saving over the loaded file works; a failed save leaves the existing file alone.
            PdfOperation.LoadFile(path).TakePages("2").Save(path);
            Assert.Equal(Ops.Labels("Page", 2), Ops.Texts(File.ReadAllBytes(path)));
            var empty = PdfOperation.LoadFile(path).TakePages("1:even");
            Assert.Throws<PdfOperationException>(() => empty.Save(path));
            Assert.Equal(Ops.Labels("Page", 2), Ops.Texts(File.ReadAllBytes(path)));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".*.tmp"));
        }
        finally
        {
            File.Delete(path);
            File.Delete(saved);
        }
    }

    [Theory]
    [InlineData("1-3,5", new[] { 1, 2, 3, 5 })]
    [InlineData("z-1", new[] { 6, 5, 4, 3, 2, 1 })]
    [InlineData("1-z:even", new[] { 2, 4, 6 })]
    [InlineData("1-z:odd", new[] { 1, 3, 5 })]
    [InlineData("3", new[] { 3 })]
    [InlineData("r1,r2-r3", new[] { 6, 5, 4 })]
    [InlineData(" 2 - 3 , z ", new[] { 2, 3, 6 })]
    [InlineData("1,1,2,1", new[] { 1, 1, 2, 1 })]
    [InlineData("5-2:even", new[] { 4, 2 })]
    public void TakePages_selects_reorders_and_repeats(string selector, int[] expected)
    {
        var result = PdfOperation.Load(Ops.Pdf(6)).TakePages(selector).ToArray();
        Assert.Equal(Ops.Labels("Page", expected), Ops.Texts(result));
        Assert.Equal(expected.Length, PdfOperation.Load(result).PageCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("7")]
    [InlineData("1-9")]
    [InlineData("1,,2")]
    [InlineData("a")]
    [InlineData("1-")]
    [InlineData("2 3")]
    [InlineData("r0")]
    [InlineData("1:odd,2")]
    public void TakePages_rejects_invalid_selections(string selector)
    {
        var operation = PdfOperation.Load(Ops.Pdf(6));
        var error = Assert.Throws<PdfOperationException>(() => operation.TakePages(selector));
        Assert.Contains("page", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(6, operation.PageCount); // unchanged
    }

    [Fact]
    public void TakePages_applies_to_the_current_pages()
    {
        var result = PdfOperation.Load(Ops.Pdf(6)).TakePages("2-5").TakePages("z,1").ToArray();
        Assert.Equal(Ops.Labels("Page", 5, 2), Ops.Texts(result));
    }

    [Fact]
    public void Removed_pages_are_not_written()
    {
        var source = Ops.Pdf(40, objectStreams: false);
        var one = PdfOperation.Load(source).TakePages("7").UseObjectStreams(false).ToArray();
        Assert.True(one.Length < source.Length / 2, $"{one.Length} vs {source.Length}");
        var text = Ops.Latin1(one);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"/Type\s*/Page(?![s\w])"));
        var structure = PdfStructure.Parse(one);
        Assert.DoesNotContain("null", structure.Trailer);
    }

    [Fact]
    public void Bookmarks_of_removed_pages_are_dropped()
    {
        var source = Ops.Pdf(4, bookmarks: true);
        var result = PdfOperation.Load(source).TakePages("2,4").UseObjectStreams(false).ToArray();
        var text = Ops.Latin1(result);
        Assert.Contains("(Chapter 2)", text);
        Assert.Contains("(Chapter 4)", text);
        Assert.DoesNotContain("(Chapter 1)", text);
        Assert.DoesNotContain("(Chapter 3)", text);
        Assert.DoesNotContain("[null", text); // no destination without its page
        Assert.Equal(Ops.Labels("Page", 2, 4), Ops.Texts(result));

        // All bookmarks gone: no outline at all.
        var merged = PdfOperation.Load(source).MergeFile(Ops.Pdf(1, "Other")).TakePages("z").UseObjectStreams(false).ToArray();
        Assert.DoesNotContain("/Outlines", Ops.Latin1(merged));
        Assert.Equal(Ops.Labels("Other", 1), Ops.Texts(merged));
    }

    [Fact]
    public void Merge_appends_pages_of_other_documents()
    {
        var a = Ops.Pdf(2, "Alpha");
        var b = Ops.Pdf(3, "Beta", objectStreams: false);
        var result = PdfOperation.Load(a)
            .MergeFile(b)
            .MergeFile(b, "z-2")
            .Merge(Ops.Document(1, "Gamma"))
            .ToArray();
        Assert.Equal(
            ["Alpha 1", "Alpha 2", "Beta 1", "Beta 2", "Beta 3", "Beta 3", "Beta 2", "Gamma 1"],
            Ops.Texts(result));
        Assert.Equal(8, PdfOperation.Load(result).PageCount);
        Assert.Equal(0, PdfRasterizer.Render(b, 1).DiffRatio(PdfRasterizer.Render(result, 3)), 3);
    }

    [Fact]
    public void Merge_keeps_page_sizes_and_links()
    {
        var a = Ops.Pdf(1, "Small", size: PageSize.A5);
        var linked = new PdfDocument();
        linked.AddPage(PageSize.A4.Landscape(), 30, page => page.Content.Link("https://example.org/").Text("Linked"));
        var result = PdfOperation.Load(a).MergeFile(linked.ToArray()).UseObjectStreams(false).ToArray();

        var first = PdfRasterizer.Render(result, 0, 1);
        var second = PdfRasterizer.Render(result, 1, 1);
        Assert.InRange(first.Width, 419, 421);
        Assert.InRange(second.Width, 841, 843);
        Assert.Contains("example.org", Ops.Latin1(result));
    }

    [Fact]
    public void Merging_the_same_page_many_times_shares_its_content()
    {
        var a = Ops.Pdf(1, "Alpha");
        var once = PdfOperation.Load(a).ToArray();
        var many = PdfOperation.Load(a).TakePages("1,1,1,1,1,1,1,1,1,1").ToArray();
        Assert.Equal(10, Ops.Texts(many).Length);
        Assert.True(many.Length < once.Length + 2000, $"{many.Length} vs {once.Length}");
    }

    [Fact]
    public void Empty_result_is_rejected()
    {
        var operation = PdfOperation.Load(Ops.Pdf(2)).TakePages("1-2:even").TakePages("1:even");
        Assert.Equal(0, operation.PageCount);
        Assert.Throws<PdfOperationException>(() => operation.ToArray());
    }

    [Fact]
    public void Not_a_pdf_is_rejected()
    {
        Assert.Throws<PdfOperationException>(() => PdfOperation.Load("hello world"u8.ToArray()));
        Assert.Throws<PdfOperationException>(() => PdfOperation.Load("%PDF-1.7\nnothing here"u8.ToArray()));
        Assert.Throws<PdfOperationException>(() => PdfOperation.Load([]));
    }
}
