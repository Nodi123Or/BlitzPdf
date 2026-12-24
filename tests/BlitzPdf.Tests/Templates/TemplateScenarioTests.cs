using System.Text.Json;
using BlitzPdf.Data;
using BlitzPdf.Images;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Templates;

/// <summary>
/// The template (<c>samples/*.blitzpdf.xml</c>) and the C# API (<c>tests/BlitzPdf.Tests/Samples</c>) describe the same document:
/// the PDF must be BYTE-IDENTICAL (fixed date), and the Shops template works with POCO, JSON and XLSX data.
/// </summary>
public sealed class TemplateScenarioTests
{
    private const string SourceName = "shops.xlsx";

    internal static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name, name + ".blitzpdf.xml");

    private static readonly Dictionary<string, object?> ShopsVariables = new()
    {
        ["source"] = SourceName,
        ["now"] = SampleData.FixedDate,
        ["generator"] = "BlitzPdf",
    };

    private static List<SampleShop> Shops(int factor = 1)
    {
        var shops = JsonSerializer.Deserialize<List<ShopRow>>(File.ReadAllText(TestFiles.Data("shops.json")))!
            .Select(s => new SampleShop(s.Name, s.Website, s.Category, s.Products, s.Note)).ToList();
        return [.. Enumerable.Repeat(shops, factor).SelectMany(x => x)];
    }

    private static byte[] ApiShops(List<SampleShop> shops) =>
        ShopsDocument.Create(shops, SourceName, SampleData.FixedDate).ToArray();

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public void Shops_template_matches_csharp_api(int factor)
    {
        var shops = Shops(factor);
        var template = PdfTemplate.Load(Sample("shops"));
        var pdf = template.CreateDocument(new { shops }, ShopsVariables).ToArray();
        Assert.Equal(ApiShops(shops), pdf);
    }

    [Fact]
    public void Shops_template_from_json_and_xlsx()
    {
        var expected = ApiShops(Shops());
        var template = PdfTemplate.Load(Sample("shops"));

        using var json = JsonDocument.Parse($"{{\"shops\": {File.ReadAllText(TestFiles.Data("shops.json"))}}}");
        Assert.Equal(expected, template.CreateDocument(json.RootElement, ShopsVariables).ToArray());

        var xlsx = XlsxReader.Read(Path.Combine(AppContext.BaseDirectory, "TestData", "shops.xlsx"), new XlsxOptions { Trim = true })
            .Rename(("Shop", "Name"), ("Web page", "Website"), ("What they sell", "Products"), ("Remark", "Note"))
            .Where(r => r["Name"] is not null);
        Assert.Equal(expected, template.CreateDocument(new Dictionary<string, object?> { ["shops"] = xlsx }, ShopsVariables).ToArray());
    }

    [Fact]
    public void Invoice_template_matches_csharp_api()
    {
        var invoice = SampleData.Invoice();
        var logo = Image.FromBytes(SampleImages.Logo());
        var expected = InvoiceDocument.Create(invoice, logo).ToArray();

        var pdf = PdfTemplate.Load(Sample("invoice"))
            .CreateDocument(new { invoice }, new Dictionary<string, object?> { ["logo"] = logo, ["now"] = SampleData.FixedDate })
            .ToArray();
        Assert.Equal(expected, pdf);
    }

    [Fact]
    public void Report_template_matches_csharp_api()
    {
        var report = SampleData.Report();
        var figure = Image.FromBytes(SampleImages.Figure());
        var expected = ReportDocument.Create(report, figure).ToArray();

        var pdf = PdfTemplate.Load(Sample("report"))
            .CreateDocument(new { report }, new Dictionary<string, object?> { ["figure"] = figure })
            .ToArray();
        Assert.Equal(expected, pdf);
    }

    [Fact]
    public void Template_is_reusable_and_thread_safe()
    {
        var template = PdfTemplate.Load(Sample("shops"));
        var shops = Shops();
        var expected = ApiShops(shops);
        var results = new byte[8][];
        Parallel.For(0, results.Length, i => results[i] = template.CreateDocument(new { shops }, ShopsVariables).ToArray());
        Assert.All(results, r => Assert.Equal(expected, r));
    }
}

public sealed class TemplateSchemaTests
{
    private static System.Xml.Schema.XmlSchemaSet Schema()
    {
        var set = new System.Xml.Schema.XmlSchemaSet();
        set.Add(null, Path.Combine(AppContext.BaseDirectory, "schemas", "blitzpdf.xsd"));
        set.Compile();
        return set;
    }

    [Theory]
    [InlineData("shops")]
    [InlineData("invoice")]
    [InlineData("report")]
    [InlineData("label")]
    [InlineData("dashboard")]
    public void Samples_are_valid_against_xsd(string name)
    {
        var errors = new List<string>();
        var settings = new System.Xml.XmlReaderSettings { ValidationType = System.Xml.ValidationType.Schema, Schemas = Schema() };
        settings.ValidationEventHandler += (_, e) => errors.Add($"{e.Exception.LineNumber}: {e.Message}");
        using (var reader = System.Xml.XmlReader.Create(TemplateScenarioTests.Sample(name), settings))
            while (reader.Read()) { }
        Assert.Empty(errors);
    }

    [Fact]
    public void Documentation_templates_are_valid_against_xsd()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "BlitzPdf.slnx")))
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Repository root not found.");
        var snippets = Directory.GetFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories)
            .SelectMany(BlitzPdf.Docs.DocSnippets.Read)
            .Where(s => s.Kind == "template")
            .ToList();
        Assert.NotEmpty(snippets);
        var errors = new List<string>();
        foreach (var snippet in snippets)
        {
            var settings = new System.Xml.XmlReaderSettings { ValidationType = System.Xml.ValidationType.Schema, Schemas = Schema() };
            settings.ValidationEventHandler += (_, e) => errors.Add($"{snippet}, line {e.Exception.LineNumber}: {e.Message}");
            using var reader = System.Xml.XmlReader.Create(new StringReader(snippet.Code), settings);
            while (reader.Read()) { }
        }
        Assert.Empty(errors);
    }

    [Fact]
    public void Xsd_rejects_unknown_attribute()
    {
        var errors = new List<string>();
        var settings = new System.Xml.XmlReaderSettings { ValidationType = System.Xml.ValidationType.Schema, Schemas = Schema() };
        settings.ValidationEventHandler += (_, e) => errors.Add(e.Message);
        using (var reader = System.Xml.XmlReader.Create(new StringReader("<document><page><content><text paddding=\"1\">x</text></content></page></document>"), settings))
            while (reader.Read()) { }
        Assert.Contains(errors, e => e.Contains("paddding"));
    }
}
