using System.IO.Compression;

namespace BlitzPdf.Operations;

/// <summary>
/// Writes an object graph as a new PDF file. Only the objects reachable from the catalog and the information
/// dictionary are written and numbered anew; stream data is copied as stored (never recompressed). Three layouts:
/// compact (object streams and a cross-reference stream), classic (cross-reference table) and linearized.
/// </summary>
internal sealed class PdfFileWriter
{
    private const int ObjectsPerStream = 200;

    /// <summary>Pack objects into object streams and write a cross-reference stream (ignored for linearized files).</summary>
    public bool ObjectStreams = true;
    public bool Linearize;

    /// <summary>Major × 10 + minor.</summary>
    public int Version = 17;
    public PdfCrypt? Crypt;
    public byte[] Id0 = [];
    public byte[] Id1 = [];
    public CancellationToken Cancellation;

    private PdfIndirect? _encryptRef;
    private readonly List<PdfIndirect> _numbered = [];
    private readonly Stack<PdfObj> _stack = new();

    public void Write(Stream output, PdfIndirect catalog, PdfIndirect? info, List<PdfIndirect> pages)
    {
        if (info is not null && info.Resolve() is not PdfDict)
            info = null;
        _encryptRef = Crypt is null ? null : new PdfIndirect(Crypt.Dictionary);
        try
        {
            if (Linearize)
                new Linearizer(this, output, catalog, info, pages).Write();
            else
                WriteSequential(output, catalog, info);
        }
        finally
        {
            foreach (var slot in _numbered)
            {
                slot.OutNumber = 0;
                slot.Mark = 0;
                slot.LinUse = 0;
                slot.LinPage = 0;
            }
        }
    }

    // ---------------------------------------------------------------- common

    private void WriteHeader(PdfOut w)
    {
        w.Write("%PDF-"u8);
        w.WriteInt(Version / 10);
        w.Write((byte)'.');
        w.WriteInt(Version % 10);
        w.Write("\n%"u8);
        w.Write([0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
    }

    /// <summary>"N 0 obj … endobj" for a numbered slot.</summary>
    private void WriteObject(PdfOut w, PdfIndirect slot)
    {
        Cancellation.ThrowIfCancellationRequested();
        var number = slot.OutNumber;
        var crypt = ReferenceEquals(slot, _encryptRef) ? null : Crypt;
        w.WriteInt(number);
        w.Write(" 0 obj\n"u8);
        var value = slot.Value;
        if (value is PdfStm stream)
        {
            var data = stream.Encoded;
            if (crypt is not null && !crypt.IsPlainStream(stream.Dict))
                data = crypt.Encrypt(crypt.StreamMethod, number, data);
            PdfSerializer.WriteDict(w, stream.Dict, crypt, number, data.Length);
            w.Write("\nstream\n"u8);
            w.WriteData(data);
            w.Write("\nendstream"u8);
        }
        else
            PdfSerializer.Write(w, value, crypt, number);
        w.Write("\nendobj\n"u8);
    }

    private void WriteTrailerEntries(PdfOut w, int size, PdfIndirect catalog, PdfIndirect? info)
    {
        w.Write("/Size "u8);
        w.WriteInt(size);
        w.Write("/Root "u8);
        w.WriteInt(catalog.OutNumber);
        w.Write(" 0 R"u8);
        if (info is { OutNumber: > 0 })
        {
            w.Write("/Info "u8);
            w.WriteInt(info.OutNumber);
            w.Write(" 0 R"u8);
        }
        w.Write("/ID[<"u8);
        w.WriteHex(Id0);
        w.Write("><"u8);
        w.WriteHex(Id1);
        w.Write(">]"u8);
        if (_encryptRef is { OutNumber: > 0 })
        {
            w.Write("/Encrypt "u8);
            w.WriteInt(_encryptRef.OutNumber);
            w.Write(" 0 R"u8);
        }
    }

    /// <summary>Pushes the references and containers directly inside a value (a stream: inside its dictionary).</summary>
    private static void PushChildren(Stack<PdfObj> stack, PdfObj value, bool isTopPage)
    {
        switch (value)
        {
            case PdfArr array:
                // Reverse order, so objects are met (and numbered) in document order.
                for (var i = array.Items.Count - 1; i >= 0; i--)
                    if (array.Items[i] is PdfIndirect or PdfArr or PdfDict)
                        stack.Push(array.Items[i]);
                break;
            case PdfStm stream:
                PushEntries(stack, stream.Dict, isStream: true, isTopPage: false);
                break;
            case PdfDict dict:
                PushEntries(stack, dict, isStream: false, isTopPage);
                break;
        }
    }

    private static void PushEntries(Stack<PdfObj> stack, PdfDict dict, bool isStream, bool isTopPage)
    {
        for (var i = dict.Count - 1; i >= 0; i--)
        {
            var value = dict.ValueAt(i);
            if (value is not (PdfIndirect or PdfArr or PdfDict))
                continue;
            if (isStream && dict.KeyAt(i) == "Length")
                continue;
            if (isTopPage && dict.KeyAt(i) is "Parent" or "Thumb")
                continue;
            stack.Push(value);
        }
    }

    // ---------------------------------------------------------------- sequential layouts

    /// <summary>Numbers every live object reachable from the roots, in the order they are found.</summary>
    private void NumberReachable(params ReadOnlySpan<PdfIndirect?> roots)
    {
        var stack = _stack;
        for (var i = roots.Length - 1; i >= 0; i--)
            if (roots[i] is { } root)
                stack.Push(root);
        while (stack.TryPop(out var item))
        {
            if (item is PdfIndirect slot)
            {
                if (slot.OutNumber != 0 || slot.IsDead)
                    continue;
                var value = slot.Value;
                if (value is PdfNull)
                    continue;
                _numbered.Add(slot);
                slot.OutNumber = _numbered.Count;
                PushChildren(stack, value, false);
            }
            else
                PushChildren(stack, item, false);
        }
    }

    private void WriteSequential(Stream output, PdfIndirect catalog, PdfIndirect? info)
    {
        NumberReachable(catalog, info, _encryptRef);
        var objects = _numbered;
        var w = new PdfOut(output);
        WriteHeader(w);

        if (!ObjectStreams)
        {
            var offsets = new long[objects.Count + 1];
            foreach (var slot in objects)
            {
                offsets[slot.OutNumber] = w.Position;
                WriteObject(w, slot);
                w.FlushIfLarge();
            }
            var xref = w.Position;
            w.Write("xref\n0 "u8);
            w.WriteInt(objects.Count + 1);
            w.Write("\n0000000000 65535 f \n"u8);
            for (var n = 1; n <= objects.Count; n++)
            {
                w.WritePadded(offsets[n], 10);
                w.Write(" 00000 n \n"u8);
            }
            w.Write("trailer\n<<"u8);
            WriteTrailerEntries(w, objects.Count + 1, catalog, info);
            w.Write(">>\nstartxref\n"u8);
            w.WriteInt(xref);
            w.Write("\n%%EOF\n"u8);
            w.Flush();
            return;
        }

        // Objects without stream data go into object streams, which get the numbers after all other objects.
        var total = objects.Count;
        var streamCount = 0;
        foreach (var slot in objects)
            if (slot.Value is not PdfStm && !ReferenceEquals(slot, _encryptRef))
                streamCount++;
        streamCount = (streamCount + ObjectsPerStream - 1) / ObjectsPerStream;
        var size = total + streamCount + 2; // + object 0 and the cross-reference stream
        var kind = new byte[size];
        var field1 = new long[size];
        var field2 = new int[size];

        var body = new PdfOut();
        var index = new PdfOut(capacity: 2048);
        var inBatch = 0;
        var batchNumber = total + 1;

        void FlushBatch()
        {
            if (inBatch == 0)
                return;
            var first = index.Length;
            index.Write(body.Span);
            var data = StreamFilters.Deflate(index.Span);
            if (Crypt is not null)
                data = Crypt.Encrypt(Crypt.StreamMethod, batchNumber, data);
            kind[batchNumber] = 1;
            field1[batchNumber] = w.Position;
            w.WriteInt(batchNumber);
            w.Write(" 0 obj\n<</Type/ObjStm/N "u8);
            w.WriteInt(inBatch);
            w.Write("/First "u8);
            w.WriteInt(first);
            w.Write("/Filter/FlateDecode/Length "u8);
            w.WriteInt(data.Length);
            w.Write(">>\nstream\n"u8);
            w.WriteData(data);
            w.Write("\nendstream\nendobj\n"u8);
            body.Clear();
            index.Clear();
            inBatch = 0;
            batchNumber++;
        }

        foreach (var slot in objects)
        {
            var n = slot.OutNumber;
            if (slot.Value is PdfStm || ReferenceEquals(slot, _encryptRef))
            {
                kind[n] = 1;
                field1[n] = w.Position;
                WriteObject(w, slot);
                w.FlushIfLarge();
                continue;
            }
            kind[n] = 2;
            field1[n] = batchNumber;
            field2[n] = inBatch;
            index.WriteInt(n);
            index.Write((byte)' ');
            index.WriteInt(body.Length);
            index.Write((byte)' ');
            PdfSerializer.Write(body, slot.Value, null, n);
            body.Write((byte)'\n');
            if (++inBatch == ObjectsPerStream)
                FlushBatch();
        }
        FlushBatch();

        var xrefNumber = batchNumber;
        size = xrefNumber + 1;
        var xrefOffset = w.Position;
        kind[xrefNumber] = 1;
        field1[xrefNumber] = xrefOffset;
        var offsetWidth = xrefOffset < 1 << 16 ? 2 : xrefOffset < 1 << 24 ? 3 : xrefOffset < 1L << 32 ? 4 : 5;
        var rowLength = 1 + offsetWidth + 2;

        // PNG "Up" predictor: rows of a cross-reference stream differ little from the row above.
        var rows = new byte[size * (rowLength + 1)];
        var previous = new byte[rowLength];
        var current = new byte[rowLength];
        for (var n = 0; n < size; n++)
        {
            current[0] = kind[n];
            var f1 = field1[n];
            for (var k = offsetWidth; k >= 1; k--)
            {
                current[k] = (byte)f1;
                f1 >>= 8;
            }
            var f2 = n == 0 ? 65535 : field2[n];
            current[offsetWidth + 1] = (byte)(f2 >> 8);
            current[offsetWidth + 2] = (byte)f2;
            var row = rows.AsSpan(n * (rowLength + 1), rowLength + 1);
            row[0] = 2;
            for (var k = 0; k < rowLength; k++)
                row[k + 1] = (byte)(current[k] - previous[k]);
            (previous, current) = (current, previous);
        }
        var packed = StreamFilters.Deflate(rows);
        w.WriteInt(xrefNumber);
        w.Write(" 0 obj\n<</Type/XRef/W[1 "u8);
        w.WriteInt(offsetWidth);
        w.Write(" 2]"u8);
        WriteTrailerEntries(w, size, catalog, info);
        w.Write("/Filter/FlateDecode/DecodeParms<</Predictor 12/Columns "u8);
        w.WriteInt(rowLength);
        w.Write(">>/Length "u8);
        w.WriteInt(packed.Length);
        w.Write(">>\nstream\n"u8);
        w.Write(packed);
        w.Write("\nendstream\nendobj\nstartxref\n"u8);
        w.WriteInt(xrefOffset);
        w.Write("\n%%EOF\n"u8);
        w.Flush();
    }

    // ---------------------------------------------------------------- linearized layout

    /// <summary>
    /// Linearized ("fast web view") layout, ISO 32000-1 Annex F: the linearization parameter dictionary, the
    /// cross-reference table and trailer of the first page, the catalog and document-level objects, the primary hint
    /// stream (page offset, shared object and outline hint tables), the objects of the first page, the other pages with their
    /// private objects, the objects shared by pages, everything else and the main cross-reference table.
    /// The file uses classic cross-reference tables and no object streams.
    /// </summary>
    private sealed class Linearizer(PdfFileWriter owner, Stream output, PdfIndirect catalog, PdfIndirect? info, List<PdfIndirect> pages)
    {
        private const byte FirstPage = 1, OpenDocument = 2, Outlines = 4, Other = 8, Root = 16;

        private readonly List<PdfIndirect> _all = owner._numbered;
        private readonly Stack<PdfObj> _stack = owner._stack;
        private int _stamp;

        /// <summary>Marks what is reachable from <paramref name="root"/> without entering another page.</summary>
        private void Mark(PdfObj root, PdfIndirect? topPage, byte use, int page, List<PdfIndirect>? record)
        {
            _stamp++;
            var stack = _stack;
            stack.Push(root);
            while (stack.TryPop(out var item))
            {
                if (item is not PdfIndirect slot)
                {
                    PushChildren(stack, item, false);
                    continue;
                }
                if (slot.IsDead || slot.Mark == _stamp)
                    continue;
                var isTop = ReferenceEquals(slot, topPage);
                if (slot.IsPageNode && !isTop)
                    continue; // another page: its objects belong to that page
                slot.Mark = _stamp;
                var value = slot.Value;
                if (value is PdfNull)
                    continue;
                if (slot.OutNumber == 0)
                {
                    slot.OutNumber = -1;
                    _all.Add(slot);
                }
                slot.LinUse |= use;
                if (page > 0)
                    slot.LinPage = slot.LinPage == 0 ? page : -1;
                record?.Add(slot);
                PushChildren(stack, value, isTop);
            }
        }

        public void Write()
        {
            if (pages.Count == 0)
                throw new PdfOperationException("A document without pages cannot be linearized.");
            var encrypt = owner._encryptRef;
            var catalogDict = (PdfDict)catalog.Resolve();

            // The outline needs an object of its own: its hint table names the first object of the outline.
            if (catalogDict.GetRaw("Outlines") is { } outlineRoot and not PdfIndirect && outlineRoot.Resolve() is PdfDict)
                catalogDict.Set("Outlines", new PdfIndirect(outlineRoot));

            // 1. Who uses each object.
            catalog.OutNumber = -1;
            catalog.LinUse = Root;
            _all.Add(catalog);
            for (var i = 0; i < catalogDict.Count; i++)
            {
                var use = catalogDict.KeyAt(i) switch
                {
                    "ViewerPreferences" or "PageMode" or "Threads" or "OpenAction" or "AcroForm" => OpenDocument,
                    "Outlines" => Outlines,
                    _ => Other,
                };
                Mark(catalogDict.ValueAt(i), null, use, 0, null);
            }
            if (info is not null)
                Mark(info, null, Other, 0, null);
            if (encrypt is not null)
                Mark(encrypt, null, OpenDocument, 0, null);
            var reached = new List<PdfIndirect>?[pages.Count];
            for (var i = 0; i < pages.Count; i++)
            {
                if (i > 0)
                    reached[i] = [];
                Mark(pages[i], pages[i], i == 0 ? FirstPage : (byte)0, i, reached[i]);
            }
            foreach (var page in pages)
                if (page.Resolve() is PdfDict dict && dict.GetRaw("Thumb") is { } thumb)
                    Mark(thumb, null, Other, 0, null);

            // 2. The parts of the file.
            var part4 = new List<PdfIndirect> { catalog };
            var part6 = new List<PdfIndirect> { pages[0] };
            var firstShared = new List<PdfIndirect>();
            var outlines = new List<PdfIndirect>();
            var privates = new List<PdfIndirect>?[pages.Count];
            var part8 = new List<PdfIndirect>();
            var part9 = new List<PdfIndirect>();
            foreach (var slot in _all)
            {
                var use = slot.LinUse;
                if ((use & Root) != 0 || slot.IsPageNode)
                    continue; // placed explicitly
                if ((use & Outlines) != 0)
                    outlines.Add(slot);
                else if ((use & OpenDocument) != 0)
                    part4.Add(slot);
                else if ((use & FirstPage) != 0)
                    (use == FirstPage && slot.LinPage == 0 ? part6 : firstShared).Add(slot);
                else if (slot.LinPage > 0 && use == 0)
                    (privates[slot.LinPage] ??= []).Add(slot);
                else if (slot.LinPage == -1)
                    part8.Add(slot);
                else
                    part9.Add(slot);
            }
            part6.AddRange(firstShared);
            // The outline is one group that starts with its root.
            if (catalogDict.GetRaw("Outlines") is PdfIndirect outlineFirst && outlines.Remove(outlineFirst))
                outlines.Insert(0, outlineFirst);
            if (catalogDict.GetName("PageMode") == "UseOutlines")
                part6.AddRange(outlines);
            else
                part9.AddRange(outlines);

            // 3. Numbers: the second half of the file first (1…), then the first half.
            var number = 0;
            var pageObjects = new int[pages.Count];
            pageObjects[0] = part6.Count;
            for (var i = 1; i < pages.Count; i++)
            {
                pages[i].OutNumber = ++number;
                pageObjects[i] = 1;
                if (privates[i] is { } list)
                {
                    foreach (var slot in list)
                        slot.OutNumber = ++number;
                    pageObjects[i] += list.Count;
                }
            }
            var firstShared8 = number + 1;
            foreach (var slot in part8)
                slot.OutNumber = ++number;
            foreach (var slot in part9)
                slot.OutNumber = ++number;
            var mainCount = number + 1; // entries of the main table, including object 0
            var linNumber = ++number;
            foreach (var slot in part4)
                slot.OutNumber = ++number;
            var hintNumber = ++number;
            var first6 = number + 1;
            foreach (var slot in part6)
                slot.OutNumber = ++number;
            var size = number + 1;

            // 4. Serialize the objects; only the places of the parts depend on each other.
            var starts = new long[size]; // relative to the buffer of the part
            var lengths = new int[size];
            var buffer4 = Serialize(part4, starts, lengths);
            var buffer6 = Serialize(part6, starts, lengths);
            var bufferMain = new PdfOut(capacity: 256 * 1024);
            var pageLengths = new long[pages.Count];
            pageLengths[0] = buffer6.Length;
            for (var i = 1; i < pages.Count; i++)
            {
                var before = bufferMain.Length;
                SerializeOne(bufferMain, pages[i], starts, lengths);
                if (privates[i] is { } list)
                    foreach (var slot in list)
                        SerializeOne(bufferMain, slot, starts, lengths);
                pageLengths[i] = bufferMain.Length - before;
            }
            foreach (var slot in part8)
                SerializeOne(bufferMain, slot, starts, lengths);
            foreach (var slot in part9)
                SerializeOne(bufferMain, slot, starts, lengths);

            // 5. Shared object references of the pages after the first.
            var sharedIds = new List<int>?[pages.Count];
            for (var i = 1; i < pages.Count; i++)
            {
                foreach (var slot in reached[i]!)
                {
                    var n = slot.OutNumber;
                    int id;
                    if (n >= first6)
                        id = n - first6;
                    else if (n >= firstShared8 && n < firstShared8 + part8.Count)
                        id = part6.Count + n - firstShared8;
                    else
                        continue;
                    (sharedIds[i] ??= []).Add(id);
                }
            }

            // 6. Layout.
            var header = new PdfOut(capacity: 2048);
            owner.WriteHeader(header);
            var linOffset = header.Length;
            var linLength = LinearizationDictionary(null, linNumber, 0, 0, 0, 0, 0, 0, 0);
            var firstXref = linOffset + linLength;
            var firstCount = size - mainCount;
            var trailer = new PdfOut(capacity: 512);
            WriteFirstTrailer(trailer, size, 0);
            var firstXrefLength = 5 + Digits(mainCount) + 1 + Digits(firstCount) + 1 + firstCount * 20 + trailer.Length;
            var part4Offset = firstXref + firstXrefLength;
            var hintOffset = part4Offset + buffer4.Length;
            var hint = BuildHint(hintNumber, 0, 0, 0);
            var hintLength = hint.Length;
            var part6Offset = hintOffset + hintLength;
            var endOfFirstPage = part6Offset + buffer6.Length;
            var mainOffset = (long)endOfFirstPage;
            var mainXref = mainOffset + bufferMain.Length;
            var sharedOffset = part8.Count == 0 ? 0 : mainOffset + starts[firstShared8];

            // Locations in hint tables do not count the hint stream itself.
            long outlineOffset = 0;
            if (outlines.Count > 0)
            {
                var n = outlines[0].OutNumber;
                outlineOffset = (n >= first6 ? part6Offset : mainOffset) + starts[n] - hintLength;
            }
            hint = BuildHint(hintNumber, part6Offset - hintLength, sharedOffset == 0 ? 0 : sharedOffset - hintLength, outlineOffset);
            if (hint.Length != hintLength)
                throw new InvalidOperationException("The hint stream changed its size.");

            var tail = new PdfOut(capacity: mainCount * 20 + 128);
            tail.Write("xref\n0 "u8);
            tail.WriteInt(mainCount);
            var firstEntry = mainXref + tail.Length; // the white space before the entry of object 0
            tail.Write("\n0000000000 65535 f \n"u8);
            for (var n = 1; n < mainCount; n++)
            {
                tail.WritePadded(mainOffset + starts[n], 10);
                tail.Write(" 00000 n \n"u8);
            }
            tail.Write("trailer\n<</Size "u8);
            tail.WriteInt(mainCount);
            tail.Write(">>\nstartxref\n"u8);
            tail.WriteInt(firstXref);
            tail.Write("\n%%EOF\n"u8);
            var fileLength = mainXref + tail.Length;

            // 7. Output.
            LinearizationDictionary(header, linNumber, fileLength, hintOffset, hintLength, pages[0].OutNumber, endOfFirstPage, pages.Count, firstEntry);
            header.Write("xref\n"u8);
            header.WriteInt(mainCount);
            header.Write((byte)' ');
            header.WriteInt(firstCount);
            header.Write((byte)'\n');
            for (var n = mainCount; n < size; n++)
            {
                long offset;
                if (n == linNumber)
                    offset = linOffset;
                else if (n == hintNumber)
                    offset = hintOffset;
                else if (n >= first6)
                    offset = part6Offset + starts[n];
                else
                    offset = part4Offset + starts[n];
                header.WritePadded(offset, 10);
                header.Write(" 00000 n \n"u8);
            }
            WriteFirstTrailer(header, size, mainXref);
            if (header.Length != part4Offset)
                throw new InvalidOperationException("The first-page cross-reference section changed its size.");

            output.Write(header.Span);
            output.Write(buffer4.Span);
            output.Write(hint);
            output.Write(buffer6.Span);
            output.Write(bufferMain.Span);
            output.Write(tail.Span);

            // ---- local helpers

            byte[] BuildHint(int hintObject, long firstPageOffset, long sharedLocation, long outlineLocation)
            {
                var bits = new BitWriter();

                // Page offset hint table (F.4.1 / table F.3 and F.4).
                int minObjects = int.MaxValue, maxObjects = 0, maxShared = 0;
                long minLength = long.MaxValue, maxLength = 0;
                for (var i = 0; i < pages.Count; i++)
                {
                    minObjects = Math.Min(minObjects, pageObjects[i]);
                    maxObjects = Math.Max(maxObjects, pageObjects[i]);
                    minLength = Math.Min(minLength, pageLengths[i]);
                    maxLength = Math.Max(maxLength, pageLengths[i]);
                    maxShared = Math.Max(maxShared, sharedIds[i]?.Count ?? 0);
                }
                var sharedTotal = part6.Count + part8.Count;
                var bitsObjects = BitsFor(maxObjects - minObjects);
                var bitsLength = BitsFor(maxLength - minLength);
                var bitsShared = BitsFor(maxShared);
                var bitsSharedId = BitsFor(sharedTotal);
                bits.Write(minObjects, 32);
                bits.Write(firstPageOffset, 32);
                bits.Write(bitsObjects, 16);
                bits.Write(minLength, 32);
                bits.Write(bitsLength, 16);
                bits.Write(0, 32); // least offset of a content stream
                bits.Write(0, 16);
                bits.Write(minLength, 32); // content stream lengths: the page lengths, as other linearizers write
                bits.Write(bitsLength, 16);
                bits.Write(bitsShared, 16);
                bits.Write(bitsSharedId, 16);
                bits.Write(0, 16); // numerator of the fractional position
                bits.Write(4, 16); // denominator
                for (var i = 0; i < pages.Count; i++)
                    bits.Write(pageObjects[i] - minObjects, bitsObjects);
                bits.Align();
                for (var i = 0; i < pages.Count; i++)
                    bits.Write(pageLengths[i] - minLength, bitsLength);
                bits.Align();
                for (var i = 0; i < pages.Count; i++)
                    bits.Write(sharedIds[i]?.Count ?? 0, bitsShared);
                bits.Align();
                for (var i = 0; i < pages.Count; i++)
                    if (sharedIds[i] is { } ids)
                        foreach (var id in ids)
                            bits.Write(id, bitsSharedId);
                bits.Align();
                // Numerators: 0 bits each. Content stream offsets: 0 bits each.
                for (var i = 0; i < pages.Count; i++)
                    bits.Write(pageLengths[i] - minLength, bitsLength);
                bits.Align();
                var sharedTable = bits.Length;

                // Shared object hint table (F.4.2 / table F.5 and F.6): the objects of the first page, then part 8.
                var minGroup = int.MaxValue;
                var maxGroup = 0;
                foreach (var slot in part6)
                {
                    minGroup = Math.Min(minGroup, lengths[slot.OutNumber]);
                    maxGroup = Math.Max(maxGroup, lengths[slot.OutNumber]);
                }
                foreach (var slot in part8)
                {
                    minGroup = Math.Min(minGroup, lengths[slot.OutNumber]);
                    maxGroup = Math.Max(maxGroup, lengths[slot.OutNumber]);
                }
                var bitsGroup = BitsFor(maxGroup - minGroup);
                bits.Write(part8.Count == 0 ? 0 : firstShared8, 32);
                bits.Write(sharedLocation, 32);
                bits.Write(part6.Count, 32);
                bits.Write(sharedTotal, 32);
                bits.Write(0, 16); // every group is one object
                bits.Write(minGroup, 32);
                bits.Write(bitsGroup, 16);
                foreach (var slot in part6)
                    bits.Write(lengths[slot.OutNumber] - minGroup, bitsGroup);
                foreach (var slot in part8)
                    bits.Write(lengths[slot.OutNumber] - minGroup, bitsGroup);
                bits.Align();
                for (var i = 0; i < sharedTotal; i++)
                    bits.Write(0, 1); // no signature
                bits.Align();

                // Outline hint table (a generic hint table, F.4.3 / table F.9).
                var outlineTable = bits.Length;
                if (outlines.Count > 0)
                {
                    long outlineLength = 0;
                    foreach (var slot in outlines)
                        outlineLength += lengths[slot.OutNumber];
                    bits.Write(outlines[0].OutNumber, 32);
                    bits.Write(outlineLocation, 32);
                    bits.Write(outlines.Count, 32);
                    bits.Write(outlineLength, 32);
                }

                ReadOnlySpan<byte> data = bits.ToArray();
                var crypt = owner.Crypt;
                if (crypt is not null)
                    data = crypt.Encrypt(crypt.StreamMethod, hintObject, data);
                var w = new PdfOut(capacity: data.Length + 96);
                w.WriteInt(hintObject);
                w.Write(" 0 obj\n<</S "u8);
                w.WriteInt(sharedTable);
                if (outlines.Count > 0)
                {
                    w.Write("/O "u8);
                    w.WriteInt(outlineTable);
                }
                w.Write("/Length "u8);
                w.WriteInt(data.Length);
                w.Write(">>\nstream\n"u8);
                w.Write(data);
                w.Write("\nendstream\nendobj\n"u8);
                return w.ToArray();
            }

            void WriteFirstTrailer(PdfOut w, int totalSize, long previous)
            {
                w.Write("trailer\n<<"u8);
                owner.WriteTrailerEntries(w, totalSize, catalog, info);
                w.Write("/Prev "u8);
                var before = w.Length;
                w.WriteInt(previous);
                for (var k = w.Length - before; k < 10; k++)
                    w.Write((byte)' ');
                w.Write(">>\nstartxref\n0\n%%EOF\n"u8);
            }
        }

        /// <summary>Writes the linearization parameter dictionary with a fixed size; returns that size.</summary>
        private static int LinearizationDictionary(PdfOut? w, int number, long length, long hintOffset, long hintLength, int firstPageObject, long endOfFirstPage, int pageCount, long mainXrefEntry)
        {
            var text = $"{number} 0 obj\n<</Linearized 1/L {length}/H[{hintOffset} {hintLength}]/O {firstPageObject}/E {endOfFirstPage}/N {pageCount}/T {mainXrefEntry}>>";
            // Room for seven numbers of up to 10 digits (the template above has seven one-digit numbers when all are 0).
            var size = $"{number} 0 obj\n<</Linearized 1/L /H[ ]/O /E /N /T >>".Length + 70 + "\nendobj\n".Length;
            if (w is not null)
            {
                w.WriteAscii(text);
                for (var k = text.Length + "\nendobj\n".Length; k < size; k++)
                    w.Write((byte)' ');
                w.Write("\nendobj\n"u8);
            }
            return size;
        }

        private PdfOut Serialize(List<PdfIndirect> slots, long[] starts, int[] lengths)
        {
            var w = new PdfOut(capacity: 16 * 1024);
            foreach (var slot in slots)
                SerializeOne(w, slot, starts, lengths);
            return w;
        }

        private void SerializeOne(PdfOut w, PdfIndirect slot, long[] starts, int[] lengths)
        {
            var start = w.Length;
            owner.WriteObject(w, slot);
            starts[slot.OutNumber] = start;
            lengths[slot.OutNumber] = w.Length - start;
        }

        private static int Digits(long value)
        {
            var digits = 1;
            while (value >= 10)
            {
                value /= 10;
                digits++;
            }
            return digits;
        }

        private static int BitsFor(long value)
        {
            var bits = 0;
            while (value > 0)
            {
                bits++;
                value >>= 1;
            }
            return bits;
        }
    }

    /// <summary>Packs numbers of any bit width, most significant bit first.</summary>
    private sealed class BitWriter
    {
        private readonly MemoryStream _bytes = new();
        private int _current;
        private int _used;

        public int Length => (int)_bytes.Length + (_used > 0 ? 1 : 0);

        public void Write(long value, int bits)
        {
            for (var i = bits - 1; i >= 0; i--)
            {
                _current = _current << 1 | (int)(value >> i & 1);
                if (++_used == 8)
                {
                    _bytes.WriteByte((byte)_current);
                    _current = 0;
                    _used = 0;
                }
            }
        }

        public void Align()
        {
            if (_used > 0)
            {
                _bytes.WriteByte((byte)(_current << (8 - _used)));
                _current = 0;
                _used = 0;
            }
        }

        public byte[] ToArray()
        {
            Align();
            return _bytes.ToArray();
        }
    }
}
