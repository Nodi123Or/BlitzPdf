using System.Xml.Linq;
using BlitzPdf.Operations;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Operations;

/// <summary>Bookmarks, sections and metadata of existing files.</summary>
public class PdfNavigationTests
{
    private static PdfDocument Pages(int count, Action<int, Box>? content = null) => new PdfDocument().AddPage(PageSize.A5, 30, page => page.Content.Column(col =>
    {
        for (var i = 1; i <= count; i++)
        {
            if (i > 1)
                col.Item().PageBreak();
            var box = col.Item();
            if (content is null)
                box.Text($"page {i}");
            else
                content(i, box);
        }
    }));

    /// <summary>Per link annotation of a page: the page it leads to (0 = nowhere).</summary>
    private static int[] Links(byte[] pdf, int page)
    {
        var reader = new PdfReader(pdf, null);
        var pages = reader.Pages.ToList();
        var table = new DestinationTable(reader.Catalog);
        return pages[page - 1].Resolve() is PdfDict dict && dict.GetArr("Annots") is { } annots
            ? [.. annots.Items.Select(a => table.Explicit(((PdfDict)a.Resolve()).GetRaw("Dest")) is { } place ? pages.IndexOf((PdfIndirect)place.Items[0]) + 1 : 0)]
            : [];
    }

    [Fact]
    public void Bookmarks_are_added_at_every_level_and_read_back()
    {
        var pdf = PdfOperation.Load(Pages(5))
            .AddBookmark("One", 1)
            .AddBookmark("One.One", 2, level: 1)
            .AddBookmark("One.One.One", 2, level: 2, top: 100)
            .AddBookmark("One.Two", 3, level: 1)
            .AddBookmark("Zwei – 二", 4)
            .AddBookmark("skipped levels", 5, level: 7)
            .ToArray();
        string[] expected = ["1 One → 1", "2 One.One → 2", "3 One.One.One → 2", "2 One.Two → 3", "1 Zwei – 二 → 4", "2 skipped levels → 5"];
        Assert.Equal(expected, MergedBookmarkTests.Outline(pdf)); // checks the links and counts of the tree too
        Assert.Equal(expected, PdfOperation.Load(pdf).Bookmarks.Select(b => $"{b.Level + 1} {b.Title} → {b.Page}"));
        Assert.Equal("UseOutlines", new PdfReader(pdf, null).Catalog.GetName("PageMode"));
        Assert.Equal(5, PdfRasterizer.PageCount(pdf));
    }

    [Fact]
    public void Bookmarks_join_the_ones_that_are_there_and_follow_the_pages()
    {
        var source = Pages(3, (i, box) => box.Bookmark($"Old {i}", i == 1 ? 0 : 1).Text($"{i}")).ToArray();
        var operation = PdfOperation.Load(source).AddBookmark("New", 3).AddBookmark("Under new", 2, level: 1);
        Assert.Equal(["1 Old 1 → 1", "2 Old 2 → 2", "2 Old 3 → 3", "1 New → 3", "2 Under new → 2"], MergedBookmarkTests.Outline(operation.ToArray()));

        operation.TakePages("3,1");
        Assert.Equal([2, null, 1, 1, null], operation.Bookmarks.Select(b => b.Page));
        Assert.Equal(["1 Old 1 → 2", "2 Old 3 → 1", "1 New → 1"], MergedBookmarkTests.Outline(operation.ToArray()));

        Assert.Empty(MergedBookmarkTests.Outline(PdfOperation.Load(source).RemoveBookmarks().ToArray()));
        Assert.Equal(["1 Only → 2"], MergedBookmarkTests.Outline(PdfOperation.Load(source).RemoveBookmarks().AddBookmark("Only", 2).ToArray()));
        Assert.Empty(PdfOperation.Load(Pages(1)).Bookmarks);
    }

    [Fact]
    public void Wrong_pages_are_errors()
    {
        var operation = PdfOperation.Load(Pages(2));
        Assert.Contains("Page 3 does not exist: the document has 2", Assert.Throws<PdfOperationException>(() => operation.AddBookmark("x", 3)).Message);
        Assert.Throws<PdfOperationException>(() => operation.AddSection("x", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => operation.AddBookmark("x", 1, level: -1));
        Assert.Throws<ArgumentNullException>(() => operation.AddBookmark(null!, 1));
        Assert.Throws<ArgumentException>(() => operation.AddSection("", 1));
    }

    [Theory]
    [InlineData(0, "null 575.28")]
    [InlineData(90, "20 null")]
    [InlineData(180, "null 20")]
    [InlineData(270, "399.53 null")]
    public void The_distance_from_the_top_follows_the_rotation(int rotate, string expected)
    {
        var turned = PdfOperation.Load(Turned(rotate)).AddBookmark("x", 1, top: 20).ToArray();
        var again = new PdfReader(turned, null);
        var item = (PdfDict)((PdfDict)again.Catalog.Get("Outlines")!).Get("First")!;
        var place = item.GetArr("Dest")!;
        string Text(int i) => place[i] is PdfNull ? "null" : Math.Round(place.Number(i), 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, $"{Text(2)} {Text(3)}");

        // The page dictionary is plain text in a file without object streams.
        static byte[] Turned(int degrees)
        {
            var pdf = System.Text.Encoding.Latin1.GetString(PdfOperation.Load(Pages(1)).UseObjectStreams(false).ToArray());
            return System.Text.Encoding.Latin1.GetBytes(pdf.Replace("/Type/Page/", $"/Type/Page/Rotate {degrees}/", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_new_document_links_to_pages_of_a_merged_file()
    {
        var cover = Pages(1, (_, box) => box.Column(col =>
        {
            col.Item().Section("here").SectionLink("terms").Text("Terms");
            col.Item().SectionLink("prices – 价格").Text("Prices");
            col.Item().SectionLink("here").Text("Here");
            col.Item().Text(t => t.SectionLink("nowhere", "nowhere"));
        })).ToArray();
        var pdf = PdfOperation.Load(cover).MergeFile(Pages(4).ToArray())
            .AddSection("terms", page: 3)
            .AddSection("prices – 价格", page: 5, top: 50)
            .ToArray();
        Assert.Equal([3, 5, 1, 0], Links(pdf, 1));

        // A page that goes away takes the link with it, and the others follow their pages.
        Assert.Equal([2, 1, 0], Links(PdfOperation.Load(pdf).TakePages("1,3").ToArray(), 1));
    }

    [Fact]
    public void Links_of_an_appended_file_find_the_section_before_and_after_it()
    {
        var linking = Pages(1, (_, box) => box.Column(col =>
        {
            col.Item().SectionLink("first").Text("a");
            col.Item().SectionLink("second").Text("b");
            col.Item().SectionLink("third").Text("c");
        })).ToArray();
        var pdf = PdfOperation.Load(Pages(2)).AddSection("first", 2).MergeFile(linking).AddSection("second", 1).ToArray();
        Assert.Equal([2, 1, 0], Links(pdf, 3));
        // A later definition of the same name wins.
        Assert.Equal([1, 1, 0], Links(PdfOperation.Load(Pages(2)).AddSection("first", 2).MergeFile(linking).AddSection("second", 1).AddSection("first", 1).ToArray(), 3));
    }

    [Fact]
    public void Metadata_is_read_as_xml()
    {
        Assert.Null(PdfOperation.Load(Pages(1)).XmpMetadata);
        var extended = PdfOperation.Load(Pages(1)).ExtendMetadata("""<rdf:Description rdf:about="" xmlns:fx="urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#"><fx:ConformanceLevel>EN 16931 – ü</fx:ConformanceLevel></rdf:Description>""");
        var xml = XDocument.Parse(PdfOperation.Load(extended.ToArray()).XmpMetadata!.Trim('\uFEFF'));
        Assert.Equal("EN 16931 – ü", xml.Descendants(XName.Get("ConformanceLevel", "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#")).Single().Value);
        // Readable also from an encrypted file, and before it is written.
        Assert.Contains("ConformanceLevel", extended.XmpMetadata);
        var secret = extended.Encrypt(new EncryptionOptions { UserPassword = "x" }).ToArray();
        Assert.Contains("EN 16931", PdfOperation.Load(secret, "x").XmpMetadata);
    }
}
