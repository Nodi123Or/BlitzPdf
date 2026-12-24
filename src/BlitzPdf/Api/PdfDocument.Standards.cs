using BlitzPdf.Pdf;

namespace BlitzPdf;

/// <summary>PDF/A (ISO 19005) conformance of a document: a file made for long-term archiving.</summary>
public enum PdfAConformance
{
    /// <summary>The document is not a PDF/A file (default).</summary>
    None,

    /// <summary>PDF/A-2b: the visual appearance is preserved.</summary>
    PdfA2B,

    /// <summary>PDF/A-2u: like 2b, and all text can be extracted as Unicode.</summary>
    PdfA2U,

    /// <summary>PDF/A-2a: like 2u, and the document is tagged (see <see cref="PdfDocument.Tagged"/>).</summary>
    PdfA2A,

    /// <summary>PDF/A-3b: like 2b, and any file may be attached (e.g. the XML of an e-invoice).</summary>
    PdfA3B,

    /// <summary>PDF/A-3u: like 3b, and all text can be extracted as Unicode.</summary>
    PdfA3U,

    /// <summary>PDF/A-3a: like 3u, and the document is tagged.</summary>
    PdfA3A,
}

/// <summary>PDF/UA (ISO 14289) conformance of a document: a file that is accessible to assistive technology.</summary>
public enum PdfUAConformance
{
    /// <summary>The document does not claim PDF/UA conformance (default).</summary>
    None,

    /// <summary>PDF/UA-1.</summary>
    PdfUA1,
}

/// <summary>The profile of a Factur-X / ZUGFeRD invoice: how much of the invoice its XML carries.</summary>
public enum FacturXProfile
{
    /// <summary>MINIMUM: the totals only.</summary>
    Minimum,

    /// <summary>BASIC WL: the document level without lines.</summary>
    BasicWL,

    /// <summary>BASIC.</summary>
    Basic,

    /// <summary>EN 16931 (formerly COMFORT): the European standard for e-invoices.</summary>
    EN16931,

    /// <summary>EXTENDED.</summary>
    Extended,

    /// <summary>XRECHNUNG: the German CIUS; the attached file is named <c>xrechnung.xml</c>.</summary>
    XRechnung,
}

public sealed partial class PdfDocument
{
    private List<EmbeddedFile>? _attachments;
    private List<string>? _xmpFragments;
    private List<string>? _xmpSchemas;

    /// <summary>
    /// PDF/A conformance. The document then gets XMP metadata with the conformance claim and an sRGB output intent,
    /// and what the standard forbids is an error when the document is written (a font that is not embedded, a file
    /// attached to PDF/A-2 that is not a PDF). Levels 2a and 3a also make the document tagged. Can be combined with
    /// <see cref="PdfUA"/>.
    /// <para>
    /// The library writes colours as DeviceRGB/DeviceGray, which the sRGB output intent covers; a CMYK JPEG image is
    /// embedded as it is and is not valid in such a file.
    /// </para>
    /// </summary>
    public PdfAConformance PdfA { get; set; }

    /// <summary>
    /// PDF/UA conformance: the document is tagged (see <see cref="Tagged"/>), and <see cref="DocumentInfo.Title"/> and
    /// <see cref="DocumentInfo.Language"/> are required. Every figure needs alternative text
    /// (<see cref="Box.SemanticImage"/>); an image without it is treated as decoration. The meaning of the tags
    /// (a real reading order, headings that are headings) is up to the author. Can be combined with <see cref="PdfA"/>.
    /// </summary>
    public PdfUAConformance PdfUA { get; set; }

    /// <summary>
    /// The PDF is tagged: it carries its logical structure (headings, paragraphs, lists, tables, figures) for screen
    /// readers, reflow and text export, as described by the <c>Semantic…</c> methods of <see cref="Box"/>. PDF/UA and
    /// PDF/A levels 2a and 3a tag the document whatever this says. A document that is not tagged is written exactly as
    /// before, and semantic tags in it have no effect.
    /// </summary>
    public bool Tagged { get; set; }

    /// <summary>
    /// In a tagged document semantic headings (<see cref="Box.SemanticHeading1"/>…) become outline entries (bookmarks)
    /// by themselves, unless the heading has a <see cref="Box.Bookmark"/> of its own. Default: true.
    /// </summary>
    public bool OutlineFromHeadings { get; set; } = true;

    private bool IsTagged => Tagged || PdfUA != PdfUAConformance.None || PdfA is PdfAConformance.PdfA2A or PdfAConformance.PdfA3A;

    /// <summary>
    /// Embeds a file in the document (the paper clip of PDF viewers), with its relationship to the document
    /// (<c>/AFRelationship</c>). PDF/A-3 allows any file, PDF/A-2 only PDF/A files (set <see cref="AttachmentOptions.MimeType"/>
    /// to <c>application/pdf</c>). A file read from <see cref="AttachmentOptions.FilePath"/> is read now.
    /// </summary>
    /// <exception cref="ArgumentException">The options have neither data nor a path, or no name.</exception>
    /// <exception cref="InvalidOperationException">An attachment with the same key exists and <see cref="AttachmentOptions.Replace"/> is false.</exception>
    public PdfDocument AddAttachment(AttachmentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Data is null && string.IsNullOrEmpty(options.FilePath))
            throw new ArgumentException("An attachment needs Data or FilePath.", nameof(options));
        var fileName = options.FileName;
        var created = options.CreationDate;
        var modified = options.ModificationDate;
        var data = options.Data;
        if (data is null)
        {
            var path = options.FilePath!;
            fileName ??= Path.GetFileName(path);
            var file = new FileInfo(path);
            data = File.ReadAllBytes(path);
            created ??= file.CreationTime;
            modified ??= file.LastWriteTime;
        }
        var key = options.Key ?? fileName;
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("An attachment needs a Key or a FileName.", nameof(options));
        fileName ??= key;

        _attachments ??= [];
        var existing = _attachments.FindIndex(a => a.Key == key);
        if (existing >= 0)
        {
            if (!options.Replace)
                throw new InvalidOperationException($"The document already has an attachment with the key \"{key}\" (set Replace to overwrite it).");
            _attachments.RemoveAt(existing);
        }
        _attachments.Add(new EmbeddedFile(key, fileName, data, options.Description, options.MimeType, created, modified, options.Relationship));
        return this;
    }

    /// <summary>Embeds a file given as bytes; see <see cref="AddAttachment(AttachmentOptions)"/>.</summary>
    /// <param name="fileName">The file name shown by viewers.</param>
    /// <param name="data">The content of the file.</param>
    /// <param name="mimeType">The media type, e.g. <c>text/xml</c>; null = <c>application/octet-stream</c>.</param>
    /// <param name="description">A description shown by viewers.</param>
    /// <param name="relationship">The relationship of the file to the document.</param>
    public PdfDocument AddAttachment(string fileName, byte[] data, string? mimeType = null, string? description = null,
        AttachmentRelationship relationship = AttachmentRelationship.Unspecified)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        ArgumentNullException.ThrowIfNull(data);
        return AddAttachment(new AttachmentOptions { FileName = fileName, Data = data, MimeType = mimeType, Description = description, Relationship = relationship });
    }

    /// <summary>
    /// Extends the XMP metadata of the document: the given <c>rdf:Description</c> element(s) are added to the packet,
    /// after the description made from <see cref="Info"/>. A document with a fragment gets an XMP metadata stream
    /// even without PDF/A. Under PDF/A, properties of a namespace the standard does not know need a description of
    /// their schema (<c>pdfaExtension:schemas</c>) in the fragment.
    /// </summary>
    /// <param name="xmpRdfFragment">One or more complete <c>&lt;rdf:Description …&gt;</c> elements with their namespace declarations.</param>
    public PdfDocument ExtendMetadata(string xmpRdfFragment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xmpRdfFragment);
        Operations.XmpMetadata.Validate(xmpRdfFragment);
        (_xmpFragments ??= []).Add(xmpRdfFragment);
        return this;
    }

    /// <summary>
    /// Makes the document a Factur-X / ZUGFeRD invoice: attaches the invoice XML (as <c>factur-x.xml</c>, or
    /// <c>xrechnung.xml</c> for <see cref="FacturXProfile.XRechnung"/>) with the relationship the specification asks
    /// for (<c>Data</c> for MINIMUM and BASIC WL, otherwise <c>Alternative</c>), adds the Factur-X XMP properties with
    /// the description of their schema, and sets <see cref="PdfA"/> to PDF/A-3b unless a PDF/A-3 level is already set.
    /// The XML itself (UN/CEFACT Cross Industry Invoice) is made by the caller and is not checked.
    /// </summary>
    /// <param name="invoiceXml">The invoice as CII XML.</param>
    /// <param name="profile">The profile the XML conforms to.</param>
    /// <param name="version">The <c>fx:Version</c> property; null = <c>"1.0"</c> (for XRechnung: <c>"3.0"</c>, the version of that standard).</param>
    /// <param name="relationship">Overrides the relationship of the attachment.</param>
    public PdfDocument AddFacturX(byte[] invoiceXml, FacturXProfile profile = FacturXProfile.EN16931, string? version = null,
        AttachmentRelationship? relationship = null)
    {
        ArgumentNullException.ThrowIfNull(invoiceXml);
        var fileName = profile == FacturXProfile.XRechnung ? "xrechnung.xml" : "factur-x.xml";
        var level = profile switch
        {
            FacturXProfile.Minimum => "MINIMUM",
            FacturXProfile.BasicWL => "BASIC WL",
            FacturXProfile.Basic => "BASIC",
            FacturXProfile.EN16931 => "EN 16931",
            FacturXProfile.Extended => "EXTENDED",
            FacturXProfile.XRechnung => "XRECHNUNG",
            _ => throw new ArgumentOutOfRangeException(nameof(profile)),
        };
        version ??= profile == FacturXProfile.XRechnung ? "3.0" : "1.0";

        if (PdfA is not (PdfAConformance.PdfA3B or PdfAConformance.PdfA3U or PdfAConformance.PdfA3A))
            PdfA = PdfAConformance.PdfA3B;
        AddAttachment(new AttachmentOptions
        {
            FileName = fileName,
            Data = invoiceXml,
            MimeType = "text/xml",
            Description = "Factur-X/ZUGFeRD invoice",
            Relationship = relationship ?? (profile is FacturXProfile.Minimum or FacturXProfile.BasicWL ? AttachmentRelationship.Data : AttachmentRelationship.Alternative),
            ModificationDate = Info.ModifiedDate ?? Info.CreationDate,
        });

        const string prefix = "<rdf:Description rdf:about=\"\" xmlns:fx=\"" + FacturXNamespace + "\">";
        _xmpFragments?.RemoveAll(f => f.StartsWith(prefix, StringComparison.Ordinal));
        (_xmpFragments ??= []).Add(
            prefix + "\n" +
            "<fx:DocumentType>INVOICE</fx:DocumentType>\n" +
            "<fx:DocumentFileName>" + fileName + "</fx:DocumentFileName>\n" +
            "<fx:Version>" + PdfStandards.Escape(version) + "</fx:Version>\n" +
            "<fx:ConformanceLevel>" + level + "</fx:ConformanceLevel>\n" +
            "</rdf:Description>");
        _xmpSchemas ??= [];
        if (!_xmpSchemas.Contains(FacturXSchema))
            _xmpSchemas.Add(FacturXSchema);
        return this;
    }

    private const string FacturXNamespace = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#";

    private const string FacturXSchema =
        "<rdf:li rdf:parseType=\"Resource\">\n" +
        "<pdfaSchema:schema>Factur-X PDFA Extension Schema</pdfaSchema:schema>\n" +
        "<pdfaSchema:namespaceURI>" + FacturXNamespace + "</pdfaSchema:namespaceURI>\n" +
        "<pdfaSchema:prefix>fx</pdfaSchema:prefix>\n" +
        "<pdfaSchema:property><rdf:Seq>\n" +
        "<rdf:li rdf:parseType=\"Resource\"><pdfaProperty:name>DocumentFileName</pdfaProperty:name><pdfaProperty:valueType>Text</pdfaProperty:valueType><pdfaProperty:category>external</pdfaProperty:category><pdfaProperty:description>The name of the embedded XML document</pdfaProperty:description></rdf:li>\n" +
        "<rdf:li rdf:parseType=\"Resource\"><pdfaProperty:name>DocumentType</pdfaProperty:name><pdfaProperty:valueType>Text</pdfaProperty:valueType><pdfaProperty:category>external</pdfaProperty:category><pdfaProperty:description>The type of the hybrid document in capital letters, e.g. INVOICE or ORDER</pdfaProperty:description></rdf:li>\n" +
        "<rdf:li rdf:parseType=\"Resource\"><pdfaProperty:name>Version</pdfaProperty:name><pdfaProperty:valueType>Text</pdfaProperty:valueType><pdfaProperty:category>external</pdfaProperty:category><pdfaProperty:description>The actual version of the standard applying to the embedded XML document</pdfaProperty:description></rdf:li>\n" +
        "<rdf:li rdf:parseType=\"Resource\"><pdfaProperty:name>ConformanceLevel</pdfaProperty:name><pdfaProperty:valueType>Text</pdfaProperty:valueType><pdfaProperty:category>external</pdfaProperty:category><pdfaProperty:description>The conformance level of the embedded XML document</pdfaProperty:description></rdf:li>\n" +
        "</rdf:Seq></pdfaSchema:property>\n" +
        "</rdf:li>";

    /// <summary>Checks what the chosen standards require of the document itself; called before anything is written.</summary>
    private void CheckStandards()
    {
        if (PdfUA != PdfUAConformance.None)
        {
            if (string.IsNullOrWhiteSpace(Info.Title))
                throw new InvalidOperationException("PDF/UA requires a document title: set Info.Title.");
            if (string.IsNullOrWhiteSpace(Info.Language))
                throw new InvalidOperationException("PDF/UA requires the language of the document: set Info.Language (e.g. \"en-US\").");
        }
        if (PdfA is PdfAConformance.PdfA2B or PdfAConformance.PdfA2U or PdfAConformance.PdfA2A && _attachments is { } files)
        {
            foreach (var file in files)
                if (!string.Equals(file.MimeType, "application/pdf", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"PDF/A-2 allows only PDF/A files as attachments: '{file.FileName}' has the media type '{file.MimeType ?? "(none)"}'. " +
                        "Use PDF/A-3 (PdfAConformance.PdfA3B…) to attach other files, or set MimeType to application/pdf for a PDF/A file.");
        }
    }

    /// <summary>Hands the standards, attachments and tagging to the writer; does nothing for a plain document.</summary>
    private void ApplyStandards(PdfDocumentWriter writer)
    {
        var tagged = IsTagged;
        if (!tagged && PdfA == PdfAConformance.None && _attachments is null && _xmpFragments is null)
            return;
        if (PdfA != PdfAConformance.None || PdfUA != PdfUAConformance.None || _attachments is { Count: > 0 } || _xmpFragments is { Count: > 0 })
        {
            writer.Standards = new PdfStandards
            {
                PdfAPart = PdfA switch
                {
                    PdfAConformance.None => 0,
                    PdfAConformance.PdfA2B or PdfAConformance.PdfA2U or PdfAConformance.PdfA2A => 2,
                    _ => 3,
                },
                PdfALevel = PdfA switch
                {
                    PdfAConformance.PdfA2U or PdfAConformance.PdfA3U => 'U',
                    PdfAConformance.PdfA2A or PdfAConformance.PdfA3A => 'A',
                    _ => 'B',
                },
                PdfUA = PdfUA != PdfUAConformance.None,
                Attachments = _attachments,
                XmpFragments = _xmpFragments,
                ExtensionSchemas = _xmpSchemas,
            };
        }
        if (tagged)
            writer.Tags = new StructureBuilder { OutlineFromHeadings = OutlineFromHeadings, RequireAlternativeText = PdfUA != PdfUAConformance.None };
    }

    private void CopyStandardsTo(PdfDocument other)
    {
        (other.PdfA, other.PdfUA, other.Tagged, other.OutlineFromHeadings) = (PdfA, PdfUA, Tagged, OutlineFromHeadings);
        other._attachments = _attachments is null ? null : [.. _attachments];
        other._xmpFragments = _xmpFragments is null ? null : [.. _xmpFragments];
        other._xmpSchemas = _xmpSchemas is null ? null : [.. _xmpSchemas];
    }
}
