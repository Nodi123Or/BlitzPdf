using BlitzPdf.Operations;

namespace BlitzPdf.Tests.Operations;

/// <summary>Bookmarks of appended files are added to those of the first file.</summary>
public class MergedBookmarkTests
{
    /// <summary>The outline as lines "level title → page", with every link between the items checked.</summary>
    internal static string[] Outline(byte[] pdf)
    {
        var reader = new PdfReader(pdf, null);
        var pages = reader.Pages.ToList();
        var destinations = new DestinationTable(reader.Catalog);
        var lines = new List<string>();
        if (reader.Catalog.GetDict("Outlines") is { } root)
            Assert.Equal(root.GetInt("Count"), Read((PdfIndirect)reader.Catalog.GetRaw("Outlines")!, root, 1));
        return [.. lines];

        long Read(PdfIndirect parentRef, PdfDict parent, int level)
        {
            long visible = 0;
            PdfIndirect? previous = null;
            var item = parent.GetRaw("First") as PdfIndirect;
            while (item is not null)
            {
                var dict = (PdfDict)item.Resolve();
                Assert.Same(parentRef, dict.GetRaw("Parent"));
                Assert.Same(previous, dict.GetRaw("Prev"));
                var page = destinations.Explicit(dict.GetRaw("Dest") ?? dict.GetDict("A")?.GetRaw("D")) is { } place ? pages.IndexOf((PdfIndirect)place.Items[0]) + 1 : 0;
                lines.Add($"{level} {PdfText.Decode((dict.Get("Title") as PdfStr)?.Value)} → {page}");
                visible++;
                if (dict.Contains("First"))
                {
                    var below = Read(item, dict, level + 1);
                    Assert.Equal(dict.GetInt("Count"), dict.GetInt("Count") < 0 ? -below : below);
                    visible += Math.Max(0, dict.GetInt("Count"));
                }
                previous = item;
                item = dict.GetRaw("Next") as PdfIndirect;
            }
            Assert.Same(previous, parent.GetRaw("Last"));
            return visible;
        }
    }

    private static byte[] Book(string name, int chapters)
    {
        var document = new PdfDocument();
        for (var i = 1; i <= chapters; i++)
        {
            var n = i;
            document.AddPage(new PageSize(200, 200), 10, page => page.Content.Column(c =>
            {
                c.Item().Bookmark($"{name}{n}").Text($"{name} {n}");
                c.Item().Bookmark($"{name}{n}.1", 2).Text("part");
            }));
        }
        return document.ToArray();
    }

    [Fact]
    public void Bookmarks_of_all_files_are_in_the_result()
    {
        var pdf = PdfOperation.Load(Book("a", 2)).MergeFile(Book("š", 2)).MergeFile(Book("c", 1)).ToArray();
        Assert.Equal(["1 a1 → 1", "2 a1.1 → 1", "1 a2 → 2", "2 a2.1 → 2", "1 š1 → 3", "2 š1.1 → 3", "1 š2 → 4", "2 š2.1 → 4", "1 c1 → 5", "2 c1.1 → 5"], Outline(pdf));
    }

    [Fact]
    public void First_file_without_bookmarks()
    {
        var pdf = PdfOperation.Load(Ops.Pdf(2)).MergeFile(Book("b", 1)).ToArray();
        Assert.Equal(["1 b1 → 3", "2 b1.1 → 3"], Outline(pdf));
        Assert.Empty(Outline(PdfOperation.Load(Ops.Pdf(1)).MergeFile(Ops.Pdf(1)).ToArray()));
    }

    [Fact]
    public void Only_bookmarks_of_appended_pages()
    {
        var pdf = PdfOperation.Load(Book("a", 1)).MergeFile(Book("b", 3), "3,1").ToArray();
        Assert.Equal(["1 a1 → 1", "2 a1.1 → 1", "1 b1 → 3", "2 b1.1 → 3", "1 b3 → 2", "2 b3.1 → 2"], Outline(pdf));
    }

    [Fact]
    public void Pages_removed_later_take_their_bookmarks_with_them()
    {
        var pdf = PdfOperation.Load(Book("a", 1)).MergeFile(Book("b", 2)).TakePages("1,3").ToArray();
        Assert.Equal(["1 a1 → 1", "2 a1.1 → 1", "1 b2 → 2", "2 b2.1 → 2"], Outline(pdf));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Encrypted_and_linearized_files(bool linearize)
    {
        var secret = PdfOperation.Load(Book("tajna-ž", 1)).Encrypt(new EncryptionOptions { UserPassword = "x" }).ToArray();
        var pdf = PdfOperation.Load(Book("a", 1)).MergeFile(secret, password: "x").Linearize(linearize).ToArray();
        Assert.Equal(["1 a1 → 1", "2 a1.1 → 1", "1 tajna-ž1 → 2", "2 tajna-ž1.1 → 2"], Outline(pdf));
    }

    [Fact]
    public void The_same_file_twice()
    {
        var book = Book("a", 1);
        Assert.Equal(["1 a1 → 1", "2 a1.1 → 1", "1 a1 → 2", "2 a1.1 → 2"], Outline(PdfOperation.Load(book).MergeFile(book).ToArray()));
    }
}
