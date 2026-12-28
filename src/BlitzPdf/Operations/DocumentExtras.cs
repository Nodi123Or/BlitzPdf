using System.Security.Cryptography;
using System.Text;

namespace BlitzPdf.Operations;

/// <summary>Embedded files: the /EmbeddedFiles name tree and the /AF array of the catalog.</summary>
internal static class Attachments
{
    /// <param name="data">The content: <see cref="AttachmentOptions.Data"/> or the file of <see cref="AttachmentOptions.FilePath"/>.</param>
    public static void Add(PdfDict catalog, AttachmentOptions options, byte[] data)
    {
        var fileName = options.FileName;
        var created = options.CreationDate;
        var modified = options.ModificationDate;
        if (options.Data is null && options.FilePath is { } path)
        {
            fileName ??= Path.GetFileName(path);
            var file = new FileInfo(path);
            created ??= file.CreationTime;
            modified ??= file.LastWriteTime;
        }
        var key = options.Key ?? fileName ?? "";
        fileName ??= key;

        // The embedded file stream.
        var parameters = new PdfDict(4);
        parameters.Set("Size", PdfInt.Of(data.Length));
        if (created is { } c)
            parameters.Set("CreationDate", PdfText.Date(c));
        if (modified is { } m)
            parameters.Set("ModDate", PdfText.Date(m));
        parameters.Set("CheckSum", new PdfStr(MD5.HashData(data), hex: true));
        var streamDict = new PdfDict(5);
        streamDict.Set("Type", PdfName.Of("EmbeddedFile"));
        if (!string.IsNullOrEmpty(options.MimeType))
            streamDict.Set("Subtype", PdfName.Of(options.MimeType));
        streamDict.Set("Params", parameters);
        streamDict.Set("Filter", PdfName.Of("FlateDecode"));
        var stream = new PdfIndirect(new PdfStm(streamDict, StreamFilters.Deflate(data)));

        // The file specification.
        var spec = new PdfDict(7);
        spec.Set("Type", PdfName.Of("Filespec"));
        spec.Set("F", PdfText.Encode(fileName));
        spec.Set("UF", PdfText.Encode(fileName));
        if (!string.IsNullOrEmpty(options.Description))
            spec.Set("Desc", PdfText.Encode(options.Description));
        spec.Set("AFRelationship", PdfName.Of(options.Relationship.ToString()));
        var ef = new PdfDict(2);
        ef.Set("F", stream);
        ef.Set("UF", stream);
        spec.Set("EF", ef);
        var specRef = new PdfIndirect(spec);

        // The name tree is rebuilt with the new entry.
        var names = catalog.GetDict("Names")?.ShallowCopy() ?? new PdfDict(1);
        var entries = NameTree.Read(names.GetDict("EmbeddedFiles"));
        var keyBytes = PdfText.Encode(key).Value;
        PdfObj? replaced = null;
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            if (!entries[i].Key.AsSpan().SequenceEqual(keyBytes))
                continue;
            if (!options.Replace)
                throw new PdfOperationException($"The PDF already has an attachment with the key \"{key}\" (set Replace to overwrite it).");
            replaced = entries[i].Value;
            entries.RemoveAt(i);
        }
        entries.Add(new(keyBytes, specRef));
        names.Set("EmbeddedFiles", new PdfIndirect(NameTree.Build(entries)));
        catalog.Set("Names", names);

        var associated = new PdfArr();
        if (catalog.GetArr("AF") is { } existing)
            foreach (var item in existing.Items)
                if (replaced is null || !ReferenceEquals(item, replaced))
                    associated.Add(item);
        associated.Add(specRef);
        catalog.Set("AF", associated);
    }
}

/// <summary>The XMP metadata stream of the catalog.</summary>
internal static class XmpMetadata
{
    /// <summary>
    /// Checks that the text is well-formed XML made of <c>rdf:Description</c> elements: anything else would make the
    /// whole metadata packet unreadable.
    /// </summary>
    public static void Validate(string fragment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fragment);
        try
        {
            var wrapped = "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" + fragment + "</rdf:RDF>";
            using var reader = System.Xml.XmlReader.Create(new StringReader(wrapped),
                new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
            var found = false;
            while (reader.Read())
            {
                if (reader.Depth != 1)
                    continue;
                if (reader.NodeType == System.Xml.XmlNodeType.Element)
                {
                    if (reader.LocalName != "Description" || reader.NamespaceURI != "http://www.w3.org/1999/02/22-rdf-syntax-ns#")
                        throw new ArgumentException($"XMP metadata is extended with <rdf:Description> elements; found <{reader.Name}>.", nameof(fragment));
                    found = true;
                }
                else if (reader.NodeType is System.Xml.XmlNodeType.Text or System.Xml.XmlNodeType.CDATA)
                    throw new ArgumentException("XMP metadata is extended with <rdf:Description> elements; found text outside an element.", nameof(fragment));
            }
            if (!found)
                throw new ArgumentException("XMP metadata is extended with <rdf:Description> elements; none was found.", nameof(fragment));
        }
        catch (System.Xml.XmlException e)
        {
            throw new ArgumentException($"The XMP fragment is not well-formed XML: {e.Message}", nameof(fragment), e);
        }
    }

    /// <summary>The metadata packet as text; null when the document has none.</summary>
    public static string? Read(PdfDict catalog)
    {
        if (catalog.GetStm("Metadata") is not { } stream)
            return null;
        var bytes = stream.Decode();
        return bytes.AsSpan() switch
        {
            [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2),
            [0xFF, 0xFE, ..] => Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2),
            [0xEF, 0xBB, 0xBF, ..] => Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3),
            _ => Encoding.UTF8.GetString(bytes),
        };
    }

    public static void Extend(PdfDict catalog, PdfDict? info, string fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var packet = Read(catalog) ?? Create(info);

        var end = packet.LastIndexOf("</rdf:RDF>", StringComparison.Ordinal);
        if (end < 0)
            throw new PdfOperationException("The XMP metadata of the PDF has no </rdf:RDF> element to extend.");
        packet = string.Concat(packet.AsSpan(0, end), fragment.Trim(), "\n", packet.AsSpan(end));

        var dict = new PdfDict(3);
        dict.Set("Type", PdfName.Of("Metadata"));
        dict.Set("Subtype", PdfName.Of("XML"));
        catalog.Set("Metadata", new PdfIndirect(new PdfStm(dict, Encoding.UTF8.GetBytes(packet))));
    }

    /// <summary>A packet with the entries of the document information dictionary.</summary>
    private static string Create(PdfDict? info)
    {
        var sb = new StringBuilder(1024);
        sb.Append("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n");
        sb.Append("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n");
        sb.Append("<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n");
        sb.Append("<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:pdf=\"http://ns.adobe.com/pdf/1.3/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\">\n");
        if (Text("Title") is { } title)
            sb.Append("<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">").Append(title).Append("</rdf:li></rdf:Alt></dc:title>\n");
        if (Text("Author") is { } author)
            sb.Append("<dc:creator><rdf:Seq><rdf:li>").Append(author).Append("</rdf:li></rdf:Seq></dc:creator>\n");
        if (Text("Subject") is { } subject)
            sb.Append("<dc:description><rdf:Alt><rdf:li xml:lang=\"x-default\">").Append(subject).Append("</rdf:li></rdf:Alt></dc:description>\n");
        if (Text("Keywords") is { } keywords)
            sb.Append("<pdf:Keywords>").Append(keywords).Append("</pdf:Keywords>\n");
        if (Text("Producer") is { } producer)
            sb.Append("<pdf:Producer>").Append(producer).Append("</pdf:Producer>\n");
        if (Text("Creator") is { } creator)
            sb.Append("<xmp:CreatorTool>").Append(creator).Append("</xmp:CreatorTool>\n");
        if (Text("CreationDate") is { } created && PdfText.DateToIso(created) is { } createdIso)
            sb.Append("<xmp:CreateDate>").Append(createdIso).Append("</xmp:CreateDate>\n");
        if (Text("ModDate") is { } modified && PdfText.DateToIso(modified) is { } modifiedIso)
            sb.Append("<xmp:ModifyDate>").Append(modifiedIso).Append("</xmp:ModifyDate>\n");
        sb.Append("</rdf:Description>\n");
        sb.Append("</rdf:RDF>\n");
        sb.Append("</x:xmpmeta>\n");
        sb.Append("<?xpacket end=\"w\"?>");
        return sb.ToString();

        string? Text(string key)
        {
            var value = PdfText.Decode(info?.GetBytes(key));
            return value.Length == 0 ? null : System.Security.SecurityElement.Escape(value);
        }
    }
}
