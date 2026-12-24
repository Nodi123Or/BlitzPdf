namespace BlitzPdf.Operations;

/// <summary>
/// After pages were removed: drops what leads to them, so the output has no references into removed pages.
/// Outline items, named destinations and link annotations whose target page is gone are removed, as are form fields
/// whose widgets were all on removed pages. (Any other reference to a removed page is written as null.)
/// </summary>
internal static class DocumentPruner
{
    public static void Run(PdfDict catalog, List<PdfIndirect> pages, IEnumerable<PdfReader> sources)
    {
        var destinations = new DestinationTable(catalog);

        PruneNamedDestinations(catalog, destinations);
        PruneOutlines(catalog, destinations);

        if (catalog.Get("OpenAction") is { } open &&
            (open is PdfDict action ? action.GetName("S") == "GoTo" && destinations.IsDead(action.GetRaw("D")) : destinations.IsDead(open)))
            catalog.Remove("OpenAction");

        foreach (var page in pages)
        {
            if (page.Resolve() is not PdfDict dict || dict.GetArr("Annots") is not { } annots)
                continue;
            PdfArr? kept = null;
            for (var i = 0; i < annots.Count; i++)
            {
                var dead = annots[i] is PdfDict annot && annot.GetName("Subtype") == "Link" && destinations.IsDeadLink(annot);
                if (dead && kept is null)
                    kept = new PdfArr(annots.Items.Take(i));
                else if (!dead)
                    kept?.Add(annots.Items[i]);
            }
            if (kept is not null)
            {
                if (kept.Count == 0)
                    dict.Remove("Annots");
                else
                    dict.Set("Annots", kept);
            }
        }

        PruneFields(catalog, pages, sources);
    }

    private static void PruneNamedDestinations(PdfDict catalog, DestinationTable destinations)
    {
        if (catalog.GetDict("Dests") is { } dests)
        {
            PdfDict? kept = null;
            for (var i = 0; i < dests.Count; i++)
            {
                var dead = destinations.IsDead(dests.ValueAt(i));
                if (dead && kept is null)
                {
                    kept = new PdfDict(dests.Count);
                    for (var k = 0; k < i; k++)
                        kept.Append(dests.KeyAt(k), dests.ValueAt(k));
                }
                else if (!dead)
                    kept?.Append(dests.KeyAt(i), dests.ValueAt(i));
            }
            if (kept is not null)
                catalog.Set("Dests", new PdfIndirect(kept));
        }

        if (catalog.GetDict("Names") is { } names && names.GetDict("Dests") is { } tree)
        {
            var entries = NameTree.Read(tree);
            var before = entries.Count;
            entries.RemoveAll(e => destinations.IsDead(e.Value));
            if (entries.Count != before)
            {
                var copy = names.ShallowCopy();
                if (entries.Count == 0)
                    copy.Remove("Dests");
                else
                    copy.Set("Dests", new PdfIndirect(NameTree.Build(entries)));
                catalog.Set("Names", copy);
            }
        }
    }

    // ---------------------------------------------------------------- outlines

    private static void PruneOutlines(PdfDict catalog, DestinationTable destinations)
    {
        if (catalog.GetRaw("Outlines") is not { } rootRaw || rootRaw.Resolve() is not PdfDict root)
            return;
        var rootRef = rootRaw as PdfIndirect ?? new PdfIndirect(root);
        var seen = new HashSet<PdfIndirect> { rootRef };
        var items = PruneLevel(root.GetRaw("First"), destinations, seen, 0);
        if (items.Count == 0)
        {
            catalog.Remove("Outlines");
            if (catalog.GetName("PageMode") == "UseOutlines")
                catalog.Remove("PageMode");
            return;
        }
        Link(root, rootRef, items, isRoot: true);
        catalog.Set("Outlines", rootRef);
    }

    /// <summary>The items of one level that stay, with their own levels already pruned and linked.</summary>
    private static List<PdfIndirect> PruneLevel(PdfObj? first, DestinationTable destinations, HashSet<PdfIndirect> seen, int depth)
    {
        var items = new List<PdfIndirect>();
        var current = first as PdfIndirect;
        while (current is not null && seen.Add(current) && current.Resolve() is PdfDict item)
        {
            var next = item.GetRaw("Next") as PdfIndirect;
            var children = depth < 64 && item.Contains("First") ? PruneLevel(item.GetRaw("First"), destinations, seen, depth + 1) : [];
            var dead = destinations.IsDeadLink(item);
            if (!dead || children.Count > 0)
            {
                if (dead)
                {
                    // A chapter whose own page is gone but which still has sections: keep it as a plain heading.
                    item.Remove("Dest");
                    item.Remove("A");
                }
                Link(item, current, children, isRoot: false);
                items.Add(current);
            }
            current = next;
        }
        return items;
    }

    private static void Link(PdfDict parent, PdfIndirect parentRef, List<PdfIndirect> children, bool isRoot)
    {
        if (children.Count == 0)
        {
            parent.Remove("First");
            parent.Remove("Last");
            parent.Remove("Count");
            return;
        }
        parent.Set("First", children[0]);
        parent.Set("Last", children[^1]);
        long visible = 0;
        for (var i = 0; i < children.Count; i++)
        {
            var child = (PdfDict)children[i].Resolve();
            child.Set("Parent", parentRef);
            if (i > 0)
                child.Set("Prev", children[i - 1]);
            else
                child.Remove("Prev");
            if (i + 1 < children.Count)
                child.Set("Next", children[i + 1]);
            else
                child.Remove("Next");
            visible += 1 + Math.Max(0, child.GetInt("Count"));
        }
        var closed = !isRoot && parent.GetInt("Count") < 0;
        parent.Set("Count", PdfInt.Of(closed ? -visible : visible));
    }

    // ---------------------------------------------------------------- form fields

    private static void PruneFields(PdfDict catalog, List<PdfIndirect> pages, IEnumerable<PdfReader> sources)
    {
        if (catalog.GetDict("AcroForm") is not { } form || form.GetArr("Fields") is not { } fields)
            return;
        var dead = new HashSet<PdfIndirect>();
        foreach (var source in sources)
            foreach (var page in source.Pages)
                if (!page.Kept && page.Resolve() is PdfDict dict && dict.GetArr("Annots") is { } annots)
                    foreach (var annot in annots.Items)
                        if (annot is PdfIndirect slot)
                            dead.Add(slot);
        if (dead.Count == 0)
            return;
        foreach (var page in pages)
            if (page.Resolve() is PdfDict dict && dict.GetArr("Annots") is { } annots)
                foreach (var annot in annots.Items)
                    if (annot is PdfIndirect slot)
                        dead.Remove(slot);
        if (dead.Count == 0)
            return;

        var removed = new HashSet<PdfIndirect>();
        if (PruneFieldList(fields, dead, removed, 0) is { } keptFields)
            form.Set("Fields", keptFields);
        if (removed.Count > 0 && form.GetArr("CO") is { } order)
            form.Set("CO", new PdfArr(order.Items.Where(o => o is not PdfIndirect slot || !removed.Contains(slot))));
    }

    /// <summary>The list without removed fields; null when nothing was removed.</summary>
    private static PdfArr? PruneFieldList(PdfArr fields, HashSet<PdfIndirect> dead, HashSet<PdfIndirect> removed, int depth)
    {
        PdfArr? kept = null;
        for (var i = 0; i < fields.Count; i++)
        {
            var raw = fields.Items[i];
            var remove = false;
            if (raw is PdfIndirect slot)
            {
                if (dead.Contains(slot))
                    remove = true;
                else if (depth < 32 && slot.Resolve() is PdfDict field && field.GetArr("Kids") is { Count: > 0 } kids)
                {
                    if (PruneFieldList(kids, dead, removed, depth + 1) is { } keptKids)
                    {
                        if (keptKids.Count == 0)
                            remove = true;
                        else
                            field.Set("Kids", keptKids);
                    }
                }
                if (remove)
                    removed.Add(slot);
            }
            if (remove && kept is null)
                kept = new PdfArr(fields.Items.Take(i));
            else if (!remove)
                kept?.Add(raw);
        }
        return kept;
    }
}
