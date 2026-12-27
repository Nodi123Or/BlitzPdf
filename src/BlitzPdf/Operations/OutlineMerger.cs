namespace BlitzPdf.Operations;

/// <summary>Copies the bookmarks (outline) of an appended document to the end of the outline of the first one.</summary>
internal static class OutlineMerger
{
    private const int MaxDepth = 64;

    /// <param name="indexes">The appended pages as indexes into <paramref name="sourcePages"/>.</param>
    /// <param name="added">The page objects they became, in the same order.</param>
    public static void Append(PdfDict catalog, PdfDict source, IReadOnlyList<PdfIndirect> sourcePages, List<int> indexes, List<PdfIndirect> added)
    {
        if (source.GetDict("Outlines") is not { } sourceRoot || sourceRoot.GetRaw("First") is not PdfIndirect first)
            return;

        // Where every page of the source ended up: its first occurrence.
        var target = new Dictionary<PdfObj, PdfIndirect>();
        for (var i = 0; i < indexes.Count; i++)
            target.TryAdd(sourcePages[indexes[i]], added[i]);

        var copies = Copy(first, new DestinationTable(source), target, [], 0);
        if (copies.Count == 0)
            return;

        var rootRef = catalog.GetRaw("Outlines") as PdfIndirect;
        if (rootRef?.Resolve() is not PdfDict root)
        {
            root = catalog.GetDict("Outlines") ?? new PdfDict();
            root.Set("Type", new PdfName("Outlines"));
            rootRef = new PdfIndirect(root);
            catalog.Set("Outlines", rootRef);
        }

        var visible = Math.Max(0, root.GetInt("Count"));
        PdfIndirect? previous = root.GetRaw("Last") as PdfIndirect;
        if (previous?.Resolve() is not PdfDict last)
        {
            previous = null;
            root.Set("First", copies[0]);
        }
        else
        {
            last.Set("Next", copies[0]);
        }
        Link(rootRef, previous, copies);
        root.Set("Last", copies[^1]);
        foreach (var copy in copies)
            visible += 1 + Math.Max(0, ((PdfDict)copy.Resolve()).GetInt("Count"));
        root.Set("Count", PdfInt.Of(visible));
    }

    /// <summary>One level of the outline: items whose page was appended, and headings that still have such items under them.</summary>
    private static List<PdfIndirect> Copy(PdfIndirect? item, DestinationTable destinations, Dictionary<PdfObj, PdfIndirect> target, HashSet<PdfIndirect> seen, int depth)
    {
        var result = new List<PdfIndirect>();
        while (item is not null && seen.Add(item) && item.Resolve() is PdfDict dict)
        {
            var children = depth < MaxDepth ? Copy(dict.GetRaw("First") as PdfIndirect, destinations, target, seen, depth + 1) : [];
            var copy = new PdfDict();
            foreach (var key in (ReadOnlySpan<string>)["Title", "C", "F"])
                if (dict.GetRaw(key) is { } value)
                    copy.Set(key, value);

            var action = dict.GetDict("A");
            var leads = false;
            if (dict.GetRaw("Dest") is { } destination || action?.GetName("S") == "GoTo" && (destination = action.GetRaw("D")!) is not null)
            {
                if (destinations.Explicit(destination) is { Count: > 0 } place && target.TryGetValue(place.Items[0], out var page))
                {
                    copy.Set("Dest", new PdfArr([page, .. place.Items.Skip(1)]));
                    leads = true;
                }
            }
            else if (action is not null)
            {
                copy.Set("A", action); // a web address, for example
                leads = true;
            }

            if (leads || children.Count > 0)
            {
                var copyRef = new PdfIndirect(copy);
                if (children.Count > 0)
                {
                    Link(copyRef, null, children);
                    copy.Set("First", children[0]);
                    copy.Set("Last", children[^1]);
                    long visible = 0;
                    foreach (var child in children)
                        visible += 1 + Math.Max(0, ((PdfDict)child.Resolve()).GetInt("Count"));
                    copy.Set("Count", PdfInt.Of(dict.GetInt("Count") < 0 ? -visible : visible));
                }
                result.Add(copyRef);
            }
            item = dict.GetRaw("Next") as PdfIndirect;
        }
        return result;
    }

    private static void Link(PdfIndirect parent, PdfIndirect? previous, List<PdfIndirect> items)
    {
        foreach (var item in items)
        {
            var dict = (PdfDict)item.Resolve();
            dict.Set("Parent", parent);
            if (previous is not null)
            {
                dict.Set("Prev", previous);
                if (!ReferenceEquals(previous, item))
                    ((PdfDict)previous.Resolve()).Set("Next", item);
            }
            previous = item;
        }
    }
}
