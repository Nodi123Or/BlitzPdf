using System.Text;
using System.Xml.Linq;
using BlitzPdf.Operations;

namespace BlitzPdf.Tests.Operations;

/// <summary>Attachments and XMP metadata.</summary>
public sealed class PdfOperationDocumentTests
{
    private static Dictionary<string, PdfDict> AttachmentsOf(byte[] pdf, string? password = null)
    {
        var reader = new PdfReader(pdf, password);
        return NameTree.Read(reader.Catalog.GetDict("Names")?.GetDict("EmbeddedFiles"))
            .ToDictionary(e => PdfText.Decode(e.Key), e => (PdfDict)e.Value.Resolve());
    }

    private static byte[] Content(PdfDict fileSpec) => fileSpec.GetDict("EF")!.GetStm("F")!.Decode();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Attachment_is_embedded_with_its_properties(bool objectStreams)
    {
        var data = Encoding.UTF8.GetBytes("<invoice><total>100.00</total></invoice>");
        var created = new DateTimeOffset(2026, 2, 3, 4, 5, 6, TimeSpan.FromHours(2));
        var result = PdfOperation.Load(Ops.Pdf(2))
            .AddAttachment(new AttachmentOptions
            {
                Key = "factur-x.xml",
                Data = data,
                Description = "Račun – XML",
                MimeType = "text/xml",
                CreationDate = created,
                ModificationDate = created.AddDays(1),
                Relationship = AttachmentRelationship.Alternative,
            })
            .UseObjectStreams(objectStreams)
            .ToArray();
        Assert.Equal(Ops.Labels("Page", 1, 2), Ops.Texts(result));

        var spec = Assert.Single(AttachmentsOf(result)).Value;
        Assert.Equal("Filespec", spec.GetName("Type"));
        Assert.Equal("factur-x.xml", PdfText.Decode(spec.GetBytes("F")));
        Assert.Equal("factur-x.xml", PdfText.Decode(spec.GetBytes("UF")));
        Assert.Equal("Račun – XML", PdfText.Decode(spec.GetBytes("Desc")));
        Assert.Equal("Alternative", spec.GetName("AFRelationship"));
        var stream = spec.GetDict("EF")!.GetStm("F")!;
        Assert.Equal("EmbeddedFile", stream.Dict.GetName("Type"));
        Assert.Equal("text/xml", stream.Dict.GetName("Subtype"));
        var parameters = stream.Dict.GetDict("Params")!;
        Assert.Equal(data.Length, parameters.GetInt("Size"));
        Assert.Equal("D:20260203040506+02'00'", Encoding.ASCII.GetString(parameters.GetBytes("CreationDate")!));
        Assert.Equal("D:20260204040506+02'00'", Encoding.ASCII.GetString(parameters.GetBytes("ModDate")!));
        Assert.Equal(System.Security.Cryptography.MD5.HashData(data), parameters.GetBytes("CheckSum"));
        Assert.Equal(data, stream.Decode());

        // The document lists it as an associated file.
        var reader = new PdfReader(result, null);
        var associated = reader.Catalog.GetArr("AF")!;
        var listed = NameTree.Read(reader.Catalog.GetDict("Names")!.GetDict("EmbeddedFiles")).Single().Value;
        Assert.Same(listed, Assert.Single(associated.Items));
        if (!objectStreams)
            Assert.Contains("/Subtype/text#2Fxml", Ops.Latin1(result));
    }

    [Fact]
    public void Attachments_from_files_take_name_and_dates_from_the_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"blitzpdf-attachment-{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllText(path, "a;b\n1;2\n");
            var result = PdfOperation.Load(Ops.Pdf(1)).AddAttachment(new AttachmentOptions { FilePath = path }).ToArray();
            var (key, spec) = Assert.Single(AttachmentsOf(result));
            Assert.Equal(Path.GetFileName(path), key);
            Assert.Equal(Path.GetFileName(path), PdfText.Decode(spec.GetBytes("UF")));
            Assert.Equal("Unspecified", spec.GetName("AFRelationship"));
            Assert.Equal("a;b\n1;2\n", Encoding.UTF8.GetString(Content(spec)));
            Assert.NotNull(spec.GetDict("EF")!.GetStm("F")!.Dict.GetDict("Params")!.GetBytes("ModDate"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Attachments_with_the_same_key_are_replaced_or_rejected()
    {
        var operation = PdfOperation.Load(Ops.Pdf(1))
            .AddAttachment(new AttachmentOptions { Key = "a.txt", Data = "one"u8.ToArray() })
            .AddAttachment(new AttachmentOptions { Key = "b.txt", Data = "two"u8.ToArray() })
            .AddAttachment(new AttachmentOptions { Key = "a.txt", Data = "three"u8.ToArray() });
        var error = Assert.Throws<PdfOperationException>(() =>
            operation.AddAttachment(new AttachmentOptions { Key = "b.txt", Data = "four"u8.ToArray(), Replace = false }));
        Assert.Contains("b.txt", error.Message);

        var result = operation.ToArray();
        var attachments = AttachmentsOf(result);
        Assert.Equal(["a.txt", "b.txt"], attachments.Keys.Order());
        Assert.Equal("three", Encoding.ASCII.GetString(Content(attachments["a.txt"])));
        Assert.Equal("two", Encoding.ASCII.GetString(Content(attachments["b.txt"])));
        Assert.Equal(2, new PdfReader(result, null).Catalog.GetArr("AF")!.Count);
        Assert.DoesNotContain("one", attachments.Values.Select(v => Encoding.ASCII.GetString(Content(v))));

        // An attachment added to a file that already has some.
        var more = PdfOperation.Load(result).AddAttachment(new AttachmentOptions { Key = "Ünïcode ✓.bin", Data = [1, 2, 3] }).ToArray();
        var all = AttachmentsOf(more);
        Assert.Equal(3, all.Count);
        Assert.Equal([1, 2, 3], Content(all["Ünïcode ✓.bin"]));
        Assert.Equal("Ünïcode ✓.bin", PdfText.Decode(all["Ünïcode ✓.bin"].GetBytes("UF")));
    }

    [Fact]
    public void Many_attachments_form_a_sorted_name_tree()
    {
        var operation = PdfOperation.Load(Ops.Pdf(1));
        for (var i = 199; i >= 0; i--)
            operation.AddAttachment(new AttachmentOptions { Key = $"file-{i:000}.txt", Data = Encoding.ASCII.GetBytes($"content {i}") });
        var result = operation.ToArray();
        var reader = new PdfReader(result, null);
        var tree = reader.Catalog.GetDict("Names")!.GetDict("EmbeddedFiles")!;
        Assert.NotNull(tree.GetArr("Kids"));
        var entries = NameTree.Read(tree);
        Assert.Equal(Enumerable.Range(0, 200).Select(i => $"file-{i:000}.txt"), entries.Select(e => PdfText.Decode(e.Key)));
        Assert.Equal("content 137", Encoding.ASCII.GetString(Content((PdfDict)entries[137].Value.Resolve())));
        // Every leaf states the range of its keys.
        var kids = tree.GetArr("Kids")!;
        for (var i = 0; i < kids.Count; i++)
        {
            var leaf = (PdfDict)kids[i];
            var names = leaf.GetArr("Names")!;
            Assert.Equal(((PdfStr)names[0]).Value, ((PdfStr)leaf.GetArr("Limits")![0]).Value);
            Assert.Equal(((PdfStr)names[names.Count - 2]).Value, ((PdfStr)leaf.GetArr("Limits")![1]).Value);
        }
    }

    [Fact]
    public void Attachments_survive_encryption_and_page_operations()
    {
        var data = Enumerable.Range(0, 5000).Select(i => (byte)(i * 31)).ToArray();
        var result = PdfOperation.Load(Ops.Pdf(3))
            .AddAttachment(new AttachmentOptions { Key = "data.bin", Data = data })
            .TakePages("2")
            .Encrypt(new EncryptionOptions { UserPassword = "pw" })
            .ToArray();
        Assert.Equal(data, Content(AttachmentsOf(result, "pw")["data.bin"]));
        Assert.Equal(["Page 2"], Ops.Texts(result, "pw"));
    }

    [Fact]
    public void Attachment_needs_content_and_a_name()
    {
        var operation = PdfOperation.Load(Ops.Pdf(1));
        Assert.Throws<ArgumentException>(() => operation.AddAttachment(new AttachmentOptions { Key = "x" }));
        Assert.Throws<ArgumentException>(() => operation.AddAttachment(new AttachmentOptions { Data = [1] }));
        Assert.Throws<ArgumentNullException>(() => operation.AddAttachment(null!));
    }

    // ---------------------------------------------------------------- XMP

    private const string Fragment = """
        <rdf:Description rdf:about="" xmlns:fx="urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#">
          <fx:DocumentType>INVOICE</fx:DocumentType>
          <fx:DocumentFileName>factur-x.xml</fx:DocumentFileName>
        </rdf:Description>
        """;

    private static string Xmp(byte[] pdf)
    {
        var stream = new PdfReader(pdf, null).Catalog.GetStm("Metadata")!;
        Assert.Equal("Metadata", stream.Dict.GetName("Type"));
        Assert.Equal("XML", stream.Dict.GetName("Subtype"));
        Assert.False(stream.Dict.Contains("Filter")); // not compressed
        return Encoding.UTF8.GetString(stream.Decode());
    }

    [Fact]
    public void Metadata_is_created_from_the_information_dictionary()
    {
        var result = PdfOperation.Load(Ops.Pdf(1)).ExtendMetadata(Fragment).ToArray();
        var xmp = Xmp(result);
        Assert.Contains(xmp, Encoding.UTF8.GetString(result)); // readable in the file as it is
        Assert.StartsWith("<?xpacket begin=\"\uFEFF\"", xmp);
        Assert.EndsWith("<?xpacket end=\"w\"?>", xmp);

        var xml = XDocument.Parse(xmp);
        XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        XNamespace xmpNs = "http://ns.adobe.com/xap/1.0/";
        XNamespace pdfNs = "http://ns.adobe.com/pdf/1.3/";
        XNamespace fx = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#";
        var descriptions = xml.Descendants(rdf + "Description").ToList();
        Assert.Equal(2, descriptions.Count);
        Assert.Equal("Operations <test>", xml.Descendants(dc + "title").Single().Value);
        Assert.Equal("BlitzPdf", xml.Descendants(dc + "creator").Single().Value);
        Assert.Equal("2026-03-01T10:30:00+01:00", xml.Descendants(xmpNs + "CreateDate").Single().Value);
        Assert.StartsWith("BlitzPdf", xml.Descendants(pdfNs + "Producer").Single().Value);
        Assert.Equal("INVOICE", descriptions[1].Element(fx + "DocumentType")!.Value);
        Assert.Equal(["Page 1"], Ops.Texts(result));
    }

    [Fact]
    public void Existing_metadata_is_extended()
    {
        var first = PdfOperation.Load(Ops.Pdf(1)).ExtendMetadata(Fragment).ToArray();
        var second = PdfOperation.Load(first)
            .ExtendMetadata("<rdf:Description rdf:about=\"\" xmlns:ex=\"http://example.org/\"><ex:Second>2</ex:Second></rdf:Description>")
            .ExtendMetadata("<rdf:Description rdf:about=\"\" xmlns:ex=\"http://example.org/\"><ex:Third>3</ex:Third></rdf:Description>")
            .ToArray();
        var xml = XDocument.Parse(Xmp(second));
        XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        XNamespace ex = "http://example.org/";
        Assert.Equal(4, xml.Descendants(rdf + "Description").Count());
        Assert.Equal("2", xml.Descendants(ex + "Second").Single().Value);
        Assert.Equal("3", xml.Descendants(ex + "Third").Single().Value);
        Assert.Single(xml.Descendants(rdf + "RDF"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Ops.Latin1(PdfOperation.Load(second).UseObjectStreams(false).ToArray()), "/Type/Metadata"));
    }

    [Fact]
    public void Compressed_metadata_of_other_producers_is_read()
    {
        const string packet = "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:format>application/pdf</dc:format></rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>";
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R/Metadata 5 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R]/Count 1{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "Hello");
        pdf.Stream(5, "/Type/Metadata/Subtype/XML/Filter/FlateDecode", PdfOperationLayerTests.Zlib(Encoding.UTF8.GetBytes(packet)));
        var result = PdfOperation.Load(pdf.Finish()).ExtendMetadata(Fragment).ToArray();
        var xmp = Xmp(result);
        Assert.Contains("<dc:format>application/pdf</dc:format>", xmp);
        Assert.Contains("<fx:DocumentType>INVOICE</fx:DocumentType>", xmp);
        XDocument.Parse(xmp);
    }

    [Fact]
    public void Metadata_without_rdf_cannot_be_extended()
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R/Metadata 5 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R]/Count 1{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "Hello");
        pdf.Stream(5, "/Type/Metadata/Subtype/XML", "<not-xmp/>");
        var operation = PdfOperation.Load(pdf.Finish());
        Assert.Throws<PdfOperationException>(() => operation.ExtendMetadata(Fragment));
        Assert.Throws<ArgumentNullException>(() => operation.ExtendMetadata(null!));
    }
}
