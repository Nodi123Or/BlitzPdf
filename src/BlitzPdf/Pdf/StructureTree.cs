namespace BlitzPdf.Pdf;

/// <summary>A structure element of a tagged PDF (ISO 32000-1, 14.7.2) while the document is being drawn.</summary>
internal sealed class StructNode(string type, StructNode? parent)
{
    /// <summary>Standard structure type (<c>P</c>, <c>H1</c>, <c>Table</c>…).</summary>
    public string Type = type;

    public readonly StructNode? Parent = parent;

    /// <summary>Child elements, marked content and annotations, in reading order.</summary>
    public List<StructKid>? Kids;

    public string? Alt;
    public string? Lang;

    /// <summary>Object number of the first page with content of this element (0 = none yet).</summary>
    public int Page;

    /// <summary>A table cell made by the table itself; a semantic cell tag inside it changes it instead of nesting.</summary>
    public bool AutoCell;

    /// <summary>Scope of a header cell: 0 = none, 1 = Column, 2 = Row, 3 = Both.</summary>
    public byte Scope;

    public ushort ColSpan = 1;
    public ushort RowSpan = 1;

    /// <summary>Bounding box of a figure in PDF coordinates (left, bottom, right, top).</summary>
    public double[]? BBox;

    public PdfRef Reference;

    public bool HasKids => Kids is { Count: > 0 };

    public void Add(StructKid kid) => (Kids ??= []).Add(kid);
}

/// <summary>What a structure element contains: an element, marked content of a page, or an annotation.</summary>
/// <param name="Node">The child element, or null.</param>
/// <param name="Page">Object number of the page (marked content and annotations).</param>
/// <param name="Value">The MCID, or the object number of the annotation.</param>
/// <param name="Kind">0 = element, 1 = marked content, 2 = annotation.</param>
internal readonly record struct StructKid(StructNode? Node, int Page, int Value, byte Kind);

/// <summary>The marked content and tagged links of one page.</summary>
internal sealed class PageTags(int key)
{
    /// <summary>Key of the page in the parent tree (<c>/StructParents</c>).</summary>
    public int Key { get; } = key;

    /// <summary>The structure element of each marked-content sequence; the index is the MCID.</summary>
    public List<StructNode> Owners { get; } = [];

    /// <summary>Structure elements of the links of the page (index in the list of links, element, description).</summary>
    public List<(int Link, StructNode Node, string Contents)>? Links { get; set; }

    public int Page { get; set; }
}

/// <summary>Kinds of content that is not part of the logical structure.</summary>
internal enum ArtifactKind : byte
{
    /// <summary>Decoration: backgrounds, borders, lines, untagged content.</summary>
    Plain,
    Header,
    Footer,
    Background,
}

/// <summary>
/// Builds the logical structure of a tagged PDF while the pages are drawn, and writes the structure tree at the end.
/// It exists only for a tagged document (<see cref="PdfDocumentWriter.Tags"/> is null otherwise).
/// </summary>
/// <remarks>
/// Every content stream is by default inside an <c>/Artifact</c> marked-content sequence. Real content (text, a
/// figure) closes it, writes its own sequence with an MCID, and opens the artifact sequence again. So everything that
/// draws without knowing about tags (backgrounds, borders, lines, page headers) is an artifact, as PDF/UA requires.
/// </remarks>
internal sealed class StructureBuilder
{
    private readonly StructNode _root = new("Document", null);
    private readonly List<PageTags> _pages = [];
    private readonly List<(int Key, StructNode Node)> _annotations = [];
    private Dictionary<object, StructNode>? _continued;
    private int _nextKey;

    /// <summary>The element that new elements and content go into; null = the root.</summary>
    public StructNode? Current { get; set; }

    /// <summary>Greater than 0: everything drawn is an artifact (page header, repeated table header, <c>SemanticIgnore</c>).</summary>
    public int Suppress { get; set; }

    /// <summary>A marked-content sequence with an MCID is open: all that is drawn belongs to it.</summary>
    public bool InContent { get; private set; }

    /// <summary>Language for the elements created next (<c>SemanticLanguage</c>); null = inherited.</summary>
    public string? Language { get; set; }

    /// <summary>The kind of artifact sequences that are opened now.</summary>
    public ArtifactKind Artifact { get; set; }

    /// <summary>Semantic headings add outline entries.</summary>
    public bool OutlineFromHeadings { get; init; } = true;

    /// <summary>Greater than 0: drawing inside a box with an explicit bookmark (its headings add no outline entry).</summary>
    public int ExplicitBookmarks { get; set; }

    /// <summary>PDF/UA: figures and formulas without alternative text are an error.</summary>
    public bool RequireAlternativeText { get; init; }

    /// <summary>The link element for the next link added to a page (set by a hyperlink box).</summary>
    public StructNode? PendingLink { get; set; }

    /// <summary>Whether content drawn now can be tagged.</summary>
    public bool CanTag(bool dryRun, PendingPage? page) => !dryRun && Suppress == 0 && !InContent && page is not null;

    // ---- Elements ---------------------------------------------------------------------------------------------

    public StructNode NewNode(string type, StructNode? parent = null)
    {
        parent ??= Current ?? _root;
        var node = new StructNode(type, parent);
        if (Language is { } language && !string.Equals(Inherited(parent), language, StringComparison.Ordinal))
            node.Lang = language;
        parent.Add(new StructKid(node, 0, 0, 0));
        return node;
    }

    private static string? Inherited(StructNode? node)
    {
        for (; node is not null; node = node.Parent)
            if (node.Lang is { } lang)
                return lang;
        return null;
    }

    /// <summary>Content of these types goes directly into them; in all others text gets its own paragraph.</summary>
    public static bool HoldsContent(string type) => type is not ("Document" or "Part" or "Art" or "Sect" or "Div" or "BlockQuote"
        or "L" or "LI" or "Table" or "TR" or "THead" or "TBody" or "TFoot" or "TOC" or "Index" or "NonStruct" or "Private");

    /// <summary>The element for text drawn now: the current one when it holds content, otherwise a new paragraph (or what the parent requires).</summary>
    public StructNode TextNode(object element, bool continued)
    {
        var current = Current;
        if (current is not null && HoldsContent(current.Type))
            return current;
        if (continued && _continued is not null && _continued.TryGetValue(element, out var existing))
            return existing;
        return NewNode(current?.Type switch { "LI" => "LBody", "TR" => "TD", "TOC" => "TOCI", "L" => "Caption", _ => "P" });
    }

    /// <summary>Remembers (or forgets) the element of content that continues on the next page.</summary>
    public void Continue(object element, StructNode node, bool more)
    {
        if (more)
            (_continued ??= [])[element] = node;
        else
            _continued?.Remove(element);
    }

    public StructNode? Continued(object element) =>
        _continued is not null && _continued.TryGetValue(element, out var node) ? node : null;

    // ---- Marked content ---------------------------------------------------------------------------------------

    /// <summary>Starts a content stream: everything in it is an artifact until content is tagged.</summary>
    public void BeginStream(ContentStream canvas) => OpenArtifact(canvas);

    /// <summary>Ends a content stream.</summary>
    public void EndStream(ContentStream canvas) => CloseArtifact(canvas);

    private void OpenArtifact(ContentStream canvas)
    {
        canvas.ArtifactStart = canvas.Length;
        canvas.Raw(Artifact switch
        {
            ArtifactKind.Header => "/Artifact<</Type/Pagination/Subtype/Header>>BDC\n"u8,
            ArtifactKind.Footer => "/Artifact<</Type/Pagination/Subtype/Footer>>BDC\n"u8,
            ArtifactKind.Background => "/Artifact<</Type/Background>>BDC\n"u8,
            _ => "/Artifact BMC\n"u8,
        });
        canvas.ArtifactOpenLength = canvas.Length - canvas.ArtifactStart;
    }

    private static void CloseArtifact(ContentStream canvas)
    {
        if (canvas.ArtifactStart < 0)
            return;
        if (canvas.Length == canvas.ArtifactStart + canvas.ArtifactOpenLength)
            canvas.Truncate(canvas.ArtifactStart); // nothing was drawn in it
        else
            canvas.Raw("EMC\n"u8);
        canvas.ArtifactStart = -1;
    }

    /// <summary>Opens a marked-content sequence of <paramref name="node"/> on the page; close it with <see cref="EndContent"/>.</summary>
    public void BeginContent(ContentStream canvas, PendingPage page, StructNode node)
    {
        var artifact = canvas.ArtifactStart >= 0;
        CloseArtifact(canvas);
        if (!artifact)
            canvas.ArtifactStart = -2; // a stream that was not started with BeginStream gets no artifact sequence afterwards
        var tags = TagsOf(page);
        var mcid = tags.Owners.Count;
        tags.Owners.Add(node);
        canvas.BeginMarkedContent(node.Type, mcid);
        if (node.Page == 0)
            node.Page = page.Reference.Number;
        node.Add(new StructKid(null, page.Reference.Number, mcid, 1));
        InContent = true;
    }

    public void EndContent(ContentStream canvas)
    {
        canvas.Raw("EMC\n"u8);
        InContent = false;
        if (canvas.ArtifactStart == -2)
            canvas.ArtifactStart = -1;
        else
            OpenArtifact(canvas);
    }

    private PageTags TagsOf(PendingPage page)
    {
        if (page.Tags is { } tags)
            return tags;
        tags = page.Tags = new PageTags(_nextKey++) { Page = page.Reference.Number };
        _pages.Add(tags);
        return tags;
    }

    // ---- Links ------------------------------------------------------------------------------------------------

    /// <summary>A link was added to the page as its link number <paramref name="index"/>: it gets a <c>Link</c> element.</summary>
    public void AddLink(PendingPage page, int index, string target)
    {
        var node = PendingLink;
        PendingLink = null;
        if (node is null)
        {
            var parent = Current is { } current && (Suppress == 0 || InContent) ? current : _root;
            node = parent.Type == "Link" ? parent : NewNode("Link", parent);
        }
        (TagsOf(page).Links ??= []).Add((index, node, node.Alt ?? target));
    }

    /// <summary>The annotation of a tagged link is being written: returns its key in the parent tree.</summary>
    public int RegisterAnnotation(PendingPage page, StructNode node, PdfRef annotation)
    {
        var key = _nextKey++;
        _annotations.Add((key, node));
        node.Add(new StructKid(null, page.Reference.Number, annotation.Number, 2));
        if (node.Page == 0)
            node.Page = page.Reference.Number;
        return key;
    }

    // ---- Writing ----------------------------------------------------------------------------------------------

    /// <summary>Writes the structure elements and the parent tree; returns the structure tree root.</summary>
    public PdfRef Write(PdfWriter w)
    {
        // A document element given by the user replaces the implicit one.
        var top = _root.Kids is { Count: 1 } kids && kids[0].Node is { Type: "Document" } document ? document : _root;
        var rootRef = w.Allocate();
        var all = new List<StructNode>();
        Collect(top, all, w);

        var b = w.Out;
        foreach (var node in all)
        {
            w.BeginObject(node.Reference);
            b.Write("<</Type/StructElem/S/"u8);
            b.WriteAscii(node.Type);
            b.Write("/P "u8);
            b.WriteRef(ReferenceEquals(node, top) ? rootRef : node.Parent!.Reference);
            if (node.Page != 0)
            {
                b.Write("/Pg "u8);
                b.WriteRef(new PdfRef(node.Page));
            }
            if (node.Alt is { } alt)
            {
                b.Write("/Alt"u8);
                b.WriteTextString(alt);
            }
            if (node.Lang is { } lang)
            {
                b.Write("/Lang"u8);
                b.WriteTextString(lang);
            }
            WriteAttributes(b, node);
            if (node.Kids is { Count: > 0 } children)
            {
                b.Write("/K["u8);
                var first = true;
                foreach (var kid in children)
                {
                    if (!first)
                        b.Write((byte)' ');
                    first = false;
                    switch (kid.Kind)
                    {
                        case 0:
                            b.WriteRef(kid.Node!.Reference);
                            break;
                        case 1 when kid.Page == node.Page:
                            b.WriteInt(kid.Value);
                            break;
                        case 1:
                            b.Write("<</Type/MCR/Pg "u8);
                            b.WriteRef(new PdfRef(kid.Page));
                            b.Write("/MCID "u8);
                            b.WriteInt(kid.Value);
                            b.Write(">>"u8);
                            break;
                        default:
                            b.Write("<</Type/OBJR/Obj "u8);
                            b.WriteRef(new PdfRef(kid.Value));
                            b.Write("/Pg "u8);
                            b.WriteRef(new PdfRef(kid.Page));
                            b.Write(">>"u8);
                            break;
                    }
                }
                b.Write((byte)']');
            }
            b.Write(">>"u8);
            w.EndObject();
        }

        // Parent tree: page key → the elements of its MCIDs; annotation key → its element.
        var entries = new List<(int Key, PdfRef Value)>(_pages.Count + _annotations.Count);
        foreach (var page in _pages)
        {
            var array = w.Allocate();
            w.BeginObject(array);
            b.Write((byte)'[');
            for (var i = 0; i < page.Owners.Count; i++)
            {
                if (i > 0)
                    b.Write((byte)' ');
                b.WriteRef(page.Owners[i].Reference);
            }
            b.Write((byte)']');
            w.EndObject();
            entries.Add((page.Key, array));
        }
        foreach (var (key, node) in _annotations)
            entries.Add((key, node.Reference));
        entries.Sort((x, y) => x.Key.CompareTo(y.Key));

        var parentTree = w.Allocate();
        w.BeginObject(parentTree);
        b.Write("<</Nums["u8);
        for (var i = 0; i < entries.Count; i++)
        {
            if (i > 0)
                b.Write((byte)' ');
            b.WriteInt(entries[i].Key);
            b.Write((byte)' ');
            b.WriteRef(entries[i].Value);
        }
        b.Write("]>>"u8);
        w.EndObject();

        w.BeginObject(rootRef);
        b.Write("<</Type/StructTreeRoot/K["u8);
        b.WriteRef(top.Reference);
        b.Write((byte)']');
        // PDF 1.7 knows H1 to H6; deeper headings are types of their own that stand for H6.
        var deepest = all.Max(node => HeadingLevel(node.Type));
        if (deepest > 6)
        {
            b.Write("/RoleMap<<"u8);
            for (var level = 7; level <= deepest; level++)
            {
                b.Write("/H"u8);
                b.WriteInt(level);
                b.Write("/H6"u8);
            }
            b.Write(">>"u8);
        }
        b.Write("/ParentTree "u8);
        b.WriteRef(parentTree);
        b.Write("/ParentTreeNextKey "u8);
        b.WriteInt(_nextKey);
        b.Write(">>"u8);
        w.EndObject();
        return rootRef;
    }

    /// <summary>The deepest heading level (more than anybody needs; it keeps the role map of the file small).</summary>
    public const int MaxHeadingLevel = 20;

    /// <summary>1 for <c>H1</c> and so on; 0 for a type that is not a heading with a level.</summary>
    public static int HeadingLevel(string type) =>
        type.Length is 2 or 3 && type[0] == 'H' && type[1] is >= '1' and <= '9' && (type.Length == 2 || char.IsAsciiDigit(type[2]))
        && int.Parse(type.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture) is <= MaxHeadingLevel and var level ? level : 0;

    private static void Collect(StructNode node, List<StructNode> all, PdfWriter w)
    {
        node.Reference = w.Allocate();
        all.Add(node);
        if (node.Kids is { } kids)
            foreach (var kid in kids)
                if (kid.Node is { } child)
                    Collect(child, all, w);
    }

    private static void WriteAttributes(ByteBuffer b, StructNode node)
    {
        var table = node.Scope != 0 || node.ColSpan > 1 || node.RowSpan > 1;
        if (!table && node.BBox is null)
            return;
        b.Write("/A"u8);
        if (table && node.BBox is not null)
            b.Write((byte)'[');
        if (table)
        {
            b.Write("<</O/Table"u8);
            if (node.Scope != 0)
                b.Write(node.Scope switch { 1 => "/Scope/Column"u8, 2 => "/Scope/Row"u8, _ => "/Scope/Both"u8 });
            if (node.ColSpan > 1)
            {
                b.Write("/ColSpan "u8);
                b.WriteInt(node.ColSpan);
            }
            if (node.RowSpan > 1)
            {
                b.Write("/RowSpan "u8);
                b.WriteInt(node.RowSpan);
            }
            b.Write(">>"u8);
        }
        if (node.BBox is { } box)
        {
            b.Write("<</O/Layout/Placement/Block/BBox["u8);
            for (var i = 0; i < 4; i++)
            {
                if (i > 0)
                    b.Write((byte)' ');
                b.WriteReal(box[i]);
            }
            b.Write("]>>"u8);
        }
        if (table && node.BBox is not null)
            b.Write((byte)']');
    }
}
