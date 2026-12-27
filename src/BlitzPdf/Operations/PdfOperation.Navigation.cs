using BlitzPdf.Operations;

namespace BlitzPdf;

/// <summary>A bookmark (outline entry) of a loaded PDF; see <see cref="PdfOperation.Bookmarks"/>.</summary>
/// <param name="Title">The text of the entry.</param>
/// <param name="Level">0 = top level, 1 = under the last entry of level 0, and so on.</param>
/// <param name="Page">The page it leads to, starting at 1; null when it leads to no page of the document (a heading, a web address).</param>
public sealed record PdfBookmark(string Title, int Level, int? Page);

public sealed partial class PdfOperation
{
    // ---------------------------------------------------------------- bookmarks

    /// <summary>
    /// The bookmarks of the document at this point, in reading order. Pages are counted as they are now, after
    /// <see cref="TakePages"/> and <see cref="MergeFile(string, string?, string?)"/>.
    /// </summary>
    public IReadOnlyList<PdfBookmark> Bookmarks => Guarded(() =>
    {
        var result = new List<PdfBookmark>();
        if (_primary.Catalog.GetDict("Outlines") is not { } root)
            return result;
        var destinations = new DestinationTable(_primary.Catalog);
        var numbers = new Dictionary<PdfObj, int>();
        for (var i = 0; i < _pages.Count; i++)
            numbers.TryAdd(_pages[i], i + 1);
        Read(root.GetRaw("First") as PdfIndirect, 0, []);
        return result;

        void Read(PdfIndirect? item, int level, HashSet<PdfIndirect> seen)
        {
            for (; item is not null && seen.Add(item) && item.Resolve() is PdfDict dict; item = dict.GetRaw("Next") as PdfIndirect)
            {
                var target = dict.GetRaw("Dest") ?? (dict.GetDict("A") is { } action && action.GetName("S") == "GoTo" ? action.GetRaw("D") : null);
                int? page = destinations.Explicit(target) is { Count: > 0 } place && numbers.TryGetValue(place.Items[0], out var number) ? number : null;
                result.Add(new PdfBookmark(PdfText.Decode(dict.GetBytes("Title")), level, page));
                if (level < 64)
                    Read(dict.GetRaw("First") as PdfIndirect, level + 1, seen);
            }
        }
    });

    /// <summary>
    /// Adds a bookmark at the end of the outline. A <paramref name="level"/> above 0 puts it under the last entry of the
    /// level before; levels that are skipped do not count.
    /// <code>
    /// PdfOperation.LoadFile("report.pdf")
    ///     .AddBookmark("Results", page: 4)
    ///     .AddBookmark("Table 1", page: 5, level: 1)
    ///     .Save("report.pdf");
    /// </code>
    /// </summary>
    /// <param name="title">The text of the entry.</param>
    /// <param name="page">The page it leads to: a page of the document at this point, starting at 1.</param>
    /// <param name="level">0 = top level.</param>
    /// <param name="top">Distance from the top of the page in points, to lead to a place further down.</param>
    /// <exception cref="PdfOperationException">The document has no such page.</exception>
    public PdfOperation AddBookmark(string title, int page, int level = 0, double top = 0)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        return Guarded(() =>
        {
            var destination = Place(page, top);
            var catalog = _primary.Catalog;
            var parentRef = catalog.GetRaw("Outlines") as PdfIndirect;
            if (parentRef?.Resolve() is not PdfDict parent)
            {
                parent = catalog.GetDict("Outlines") ?? new PdfDict();
                parent.Set("Type", PdfName.Of("Outlines"));
                parentRef = new PdfIndirect(parent);
                catalog.Set("Outlines", parentRef);
                if (!catalog.Contains("PageMode"))
                    catalog.Set("PageMode", PdfName.Of("UseOutlines"));
            }

            var above = new List<PdfDict> { parent };
            for (; level > 0 && above.Count < 64 && parent.GetRaw("Last") is PdfIndirect lastRef && lastRef.Resolve() is PdfDict last; level--)
            {
                (parentRef, parent) = (lastRef, last);
                above.Add(parent);
            }

            var item = new PdfDict(5);
            item.Set("Title", PdfText.Encode(title));
            item.Set("Parent", parentRef);
            item.Set("Dest", destination);
            var itemRef = new PdfIndirect(item);
            if (parent.GetRaw("Last") is PdfIndirect previousRef && previousRef.Resolve() is PdfDict previous)
            {
                item.Set("Prev", previousRef);
                previous.Set("Next", itemRef);
            }
            else
            {
                parent.Set("First", itemRef);
            }
            parent.Set("Last", itemRef);

            // Count: the entries that are visible under each one above, negative while it is closed.
            for (var i = above.Count - 1; i >= 0; i--)
            {
                var count = above[i].GetInt("Count");
                above[i].Set("Count", PdfInt.Of(count < 0 ? count - 1 : count + 1));
                if (count < 0)
                    break;
            }
            return Changed();
        });
    }

    /// <summary>Removes every bookmark, for example to write new ones with <see cref="AddBookmark"/>.</summary>
    public PdfOperation RemoveBookmarks()
    {
        _primary.Catalog.Remove("Outlines");
        if (_primary.Catalog.GetName("PageMode") == "UseOutlines")
            _primary.Catalog.Remove("PageMode");
        return Changed();
    }

    // ---------------------------------------------------------------- links between files

    private readonly Dictionary<string, PdfArr> _sections = new(StringComparer.Ordinal);
    private readonly List<(PdfDict Annotation, string Name)> _openLinks = [];

    /// <summary>
    /// Gives a section name a place in the document. Links to a name that the files do not have themselves lead there: a
    /// new table of contents can link to the pages of a file that is merged behind it.
    /// <code>
    /// // cover.Item().SectionLink("terms").Text("Terms of delivery");
    /// PdfOperation.Load(cover)
    ///     .MergeFile("terms.pdf")
    ///     .AddSection("terms", page: 2)
    ///     .Save("offer.pdf");
    /// </code>
    /// The name is also a named destination of the file: <c>offer.pdf#nameddest=terms</c> opens it there in a browser.
    /// </summary>
    /// <param name="name">The name used in <see cref="Box.SectionLink"/>.</param>
    /// <param name="page">A page of the document at this point, starting at 1.</param>
    /// <param name="top">Distance from the top of the page in points.</param>
    /// <exception cref="PdfOperationException">The document has no such page.</exception>
    public PdfOperation AddSection(string name, int page, double top = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return Guarded(() =>
        {
            var destination = Place(page, top);
            _sections[name] = destination;
            foreach (var (annotation, wanted) in _openLinks)
                if (wanted == name)
                    annotation.Set("Dest", destination);

            var catalog = _primary.Catalog;
            var names = catalog.GetDict("Names")?.ShallowCopy() ?? new PdfDict(1);
            var entries = NameTree.Read(names.GetDict("Dests"));
            var key = PdfText.Encode(name).Value;
            entries.RemoveAll(e => e.Key.AsSpan().SequenceEqual(key));
            entries.Add(new(key, destination));
            names.Set("Dests", new PdfIndirect(NameTree.Build(entries)));
            catalog.Set("Names", names);
            return Changed();
        });
    }

    /// <summary>A link of an appended file to a name the file does not have: it leads nowhere until <see cref="AddSection"/> knows the name.</summary>
    private void KeepOpen(PdfDict annotation, PdfObj? destination)
    {
        annotation.Remove("Dest");
        if (destination is not PdfStr text)
            return;
        var name = PdfText.Decode(text.Value);
        _openLinks.Add((annotation, name));
        if (_sections.TryGetValue(name, out var place))
            annotation.Set("Dest", place);
    }

    /// <summary>The destination for a page (starting at 1) and a distance from its top.</summary>
    private PdfArr Place(int page, double top)
    {
        if (page < 1 || page > _pages.Count)
            throw new PdfOperationException($"Page {page} does not exist: the document has {_pages.Count} page(s).");
        if (!double.IsFinite(top))
            throw new ArgumentOutOfRangeException(nameof(top), top, "The distance must be a number.");
        var target = _pages[page - 1];
        var (x, y, width, height, rotate) = PageStamper.Geometry(target.Resolve() as PdfDict ?? new PdfDict());
        // "Down" on a turned page is sideways in its own coordinates.
        PdfObj left = PdfNull.Instance, up = PdfNull.Instance;
        switch (rotate)
        {
            case 90: left = new PdfReal(x + top); break;
            case 180: up = new PdfReal(y + top); break;
            case 270: left = new PdfReal(x + width - top); break;
            default: up = new PdfReal(y + height - top); break;
        }
        return new PdfArr([target, PdfName.Of("XYZ"), left, up, PdfNull.Instance]);
    }

    // ---------------------------------------------------------------- metadata

    /// <summary>
    /// The XMP metadata of the document as XML text; null when it has none. It can be read with
    /// <see cref="System.Xml.Linq.XDocument"/>, for example to find the profile of an e-invoice.
    /// </summary>
    public string? XmpMetadata => Guarded(() => Operations.XmpMetadata.Read(_primary.Catalog));
}
