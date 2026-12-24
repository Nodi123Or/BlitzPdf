using BlitzPdf.Templates;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Templates;

/// <summary>The features added to the box model, text and tables, used from XML templates.</summary>
public class TemplateFeatureTests
{
    private const string Everything = """
        <document language="en-GB" size="10" image-dpi="150" image-quality="high">
          <styles>
            <color name="brand" value="#1565C0" />
            <style name="card" radius="6" shadow="0 2 4 #40000000" padding="6" background="white" />
          </styles>
          <page size="A5" margin="20" restart-page-numbers="true">
            <backdrop><box margin="10" border="0.5 brand" radius="8" /></backdrop>
            <foreground><text align="right bottom" margin="6" size="6" color="#80FF0000">DRAFT</text></foreground>
            <header>
              <text show-on="not-first" size="7">continued</text>
            </header>
            <content spacing="6">
              <text section="intro" font="Lato, Noto Sans">Intro <a href="https://example.com" underline="true" decoration-color="brand">a link</a>,
                H<span position="sub">2</span>O, x<span position="super">2</span>,
                <span text-background="#FFF59D" overline="true" decoration-style="wavy">marked</span>
                <inline width="8" height="8" background="brand" inline-align="middle" /> and <a section="details">details</a>
                on page <section-page section="details" /> of <section-page section="details" show="end" format="roman" />.</text>
              <text max-lines="2" ellipsis=" …" paragraph-spacing="4" first-line-indent="12" word-spacing="0.1" break-anywhere="false" direction="ltr" font-features="liga -kern">{long}</text>
              <box style="card" background-gradient="90 #E3F2FD #FFFFFF" border="1" border-gradient="brand #90CAF9" border-align="inside" keep-together="true">
                <text>Card</text>
              </box>
              <layers>
                <layer background="#EEEEEE" radius-top-left="4" />
                <layer primary="true" padding="4"><text>Primary</text></layer>
                <layer z-index="2" align="right top"><box width="6" height="6" background="brand" /></layer>
              </layers>
              <decoration>
                <before><text bold="true">Before</text></before>
                <content><text>Decorated</text></content>
                <after><text show-once="true" size="7">after</text></after>
              </decoration>
              <multi-column columns="2" column-spacing="10" balance="true">
                <text>{long}</text>
              </multi-column>
              <inlined spacing="4" distribute="center" line-align="middle">
                <foreach item="tag" in="tags">
                  <text padding="2 6" radius="8" background="#E0E0E0">{tag}</text>
                </foreach>
              </inlined>
              <box content-direction="rtl"><text align="start">rtl</text></box>
              <row>
                <col width="40"><box rotate="-8" offset="2 2" scale="0.9" flip="none"><text>tilted</text></box></col>
                <col width="20"><text turn="left">side</text></col>
                <col><box aspect-ratio="4" extend="horizontal" background="#FAFAFA"><placeholder label="chart" /></box></col>
              </row>
              <line thickness="1" dash="3 2" color="brand" />
              <line thickness="2" gradient="brand #FFFFFF" />
              <table columns="40, *, 60" extend-last-cells="false" section="details" ensure-space="60">
                <thead><td>#</td><td>Name</td><td>Sum</td></thead>
                <tfoot><td colspan="2">Total</td><td align="right">6</td></tfoot>
                <td rowspan="2">A</td><td>one</td><td>1</td>
                <td>two</td><td>2</td>
                <td row="3" column="2" colspan="2">placed</td>
              </table>
              <image src="{photo}" fit="cover" width="60" height="30" capture="photo" debug-name="photo" />
              <box height="20" stop-paging="true"><box scale-to-fit="true"><text>{long}</text></box></box>
              <text debug="area">debugged</text>
            </content>
            <footer>
              <text text-align="end"><page-number format="000" /> / <total-pages format="ROMAN" /></text>
            </footer>
          </page>
        </document>
        """;

    private static readonly object Data = new
    {
        @long = string.Join(" ", Enumerable.Range(0, 60).Select(i => $"word{i}")),
        tags = new[] { "alpha", "beta", "gamma" },
        photo = Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"),
    };

    [Fact]
    public void Template_with_all_new_features_renders()
    {
        var template = PdfTemplate.Parse(Everything, AppContext.BaseDirectory);
        var document = template.CreateDocument(Data);
        var trace = new List<TextTrace>();
        using var ms = new MemoryStream();
        document.WriteTo(ms, trace);
        var pdf = ms.ToArray();

        var text = PdfRasterizer.PageText(pdf, 0);
        Assert.Contains("on page 1 of i.", text.Replace("\r\n", " ", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains(trace, t => t.Text == "001");
        Assert.Contains(trace, t => t.Text == "I");
        Assert.Contains(trace, t => t.Text == "DRAFT");
        Assert.Contains(trace, t => t.Text == "placed");
        Assert.Contains(trace, t => t.Text == "Total");
        Assert.Contains(trace, t => t.Text == "gamma");
        Assert.DoesNotContain(trace, t => t.Text == "continued");
        Assert.Single(document.CapturedPositions["photo"]);

        var structure = PdfStructure.Parse(pdf);
        Assert.Contains("/Lang(en-GB)", structure.DictionaryOf(structure.RootObject), StringComparison.Ordinal);
        Assert.Equal(2, structure.FindObjects("/Subtype/Link").Count());
    }

    [Fact]
    public void Template_with_all_new_features_is_valid_against_the_schema()
    {
        var set = new System.Xml.Schema.XmlSchemaSet();
        set.Add(null, Path.Combine(AppContext.BaseDirectory, "schemas", "blitzpdf.xsd"));
        set.Compile();
        var errors = new List<string>();
        var settings = new System.Xml.XmlReaderSettings { ValidationType = System.Xml.ValidationType.Schema, Schemas = set };
        settings.ValidationEventHandler += (_, e) => errors.Add($"{e.Exception.LineNumber}: {e.Message}");
        using (var reader = System.Xml.XmlReader.Create(new StringReader(Everything), settings))
            while (reader.Read()) { }
        Assert.Empty(errors);
    }

    [Fact]
    public void Every_common_attribute_is_declared_in_the_schema()
    {
        var xsd = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schemas", "blitzpdf.xsd"));
        foreach (var name in AttributeParsers.BoxAttributes.Concat(AttributeParsers.TextAttributes))
            Assert.True(xsd.Contains($"<xs:attribute name=\"{name}\"", StringComparison.Ordinal), $"The schema does not declare '{name}'.");
    }

    [Theory]
    [InlineData("<text turn=\"sideways\">x</text>", "turn")]
    [InlineData("<text shadow=\"1\">x</text>", "shadow")]
    [InlineData("<text background-gradient=\"#fff\">x</text>", "background-gradient")]
    [InlineData("<text show-on=\"sometimes\">x</text>", "show-on")]
    [InlineData("<text font-features=\"ligatures\">x</text>", "font-features")]
    [InlineData("<layers><box /></layers>", "layer")]
    [InlineData("<text><a>x</a></text>", "href")]
    public void Invalid_values_are_template_errors(string body, string expected)
    {
        var xml = $"<document><page><content>{body}</content></page></document>";
        var ex = Assert.Throws<TemplateException>(() => PdfTemplate.Parse(xml));
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }
}
