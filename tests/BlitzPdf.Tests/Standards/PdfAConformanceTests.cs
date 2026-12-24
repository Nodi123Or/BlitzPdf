using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using BlitzPdf.Pdf;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Standards;

/// <summary>PDF/A and PDF/UA: what the conformance settings add to the file and what they refuse.</summary>
public class PdfAConformanceTests
{
    private static (PdfStructure Pdf, string Catalog, string Xmp) Parse(PdfDocument doc)
    {
        var pdf = PdfStructure.Parse(doc.ToArray());
        var catalog = pdf.DictionaryOf(pdf.RootObject);
        var metadata = Regex.Match(catalog, @"/Metadata (\d+) 0 R");
        return (pdf, catalog, metadata.Success ? Encoding.UTF8.GetString(pdf.StreamData(int.Parse(metadata.Groups[1].Value))) : "");
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA2B, "2", "B", false)]
    [InlineData(PdfAConformance.PdfA2U, "2", "U", false)]
    [InlineData(PdfAConformance.PdfA2A, "2", "A", true)]
    [InlineData(PdfAConformance.PdfA3B, "3", "B", false)]
    [InlineData(PdfAConformance.PdfA3U, "3", "U", false)]
    [InlineData(PdfAConformance.PdfA3A, "3", "A", true)]
    public void PdfA_writes_metadata_output_intent_and_tags_for_level_a(PdfAConformance conformance, string part, string level, bool tagged)
    {
        var (pdf, catalog, xmp) = Parse(StandardsSample.Create(conformance, rows: 20));

        Assert.Contains($"<pdfaid:part>{part}</pdfaid:part>", xmp);
        Assert.Contains($"<pdfaid:conformance>{level}</pdfaid:conformance>", xmp);
        Assert.DoesNotContain("pdfuaid", xmp);
        Assert.Equal(tagged, catalog.Contains("/StructTreeRoot"));
        Assert.Equal(tagged, catalog.Contains("/MarkInfo<</Marked true>>"));
        Assert.DoesNotContain("/ViewerPreferences", catalog);

        // The metadata stream is not compressed and is a well-formed packet.
        var metadata = pdf.DictionaryOf(int.Parse(Regex.Match(catalog, @"/Metadata (\d+) 0 R").Groups[1].Value));
        Assert.Contains("/Type/Metadata/Subtype/XML", metadata);
        Assert.DoesNotContain("/Filter", metadata);
        Assert.StartsWith("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>", xmp);
        Assert.EndsWith("<?xpacket end=\"w\"?>", xmp);
        var rdf = System.Xml.Linq.XDocument.Parse(xmp[xmp.IndexOf("<x:xmpmeta", StringComparison.Ordinal)..xmp.IndexOf("<?xpacket end", StringComparison.Ordinal)]);
        Assert.Equal("xmpmeta", rdf.Root!.Name.LocalName);

        // The same values as in the information dictionary.
        Assert.Contains("<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">Standards sample</rdf:li></rdf:Alt></dc:title>", xmp);
        Assert.Contains("<dc:creator><rdf:Seq><rdf:li>BlitzPdf tests</rdf:li></rdf:Seq></dc:creator>", xmp);
        Assert.Contains("<dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">PDF/A &amp; PDF/UA &lt;sample&gt;</rdf:li></rdf:Alt></dc:description>", xmp);
        Assert.Contains("<pdf:Keywords>pdfa, pdfua, tagged</pdf:Keywords>", xmp);
        Assert.Contains($"<pdf:Producer>{BlitzPdfInfo.Producer}</pdf:Producer>", xmp);
        Assert.Contains("<xmp:CreatorTool>BlitzPdf.Tests</xmp:CreatorTool>", xmp);
        Assert.Contains("<xmp:CreateDate>2026-01-15T10:30:00+01:00</xmp:CreateDate>", xmp);
        Assert.Contains("<xmp:ModifyDate>2026-01-16T08:00:00Z</xmp:ModifyDate>", xmp);
        var info = pdf.DictionaryOf(pdf.InfoObject!.Value);
        Assert.Contains("/Title(Standards sample)", info);
        Assert.Contains("/CreationDate(D:20260115103000+01'00')", info);

        // Output intent with an sRGB profile.
        var intent = Regex.Match(catalog, @"/OutputIntents\[<</Type/OutputIntent/S/GTS_PDFA1/OutputConditionIdentifier\(sRGB IEC61966-2\.1\)/Info\(sRGB IEC61966-2\.1\)/DestOutputProfile (\d+) 0 R>>\]");
        Assert.True(intent.Success, catalog);
        var profileObject = int.Parse(intent.Groups[1].Value);
        Assert.Contains("/N 3", pdf.DictionaryOf(profileObject));
        Assert.Equal(IccProfile.Srgb, pdf.StreamData(profileObject));

        // Annotations are printed, the file has an identifier, and nothing is interpolated or encrypted.
        var links = pdf.FindObjects("/Subtype/Link").ToList();
        Assert.NotEmpty(links);
        Assert.All(links, link => Assert.Contains("/F 4", pdf.DictionaryOf(link)));
        Assert.Matches(@"/ID\s*\[\s*<[0-9A-F]{32}>\s*<[0-9A-F]{32}>\s*\]", pdf.Trailer);
        Assert.DoesNotContain("/Encrypt", pdf.Trailer);
        foreach (var number in pdf.Objects)
            Assert.DoesNotContain("/Interpolate true", pdf.DictionaryOf(number));

        // Every font is embedded and has a ToUnicode map.
        var fonts = pdf.FindObjects("/Type/Font/Subtype/Type0").ToList();
        Assert.NotEmpty(fonts);
        Assert.All(fonts, font => Assert.Contains("/ToUnicode ", pdf.DictionaryOf(font)));
        Assert.All(pdf.FindObjects("/Type/FontDescriptor"), d => Assert.Matches(@"/FontFile[23] \d+ 0 R", pdf.DictionaryOf(d)));
        Assert.Empty(pdf.FindObjects("/Subtype/Type1"));
    }

    [Fact]
    public void PdfUA_writes_title_display_language_tabs_and_identification()
    {
        var (pdf, catalog, xmp) = Parse(StandardsSample.Create(pdfUA: PdfUAConformance.PdfUA1, rows: 20));
        Assert.Contains("/StructTreeRoot", catalog);
        Assert.Contains("/MarkInfo<</Marked true>>", catalog);
        Assert.Contains("/ViewerPreferences<</DisplayDocTitle true>>", catalog);
        Assert.Contains("/Lang(en-US)", catalog);
        Assert.DoesNotContain("/OutputIntents", catalog);
        Assert.Contains("xmlns:pdfuaid=\"http://www.aiim.org/pdfua/ns/id/\"", xmp);
        Assert.Contains("<pdfuaid:part>1</pdfuaid:part>", xmp);
        Assert.DoesNotContain("pdfaid", xmp);
        Assert.DoesNotContain("pdfaExtension", xmp);
        Assert.Contains("<dc:title>", xmp);

        foreach (var page in pdf.FindObjects("/Type/Page/"))
        {
            var dictionary = pdf.DictionaryOf(page);
            Assert.Equal(dictionary.Contains("/Annots"), dictionary.Contains("/Tabs/S"));
            Assert.Contains("/StructParents ", dictionary);
        }
        Assert.All(pdf.FindObjects("/Subtype/Link"), link =>
        {
            Assert.Contains("/StructParent ", pdf.DictionaryOf(link));
            Assert.Matches(@"/Contents\(.+\)", pdf.DictionaryOf(link));
        });
        new TagTree(StandardsSample.Create(pdfUA: PdfUAConformance.PdfUA1, rows: 20).ToArray()).AssertConsistent();
    }

    [Fact]
    public void PdfA_and_PdfUA_together_describe_the_pdfua_schema()
    {
        var (_, catalog, xmp) = Parse(StandardsSample.Create(PdfAConformance.PdfA2A, PdfUAConformance.PdfUA1, rows: 5));
        Assert.Contains("/OutputIntents", catalog);
        Assert.Contains("/ViewerPreferences", catalog);
        Assert.Contains("<pdfaid:part>2</pdfaid:part>", xmp);
        Assert.Contains("<pdfuaid:part>1</pdfuaid:part>", xmp);
        // PDF/A knows no pdfuaid schema: it is described as an extension schema.
        Assert.Contains("<pdfaExtension:schemas><rdf:Bag>", xmp);
        Assert.Contains("<pdfaSchema:namespaceURI>http://www.aiim.org/pdfua/ns/id/</pdfaSchema:namespaceURI>", xmp);
        Assert.Contains("<pdfaProperty:name>part</pdfaProperty:name>", xmp);
        Assert.Single(Regex.Matches(xmp, "<pdfaExtension:schemas>"));
    }

    [Fact]
    public void PdfUA_requires_title_and_language()
    {
        var doc = new PdfDocument { PdfUA = PdfUAConformance.PdfUA1 };
        doc.AddPage(page => page.Content.Text("x"));
        var error = Assert.Throws<InvalidOperationException>(() => doc.ToArray());
        Assert.Contains("Info.Title", error.Message);
        doc.Info.Title = "Title";
        error = Assert.Throws<InvalidOperationException>(() => doc.ToArray());
        Assert.Contains("Info.Language", error.Message);
        doc.Info.Language = "en";
        Assert.NotEmpty(doc.ToArray());
    }

    [Fact]
    public void PdfUA_requires_alternative_text_for_figures()
    {
        PdfDocument Create(PdfUAConformance conformance)
        {
            var doc = new PdfDocument { PdfUA = conformance, Tagged = true, Info = { Title = "Title", Language = "en" } };
            doc.AddPage(page => page.Content.Column(col =>
            {
                col.Item().Text("first page");
                col.Item().PageBreak();
                col.Item().SemanticTag("Figure").Height(20).Placeholder();
            }));
            return doc;
        }
        var error = Assert.Throws<InvalidOperationException>(() => Create(PdfUAConformance.PdfUA1).ToArray());
        Assert.Contains("alternative text", error.Message);
        Assert.Contains("page 2", error.Message);
        Assert.Contains("Placeholder", error.Message);
        // Without PDF/UA a figure without a description is allowed.
        Assert.NotEmpty(Create(PdfUAConformance.None).ToArray());
    }

    [Fact]
    public void Standard_fonts_are_refused_under_PdfA_and_PdfUA()
    {
        using var plain = new PdfDocumentWriter(Stream.Null);
        Assert.NotNull(plain.GetStandardFont(StandardFont.Helvetica));

        using var archive = new PdfDocumentWriter(Stream.Null) { Standards = new PdfStandards { PdfAPart = 2 } };
        var error = Assert.Throws<InvalidOperationException>(() => archive.GetStandardFont(StandardFont.Helvetica));
        Assert.Contains("embedded", error.Message);

        using var accessible = new PdfDocumentWriter(Stream.Null) { Standards = new PdfStandards { PdfUA = true } };
        Assert.Throws<InvalidOperationException>(() => accessible.GetStandardFont(StandardFont.Courier));
    }

    [Fact]
    public void Srgb_profile_is_a_valid_icc_v2_matrix_profile()
    {
        var profile = IccProfile.Srgb;
        Assert.Same(profile, IccProfile.Srgb);
        Assert.Equal(profile.Length, (int)BinaryPrimitives.ReadUInt32BigEndian(profile));
        Assert.Equal(0, profile.Length % 4);
        Assert.Equal(0x02100000u, BinaryPrimitives.ReadUInt32BigEndian(profile.AsSpan(8)));
        Assert.Equal("mntrRGB XYZ ", Encoding.ASCII.GetString(profile, 12, 12));
        Assert.Equal("acsp", Encoding.ASCII.GetString(profile, 36, 4));
        // The illuminant of the profile connection space is D50.
        Assert.Equal(0x0000F6D6u, BinaryPrimitives.ReadUInt32BigEndian(profile.AsSpan(68)));
        Assert.Equal(0x00010000u, BinaryPrimitives.ReadUInt32BigEndian(profile.AsSpan(72)));
        Assert.Equal(0x0000D32Du, BinaryPrimitives.ReadUInt32BigEndian(profile.AsSpan(76)));

        var count = (int)BinaryPrimitives.ReadUInt32BigEndian(profile.AsSpan(128));
        var tags = new Dictionary<string, (int Offset, int Size)>();
        for (var i = 0; i < count; i++)
        {
            var entry = profile.AsSpan(132 + i * 12);
            var (offset, size) = ((int)BinaryPrimitives.ReadUInt32BigEndian(entry[4..]), (int)BinaryPrimitives.ReadUInt32BigEndian(entry[8..]));
            Assert.True(offset >= 132 + count * 12 && offset % 4 == 0 && offset + size <= profile.Length);
            tags.Add(Encoding.ASCII.GetString(entry[..4]), (offset, size));
        }
        Assert.Equal(["bTRC", "bXYZ", "cprt", "desc", "gTRC", "gXYZ", "rTRC", "rXYZ", "wtpt"], tags.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("desc", Encoding.ASCII.GetString(profile, tags["desc"].Offset, 4));
        Assert.Equal("sRGB IEC61966-2.1", Encoding.ASCII.GetString(profile, tags["desc"].Offset + 12, 17));
        Assert.Equal("text", Encoding.ASCII.GetString(profile, tags["cprt"].Offset, 4));
        foreach (var name in new[] { "wtpt", "rXYZ", "gXYZ", "bXYZ" })
            Assert.Equal("XYZ ", Encoding.ASCII.GetString(profile, tags[name].Offset, 4));
        Assert.Equal(tags["rTRC"], tags["gTRC"]);
        Assert.Equal(tags["rTRC"], tags["bTRC"]);

        // The curve is the sRGB transfer function: 0 → 0, 1 → 1, mid grey ≈ 0.214.
        var curve = profile.AsSpan(tags["rTRC"].Offset);
        Assert.Equal("curv", Encoding.ASCII.GetString(curve[..4]));
        var points = (int)BinaryPrimitives.ReadUInt32BigEndian(curve[8..]);
        Assert.Equal(1024, points);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(curve[12..]));
        Assert.Equal(65535, BinaryPrimitives.ReadUInt16BigEndian(curve[(12 + (points - 1) * 2)..]));
        Assert.Equal(0.2140, BinaryPrimitives.ReadUInt16BigEndian(curve[(12 + 512 * 2)..]) / 65535.0, 2);

        // The primaries add up to the D50 white point.
        double Sum(int component) => new[] { "rXYZ", "gXYZ", "bXYZ" }.Sum(t => BinaryPrimitives.ReadInt32BigEndian(profile.AsSpan(tags[t].Offset + 8 + component * 4)) / 65536.0);
        Assert.Equal(0.9642, Sum(0), 3);
        Assert.Equal(1.0, Sum(1), 3);
        Assert.Equal(0.8249, Sum(2), 3);
    }

    [Fact]
    public void Merged_document_keeps_the_conformance_of_the_first()
    {
        var first = StandardsSample.Create(PdfAConformance.PdfA3A, PdfUAConformance.PdfUA1, attachment: true, rows: 5);
        var second = new PdfDocument();
        second.AddPage(page => page.Content.Text("appended"));
        var merged = PdfDocument.Merge(first, second);
        Assert.Equal(PdfAConformance.PdfA3A, merged.PdfA);
        Assert.Equal(PdfUAConformance.PdfUA1, merged.PdfUA);
        var (_, catalog, xmp) = Parse(merged);
        Assert.Contains("/StructTreeRoot", catalog);
        Assert.Contains("/EmbeddedFiles", catalog);
        Assert.Contains("fx:ConformanceLevel", xmp);
    }

    [Fact]
    public void Character_without_a_glyph_is_refused_under_PdfA_and_PdfUA()
    {
        static PdfDocument Create(PdfAConformance conformance)
        {
            var doc = new PdfDocument { PdfA = conformance };
            doc.AddPage(page => page.Content.Text("Latin and \u4E2D\u6587"));
            return doc;
        }
        var error = Assert.Throws<InvalidOperationException>(() => Create(PdfAConformance.PdfA2B).ToArray());
        Assert.Contains("no glyph", error.Message);
        Assert.Contains("Lato", error.Message);
        Assert.NotEmpty(Create(PdfAConformance.None).ToArray());
    }
}
