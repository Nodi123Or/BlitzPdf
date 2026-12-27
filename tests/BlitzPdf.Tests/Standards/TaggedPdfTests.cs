using System.Text.RegularExpressions;
using BlitzPdf.Images;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Standards;

/// <summary>Tagged PDF: the structure tree, marked content, artifacts and what is tagged automatically.</summary>
public class TaggedPdfTests
{
    private const string Lorem = "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. ";

    private static PdfDocument Document(Action<ColumnBuilder> compose, bool tagged = true, Action<Page>? page = null)
    {
        var doc = new PdfDocument { Tagged = tagged, Info = { Title = "Test", Language = "en" } };
        doc.AddPage(PageSize.A5, 30, p =>
        {
            page?.Invoke(p);
            p.Content.Column(compose);
        });
        return doc;
    }

    private static TagTree Tree(PdfDocument doc)
    {
        var tree = new TagTree(doc.ToArray());
        tree.AssertConsistent();
        return tree;
    }

    // ---- A document that is not tagged ---------------------------------------------------------------------

    [Fact]
    public void Untagged_document_has_no_trace_of_tagging()
    {
        var pdf = StandardsSample.Create().ToArray();
        var structure = PdfStructure.Parse(pdf);
        var catalog = structure.DictionaryOf(structure.RootObject);
        Assert.DoesNotContain("/StructTreeRoot", catalog);
        Assert.DoesNotContain("/MarkInfo", catalog);
        Assert.DoesNotContain("/Metadata", catalog);
        Assert.DoesNotContain("/OutputIntents", catalog);
        Assert.DoesNotContain("/ViewerPreferences", catalog);
        foreach (var number in structure.Objects)
        {
            var dictionary = structure.DictionaryOf(number);
            Assert.DoesNotContain("/StructElem", dictionary);
            Assert.DoesNotContain("/StructParent", dictionary);
            Assert.DoesNotContain("/F 4", dictionary);
            Assert.DoesNotContain("/Tabs", dictionary);
        }
        foreach (var page in structure.FindObjects("/Type/Page/"))
        {
            foreach (Match content in Regex.Matches(Regex.Match(structure.DictionaryOf(page), @"/Contents\[?([^\]/>]*)").Groups[1].Value, @"(\d+) 0 R"))
            {
                var text = structure.StreamText(int.Parse(content.Groups[1].Value));
                Assert.DoesNotContain("BDC", text);
                Assert.DoesNotContain("BMC", text);
                Assert.DoesNotContain("EMC", text);
            }
        }
    }

    [Fact]
    public void Semantic_calls_change_nothing_in_an_untagged_document()
    {
        static byte[] Render(bool semantic)
        {
            var doc = new PdfDocument { Info = { Title = "Same" } };
            doc.AddPage(page => page.Content.Column(col =>
            {
                var heading = col.Item();
                var paragraph = col.Item();
                var image = col.Item().Width(50);
                if (semantic)
                {
                    heading.SemanticHeading1();
                    paragraph.SemanticParagraph().SemanticLanguage("de");
                    image.SemanticImage("A logo");
                }
                heading.Text("Heading");
                paragraph.Text(Lorem);
                image.Image(Image.FromBytes(SampleImages.Logo()));
                var hidden = col.Item();
                if (semantic)
                    hidden.SemanticIgnore();
                hidden.Text("decoration");
            }));
            return doc.ToArray();
        }
        Assert.Equal(Render(false), Render(true));
    }

    // ---- The structure of the sample -------------------------------------------------------------------------

    [Fact]
    public void Tagged_document_has_structure_tree_and_mark_info()
    {
        var tree = Tree(StandardsSample.Create(tagged: true));
        Assert.Contains("/MarkInfo<</Marked true>>", tree.Catalog);
        Assert.Contains("/Lang(en-US)", tree.Catalog);
        Assert.Contains("/ParentTree ", tree.TreeRoot);
        Assert.Contains("/ParentTreeNextKey ", tree.TreeRoot);
        Assert.Equal("Document", tree.Root.Type);
        Assert.True(tree.Pages.Count >= 3);

        // Tagging alone is not PDF/A or PDF/UA.
        Assert.DoesNotContain("/OutputIntents", tree.Catalog);
        Assert.DoesNotContain("/Metadata", tree.Catalog);

        var types = tree.Root.Children.Select(c => c.Type).ToList();
        Assert.Equal("H1", types[0]);
        Assert.Equal("P", types[1]);
        Assert.Contains("L", types);
        Assert.Contains("Table", types);
        Assert.Contains("BlockQuote", types);
        Assert.Equal(1, types.Count(t => t == "H1"));
        Assert.Equal(3, types.Count(t => t == "H2"));
        Assert.Equal(1, types.Count(t => t == "H3"));
    }

    [Fact]
    public void List_has_items_with_label_and_body()
    {
        var tree = Tree(StandardsSample.Create(tagged: true));
        var list = tree.Single("L");
        Assert.Equal("LI LI LI", list.Shape);
        foreach (var item in list.Children)
        {
            Assert.Equal("Lbl LBody", item.Shape);
            Assert.All(item.Children, part => Assert.Single(part.Content));
            Assert.Empty(item.Content);
        }
    }

    [Fact]
    public void Table_is_tagged_with_head_body_foot_rows_and_cells()
    {
        const int rows = 120;
        var tree = Tree(StandardsSample.Create(tagged: true, rows: rows));
        var table = tree.Single("Table");
        Assert.Equal("THead TBody TFoot", table.Shape);

        var head = table.Children[0];
        Assert.Equal("TR", head.Shape);
        Assert.Equal("TH TH TH TH", head.Children[0].Shape);
        Assert.All(head.Children[0].Children, th =>
        {
            Assert.Contains("/A<</O/Table/Scope/Column>>", th.Dictionary);
            Assert.Single(th.Content); // the header repeated on the following pages is an artifact
        });

        var body = table.Children[1];
        Assert.Equal(rows, body.Children.Count);
        Assert.All(body.Children, tr =>
        {
            Assert.Equal("TH TD TD TD", tr.Shape);
            Assert.Contains("/A<</O/Table/Scope/Row>>", tr.Children[0].Dictionary);
        });
        // The table spans several pages, and its rows are on all of them.
        var pagesOfRows = body.Descendants().SelectMany(e => e.Content).Select(c => c.Page).Distinct().Count();
        Assert.True(pagesOfRows >= 3, $"rows on {pagesOfRows} pages");

        var foot = table.Children[2];
        Assert.Equal("TR", foot.Shape);
        Assert.Equal("TD TD TD TD", foot.Children[0].Shape);
    }

    [Fact]
    public void Page_header_footer_background_and_decoration_are_artifacts()
    {
        var tree = Tree(StandardsSample.Create(tagged: true));
        for (var i = 0; i < tree.Pages.Count; i++)
        {
            var content = tree.PageContent(i);
            Assert.Contains("/Artifact<</Type/Pagination/Subtype/Header>>BDC", content);
            Assert.Contains("/Artifact<</Type/Pagination/Subtype/Footer>>BDC", content);
            Assert.Contains("/Artifact<</Type/Background>>BDC", content);
            // Nothing is painted outside marked content.
            Assert.DoesNotMatch(@"(?m)( Do| TJ| Tj| re|^f|^S|^B|^BT| sh| l| c)$", tree.UnmarkedContent(i));
        }
        // The text of the header is on every page, but in no structure element: only the content is tagged.
        Assert.DoesNotContain(tree.All, e => e.Type == "P" && e.Content.Count == 0 && e.Children.Count == 0);
    }

    // ---- Automatic tags ----------------------------------------------------------------------------------------

    [Fact]
    public void Text_becomes_a_paragraph_unless_its_box_says_otherwise()
    {
        var tree = Tree(Document(col =>
        {
            col.Item().Text("plain");
            col.Item().SemanticParagraph().Text("explicit paragraph");
            col.Item().SemanticHeading2().Text("heading");
            col.Item().SemanticSection().Column(section =>
            {
                section.Item().Text("in a section");
                section.Item().SemanticCode().Text("code");
            });
            col.Item().SemanticList().SemanticLanguage("de").Column(list => list.Item().SemanticListItem().Text("text directly in an item"));
        }));
        Assert.Equal("P P H2 Sect L", tree.Root.Shape);
        Assert.All(tree.Root.Children.Take(3), e => Assert.Single(e.Content));
        var section = tree.Root.Children[3];
        Assert.Equal("P Code", section.Shape);
        Assert.Empty(section.Content);
        var list = tree.Root.Children[4];
        Assert.Equal("de", list.Lang);
        Assert.Equal("LI", list.Shape);
        Assert.Equal("LBody", list.Children[0].Shape);
        Assert.Null(list.Children[0].Children[0].Lang); // inherited from the list
    }

    [Fact]
    public void Paragraph_that_continues_on_the_next_page_is_one_element()
    {
        var tree = Tree(Document(col =>
        {
            col.Item().Text("first");
            col.Item().Text(string.Concat(Enumerable.Repeat(Lorem, 60)));
            col.Item().Text("last");
        }));
        Assert.True(tree.Pages.Count >= 2);
        Assert.Equal("P P P", tree.Root.Shape);
        var paragraph = tree.Root.Children[1];
        Assert.Equal(tree.Pages.Count, paragraph.Content.Count);
        Assert.Equal(tree.Pages, paragraph.Content.Select(c => c.Page));
        Assert.Contains("<</Type/MCR/Pg ", paragraph.Dictionary);
        Assert.Contains($"/Pg {tree.Pages[0]} 0 R", paragraph.Dictionary);
    }

    [Fact]
    public void Semantic_box_that_continues_on_the_next_page_is_one_element()
    {
        var tree = Tree(Document(col =>
        {
            col.Item().SemanticSection().Column(section =>
            {
                section.Item().SemanticHeading1().Text("Chapter");
                for (var i = 0; i < 12; i++)
                    section.Item().Text(string.Concat(Enumerable.Repeat(Lorem, 4)));
            });
        }));
        Assert.True(tree.Pages.Count >= 2);
        var section = Assert.Single(tree.Root.Children);
        Assert.Equal("Sect", section.Type);
        Assert.Equal(13, section.Children.Count);
        Assert.True(section.Descendants().SelectMany(e => e.Content).Select(c => c.Page).Distinct().Count() >= 2);
    }

    [Fact]
    public void Table_cell_that_continues_on_the_next_page_is_one_cell()
    {
        var tree = Tree(Document(col => col.Item().Table(t =>
        {
            t.Columns("*", "2*");
            t.Header("Name", "Text");
            t.Cell().Text("short");
            t.Cell().Text(string.Concat(Enumerable.Repeat(Lorem, 50)));
            t.Cell(columnSpan: 2).Text("wide");
        })));
        Assert.True(tree.Pages.Count >= 2);
        var body = tree.Single("TBody");
        Assert.Equal("TR TR", body.Shape);
        Assert.Equal("TD TD", body.Children[0].Shape);
        var longCell = body.Children[0].Children[1];
        Assert.Equal(tree.Pages.Count, longCell.Content.Count);
        Assert.Contains("/ColSpan 2", body.Children[1].Children[0].Dictionary);
        // The header is tagged once, although it is drawn on every page.
        Assert.Equal(2, tree.OfType("TH").Count());
        Assert.All(tree.OfType("TH"), th => Assert.Single(th.Content));
    }

    [Fact]
    public void Table_with_row_spans_is_tagged()
    {
        var tree = Tree(Document(col => col.Item().Table(t =>
        {
            t.Columns("*", "*", "*");
            t.Cell(rowSpan: 2).SemanticTableHeaderCell(TableHeaderScope.Row).Text("group");
            t.Cell().Text("a1");
            t.Cell().Text("a2");
            t.Cell().Text("b1");
            t.Cell().Text("b2");
        })));
        var body = tree.Single("TBody");
        Assert.Equal("TR TR", body.Shape);
        Assert.Equal("TH TD TD", body.Children[0].Shape);
        Assert.Equal("TD TD", body.Children[1].Shape);
        Assert.Contains("/Scope/Row", body.Children[0].Children[0].Dictionary);
        Assert.Contains("/RowSpan 2", body.Children[0].Children[0].Dictionary);
        Assert.Equal("TBody", tree.Single("Table").Shape);
    }

    [Fact]
    public void Semantic_table_around_a_table_with_a_caption_is_one_table()
    {
        var tree = Tree(Document(col => col.Item().SemanticTable().Column(c =>
        {
            c.Item().SemanticCaption().Text("Table 1");
            c.Item().Table(t =>
            {
                t.Columns("*");
                t.Header("H");
                t.Row("1");
            });
        })));
        var table = tree.Single("Table");
        Assert.Equal("Caption THead TBody", table.Shape);
    }

    [Fact]
    public void Table_made_of_rows_can_be_tagged_by_hand()
    {
        var tree = Tree(Document(col => col.Item().SemanticTable().Column(rows =>
        {
            rows.Item().SemanticTableRow().Row(r =>
            {
                r.Relative().SemanticVerticalHeader().Text("Name");
                r.Relative().SemanticTableHeaderCell().Text("Value");
            });
            rows.Item().SemanticTableRow().Row(r =>
            {
                r.Relative().SemanticHorizontalHeader().Text("a");
                r.Relative().SemanticTableCell().Text("1");
            });
        })));
        var table = tree.Single("Table");
        Assert.Equal("TR TR", table.Shape);
        Assert.Equal("TH TH", table.Children[0].Shape);
        Assert.Equal("TH TD", table.Children[1].Shape);
        Assert.Contains("/Scope/Column", table.Children[0].Children[0].Dictionary);
        Assert.Contains("/Scope/Row", table.Children[1].Children[0].Dictionary);
    }

    // ---- Figures, artifacts, language ---------------------------------------------------------------------------

    [Fact]
    public void Image_is_a_figure_with_alternative_text_and_an_artifact_without()
    {
        var logo = Image.FromBytes(SampleImages.Logo());
        var tree = Tree(Document(col =>
        {
            col.Item().Width(40).SemanticImage("The company logo").Image(logo);
            col.Item().Width(40).Image(logo);
        }));
        var figure = Assert.Single(tree.Root.Children);
        Assert.Equal("Figure", figure.Type);
        Assert.Equal("The company logo", figure.Alt);
        Assert.Matches(@"/A<</O/Layout/Placement/Block/BBox\[30 [\d.]+ 70 [\d.]+\]>>", figure.Dictionary);
        Assert.Single(figure.Content);

        var content = tree.PageContent(0);
        Assert.Equal(2, Regex.Matches(content, @"/Im\d+ Do").Count);
        Assert.Matches(@"/Figure<</MCID 0>>BDC\nq\n[^\n]* cm\n/Im1 Do\nQ\nEMC\n", content);
        Assert.Matches(@"/Artifact BMC\nq\n[^\n]* cm\n/Im1 Do\nQ\n", content);
    }

    [Fact]
    public void Figure_takes_everything_its_box_draws()
    {
        var tree = Tree(Document(col => col.Item().SemanticFigure("A chart").Height(100).Chart(c =>
            c.Column(new[] { ("a", 1.0), ("b", 2.0) }, v => v.Item1, v => v.Item2))));
        var figure = Assert.Single(tree.Root.Children);
        Assert.Equal("Figure", figure.Type);
        Assert.Empty(figure.Children); // the labels of the chart are not paragraphs
        Assert.Single(figure.Content);
        Assert.Single(tree.MarkedContent(0));
    }

    [Fact]
    public void Ignored_content_is_an_artifact()
    {
        var tree = Tree(Document(col =>
        {
            col.Item().Text("real");
            col.Item().SemanticIgnore().Column(c =>
            {
                c.Item().Text("decoration");
                c.Item().SemanticHeading1().Text("not a heading");
            });
        }));
        Assert.Equal("P", tree.Root.Shape);
        Assert.Single(tree.MarkedContent(0));
        Assert.DoesNotContain("/Outlines", tree.Catalog);
    }

    [Fact]
    public void Language_is_written_where_it_changes()
    {
        var tree = Tree(Document(col =>
        {
            col.Item().Text("English");
            col.Item().SemanticLanguage("de-DE").Text("Deutsch");
            col.Item().SemanticParagraph().SemanticLanguage("fr").Text("Français");
            col.Item().SemanticTag("Note", language: "it").Text("Italiano");
        }));
        Assert.Equal("P P P Note", tree.Root.Shape);
        Assert.Equal([null, "de-DE", "fr", "it"], tree.Root.Children.Select(e => e.Lang));
    }

    // ---- Links --------------------------------------------------------------------------------------------------

    [Fact]
    public void Links_are_link_elements_with_their_annotations()
    {
        var tree = Tree(Document(col =>
        {
            col.Item().Link("https://example.com/a").Text("A box link");
            col.Item().SemanticLink("Described").Link("https://example.com/b").Text("A described link");
            col.Item().Text(t =>
            {
                t.Span("Text with a ");
                t.Hyperlink("link", "https://example.com/c");
                t.Span(" inside.");
            });
        }));
        Assert.Equal("Link Link P", tree.Root.Shape);
        var parents = tree.ParentTree();

        var box = tree.Root.Children[0];
        Assert.Single(box.Content);
        var described = tree.Root.Children[1];
        Assert.Equal("Described", described.Alt);
        var inline = Assert.Single(tree.Root.Children[2].Children);
        Assert.Equal("Link", inline.Type);

        var expected = new[] { (box, "https://example.com/a"), (described, "Described"), (inline, "https://example.com/c") };
        foreach (var (element, contents) in expected)
        {
            var annotation = tree.Pdf.DictionaryOf(Assert.Single(element.Annotations));
            Assert.Contains("/Subtype/Link", annotation);
            Assert.Contains("/F 4", annotation);
            Assert.Contains($"/Contents({contents})", annotation);
            var key = int.Parse(Regex.Match(annotation, @"/StructParent (\d+)").Groups[1].Value);
            Assert.Equal([element.Number], parents[key]);
        }
        Assert.Contains("/Tabs/S", tree.PageDictionary(0));
    }

    [Fact]
    public void Link_in_a_page_footer_has_a_link_element_too()
    {
        var tree = Tree(Document(col => col.Item().Text("content"), page: p => p.Footer.Link("https://example.com/").Text("example.com")));
        Assert.Equal("P Link", tree.Root.Shape);
        var link = tree.Root.Children[1];
        Assert.Empty(link.Content); // the text of the footer is an artifact
        Assert.Single(link.Annotations);
    }

    // ---- Outline from headings ----------------------------------------------------------------------------------

    private static List<string> OutlineTitles(byte[] pdf)
    {
        var structure = PdfStructure.Parse(pdf);
        return [.. structure.Objects.Select(structure.DictionaryOf).Where(d => d.StartsWith("<</Title", StringComparison.Ordinal) && d.Contains("/Parent "))
            .Select(d => Regex.Match(d, @"/Title\(([^)]*)\)").Groups[1].Value)];
    }

    private static void Headings(ColumnBuilder col)
    {
        col.Item().SemanticHeading1().Text("One");
        col.Item().Text("text");
        col.Item().SemanticHeading2().Text(t => { t.Span("One"); t.Span(".", s => s.Bold()); t.Span("One"); });
        col.Item().Bookmark("Explicit").SemanticHeading2().Text("One.Two");
        col.Item().SemanticHeading(3).Text("Deep");
    }

    [Fact]
    public void Headings_deeper_than_six_are_levels_of_the_outline_and_stand_for_H6()
    {
        var pdf = Document(col =>
        {
            for (var level = 1; level <= 9; level++)
                col.Item().SemanticHeading(level).Text($"Level {level}");
        }).ToArray();
        var outline = Operations.MergedBookmarkTests.Outline(pdf);
        Assert.Equal([.. Enumerable.Range(1, 9).Select(level => $"{level} Level {level} → 1")], outline);
        var structure = PdfStructure.Parse(pdf);
        Assert.Contains("/RoleMap<</H7/H6/H8/H6/H9/H6>>", structure.DictionaryOf(structure.FindObjects("/Type/StructTreeRoot").Single()));
        Assert.Single(structure.FindObjects("/S/H9"));
        // Nothing to map in a document without them.
        var plain = PdfStructure.Parse(Document(Headings).ToArray());
        Assert.DoesNotContain("/RoleMap", plain.DictionaryOf(plain.FindObjects("/Type/StructTreeRoot").Single()));
    }

    [Fact]
    public void Headings_become_outline_entries()
    {
        var pdf = Document(Headings).ToArray();
        Assert.Equal(["One", "One.One", "Explicit", "Deep"], OutlineTitles(pdf));
        var structure = PdfStructure.Parse(pdf);
        // Levels: the second-level heading is a child of the first; the explicit bookmark has the level it was given (0).
        var first = structure.Objects.Select(structure.DictionaryOf).Single(d => d.StartsWith("<</Title(One)", StringComparison.Ordinal));
        Assert.Contains("/First ", first);
        Assert.Contains("/Count 1", first);
    }

    [Fact]
    public void Outline_from_headings_can_be_turned_off()
    {
        var doc = Document(Headings);
        doc.OutlineFromHeadings = false;
        Assert.Equal(["Explicit"], OutlineTitles(doc.ToArray()));
        Assert.Equal(["Explicit"], OutlineTitles(Document(Headings, tagged: false).ToArray()));
    }

    // ---- Layout features keep the marks balanced ----------------------------------------------------------------

    [Fact]
    public void Layers_z_index_repeat_decoration_and_columns_keep_the_structure_consistent()
    {
        var tree = Tree(Document(col =>
        {
            col.Item().Layers(l =>
            {
                l.Layer().Background(Color.FromHex("#EEEEEE"));
                l.PrimaryLayer().Padding(4).Text("over a layer");
                l.Layer().ZIndex(2).AlignRight().Text("on top");
            });
            col.Item().Decoration(d =>
            {
                d.Before.Text("Decoration heading");
                d.Content.Column(c =>
                {
                    for (var i = 0; i < 40; i++)
                        c.Item().Text($"Line {i} {Lorem}");
                });
                d.After.Text("continued");
            });
            col.Item().Row(r =>
            {
                r.Constant(40).Repeat().Text("side");
                r.Relative().Text(string.Concat(Enumerable.Repeat(Lorem, 40)));
            });
            col.Item().MultiColumn(m =>
            {
                m.Columns = 2;
                m.Spacing = 10;
                m.BalanceHeight = true;
                m.Content.Text(string.Concat(Enumerable.Repeat(Lorem, 10)));
            });
            col.Item().Rotate(5).Scale(0.9).Text("transformed");
            col.Item().Text(t =>
            {
                t.Span("An element in the text: ");
                t.Element(e => e.Width(12).Height(12).Background(Color.FromHex("#CC0000")));
                t.Span(" after it.");
            });
        }));
        Assert.True(tree.Pages.Count >= 3);
        // The parts of the decoration are tagged where they appear first; their repetitions are artifacts.
        var paragraphs = tree.OfType("P").ToList();
        Assert.All(paragraphs, p => Assert.NotEmpty(p.Content));
        // Text on a z-layer is in a content stream of its own and still tagged.
        Assert.Contains(tree.MarkedContent(0), m => m.Tag == "P");
    }

    [Fact]
    public void Tagged_document_can_be_written_twice()
    {
        var doc = StandardsSample.Create(tagged: true, rows: 30);
        var first = doc.ToArray();
        var second = doc.ToArray();
        Assert.Equal(first, second);
    }

    [Fact]
    public void Section_page_numbers_work_in_a_tagged_document()
    {
        var doc = Document(col =>
        {
            col.Item().Text(t => { t.Span("The chapter is on page "); t.BeginPageNumberOfSection("chapter"); });
            col.Item().PageBreak();
            col.Item().Section("chapter").SemanticHeading1().Text("Chapter");
        });
        var tree = Tree(doc);
        Assert.Equal("P H1", tree.Root.Shape);
    }

    // ---- Errors ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Wrong_use_of_semantic_tags_is_reported()
    {
        var box = new ColumnBuilder().Item();
        Assert.Throws<ArgumentException>(() => box.SemanticTag("Heading"));
        box.SemanticHeading1();
        box.SemanticHeading1(); // the same tag again is fine
        var error = Assert.Throws<InvalidOperationException>(() => box.SemanticParagraph());
        Assert.Contains("H1", error.Message);
        Assert.Throws<InvalidOperationException>(() => box.SemanticIgnore());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColumnBuilder().Item().SemanticHeading(21));
        Assert.Throws<ArgumentException>(() => new ColumnBuilder().Item().SemanticTag("H21"));
        Assert.Throws<ArgumentException>(() => new ColumnBuilder().Item().SemanticTag("H07"));
        Assert.Throws<InvalidOperationException>(() => new ColumnBuilder().Item().SemanticIgnore().SemanticParagraph());
    }

    [Fact]
    public void Tagging_does_not_change_what_the_pages_look_like()
    {
        var plain = StandardsSample.Create().ToArray();
        var tagged = StandardsSample.Create(PdfAConformance.PdfA3A, PdfUAConformance.PdfUA1).ToArray();
        var pages = PdfRasterizer.PageCount(plain);
        Assert.Equal(pages, PdfRasterizer.PageCount(tagged));
        for (var i = 0; i < pages; i++)
            Assert.Equal(0.0, PdfRasterizer.Render(plain, i).DiffRatio(PdfRasterizer.Render(tagged, i), 2));
    }
}
