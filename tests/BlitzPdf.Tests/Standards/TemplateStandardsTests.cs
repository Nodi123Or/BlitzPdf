using System.Text;
using System.Text.RegularExpressions;
using BlitzPdf.Templates;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Standards;

/// <summary>Conformance, semantic tags and attachments in XML templates.</summary>
public class TemplateStandardsTests
{
    private const string Template = """
        <document title="Template" language="en" conformance="pdfa-3a pdfua-1">
          <attachment src="{csv}" name="data.csv" mime="text/csv" relationship="data" description="The rows" />
          <if test="{hasInvoice}">
            <attachment src="{invoice}" factur-x="basic-wl" />
          </if>
          <page size="A5" margin="30">
            <content>
              <column spacing="6">
                <text semantic="h1" size="18">Heading</text>
                <text>A paragraph.</text>
                <text lang="de">Ein Absatz.</text>
                <column semantic="list">
                  <row semantic="list-item">
                    <col width="12"><text semantic="list-label">1.</text></col>
                    <col width="*"><text semantic="list-body">First</text></col>
                  </row>
                </column>
                <box width="40" height="20" background="#336699" alt="A blue box" />
                <box width="40" height="20" background="#993333" />
                <text artifact="true">decoration</text>
                <text semantic="Note">A note</text>
                <table columns="*, *">
                  <thead><td>Name</td><td>Value</td></thead>
                  <tr><td header-scope="row">a</td><td>1</td></tr>
                </table>
              </column>
            </content>
          </page>
        </document>
        """;

    private static readonly Dictionary<string, object?> Variables = new()
    {
        ["csv"] = "a;b\n1;2\n"u8.ToArray(),
        ["invoice"] = StandardsSample.InvoiceXml,
        ["hasInvoice"] = true,
    };

    [Fact]
    public void Template_sets_conformance_tags_and_attachments()
    {
        var doc = PdfTemplate.Parse(Template).CreateDocument(null, Variables);
        Assert.Equal(PdfAConformance.PdfA3A, doc.PdfA);
        Assert.Equal(PdfUAConformance.PdfUA1, doc.PdfUA);

        var tree = new TagTree(doc.ToArray());
        tree.AssertConsistent();
        Assert.Equal("H1 P P L Figure Note Table", tree.Root.Shape);
        Assert.Equal("de", tree.Root.Children[2].Lang);
        Assert.Equal("Lbl LBody", tree.Single("LI").Shape);
        Assert.Equal("A blue box", tree.Single("Figure").Alt);
        Assert.Equal("TH TD", tree.Single("TBody").Children[0].Shape);
        Assert.Contains("/Scope/Row", tree.Single("TBody").Children[0].Children[0].Dictionary);
        Assert.Equal(2, tree.OfType("TH").Count(th => th.Dictionary.Contains("/Scope/Column")));

        Assert.Contains("/OutputIntents", tree.Catalog);
        Assert.Contains("/ViewerPreferences<</DisplayDocTitle true>>", tree.Catalog);
        Assert.Contains("(data.csv)", tree.Catalog);
        Assert.Contains("(factur-x.xml)", tree.Catalog);
        var xmp = Encoding.UTF8.GetString(tree.Pdf.StreamData(int.Parse(Regex.Match(tree.Catalog, @"/Metadata (\d+) 0 R").Groups[1].Value)));
        Assert.Contains("<pdfaid:part>3</pdfaid:part>", xmp);
        Assert.Contains("<pdfaid:conformance>A</pdfaid:conformance>", xmp);
        Assert.Contains("<pdfuaid:part>1</pdfuaid:part>", xmp);
        Assert.Contains("<fx:ConformanceLevel>BASIC WL</fx:ConformanceLevel>", xmp);

        var files = Regex.Matches(tree.Catalog, @"\(([^)]*)\) (\d+) 0 R").ToDictionary(m => m.Groups[1].Value, m => tree.Pdf.DictionaryOf(int.Parse(m.Groups[2].Value)));
        Assert.Contains("/Desc(The rows)/AFRelationship/Data", files["data.csv"]);
        Assert.Contains("/AFRelationship/Data", files["factur-x.xml"]);
    }

    [Fact]
    public void Template_without_conformance_is_a_plain_document()
    {
        var xml = Template.Replace(" conformance=\"pdfa-3a pdfua-1\"", "", StringComparison.Ordinal);
        var doc = PdfTemplate.Parse(xml).CreateDocument(null, new Dictionary<string, object?> { ["csv"] = new byte[] { 1 }, ["hasInvoice"] = false });
        Assert.Equal(PdfAConformance.None, doc.PdfA);
        Assert.False(doc.Tagged);
        var pdf = PdfStructure.Parse(doc.ToArray());
        var catalog = pdf.DictionaryOf(pdf.RootObject);
        Assert.DoesNotContain("/StructTreeRoot", catalog);
        Assert.DoesNotContain("/OutputIntents", catalog);
        Assert.Contains("(data.csv)", catalog);
        Assert.DoesNotContain("factur-x", catalog);

        var tagged = PdfTemplate.Parse(xml.Replace("<document ", "<document tagged=\"true\" outline-from-headings=\"false\" ", StringComparison.Ordinal))
            .CreateDocument(null, new Dictionary<string, object?> { ["csv"] = new byte[] { 1 }, ["hasInvoice"] = false });
        Assert.True(tagged.Tagged);
        Assert.False(tagged.OutlineFromHeadings);
        var tree = new TagTree(tagged.ToArray());
        tree.AssertConsistent();
        Assert.DoesNotContain("/Outlines", tree.Catalog);
    }

    [Fact]
    public void Attachment_from_a_file_next_to_the_template()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"blitzpdf-template-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "notes");
            File.WriteAllText(Path.Combine(folder, "doc.blitzpdf.xml"),
                "<document><attachment src=\"notes.txt\" mime=\"text/plain\" /><page><content><text>x</text></content></page></document>");
            var pdf = PdfStructure.Parse(PdfTemplate.Load(Path.Combine(folder, "doc.blitzpdf.xml")).CreateDocument().ToArray());
            Assert.Contains("(notes.txt)", pdf.DictionaryOf(pdf.RootObject));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("<document conformance=\"pdfa-4\"><page><content><text>x</text></content></page></document>", "pdfa-3b")]
    [InlineData("<document tagged=\"maybe\"><page><content><text>x</text></content></page></document>", "tagged")]
    [InlineData("<document><attachment name=\"a\" /><page><content><text>x</text></content></page></document>", "src")]
    [InlineData("<document><attachment src=\"a\" relationship=\"friend\" /><page><content><text>x</text></content></page></document>", "relationship")]
    [InlineData("<document><attachment src=\"a\" factur-x=\"gold\" /><page><content><text>x</text></content></page></document>", "factur-x")]
    [InlineData("<document><page><content><text header-scope=\"diagonal\">x</text></content></page></document>", "header-scope")]
    public void Invalid_values_are_template_errors(string xml, string expected)
    {
        var error = Assert.Throws<TemplateException>(() => PdfTemplate.Parse(xml));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Errors_at_rendering_have_the_place_in_the_template()
    {
        var missingName = PdfTemplate.Parse("<document><attachment src=\"{data}\" /><page><content><text>x</text></content></page></document>");
        var error = Assert.Throws<TemplateException>(() => missingName.CreateDocument(null, new Dictionary<string, object?> { ["data"] = new byte[] { 1 } }));
        Assert.Contains("name", error.Message);

        var unknownTag = PdfTemplate.Parse("<document><page><content><text semantic=\"heading\">x</text></content></page></document>");
        error = Assert.Throws<TemplateException>(() => unknownTag.CreateDocument());
        Assert.Contains("heading", error.Message);
    }
}
