using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace BlitzPdf.Pdf;

/// <summary>A file embedded in the document (see <see cref="PdfDocument.AddAttachment(AttachmentOptions)"/>), with its content resolved.</summary>
internal sealed record EmbeddedFile(string Key, string FileName, byte[] Data, string? Description, string? MimeType,
    DateTimeOffset? Created, DateTimeOffset? Modified, AttachmentRelationship Relationship);

/// <summary>
/// What a document needs beyond pages for PDF/A, PDF/UA, attachments and XMP metadata. It exists only for a document
/// that asks for one of them (<see cref="PdfDocumentWriter.Standards"/> is null otherwise).
/// </summary>
internal sealed class PdfStandards
{
    /// <summary>PDF/A part: 0 = none, 2 or 3.</summary>
    public int PdfAPart { get; init; }

    /// <summary>PDF/A conformance level: <c>B</c>, <c>U</c> or <c>A</c>.</summary>
    public char PdfALevel { get; init; } = 'B';

    /// <summary>PDF/UA-1.</summary>
    public bool PdfUA { get; init; }

    public IReadOnlyList<EmbeddedFile>? Attachments { get; init; }

    /// <summary>Complete <c>rdf:Description</c> elements added to the XMP packet.</summary>
    public IReadOnlyList<string>? XmpFragments { get; init; }

    /// <summary><c>rdf:li</c> elements of <c>pdfaExtension:schemas</c> that describe custom XMP properties.</summary>
    public IReadOnlyList<string>? ExtensionSchemas { get; init; }

    /// <summary>Fonts must be embedded and annotations printable.</summary>
    public bool IsStrict => PdfAPart != 0 || PdfUA;

    private bool WritesMetadata => IsStrict || XmpFragments is { Count: > 0 };

    private PdfRef _metadata;
    private PdfRef _profile;
    private List<(byte[] Key, PdfRef Spec)>? _files;

    /// <summary>Writes the objects the catalog refers to (before the catalog itself).</summary>
    public void WriteObjects(PdfWriter w, PdfMetadata info)
    {
        var b = w.Out;
        if (WritesMetadata)
        {
            _metadata = w.Allocate();
            // Not compressed (and so never encrypted or packed): PDF/A requires the packet to be readable as it is.
            w.WriteStream(_metadata, Encoding.UTF8.GetBytes(Xmp(info)), "/Type/Metadata/Subtype/XML"u8, compress: false);
        }
        if (PdfAPart != 0)
        {
            _profile = w.Allocate();
            w.WriteStream(_profile, IccProfile.Srgb, "/N 3"u8);
        }
        if (Attachments is { Count: > 0 } attachments)
        {
            _files = new List<(byte[], PdfRef)>(attachments.Count);
            using var entries = new ByteBuffer(256);
            foreach (var file in attachments)
            {
                entries.Clear();
                entries.Write("/Type/EmbeddedFile/Subtype"u8);
                entries.WriteName(string.IsNullOrEmpty(file.MimeType) ? "application/octet-stream" : file.MimeType);
                entries.Write("/Params<</Size "u8);
                entries.WriteInt(file.Data.Length);
                if (file.Created is { } created)
                {
                    entries.Write("/CreationDate"u8);
                    entries.WriteDate(created);
                }
                if (file.Modified is { } modified)
                {
                    entries.Write("/ModDate"u8);
                    entries.WriteDate(modified);
                }
                entries.Write("/CheckSum"u8);
                entries.WriteHexString(MD5.HashData(file.Data));
                entries.Write(">>"u8);
                var stream = w.Allocate();
                w.WriteStream(stream, file.Data, entries.WrittenSpan);

                var spec = w.Allocate();
                w.BeginObject(spec);
                b.Write("<</Type/Filespec/F"u8);
                b.WriteTextString(file.FileName);
                b.Write("/UF"u8);
                b.WriteTextString(file.FileName);
                if (!string.IsNullOrEmpty(file.Description))
                {
                    b.Write("/Desc"u8);
                    b.WriteTextString(file.Description);
                }
                b.Write("/AFRelationship/"u8);
                b.WriteAscii(file.Relationship.ToString());
                b.Write("/EF<</F "u8);
                b.WriteRef(stream);
                b.Write("/UF "u8);
                b.WriteRef(stream);
                b.Write(">>>>"u8);
                w.EndObject();

                entries.Clear();
                entries.WriteTextString(file.Key);
                _files.Add((entries.ToArray(), spec));
            }
            // A name tree is ordered by the bytes of its keys.
            _files.Sort((x, y) => x.Key.AsSpan().SequenceCompareTo(y.Key));
        }
    }

    /// <summary>Writes the entries of the catalog dictionary.</summary>
    public void WriteCatalogEntries(ByteBuffer b)
    {
        if (!_metadata.IsNull)
        {
            b.Write("/Metadata "u8);
            b.WriteRef(_metadata);
        }
        if (!_profile.IsNull)
        {
            b.Write("/OutputIntents[<</Type/OutputIntent/S/GTS_PDFA1/OutputConditionIdentifier(sRGB IEC61966-2.1)/Info(sRGB IEC61966-2.1)/DestOutputProfile "u8);
            b.WriteRef(_profile);
            b.Write(">>]"u8);
        }
        if (PdfUA)
            b.Write("/ViewerPreferences<</DisplayDocTitle true>>"u8);
        if (_files is { } files)
        {
            b.Write("/Names<</EmbeddedFiles<</Names["u8);
            foreach (var (key, spec) in files)
            {
                b.Write(key);
                b.Write((byte)' ');
                b.WriteRef(spec);
                b.Write((byte)' ');
            }
            b.Write("]>>>>/AF["u8);
            for (var i = 0; i < files.Count; i++)
            {
                if (i > 0)
                    b.Write((byte)' ');
                b.WriteRef(files[i].Spec);
            }
            b.Write((byte)']');
        }
    }

    // ---- XMP --------------------------------------------------------------------------------------------------

    private const string PdfUaSchema =
        "<rdf:li rdf:parseType=\"Resource\">\n" +
        "<pdfaSchema:schema>PDF/UA Universal Accessibility Schema</pdfaSchema:schema>\n" +
        "<pdfaSchema:namespaceURI>http://www.aiim.org/pdfua/ns/id/</pdfaSchema:namespaceURI>\n" +
        "<pdfaSchema:prefix>pdfuaid</pdfaSchema:prefix>\n" +
        "<pdfaSchema:property><rdf:Seq>\n" +
        "<rdf:li rdf:parseType=\"Resource\">\n" +
        "<pdfaProperty:name>part</pdfaProperty:name>\n" +
        "<pdfaProperty:valueType>Integer</pdfaProperty:valueType>\n" +
        "<pdfaProperty:category>internal</pdfaProperty:category>\n" +
        "<pdfaProperty:description>Indicates which part of ISO 14289 the document conforms to</pdfaProperty:description>\n" +
        "</rdf:li>\n" +
        "</rdf:Seq></pdfaSchema:property>\n" +
        "</rdf:li>\n";

    /// <summary>The XMP packet: the entries of the information dictionary, the conformance claims and the extra fragments.</summary>
    internal string Xmp(PdfMetadata info)
    {
        var sb = new StringBuilder(2048);
        sb.Append("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n");
        sb.Append("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n");
        sb.Append("<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n");
        sb.Append("<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\"");
        if (PdfAPart != 0)
            sb.Append(" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\"");
        if (PdfUA)
            sb.Append(" xmlns:pdfuaid=\"http://www.aiim.org/pdfua/ns/id/\"");
        sb.Append(">\n");
        if (!string.IsNullOrEmpty(info.Title))
            sb.Append("<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">").Append(Escape(info.Title)).Append("</rdf:li></rdf:Alt></dc:title>\n");
        if (!string.IsNullOrEmpty(info.Author))
            sb.Append("<dc:creator><rdf:Seq><rdf:li>").Append(Escape(info.Author)).Append("</rdf:li></rdf:Seq></dc:creator>\n");
        if (!string.IsNullOrEmpty(info.Subject))
            sb.Append("<dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">").Append(Escape(info.Subject)).Append("</rdf:li></rdf:Alt></dc:description>\n");
        if (!string.IsNullOrEmpty(info.Keywords))
            sb.Append("<pdf:Keywords>").Append(Escape(info.Keywords)).Append("</pdf:Keywords>\n");
        if (!string.IsNullOrEmpty(info.Producer))
            sb.Append("<pdf:Producer>").Append(Escape(info.Producer)).Append("</pdf:Producer>\n");
        if (!string.IsNullOrEmpty(info.Creator))
            sb.Append("<xmp:CreatorTool>").Append(Escape(info.Creator)).Append("</xmp:CreatorTool>\n");
        if (info.CreationDate is { } created)
            sb.Append("<xmp:CreateDate>").Append(Date(created)).Append("</xmp:CreateDate>\n");
        if (info.ModifiedDate is { } modified)
            sb.Append("<xmp:ModifyDate>").Append(Date(modified)).Append("</xmp:ModifyDate>\n");
        if (PdfAPart != 0)
        {
            sb.Append("<pdfaid:part>").Append(PdfAPart).Append("</pdfaid:part>\n");
            sb.Append("<pdfaid:conformance>").Append(PdfALevel).Append("</pdfaid:conformance>\n");
        }
        if (PdfUA)
            sb.Append("<pdfuaid:part>1</pdfuaid:part>\n");
        sb.Append("</rdf:Description>\n");

        // Properties outside the schemas PDF/A knows must be described (ISO 19005-2, 6.6.2.3): all in one bag.
        var schemas = new StringBuilder();
        if (PdfUA && PdfAPart != 0)
            schemas.Append(PdfUaSchema);
        if (ExtensionSchemas is { } extensions)
            foreach (var schema in extensions)
                schemas.Append(schema.Trim()).Append('\n');

        var fragments = new StringBuilder();
        if (XmpFragments is { } extra)
            foreach (var fragment in extra)
                fragments.Append(fragment.Trim()).Append('\n');

        if (schemas.Length > 0)
        {
            // A fragment that brings its own schema descriptions gets ours added to its bag (a property may occur once).
            var text = fragments.ToString();
            var own = text.IndexOf("<pdfaExtension:schemas", StringComparison.Ordinal);
            var bag = own < 0 ? -1 : text.IndexOf("<rdf:Bag>", own, StringComparison.Ordinal);
            if (bag >= 0)
            {
                fragments.Insert(bag + "<rdf:Bag>".Length, "\n" + schemas);
            }
            else
            {
                sb.Append("<rdf:Description rdf:about=\"\" xmlns:pdfaExtension=\"http://www.aiim.org/pdfa/ns/extension/\" xmlns:pdfaSchema=\"http://www.aiim.org/pdfa/ns/schema#\" xmlns:pdfaProperty=\"http://www.aiim.org/pdfa/ns/property#\">\n");
                sb.Append("<pdfaExtension:schemas><rdf:Bag>\n").Append(schemas).Append("</rdf:Bag></pdfaExtension:schemas>\n");
                sb.Append("</rdf:Description>\n");
            }
        }
        sb.Append(fragments);
        sb.Append("</rdf:RDF>\n");
        sb.Append("</x:xmpmeta>\n");
        sb.Append("<?xpacket end=\"w\"?>");
        return sb.ToString();
    }

    private static string Date(DateTimeOffset date) =>
        date.Offset == TimeSpan.Zero
            ? date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : date.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    internal static string Escape(string text)
    {
        // Control characters and halves of surrogate pairs are not allowed in XML, not even escaped.
        if (!text.All(XmlConvert.IsXmlChar))
        {
            var valid = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (XmlConvert.IsXmlChar(text[i]))
                    valid.Append(text[i]);
                else if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i]))
                    valid.Append(text[i]).Append(text[++i]);
            }
            text = valid.ToString();
        }
        if (text.AsSpan().IndexOfAny('&', '<', '>') < 0)
            return text;
        return text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
    }
}

/// <summary>
/// The sRGB colour space as an ICC profile (version 2.1, matrix/TRC), made in code: the output intent of PDF/A
/// documents. About 2.6 kB; built once.
/// </summary>
internal static class IccProfile
{
    private static byte[]? s_srgb;

    public static byte[] Srgb => s_srgb ??= BuildSrgb();

    private static byte[] BuildSrgb()
    {
        const string description = "sRGB IEC61966-2.1";
        const string copyright = "No copyright, use freely";

        // Tag data, each padded to 4 bytes. The three curves share one table.
        var desc = new byte[Pad(90 + description.Length + 1)];
        "desc"u8.CopyTo(desc);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(8), (uint)description.Length + 1);
        Encoding.ASCII.GetBytes(description, desc.AsSpan(12));
        // then: Unicode language code and count (0), ScriptCode code and count (0), 67 bytes of Macintosh description

        var cprt = new byte[Pad(8 + copyright.Length + 1)];
        "text"u8.CopyTo(cprt);
        Encoding.ASCII.GetBytes(copyright, cprt.AsSpan(8));

        // D50-adapted primaries of sRGB (Bradford), and the media white point (D50, as in the PCS).
        var wtpt = Xyz(0.9642, 1.0, 0.8249);
        var red = Xyz(0.43607, 0.22249, 0.01392);
        var green = Xyz(0.38515, 0.71687, 0.09708);
        var blue = Xyz(0.14307, 0.06061, 0.71410);

        const int points = 1024;
        var curve = new byte[Pad(12 + points * 2)];
        "curv"u8.CopyTo(curve);
        BinaryPrimitives.WriteUInt32BigEndian(curve.AsSpan(8), points);
        for (var i = 0; i < points; i++)
        {
            var v = i / (double)(points - 1);
            var linear = v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            BinaryPrimitives.WriteUInt16BigEndian(curve.AsSpan(12 + i * 2), (ushort)Math.Round(linear * 65535));
        }

        (string Signature, byte[] Data)[] tags =
        [
            ("desc", desc), ("cprt", cprt), ("wtpt", wtpt), ("rXYZ", red), ("gXYZ", green), ("bXYZ", blue),
            ("rTRC", curve), ("gTRC", curve), ("bTRC", curve),
        ];

        var offset = 128 + 4 + tags.Length * 12;
        var size = offset + desc.Length + cprt.Length + wtpt.Length * 4 + curve.Length;
        var profile = new byte[size];
        var p = profile.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(p, (uint)size);
        BinaryPrimitives.WriteUInt32BigEndian(p[8..], 0x02100000); // version 2.1
        "mntr"u8.CopyTo(p[12..]);
        "RGB "u8.CopyTo(p[16..]);
        "XYZ "u8.CopyTo(p[20..]);
        // Creation date (fixed, so that equal documents are equal files): 1998-02-09, the date of the sRGB standard profile.
        BinaryPrimitives.WriteUInt16BigEndian(p[24..], 1998);
        BinaryPrimitives.WriteUInt16BigEndian(p[26..], 2);
        BinaryPrimitives.WriteUInt16BigEndian(p[28..], 9);
        BinaryPrimitives.WriteUInt16BigEndian(p[30..], 6);
        BinaryPrimitives.WriteUInt16BigEndian(p[32..], 49);
        "acsp"u8.CopyTo(p[36..]);
        // Rendering intent 0 (perceptual); the illuminant of the profile connection space is D50.
        BinaryPrimitives.WriteInt32BigEndian(p[68..], Fixed(0.9642));
        BinaryPrimitives.WriteInt32BigEndian(p[72..], Fixed(1.0));
        BinaryPrimitives.WriteInt32BigEndian(p[76..], Fixed(0.8249));

        BinaryPrimitives.WriteUInt32BigEndian(p[128..], (uint)tags.Length);
        var entry = 132;
        byte[]? previous = null;
        var previousOffset = 0;
        foreach (var (signature, data) in tags)
        {
            var at = offset;
            if (ReferenceEquals(data, previous))
                at = previousOffset; // the shared curve
            else
            {
                data.CopyTo(p[offset..]);
                offset += data.Length;
            }
            Encoding.ASCII.GetBytes(signature, p[entry..]);
            BinaryPrimitives.WriteUInt32BigEndian(p[(entry + 4)..], (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(p[(entry + 8)..], (uint)data.Length);
            entry += 12;
            previous = data;
            previousOffset = at;
        }
        return profile;

        static int Pad(int length) => (length + 3) & ~3;

        static int Fixed(double value) => (int)Math.Round(value * 65536);

        static byte[] Xyz(double x, double y, double z)
        {
            var data = new byte[20];
            "XYZ "u8.CopyTo(data);
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), Fixed(x));
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), Fixed(y));
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), Fixed(z));
            return data;
        }
    }
}
