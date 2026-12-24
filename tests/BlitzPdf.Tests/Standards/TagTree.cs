using System.Text.RegularExpressions;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Standards;

/// <summary>The structure tree and the marked content of a tagged PDF, read back for the tests.</summary>
internal sealed partial class TagTree
{
    public sealed class Element(int number, string type, string dictionary)
    {
        public int Number { get; } = number;
        public string Type { get; } = type;
        public string Dictionary { get; } = dictionary;
        public Element? Parent { get; set; }
        public List<Element> Children { get; } = [];

        /// <summary>Marked content of the element: page object and MCID.</summary>
        public List<(int Page, int Mcid)> Content { get; } = [];

        /// <summary>Annotations of the element (object numbers).</summary>
        public List<int> Annotations { get; } = [];

        public string? Alt => Regex.Match(Dictionary, @"/Alt\(([^)]*)\)") is { Success: true } m ? m.Groups[1].Value : null;
        public string? Lang => Regex.Match(Dictionary, @"/Lang\(([^)]*)\)") is { Success: true } m ? m.Groups[1].Value : null;

        public IEnumerable<Element> Descendants() => Children.SelectMany(c => c.Descendants().Prepend(c));

        /// <summary>The types of the children, e.g. <c>"THead TBody TFoot"</c>.</summary>
        public string Shape => string.Join(' ', Children.Select(c => c.Type));

        public override string ToString() => $"{Type} #{Number}";
    }

    public PdfStructure Pdf { get; }
    public string Catalog { get; }
    public Element Root { get; }
    public List<Element> All { get; } = [];

    /// <summary>Object numbers of the pages, in order.</summary>
    public List<int> Pages { get; } = [];

    public TagTree(byte[] pdf)
    {
        Pdf = PdfStructure.Parse(pdf);
        Catalog = Pdf.DictionaryOf(Pdf.RootObject);
        var pages = int.Parse(Regex.Match(Catalog, @"/Pages (\d+) 0 R").Groups[1].Value);
        foreach (Match kid in Regex.Matches(Regex.Match(Pdf.DictionaryOf(pages), @"/Kids\[([^\]]*)\]").Groups[1].Value, @"(\d+) 0 R"))
            Pages.Add(int.Parse(kid.Groups[1].Value));

        var treeRoot = int.Parse(Regex.Match(Catalog, @"/StructTreeRoot (\d+) 0 R").Groups[1].Value);
        TreeRoot = Pdf.DictionaryOf(treeRoot);
        var top = int.Parse(Regex.Match(TreeRoot, @"/K\[(\d+) 0 R\]").Groups[1].Value);
        Root = Read(top, null);
    }

    public string TreeRoot { get; }

    private Element Read(int number, Element? parent)
    {
        var dictionary = Pdf.DictionaryOf(number);
        Assert.StartsWith("<</Type/StructElem/S/", dictionary);
        var element = new Element(number, Regex.Match(dictionary, @"/S/(\w+)").Groups[1].Value, dictionary) { Parent = parent };
        All.Add(element);
        var parentRef = int.Parse(Regex.Match(dictionary, @"/P (\d+) 0 R").Groups[1].Value);
        if (parent is not null)
            Assert.Equal(parent.Number, parentRef);
        var page = Regex.Match(dictionary, @"/Pg (\d+) 0 R") is { Success: true } pg ? int.Parse(pg.Groups[1].Value) : 0;

        var k = dictionary.IndexOf("/K[", StringComparison.Ordinal);
        if (k < 0)
            return element;
        var kids = dictionary[(k + 3)..dictionary.LastIndexOf(']')];
        foreach (Match kid in KidPattern().Matches(kids))
        {
            if (kid.Groups["mcrPage"].Success)
                element.Content.Add((int.Parse(kid.Groups["mcrPage"].Value), int.Parse(kid.Groups["mcr"].Value)));
            else if (kid.Groups["annotation"].Success)
                element.Annotations.Add(int.Parse(kid.Groups["annotation"].Value));
            else if (kid.Groups["child"].Success)
                element.Children.Add(Read(int.Parse(kid.Groups["child"].Value), element));
            else
            {
                Assert.NotEqual(0, page);
                element.Content.Add((page, int.Parse(kid.Groups["mcid"].Value)));
            }
        }
        return element;
    }

    [GeneratedRegex(@"<</Type/MCR/Pg (?<mcrPage>\d+) 0 R/MCID (?<mcr>\d+)>>|<</Type/OBJR/Obj (?<annotation>\d+) 0 R/Pg \d+ 0 R>>|(?<child>\d+) 0 R|(?<mcid>\d+)")]
    private static partial Regex KidPattern();

    public IEnumerable<Element> OfType(string type) => All.Where(e => e.Type == type);

    public Element Single(string type) => Assert.Single(OfType(type));

    /// <summary>All content streams of a page, in painting order.</summary>
    public string PageContent(int pageIndex)
    {
        var page = Pdf.DictionaryOf(Pages[pageIndex]);
        var contents = Regex.Match(page, @"/Contents(?:\[([^\]]*)\]| (\d+ 0 R))");
        var text = new System.Text.StringBuilder();
        foreach (Match stream in Regex.Matches(contents.Groups[1].Success ? contents.Groups[1].Value : contents.Groups[2].Value, @"(\d+) 0 R"))
            text.Append(Pdf.StreamText(int.Parse(stream.Groups[1].Value))).Append('\n');
        return text.ToString();
    }

    public string PageDictionary(int pageIndex) => Pdf.DictionaryOf(Pages[pageIndex]);

    /// <summary>MCIDs in the content of a page with the tag of their marked-content sequence.</summary>
    public List<(string Tag, int Mcid)> MarkedContent(int pageIndex) =>
        [.. Regex.Matches(PageContent(pageIndex), @"/(\w+)<</MCID (\d+)>>BDC").Select(m => (m.Groups[1].Value, int.Parse(m.Groups[2].Value)))];

    /// <summary>The parent tree: key → the object numbers it maps to (one for an annotation, one per MCID for a page).</summary>
    public Dictionary<int, int[]> ParentTree()
    {
        var tree = Pdf.DictionaryOf(int.Parse(Regex.Match(TreeRoot, @"/ParentTree (\d+) 0 R").Groups[1].Value));
        var result = new Dictionary<int, int[]>();
        foreach (Match entry in Regex.Matches(Regex.Match(tree, @"/Nums\[([^\]]*)\]").Groups[1].Value, @"(\d+) (\d+) 0 R"))
        {
            var target = int.Parse(entry.Groups[2].Value);
            var body = Pdf.DictionaryOf(target).Trim();
            result[int.Parse(entry.Groups[1].Value)] = body.StartsWith('[')
                ? [.. Regex.Matches(body, @"(\d+) 0 R").Select(m => int.Parse(m.Groups[1].Value))]
                : [target];
        }
        return result;
    }

    /// <summary>
    /// Checks what must hold for every tagged document: marked-content operators are balanced, MCIDs are unique per
    /// page and count from 0, every MCID belongs to exactly one structure element, and the parent tree says the same.
    /// </summary>
    public void AssertConsistent()
    {
        var parents = ParentTree();
        for (var i = 0; i < Pages.Count; i++)
        {
            var content = PageContent(i);
            var opened = Regex.Matches(content, @"\bB[DM]C\b").Count;
            var closed = Regex.Matches(content, @"\bEMC\b").Count;
            Assert.Equal(opened, closed);

            var marked = MarkedContent(i);
            Assert.Equal(Enumerable.Range(0, marked.Count), marked.Select(m => m.Mcid).Order());

            var dictionary = PageDictionary(i);
            var key = Regex.Match(dictionary, @"/StructParents (\d+)");
            if (marked.Count == 0)
                continue;
            Assert.True(key.Success, $"Page {i + 1} has marked content but no /StructParents.");
            var owners = parents[int.Parse(key.Groups[1].Value)];
            Assert.Equal(marked.Count, owners.Length);
            foreach (var (tag, mcid) in marked)
            {
                var owner = Assert.Single(All, e => e.Content.Contains((Pages[i], mcid)));
                Assert.Equal(owner.Number, owners[mcid]);
                Assert.Equal(owner.Type, tag);
            }
        }
        // Nothing in the tree points to content that is not there.
        foreach (var element in All)
            foreach (var (page, mcid) in element.Content)
                Assert.Contains(MarkedContent(Pages.IndexOf(page)), m => m.Mcid == mcid);
    }

    /// <summary>The content of a page outside all marked-content sequences with an MCID or an artifact mark.</summary>
    public string UnmarkedContent(int pageIndex)
    {
        var content = PageContent(pageIndex);
        var result = new System.Text.StringBuilder();
        var depth = 0;
        foreach (var line in content.Split('\n'))
        {
            if (Regex.IsMatch(line, @"B[DM]C$"))
                depth++;
            else if (line == "EMC")
                depth--;
            else if (depth == 0)
                result.Append(line).Append('\n');
        }
        return result.ToString();
    }
}
