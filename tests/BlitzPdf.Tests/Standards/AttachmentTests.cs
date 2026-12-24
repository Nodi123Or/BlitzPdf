using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Standards;

/// <summary>Attachments, extra XMP metadata and Factur-X / ZUGFeRD in documents BlitzPdf generates.</summary>
public class AttachmentTests
{
    private static PdfDocument Simple(PdfAConformance conformance = PdfAConformance.None)
    {
        var doc = new PdfDocument { PdfA = conformance, Info = { Title = "Attachments" } };
        doc.AddPage(page => page.Content.Text("A document with attachments."));
        return doc;
    }

    private static (PdfStructure Pdf, string Catalog, string Xmp) Parse(PdfDocument doc)
    {
        var pdf = PdfStructure.Parse(doc.ToArray());
        var catalog = pdf.DictionaryOf(pdf.RootObject);
        var metadata = Regex.Match(catalog, @"/Metadata (\d+) 0 R");
        return (pdf, catalog, metadata.Success ? Encoding.UTF8.GetString(pdf.StreamData(int.Parse(metadata.Groups[1].Value))) : "");
    }

    /// <summary>The file specifications of the name tree, by key.</summary>
    private static Dictionary<string, int> Files(string catalog) =>
        Regex.Matches(Regex.Match(catalog, @"/Names<</EmbeddedFiles<</Names\[([^\]]*)\]>>>>").Groups[1].Value, @"\(([^)]*)\) (\d+) 0 R")
            .ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value));

    [Fact]
    public void Attachment_is_written_with_file_specification_and_parameters()
    {
        var data = Encoding.UTF8.GetBytes("a;b;c\n1;2;3\n");
        var modified = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        var doc = Simple();
        doc.AddAttachment(new AttachmentOptions
        {
            FileName = "data.csv", Data = data, MimeType = "text/csv", Description = "The data (CSV)",
            Relationship = AttachmentRelationship.Data, ModificationDate = modified, CreationDate = modified.AddDays(-1),
        });
        doc.AddAttachment("b.bin", [1, 2, 3], "application/x-test");
        doc.AddAttachment("a.txt", "hello"u8.ToArray(), "text/plain", relationship: AttachmentRelationship.Supplement);

        var (pdf, catalog, xmp) = Parse(doc);
        Assert.Equal("", xmp); // attachments alone need no XMP metadata
        var files = Files(catalog);
        Assert.Equal(["a.txt", "b.bin", "data.csv"], files.Keys); // a name tree is sorted
        Assert.Equal(3, Regex.Matches(Regex.Match(catalog, @"/AF\[([^\]]*)\]").Groups[1].Value, @"\d+ 0 R").Count);
        Assert.Contains($"{files["data.csv"]} 0 R", Regex.Match(catalog, @"/AF\[([^\]]*)\]").Groups[1].Value);

        var spec = pdf.DictionaryOf(files["data.csv"]);
        Assert.StartsWith("<</Type/Filespec/F(data.csv)/UF(data.csv)/Desc(The data \\(CSV\\))/AFRelationship/Data/EF<</F ", spec);
        var ef = Regex.Match(spec, @"/EF<</F (\d+) 0 R/UF (\d+) 0 R>>");
        Assert.Equal(ef.Groups[1].Value, ef.Groups[2].Value);
        var stream = int.Parse(ef.Groups[1].Value);
        var dictionary = pdf.DictionaryOf(stream);
        Assert.Contains("/Type/EmbeddedFile/Subtype/text#2Fcsv", dictionary);
        Assert.Contains($"/Params<</Size {data.Length}/CreationDate(D:20260303050607Z)/ModDate(D:20260304050607Z)/CheckSum<{Convert.ToHexString(MD5.HashData(data))}>>>", dictionary);
        Assert.Equal(data, pdf.StreamData(stream));

        Assert.Contains("/AFRelationship/Unspecified", pdf.DictionaryOf(files["b.bin"]));
        Assert.Contains("/Subtype/application#2Fx-test", pdf.DictionaryOf(int.Parse(Regex.Match(pdf.DictionaryOf(files["b.bin"]), @"/EF<</F (\d+)").Groups[1].Value)));
        Assert.Contains("/AFRelationship/Supplement", pdf.DictionaryOf(files["a.txt"]));
        Assert.Equal(1, PdfRasterizer.PageCount(doc.ToArray()));
    }

    [Fact]
    public void Attachment_from_a_file_takes_its_name_and_dates()
    {
        var path = Path.Combine(Path.GetTempPath(), $"blitzpdf-attachment-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "from a file");
        try
        {
            var doc = Simple();
            doc.AddAttachment(new AttachmentOptions { FilePath = path, MimeType = "text/plain" });
            File.Delete(path); // the file was read when it was added
            var (pdf, catalog, _) = Parse(doc);
            var spec = pdf.DictionaryOf(Assert.Single(Files(catalog)).Value);
            Assert.Contains($"/F({Path.GetFileName(path)})", spec);
            var stream = int.Parse(Regex.Match(spec, @"/EF<</F (\d+)").Groups[1].Value);
            Assert.Equal("from a file", Encoding.UTF8.GetString(pdf.StreamData(stream)));
            Assert.Contains("/ModDate(D:", pdf.DictionaryOf(stream));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Attachment_with_the_same_key_replaces_or_fails()
    {
        var doc = Simple();
        doc.AddAttachment("a.txt", "one"u8.ToArray());
        // Without a media type the file is application/octet-stream.
        Assert.Contains("/Type/EmbeddedFile/Subtype/application#2Foctet-stream/Params", Encoding.Latin1.GetString(doc.ToArray()));
        doc.AddAttachment("a.txt", "two"u8.ToArray(), "text/plain");
        var (pdf, catalog, _) = Parse(doc);
        var spec = pdf.DictionaryOf(Assert.Single(Files(catalog)).Value);
        Assert.Equal("two", Encoding.UTF8.GetString(pdf.StreamData(int.Parse(Regex.Match(spec, @"/EF<</F (\d+)").Groups[1].Value))));

        var error = Assert.Throws<InvalidOperationException>(() => doc.AddAttachment(new AttachmentOptions { FileName = "a.txt", Data = [1], Replace = false }));
        Assert.Contains("a.txt", error.Message);
        Assert.Throws<ArgumentException>(() => doc.AddAttachment(new AttachmentOptions { FileName = "x" }));
        Assert.Throws<ArgumentException>(() => doc.AddAttachment(new AttachmentOptions { Data = [1] }));
    }

    [Fact]
    public void Non_ascii_file_name_is_a_unicode_text_string()
    {
        var doc = Simple();
        doc.AddAttachment("račun.xml", "<x/>"u8.ToArray(), "text/xml");
        var (pdf, catalog, _) = Parse(doc);
        const string name = "<FEFF00720061010D0075006E002E0078006D006C>";
        var spec = int.Parse(Regex.Match(catalog, @"/EmbeddedFiles<</Names\[" + name + @" (\d+) 0 R").Groups[1].Value);
        Assert.Contains($"/F{name}/UF{name}", pdf.DictionaryOf(spec));
    }

    [Fact]
    public void PdfA2_allows_only_pdf_attachments()
    {
        var doc = Simple(PdfAConformance.PdfA2B);
        doc.AddAttachment("invoice.xml", "<x/>"u8.ToArray(), "text/xml");
        var error = Assert.Throws<InvalidOperationException>(() => doc.ToArray());
        Assert.Contains("PDF/A-2", error.Message);
        Assert.Contains("invoice.xml", error.Message);

        doc.PdfA = PdfAConformance.PdfA3B;
        Assert.Contains("/EmbeddedFiles", Parse(doc).Catalog);

        var withPdf = Simple(PdfAConformance.PdfA2U);
        withPdf.AddAttachment("other.pdf", Simple(PdfAConformance.PdfA2B).ToArray(), "application/pdf");
        Assert.Contains("/EmbeddedFiles", Parse(withPdf).Catalog);
    }

    [Fact]
    public void Extra_metadata_is_merged_into_the_packet()
    {
        const string fragment = """
            <rdf:Description rdf:about="" xmlns:my="http://example.com/ns/my/1.0/">
              <my:Order>4711</my:Order>
            </rdf:Description>
            """;
        var doc = Simple();
        doc.ExtendMetadata(fragment);
        var (pdf, catalog, xmp) = Parse(doc);
        Assert.DoesNotContain("/OutputIntents", catalog); // metadata alone does not make a PDF/A file
        Assert.DoesNotContain("pdfaid", xmp);
        Assert.Contains("<my:Order>4711</my:Order>", xmp);
        Assert.Contains("<dc:title>", xmp);
        Assert.True(xmp.IndexOf("<my:Order>", StringComparison.Ordinal) < xmp.IndexOf("</rdf:RDF>", StringComparison.Ordinal));
        System.Xml.Linq.XDocument.Parse(xmp[xmp.IndexOf("<x:xmpmeta", StringComparison.Ordinal)..xmp.IndexOf("<?xpacket end", StringComparison.Ordinal)]);
        Assert.Throws<ArgumentException>(() => doc.ExtendMetadata(" "));
        _ = pdf;
    }

    [Fact]
    public void Extension_schemas_of_a_fragment_and_of_the_library_share_one_bag()
    {
        const string fragment = """
            <rdf:Description rdf:about="" xmlns:pdfaExtension="http://www.aiim.org/pdfa/ns/extension/" xmlns:pdfaSchema="http://www.aiim.org/pdfa/ns/schema#" xmlns:pdfaProperty="http://www.aiim.org/pdfa/ns/property#">
            <pdfaExtension:schemas><rdf:Bag>
            <rdf:li rdf:parseType="Resource"><pdfaSchema:schema>Mine</pdfaSchema:schema><pdfaSchema:namespaceURI>http://example.com/ns/my/1.0/</pdfaSchema:namespaceURI><pdfaSchema:prefix>my</pdfaSchema:prefix></rdf:li>
            </rdf:Bag></pdfaExtension:schemas>
            </rdf:Description>
            """;
        var doc = Simple();
        doc.ExtendMetadata(fragment);
        doc.AddFacturX(StandardsSample.InvoiceXml);
        var xmp = Parse(doc).Xmp;
        Assert.Single(Regex.Matches(xmp, "<pdfaExtension:schemas>"));
        Assert.Contains("<pdfaSchema:schema>Mine</pdfaSchema:schema>", xmp);
        Assert.Contains("<pdfaSchema:schema>Factur-X PDFA Extension Schema</pdfaSchema:schema>", xmp);
        System.Xml.Linq.XDocument.Parse(xmp[xmp.IndexOf("<x:xmpmeta", StringComparison.Ordinal)..xmp.IndexOf("<?xpacket end", StringComparison.Ordinal)]);
    }

    [Theory]
    [InlineData(FacturXProfile.Minimum, "factur-x.xml", "MINIMUM", "Data", "1.0")]
    [InlineData(FacturXProfile.BasicWL, "factur-x.xml", "BASIC WL", "Data", "1.0")]
    [InlineData(FacturXProfile.Basic, "factur-x.xml", "BASIC", "Alternative", "1.0")]
    [InlineData(FacturXProfile.EN16931, "factur-x.xml", "EN 16931", "Alternative", "1.0")]
    [InlineData(FacturXProfile.Extended, "factur-x.xml", "EXTENDED", "Alternative", "1.0")]
    [InlineData(FacturXProfile.XRechnung, "xrechnung.xml", "XRECHNUNG", "Alternative", "3.0")]
    public void FacturX_attaches_the_invoice_and_describes_it_in_the_metadata(FacturXProfile profile, string fileName, string level, string relationship, string version)
    {
        var doc = Simple();
        doc.AddFacturX(StandardsSample.InvoiceXml, profile);
        Assert.Equal(PdfAConformance.PdfA3B, doc.PdfA);

        var (pdf, catalog, xmp) = Parse(doc);
        var spec = pdf.DictionaryOf(Assert.Single(Files(catalog), f => f.Key == fileName).Value);
        Assert.Contains($"/F({fileName})/UF({fileName})", spec);
        Assert.Contains($"/AFRelationship/{relationship}", spec);
        var stream = int.Parse(Regex.Match(spec, @"/EF<</F (\d+)").Groups[1].Value);
        Assert.Contains("/Subtype/text#2Fxml", pdf.DictionaryOf(stream));
        Assert.Equal(StandardsSample.InvoiceXml, pdf.StreamData(stream));
        Assert.Contains("/AF[", catalog);

        Assert.Contains("<pdfaid:part>3</pdfaid:part>", xmp);
        Assert.Contains("<pdfaid:conformance>B</pdfaid:conformance>", xmp);
        Assert.Contains("xmlns:fx=\"urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#\"", xmp);
        Assert.Contains("<fx:DocumentType>INVOICE</fx:DocumentType>", xmp);
        Assert.Contains($"<fx:DocumentFileName>{fileName}</fx:DocumentFileName>", xmp);
        Assert.Contains($"<fx:Version>{version}</fx:Version>", xmp);
        Assert.Contains($"<fx:ConformanceLevel>{level}</fx:ConformanceLevel>", xmp);

        // The schema of the fx properties is described, as PDF/A requires for namespaces it does not know.
        Assert.Contains("<pdfaExtension:schemas>", xmp);
        Assert.Contains("<pdfaSchema:namespaceURI>urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#</pdfaSchema:namespaceURI>", xmp);
        Assert.Contains("<pdfaSchema:prefix>fx</pdfaSchema:prefix>", xmp);
        foreach (var property in new[] { "DocumentFileName", "DocumentType", "Version", "ConformanceLevel" })
            Assert.Contains($"<pdfaProperty:name>{property}</pdfaProperty:name>", xmp);
        System.Xml.Linq.XDocument.Parse(xmp[xmp.IndexOf("<x:xmpmeta", StringComparison.Ordinal)..xmp.IndexOf("<?xpacket end", StringComparison.Ordinal)]);
    }

    [Fact]
    public void FacturX_keeps_a_chosen_PdfA3_level_and_can_be_set_again()
    {
        var doc = Simple(PdfAConformance.PdfA3U);
        doc.AddFacturX(StandardsSample.InvoiceXml, FacturXProfile.Basic);
        doc.AddFacturX(StandardsSample.InvoiceXml, FacturXProfile.Extended, version: "1.0", relationship: AttachmentRelationship.Source);
        Assert.Equal(PdfAConformance.PdfA3U, doc.PdfA);
        var (pdf, catalog, xmp) = Parse(doc);
        var spec = pdf.DictionaryOf(Assert.Single(Files(catalog)).Value);
        Assert.Contains("/AFRelationship/Source", spec);
        Assert.Single(Regex.Matches(xmp, "<fx:ConformanceLevel>"));
        Assert.Contains("<fx:ConformanceLevel>EXTENDED</fx:ConformanceLevel>", xmp);
        Assert.Single(Regex.Matches(xmp, "<pdfaSchema:prefix>fx</pdfaSchema:prefix>"));

        var archive = Simple(PdfAConformance.PdfA2A);
        archive.AddFacturX(StandardsSample.InvoiceXml);
        Assert.Equal(PdfAConformance.PdfA3B, archive.PdfA);
    }
}
