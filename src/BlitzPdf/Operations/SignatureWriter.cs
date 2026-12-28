using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace BlitzPdf.Operations;

/// <summary>
/// Signs a file by appending to it (an incremental update, ISO 32000-1, 7.5.6): the bytes that are there do not change,
/// so signatures they contain stay valid.
/// </summary>
internal static class SignatureWriter
{
    /// <summary>Digits of the numbers in /ByteRange, which are filled in when the length of the file is known.</summary>
    private const int RangeDigits = 10;

    public static byte[] Append(byte[] file, string? password, PdfSignatureOptions options)
    {
        CmsSignature.Check(options); // once more: the certificate may have expired since Sign was called
        // Room for the signature: the certificates, and what a time stamp brings with it. More if that is not enough.
        var room = 4096 + options.AdditionalCertificates.Prepend(options.Certificate!).Sum(c => c.RawData.Length)
            + (options.TimestampServer is null && options.TimestampRequest is null ? 0 : 12 * 1024);
        var time = options.SigningTime ?? DateTimeOffset.Now;
        while (true)
        {
            var (signed, contents) = PdfOperation.Guarded(() => Prepare(file, password, options, time, room));
            var signature = CmsSignature.Create(options, algorithm =>
            {
                using var hash = IncrementalHash.CreateHash(algorithm);
                hash.AppendData(signed.AsSpan(0, contents));
                hash.AppendData(signed.AsSpan(contents + room * 2 + 2));
                return hash.GetHashAndReset();
            });
            if (signature.Length > room)
            {
                room = signature.Length + 1024;
                continue;
            }
            Convert.ToHexString(signature).AsSpan().CopyTo(signed, contents + 1);
            return signed;
        }
    }

    private static void CopyTo(this ReadOnlySpan<char> text, byte[] target, int at)
    {
        for (var i = 0; i < text.Length; i++)
            target[at + i] = (byte)text[i];
    }

    /// <summary>The whole file with an empty signature of <paramref name="room"/> bytes; its value starts at <c>Contents</c>.</summary>
    private static (byte[] File, int Contents) Prepare(byte[] file, string? password, PdfSignatureOptions options, DateTimeOffset time, int room)
    {
        var reader = new PdfReader(file, password);
        var update = new Update(reader, file);
        var catalog = reader.Catalog;
        var pages = reader.Pages;

        // The signature itself. Its value and the range are written by hand, because their places must be known.
        var signature = new PdfDict();
        signature.Set("Type", PdfName.Of("Sig"));
        signature.Set("Filter", PdfName.Of("Adobe.PPKLite"));
        signature.Set("SubFilter", PdfName.Of("ETSI.CAdES.detached"));
        signature.Set("M", PdfText.Date(time));
        var name = options.Name ?? options.Certificate!.GetNameInfo(X509NameType.SimpleName, false);
        foreach (var (key, value) in new[] { ("Name", name), ("Reason", options.Reason), ("Location", options.Location), ("ContactInfo", options.ContactInfo) })
            if (!string.IsNullOrEmpty(value))
                signature.Set(key, PdfText.Encode(value));
        var signatureRef = new PdfIndirect(signature);

        // Its field: an empty one of the form, or a new one.
        var fields = FormTree.Read(catalog, pages);
        var existing = options.FieldName is null ? null : fields.FirstOrDefault(f => f.Name == options.FieldName);
        CheckPermissions(catalog, fields, existing);
        PdfDict widget;
        if (existing is not null)
        {
            if (existing.Kind != PdfFormFieldKind.Signature)
                throw new PdfOperationException($"The field '{existing.Name}' is not a signature field.");
            if (existing.Inherited("V") is PdfDict)
                throw new PdfOperationException($"The signature field '{existing.Name}' is signed already.");
            widget = existing.Widgets[0];
            existing.Dict.Set("V", signatureRef);
            update.Change(existing.Dict);
            update.Change(widget);
            if (widget.GetArr("Rect") is { Count: >= 4 } rect)
            {
                var (width, height) = (Math.Abs(rect.Number(2) - rect.Number(0)), Math.Abs(rect.Number(3) - rect.Number(1)));
                var turned = (int)(((widget.GetDict("MK")?.GetInt("R") ?? 0) % 360 + 360) % 360) / 90 * 90;
                if (width > 0 && height > 0)
                    Draw(widget, options, name, time, width, height, turned);
            }
        }
        else
        {
            widget = new PdfDict();
            var widgetRef = new PdfIndirect(widget);
            var place = options.Place;
            if (place is not null && (place.Page < 1 || place.Page > pages.Count))
                throw new PdfOperationException($"The signature cannot be drawn on page {place.Page}: the document has {pages.Count} page(s).");
            var pageRef = pages[(place?.Page ?? 1) - 1];
            var page = (PdfDict)pageRef.Resolve();
            widget.Set("Type", PdfName.Of("Annot"));
            widget.Set("Subtype", PdfName.Of("Widget"));
            widget.Set("FT", PdfName.Of("Sig"));
            widget.Set("T", PdfText.Encode(options.FieldName ?? NewName(fields)));
            widget.Set("V", signatureRef);
            widget.Set("P", pageRef);
            widget.Set("F", PdfInt.Of(132)); // printed, and locked in its place
            widget.Set("TU", PdfText.Encode($"Signature: {name}")); // read aloud
            if (place is null)
            {
                widget.Set("Rect", new PdfArr(Enumerable.Repeat((PdfObj)PdfInt.Of(0), 4)));
            }
            else
            {
                var (x, y, width, height, rotate) = PageStamper.Geometry(page);
                var view = PageStamper.ToView(x, y, width, height, rotate).Invert();
                var viewHeight = rotate is 90 or 270 ? width : height;
                var (x0, y0) = view.Apply(place.X, viewHeight - place.Y - place.Height);
                var (x1, y1) = view.Apply(place.X + place.Width, viewHeight - place.Y);
                (x0, x1, y0, y1) = (Math.Min(x0, x1), Math.Max(x0, x1), Math.Min(y0, y1), Math.Max(y0, y1));
                widget.Set("Rect", new PdfArr([new PdfReal(x0), new PdfReal(y0), new PdfReal(x1), new PdfReal(y1)]));
                if (rotate != 0)
                {
                    var look = new PdfDict(1);
                    look.Set("R", PdfInt.Of(rotate));
                    widget.Set("MK", look);
                }
                Draw(widget, options, name, time, x1 - x0, y1 - y0, rotate);
            }
            // Not when the file is signed: validators accept new signatures, but no other changes.
            if (catalog.GetRaw("StructTreeRoot") is not null && !fields.Any(f => f.Kind == PdfFormFieldKind.Signature && f.Inherited("V") is PdfDict))
            {
                if (page.GetRaw("Tabs") is null)
                    page.Set("Tabs", PdfName.Of("S"));
                if (options.Place is not null)
                    AddToStructure(update, catalog, pageRef, widgetRef, widget);
            }
            page.Set("Annots", new PdfArr([.. page.GetArr("Annots")?.Items ?? [], widgetRef]));
            update.Change(pageRef);

            var form = catalog.GetDict("AcroForm");
            if (form is null)
                catalog.Set("AcroForm", form = new PdfDict());
            form.Set("Fields", new PdfArr([.. form.GetArr("Fields")?.Items ?? [], widgetRef]));
        }
        var acroForm = catalog.GetDict("AcroForm")!;
        acroForm.Set("SigFlags", PdfInt.Of(acroForm.GetInt("SigFlags") | 3)); // signatures exist; only append to the file
        acroForm.Remove("NeedAppearances"); // viewers would redraw the fields, and that is a change
        update.Change(catalog.GetRaw("AcroForm") as PdfIndirect ?? reader.CatalogRef);

        return update.Write(signatureRef, room);
    }

    /// <summary>
    /// A signature can forbid later changes, also further signatures (ISO 32000-1, 12.8.2.2 and 12.8.2.4). Signing anyway
    /// would make that signature invalid.
    /// </summary>
    private static void CheckPermissions(PdfDict catalog, List<FormField> fields, FormField? target)
    {
        var signed = fields.Where(f => f.Kind == PdfFormFieldKind.Signature)
            .Select(f => (f.Name, Value: f.Inherited("V") as PdfDict, Lock: f.Inherited("Lock") as PdfDict))
            .Where(f => f.Value is not null).ToList();
        if (catalog.GetDict("Perms")?.GetDict("DocMDP") is { } certification)
            signed.Add(("", certification, null));

        foreach (var (name, value, fieldLock) in signed)
        {
            var by = name.Length > 0 ? $"its signature '{name}'" : "its certification";
            // 1 = no changes at all; 2 (the default) and 3 allow signatures.
            var forbidden = fieldLock?.GetInt("P") == 1;
            var references = value!.GetArr("Reference");
            for (var i = 0; i < (references?.Count ?? 0); i++)
            {
                if (references![i] is not PdfDict reference || reference.GetDict("TransformParams") is not { } rule)
                    continue;
                switch (reference.GetName("TransformMethod"))
                {
                    case "DocMDP":
                        forbidden |= rule.GetInt("P", 2) == 1;
                        break;
                    case "FieldMDP" when target is not null && Locks(rule, target.Name):
                        throw new PdfOperationException($"The field '{target.Name}' cannot be signed: {by} locks it (FieldMDP), and signing it would make that signature invalid.");
                }
            }
            if (forbidden)
                throw new PdfOperationException($"The document cannot be signed: {by} forbids all later changes (DocMDP, level 1), and another signature would make it invalid.");
        }

        static bool Locks(PdfDict rule, string field)
        {
            var names = rule.GetArr("Fields");
            var listed = false;
            for (var i = 0; i < (names?.Count ?? 0); i++)
            {
                var name = PdfText.Decode((names![i] as PdfStr)?.Value);
                listed |= field == name || field.StartsWith(name + ".", StringComparison.Ordinal); // a name stands for all fields below it
            }
            return rule.GetName("Action") switch { "All" => true, "Include" => listed, "Exclude" => !listed, _ => false };
        }
    }

    /// <summary>In a tagged document the field is an element of the structure, as PDF/UA asks for.</summary>
    private static void AddToStructure(Update update, PdfDict catalog, PdfIndirect pageRef, PdfIndirect widgetRef, PdfDict widget)
    {
        if (catalog.GetRaw("StructTreeRoot") is not PdfIndirect rootRef || rootRef.Resolve() is not PdfDict root || root.GetDict("ParentTree") is not { } tree)
            return;

        // Below the element of the whole document, if there is one.
        var top = Kids(root);
        var parentRef = top is [PdfIndirect only] && only.Resolve() is PdfDict element && element.GetRaw("S") is not null ? only : rootRef;
        var parent = (PdfDict)parentRef.Resolve();
        var target = new PdfDict();
        target.Set("Type", PdfName.Of("OBJR"));
        target.Set("Obj", widgetRef);
        target.Set("Pg", pageRef);
        var form = new PdfDict();
        form.Set("Type", PdfName.Of("StructElem"));
        form.Set("S", PdfName.Of("Form"));
        form.Set("P", parentRef);
        form.Set("Pg", pageRef);
        form.Set("K", target);
        var formRef = new PdfIndirect(form);
        parent.Set("K", new PdfArr([.. Kids(parent), formRef]));

        // From the field back to its element.
        var key = Math.Max(root.GetInt("ParentTreeNextKey"), LastKey(tree, 0) + 1);
        root.Set("ParentTreeNextKey", PdfInt.Of(key + 1));
        widget.Set("StructParent", PdfInt.Of(key));
        PdfObj[] entry = [PdfInt.Of(key), formRef];
        if (tree.GetArr("Kids") is { } parts)
        {
            var leaf = new PdfDict();
            leaf.Set("Limits", new PdfArr([PdfInt.Of(key), PdfInt.Of(key)]));
            leaf.Set("Nums", new PdfArr(entry));
            tree.Set("Kids", new PdfArr([.. parts.Items, new PdfIndirect(leaf)]));
        }
        else
        {
            tree.Set("Nums", new PdfArr([.. tree.GetArr("Nums")?.Items ?? [], .. entry]));
        }
        update.Change(rootRef);
        update.Change(parentRef);
        if (root.GetRaw("ParentTree") is PdfIndirect treeRef)
            update.Change(treeRef);

        static List<PdfObj> Kids(PdfDict dict) => dict.Get("K") is PdfArr array ? array.Items : dict.GetRaw("K") is { } one ? [one] : [];

        static long LastKey(PdfDict node, int depth)
        {
            if (node.GetArr("Limits") is { Count: 2 } limits)
                return (long)limits.Number(1);
            if (node.GetArr("Nums") is { Count: >= 2 } nums)
                return (long)nums.Number(nums.Count / 2 * 2 - 2);
            return depth < 32 && node.GetArr("Kids") is { Count: > 0 } kids && kids[kids.Count - 1] is var last && (last is PdfIndirect slot ? slot.Resolve() : last) is PdfDict child ? LastKey(child, depth + 1) : -1;
        }
    }

    private static string NewName(List<FormField> fields)
    {
        for (var i = 1; ; i++)
        {
            var name = "Signature" + i.ToString(CultureInfo.InvariantCulture);
            if (!fields.Any(f => f.Name == name || f.Name.StartsWith(name + ".", StringComparison.Ordinal)))
                return name;
        }
    }

    // ---- Appearance ------------------------------------------------------------------------------------------

    private static void Draw(PdfDict widget, PdfSignatureOptions options, string name, DateTimeOffset time, double width, double height, int rotate)
    {
        var (viewWidth, viewHeight) = rotate is 90 or 270 ? (height, width) : (width, height);
        byte[] drawing;
        try
        {
            drawing = new PdfDocument().AddPage(page =>
            {
                page.Size = new PageSize(viewWidth, viewHeight);
                page.Margin = 0;
                if (options.Appearance is { } own)
                    own(page.Content);
                else
                    page.Content.ScaleToFit().Text(DefaultText(options, name, time), s => s.WithSize(Math.Clamp(viewHeight / 6, 5, 10)));
            }).ToArray();
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            throw new PdfOperationException($"The appearance of the signature could not be drawn: {e.Message}", e);
        }
        var pages = new PdfReader(drawing, null).Pages;
        if (pages.Count != 1)
            throw new PdfOperationException($"The appearance of the signature does not fit in its place of {viewWidth:0.##} × {viewHeight:0.##} pt.");
        var form = FormAppearances.Turned(new PageStamper().FormOf(pages[0]).XObject, viewWidth, viewHeight, rotate);
        var appearance = new PdfDict(1);
        appearance.Set("N", form);
        widget.Set("AP", appearance);
    }

    private static string DefaultText(PdfSignatureOptions options, string name, DateTimeOffset time)
    {
        var lines = new List<string> { $"Digitally signed by {name}", "Date: " + time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) };
        if (!string.IsNullOrEmpty(options.Reason))
            lines.Add($"Reason: {options.Reason}");
        if (!string.IsNullOrEmpty(options.Location))
            lines.Add($"Location: {options.Location}");
        return string.Join('\n', lines);
    }

    // ---- The appended part -------------------------------------------------------------------------------------

    /// <summary>The objects that change, and new ones, with the numbers they get.</summary>
    private sealed class Update(PdfReader reader, byte[] file)
    {
        private readonly List<PdfIndirect> _objects = [];
        private readonly HashSet<PdfIndirect> _known = [];
        private int _next = reader.Size;

        /// <summary>The object is written again with its number.</summary>
        public void Change(PdfIndirect slot)
        {
            if (_known.Add(slot))
                _objects.Add(slot);
        }

        /// <summary>The object that has this value.</summary>
        public void Change(PdfDict value) => Change(reader.Find(value)
            ?? throw new PdfOperationException("The signature field is not an object of its own; the file cannot be signed this way."));

        /// <summary>References to objects of the file keep their numbers; everything else that is found gets a new one.</summary>
        private void Number(PdfObj value)
        {
            var open = new Stack<PdfObj>();
            open.Push(value);
            while (open.TryPop(out var item))
            {
                switch (item)
                {
                    case PdfIndirect slot when ReferenceEquals(slot.Source, reader):
                        slot.OutNumber = slot.Number;
                        break;
                    case PdfIndirect slot when slot.OutNumber == 0:
                        slot.OutNumber = _next++;
                        if (_known.Add(slot))
                            _objects.Add(slot);
                        break;
                    case PdfArr array:
                        foreach (var child in array.Items)
                            open.Push(child);
                        break;
                    case PdfDict dict:
                        for (var i = 0; i < dict.Count; i++)
                            open.Push(dict.ValueAt(i));
                        break;
                    case PdfStm stream:
                        open.Push(stream.Dict);
                        break;
                }
            }
        }

        public (byte[] File, int Contents) Write(PdfIndirect signature, int room)
        {
            for (var i = 0; i < _objects.Count; i++) // grows while new objects are found
            {
                if (ReferenceEquals(_objects[i].Source, reader))
                    _objects[i].OutNumber = _objects[i].Number;
                Number(_objects[i].Value);
            }

            var crypt = reader.Crypt;
            var w = new PdfOut(capacity: file.Length + room * 2 + 16 * 1024);
            w.Write(file);
            if (file[^1] is not ((byte)'\n' or (byte)'\r'))
                w.Write((byte)'\n');
            var offsets = new SortedDictionary<int, long>();
            int contents = 0, range = 0;
            foreach (var slot in _objects)
            {
                var number = slot.OutNumber;
                offsets[number] = w.Position;
                w.WriteInt(number);
                w.Write(" 0 obj\n"u8);
                if (ReferenceEquals(slot, signature))
                {
                    var dict = (PdfDict)slot.Value;
                    w.Write("<<"u8);
                    for (var i = 0; i < dict.Count; i++)
                    {
                        PdfSerializer.WriteName(w, dict.KeyAt(i));
                        PdfSerializer.Write(w, dict.ValueAt(i), crypt, number);
                    }
                    w.Write("/ByteRange["u8);
                    range = w.Length;
                    w.WriteAscii("0" + new string(' ', 3 * (RangeDigits + 1)));
                    w.Write("]/Contents"u8);
                    contents = w.Length;
                    w.Write((byte)'<');
                    w.WriteAscii(new string('0', room * 2)); // never encrypted (7.6.1)
                    w.Write(">>>"u8);
                }
                else if (slot.Value is PdfStm stream)
                {
                    var data = stream.Encoded;
                    if (crypt is not null && !crypt.IsPlainStream(stream.Dict))
                        data = crypt.Encrypt(crypt.StreamMethod, number, data);
                    PdfSerializer.WriteDict(w, stream.Dict, crypt, number, data.Length);
                    w.Write("\nstream\n"u8);
                    w.Write(data);
                    w.Write("\nendstream"u8);
                }
                else
                {
                    PdfSerializer.Write(w, slot.Value, crypt, number);
                }
                w.Write("\nendobj\n"u8);
            }
            CrossReferences(w, offsets);

            var result = w.ToArray();
            var after = contents + room * 2 + 2;
            string.Create(CultureInfo.InvariantCulture, $"0 {contents} {after} {result.Length - after}").AsSpan().CopyTo(result, range);
            return (result, contents);
        }

        /// <summary>A cross-reference section of the same kind as the last one of the file.</summary>
        private void CrossReferences(PdfOut w, SortedDictionary<int, long> offsets)
        {
            var start = w.Position;
            var xrefNumber = 0;
            if (reader.HasCrossReferenceStream)
                offsets[xrefNumber = _next++] = start;
            var runs = new List<(int First, List<long> Offsets)>();
            foreach (var (number, offset) in offsets)
            {
                if (runs.Count == 0 || runs[^1].First + runs[^1].Offsets.Count != number)
                    runs.Add((number, []));
                runs[^1].Offsets.Add(offset);
            }

            if (xrefNumber > 0)
            {
                var rows = new List<byte>(offsets.Count * 7);
                foreach (var offset in runs.SelectMany(r => r.Offsets))
                    rows.AddRange([1, (byte)(offset >> 32), (byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset, 0]);
                w.WriteInt(xrefNumber);
                w.Write(" 0 obj\n<</Type/XRef/W[1 5 1]/Index["u8);
                foreach (var (first, list) in runs)
                {
                    w.Separate();
                    w.WriteInt(first);
                    w.Write((byte)' ');
                    w.WriteInt(list.Count);
                }
                w.Write("]"u8);
                Trailer();
                w.Write("/Length "u8);
                w.WriteInt(rows.Count);
                w.Write(">>\nstream\n"u8);
                w.Write(rows.ToArray());
                w.Write("\nendstream\nendobj\n"u8);
            }
            else
            {
                w.Write("xref\n"u8);
                foreach (var (first, list) in runs)
                {
                    w.WriteInt(first);
                    w.Write((byte)' ');
                    w.WriteInt(list.Count);
                    w.Write((byte)'\n');
                    foreach (var offset in list)
                    {
                        w.WritePadded(offset, 10);
                        w.Write(" 00000 n \n"u8);
                    }
                }
                w.Write("trailer\n<<"u8);
                Trailer();
                w.Write(">>\n"u8);
            }
            w.Write("startxref\n"u8);
            w.WriteInt(start);
            w.Write("\n%%EOF\n"u8);

            void Trailer()
            {
                w.Write("/Size "u8);
                w.WriteInt(_next);
                w.Write("/Prev "u8);
                w.WriteInt(reader.StartXref);
                foreach (var key in (ReadOnlySpan<string>)["Root", "Info", "Encrypt"])
                {
                    if (reader.Trailer.GetRaw(key) is not { } value)
                        continue;
                    Number(value);
                    PdfSerializer.WriteName(w, key);
                    PdfSerializer.Write(w, value, null, 0);
                }
                if (reader.Trailer.GetArr("ID") is { Count: >= 2 } id)
                {
                    // The first part stays, the second is that of this revision.
                    w.Write("/ID"u8);
                    PdfSerializer.Write(w, new PdfArr([id[0], new PdfStr(RandomNumberGenerator.GetBytes(16), hex: true)]), null, 0);
                }
            }
        }
    }
}
