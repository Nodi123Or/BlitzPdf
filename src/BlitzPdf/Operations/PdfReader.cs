namespace BlitzPdf.Operations;

/// <summary>
/// Reads an existing PDF file held in memory: the cross-reference data (classic tables, cross-reference streams,
/// hybrid files, incremental updates), object streams and encryption. Only the cross-reference data is read when the
/// file is opened; every object is parsed when it is first used. A file with damaged cross-reference data is
/// recovered by scanning for the objects.
/// </summary>
internal sealed class PdfReader
{
    private const byte Unset = 0, InUse = 1, Compressed = 2, Free = 3;

    private readonly byte[] _data;
    private readonly int _base;
    private byte[] _type = [];
    private int[] _field1 = []; // offset | number of the object stream
    private int[] _field2 = []; // generation | index in the object stream
    private PdfIndirect?[] _objects = [];
    private Dictionary<int, ObjectStream?>? _objectStreams;
    private List<int>? _recoveredObjectStreams;
    private bool _recovered;
    private int _encryptNumber;
    private int _lengthDepth;
    private long _decodedStructure;
    private long _parsed;

    /// <summary>The trailer of the newest revision, completed with entries of older ones.</summary>
    public PdfDict Trailer { get; private set; } = new(0);

    /// <summary>Set when the file is encrypted (the password was accepted).</summary>
    public PdfCrypt? Crypt { get; }

    /// <summary>The PDF version as major × 10 + minor (17 = 1.7), the higher of the header and the catalog.</summary>
    public int Version { get; }

    public PdfDict Catalog { get; }

    public PdfIndirect CatalogRef { get; }

    /// <summary>Where the newest cross-reference section starts.</summary>
    public long StartXref { get; private set; }

    /// <summary>The newest cross-reference section is a stream, not a table.</summary>
    public bool HasCrossReferenceStream { get; private set; }

    /// <summary>
    /// The file can be extended as it is: its cross-reference data is right, and no object number was used twice
    /// (references are written with generation 0).
    /// </summary>
    public bool CanAppend
    {
        get
        {
            if (_recovered || _base != 0 || CatalogRef.Source is null)
                return false;
            for (var i = 0; i < _type.Length; i++)
                if (_type[i] == InUse && _field2[i] != 0)
                    return false;
            return true;
        }
    }

    /// <summary>One more than the highest object number.</summary>
    public int Size => (int)Math.Clamp(Trailer.GetInt("Size"), Math.Max(1, _type.AsSpan().LastIndexOfAnyExcept(Unset) + 1), int.MaxValue / 2);

    /// <summary>The object with this value; null if the value is part of another object.</summary>
    public PdfIndirect? Find(PdfDict value) => Array.Find(_objects, o => o is not null && o.IsLoaded && ReferenceEquals(o.Value, value));

    private sealed class ObjectStream(byte[] data, int first, int[] numbers, int[] offsets)
    {
        public readonly byte[] Data = data;
        public readonly int First = first;
        public readonly int[] Numbers = numbers;
        public readonly int[] Offsets = offsets;
    }

    public PdfReader(byte[] data, string? password)
    {
        ArgumentNullException.ThrowIfNull(data);
        _data = data;
        _parsed = -(16L << 20);
        var header = data.AsSpan(0, Math.Min(data.Length, 1024)).IndexOf("%PDF-"u8);
        if (header < 0)
            throw new PdfOperationException("The data is not a PDF file (no %PDF header).");
        _base = header;
        var version = 14;
        if (header + 8 <= data.Length && char.IsAsciiDigit((char)data[header + 5]) && data[header + 6] == '.' && char.IsAsciiDigit((char)data[header + 7]))
            version = (data[header + 5] - '0') * 10 + (data[header + 7] - '0');

        try
        {
            ReadCrossReferences();
        }
        catch (Exception e) when (e is not (OutOfMemoryException or DecodedSizeException))
        {
            Recover(keepTrailer: false);
        }
        if (!_recovered && Trailer.GetRaw("Root") is not PdfIndirect)
            Recover(keepTrailer: false);

        if (Trailer.Get("Encrypt") is PdfDict encrypt)
        {
            _encryptNumber = (Trailer.GetRaw("Encrypt") as PdfIndirect)?.Number ?? 0;
            var id0 = (Trailer.GetArr("ID") is { Count: > 0 } id ? id[0] as PdfStr : null)?.Value ?? [];
            Crypt = PdfCrypt.Open(encrypt, id0, password);
        }
        RegisterRecoveredObjectStreams();

        var catalog = Trailer.GetDict("Root");
        if (catalog is null && !_recovered)
        {
            Recover(keepTrailer: true);
            RegisterRecoveredObjectStreams();
            catalog = Trailer.GetDict("Root");
        }
        if (catalog is null)
            throw new PdfOperationException("The PDF has no document catalog (the file is damaged beyond recovery).");
        // Cross-reference data that reads without error can still be wrong: a document without a single page is
        // the sign of that, and the objects in the file itself are the better source then.
        var pages = ReadPages(catalog, out var nodes);
        if (pages.Count == 0 && !_recovered)
        {
            Recover(keepTrailer: true);
            RegisterRecoveredObjectStreams();
            catalog = Trailer.GetDict("Root") ?? catalog;
            pages = ReadPages(catalog, out nodes);
        }
        foreach (var node in nodes)
            node.IsPageNode = true;
        Pages = pages;
        Catalog = catalog;
        CatalogRef = Trailer.GetRaw("Root") as PdfIndirect ?? new PdfIndirect(catalog);

        if (catalog.GetName("Version") is { Length: 3 } v && char.IsAsciiDigit(v[0]) && v[1] == '.' && char.IsAsciiDigit(v[2]))
            version = Math.Max(version, (v[0] - '0') * 10 + (v[2] - '0'));
        Version = version;
    }

    // ---------------------------------------------------------------- objects

    /// <summary>The slot of an indirect object; a number outside the file gives a slot holding null.</summary>
    public PdfIndirect GetIndirect(long number)
    {
        if (number <= 0 || number > _data.Length)
            return new PdfIndirect(PdfNull.Instance);
        var n = (int)number;
        if (n >= _objects.Length)
            Array.Resize(ref _objects, Math.Max(n + 1, Math.Min(_objects.Length * 2, _data.Length + 1)));
        return _objects[n] ??= new PdfIndirect(this, n);
    }

    /// <summary>Parses the object of a slot (called once per object, by the slot).</summary>
    public PdfObj LoadObject(PdfIndirect slot)
    {
        var n = slot.Number;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (n >= _type.Length)
                return PdfNull.Instance;
            PdfObj? value;
            try
            {
                value = _type[n] switch
                {
                    InUse => ParseAt(n, _field1[n]),
                    Compressed => LoadCompressed(_field1[n], _field2[n], n),
                    _ => PdfNull.Instance,
                };
            }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or InvalidCastException)
            {
                value = null;
            }
            if (value is not null)
                return value;
            if (_recovered)
                break;
            // The cross-reference data points to the wrong place: rebuild it from the objects in the file.
            Recover(keepTrailer: true);
            RegisterRecoveredObjectStreams();
        }
        return PdfNull.Instance;
    }

    /// <summary>
    /// Counts the bytes an object takes, stream data included. Objects lie next to each other, so all of them together
    /// are about as long as the file, or twice that when it is recovered. In a file made to do harm (or damaged beyond
    /// use) thousands of objects can each reach to the end of the file.
    /// </summary>
    private void Count(long bytes)
    {
        _parsed += bytes;
        if (_parsed > 4 * (_data.Length + _decodedStructure))
            throw new DecodedSizeException("The objects of the PDF overlap: the file is damaged beyond recovery.");
    }

    /// <summary>The object "<paramref name="number"/> G obj" at the offset; null when it is not there.</summary>
    private PdfObj? ParseAt(int number, int offset)
    {
        var position = _base + offset;
        if (position < 0 || position >= _data.Length)
            return null;
        var crypt = number == _encryptNumber ? null : Crypt;
        var parser = new PdfParser(_data, position, _data.Length, this, crypt, number);
        if (!parser.TryReadUInt(out var found) || !parser.TryReadUInt(out var generation) || !parser.TryKeyword("obj"u8) || found != number)
            return null;
        if (generation != 0 && crypt is not null)
            parser = new PdfParser(_data, parser.Position, _data.Length, this, crypt, number, (int)generation);
        return ParseBody(ref parser, crypt, number, (int)generation);
    }

    /// <summary>The object after "N G obj": a value, or a dictionary followed by stream data.</summary>
    private PdfObj ParseBody(ref PdfParser parser, PdfCrypt? crypt, int number, int generation)
    {
        var value = ParseCounted(ref parser);
        if (value is not PdfDict dict || !parser.TryKeyword("stream"u8))
            return value;

        var data = _data;
        var start = parser.Position;
        if (start < data.Length && data[start] == '\r')
            start++;
        if (start < data.Length && data[start] == '\n')
            start++;

        long length = -1;
        var rawLength = dict.GetRaw("Length");
        if (rawLength is PdfInt direct)
            length = direct.Value;
        else if (rawLength is PdfIndirect reference && reference.Number != number && _lengthDepth < 8)
        {
            // The length object could itself be a stream with an indirect length, and so on: no deep chains.
            _lengthDepth++;
            try
            {
                if (reference.Resolve() is PdfInt indirect)
                    length = indirect.Value;
            }
            finally
            {
                _lengthDepth--;
            }
        }

        if (length < 0 || start + length > data.Length || !EndStreamFollows(start + (int)length))
        {
            // Wrong or missing /Length: the data ends at the next "endstream".
            var rest = data.AsSpan(start);
            var end = Next(rest, start, "endstream"u8, ref _lastEndStream);
            if (end < 0)
            {
                end = Next(rest, start, "endobj"u8, ref _lastEndObject);
                if (end < 0)
                    end = rest.Length;
            }
            if (end >= 2 && rest[end - 2] == '\r' && rest[end - 1] == '\n')
                end -= 2;
            else if (end >= 1 && (rest[end - 1] == '\n' || rest[end - 1] == '\r'))
                end--;
            length = end;
        }

        Count(length);
        var stream = new PdfStm(dict, data, start, (int)length, crypt, number, generation);
        if (crypt is not null)
            TakeCryptFilter(stream);
        return stream;
    }

    private PdfObj ParseCounted(ref PdfParser parser)
    {
        var start = parser.Position;
        try
        {
            return parser.ParseObject();
        }
        finally
        {
            Count(parser.Position - start);
        }
    }

    private int _lastEndStream = -1, _lastEndObject = -1;

    /// <summary>The next <paramref name="keyword"/>; the place of the last one is kept, so that it is not searched for in vain again and again.</summary>
    private int Next(ReadOnlySpan<byte> rest, int start, ReadOnlySpan<byte> keyword, ref int last)
    {
        if (last < 0)
            last = Math.Max(0, _data.AsSpan().LastIndexOf(keyword));
        return start > last ? -1 : rest.IndexOf(keyword);
    }

    private bool EndStreamFollows(int position)
    {
        var data = _data;
        var limit = Math.Min(data.Length, position + 8);
        while (position < limit && PdfParser.IsWhite(data[position]))
            position++;
        return data.AsSpan(position).StartsWith("endstream"u8)
            // Some producers write the keyword of the object directly.
            || data.AsSpan(position).StartsWith("endobj"u8);
    }

    /// <summary>
    /// A leading /Crypt filter names the crypt filter of this one stream. It is noted and removed, so that the
    /// stream can be written with other (or no) encryption.
    /// </summary>
    private static void TakeCryptFilter(PdfStm stream)
    {
        var dict = stream.Dict;
        var filter = dict.Get("Filter");
        var parms = dict.Get("DecodeParms");
        if (filter is PdfName { Value: "Crypt" })
        {
            stream.CryptFilter = (parms as PdfDict)?.GetName("Name") ?? "Identity";
            dict.Remove("Filter");
            dict.Remove("DecodeParms");
        }
        else if (filter is PdfArr { Count: > 0 } filters && filters[0] is PdfName { Value: "Crypt" })
        {
            var first = parms is PdfArr { Count: > 0 } list ? list[0] as PdfDict : parms as PdfDict;
            stream.CryptFilter = first?.GetName("Name") ?? "Identity";
            var remaining = new PdfArr(filters.Items.Skip(1));
            if (remaining.Count == 0)
            {
                dict.Remove("Filter");
                dict.Remove("DecodeParms");
            }
            else
            {
                dict.Set("Filter", remaining);
                if (parms is PdfArr { Count: > 0 } all)
                    dict.Set("DecodeParms", new PdfArr(all.Items.Skip(1)));
                else
                    dict.Remove("DecodeParms");
            }
        }
    }

    private PdfObj? LoadCompressed(int streamNumber, int index, int number)
    {
        var stream = GetObjectStream(streamNumber);
        if (stream is null)
            return PdfNull.Instance;
        var numbers = stream.Numbers;
        if ((uint)index >= (uint)numbers.Length || numbers[index] != number)
        {
            index = Array.IndexOf(numbers, number);
            if (index < 0)
                return PdfNull.Instance;
        }
        var position = stream.First + stream.Offsets[index];
        if (position < 0 || position >= stream.Data.Length)
            return PdfNull.Instance;
        var parser = new PdfParser(stream.Data, position, stream.Data.Length, this);
        return ParseCounted(ref parser);
    }

    private ObjectStream? GetObjectStream(int number)
    {
        _objectStreams ??= [];
        if (_objectStreams.TryGetValue(number, out var cached))
            return cached;
        ObjectStream? result = null;
        _objectStreams[number] = null; // while it loads: an object stream cannot need itself
        if (number < _type.Length && _type[number] == InUse && GetIndirect(number).Resolve() is PdfStm stm)
        {
            try
            {
                result = ReadObjectStream(stm);
            }
            catch (PdfOperationException e) when (e is not DecodedSizeException)
            {
            }
        }
        (_objectStreams ??= [])[number] = result;
        return result;
    }

    /// <summary>Object streams stay in memory, so the limit is for all of them together.</summary>
    private byte[] DecodeStructure(PdfStm stm)
    {
        var data = stm.Decode(Math.Max(0, ResourceLimits.MaxDecodedPdfBytes - _decodedStructure));
        _decodedStructure += data.Length;
        return data;
    }

    private ObjectStream ReadObjectStream(PdfStm stm)
    {
        var data = DecodeStructure(stm);
        var count = (int)Math.Clamp(stm.Dict.GetInt("N"), 0, data.Length);
        var first = (int)Math.Clamp(stm.Dict.GetInt("First"), 0, data.Length);
        var numbers = new int[count];
        var offsets = new int[count];
        var parser = new PdfParser(data, 0, first, null);
        for (var i = 0; i < count; i++)
        {
            if (!parser.TryReadUInt(out var n) || !parser.TryReadUInt(out var offset))
            {
                Array.Resize(ref numbers, i);
                Array.Resize(ref offsets, i);
                break;
            }
            numbers[i] = (int)Math.Min(n, int.MaxValue);
            offsets[i] = (int)Math.Min(offset, int.MaxValue - first);
        }
        return new ObjectStream(data, first, numbers, offsets);
    }

    // ---------------------------------------------------------------- cross-reference data

    private void EnsureEntries(int count)
    {
        if (count <= _type.Length)
            return;
        var size = Math.Max(count, _type.Length * 2);
        Array.Resize(ref _type, size);
        Array.Resize(ref _field1, size);
        Array.Resize(ref _field2, size);
    }

    /// <summary>Records an entry unless a newer revision already has one for the object.</summary>
    private bool AddEntry(long number, byte type, long field1, long field2)
    {
        if (number < 0 || number > _data.Length)
            return false;
        var n = (int)number;
        EnsureEntries(n + 1);
        if (_type[n] != Unset)
            return false;
        if (type == InUse && (field1 <= 0 || field1 >= _data.Length))
            type = Free;
        _type[n] = type;
        _field1[n] = (int)Math.Min(field1, int.MaxValue);
        _field2[n] = (int)Math.Min(field2, int.MaxValue);
        return true;
    }

    private void ReadCrossReferences()
    {
        var data = _data;
        var tailStart = Math.Max(0, data.Length - 2048);
        var marker = data.AsSpan(tailStart).LastIndexOf("startxref"u8);
        if (marker < 0)
            throw new PdfOperationException("No startxref.");
        var parser = new PdfParser(data, tailStart + marker + 9, data.Length, null);
        if (!parser.TryReadUInt(out var offset))
            throw new PdfOperationException("No startxref offset.");
        StartXref = offset;

        PdfDict? trailer = null;
        var visited = new HashSet<long>();
        var next = offset;
        while (next > 0 && visited.Add(next))
        {
            var section = ReadSection(next, out var previous);
            if (trailer is null)
            {
                trailer = section;
                HasCrossReferenceStream = section.GetName("Type") == "XRef";
            }
            else
                Complete(trailer, section);
            next = previous;
        }
        Trailer = trailer ?? throw new PdfOperationException("No trailer.");
    }

    private static void Complete(PdfDict trailer, PdfDict older)
    {
        foreach (var key in (ReadOnlySpan<string>)["Root", "Info", "ID", "Encrypt"])
            if (!trailer.Contains(key) && older.GetRaw(key) is { } value)
                trailer.Set(key, value);
    }

    private PdfDict ReadSection(long offset, out long previous)
    {
        var position = _base + offset;
        if (position >= _data.Length)
            throw new PdfOperationException("Cross-reference offset outside the file.");
        var parser = new PdfParser(_data, (int)position, _data.Length, this);
        PdfDict trailer;
        if (parser.TryKeyword("xref"u8))
        {
            List<int>? freed = null;
            while (!parser.TryKeyword("trailer"u8))
            {
                if (!parser.TryReadUInt(out var first) || !parser.TryReadUInt(out var count))
                    throw new PdfOperationException("Damaged cross-reference table.");
                for (long i = 0; i < count; i++)
                {
                    if (!parser.TryReadUInt(out var entryOffset) || !parser.TryReadUInt(out var generation))
                        throw new PdfOperationException("Damaged cross-reference table.");
                    parser.SkipWhite();
                    if (parser.AtEnd)
                        throw new PdfOperationException("Damaged cross-reference table.");
                    var kind = _data[parser.Position++];
                    if (kind == 'n')
                        AddEntry(first + i, InUse, entryOffset, generation);
                    else if (kind == 'f')
                    {
                        if (AddEntry(first + i, Free, 0, 0))
                            (freed ??= []).Add((int)(first + i));
                    }
                    else
                        throw new PdfOperationException("Damaged cross-reference table.");
                }
            }
            trailer = ParseCounted(ref parser) as PdfDict ?? throw new PdfOperationException("Damaged trailer.");
            // Hybrid file: the objects in object streams are listed in an extra cross-reference stream.
            // The table lists those objects as free, so its free entries must not hide them.
            if (trailer.Get("XRefStm") is PdfInt hybrid)
            {
                if (freed is not null)
                    foreach (var n in freed)
                        _type[n] = Unset;
                try
                {
                    ReadXrefStream(hybrid.Value);
                }
                catch (PdfOperationException e) when (e is not DecodedSizeException)
                {
                }
                if (freed is not null)
                    foreach (var n in freed)
                        if (_type[n] == Unset)
                            _type[n] = Free;
            }
        }
        else
            trailer = ReadXrefStream(offset);
        previous = trailer.GetInt("Prev", -1);
        return trailer;
    }

    private PdfDict ReadXrefStream(long offset)
    {
        var position = _base + offset;
        if (position >= _data.Length)
            throw new PdfOperationException("Cross-reference offset outside the file.");
        var parser = new PdfParser(_data, (int)position, _data.Length, this);
        if (!parser.TryReadUInt(out var number) || !parser.TryReadUInt(out var generation) || !parser.TryKeyword("obj"u8))
            throw new PdfOperationException("No cross-reference data at the startxref offset.");
        if (ParseBody(ref parser, null, (int)Math.Min(number, int.MaxValue), (int)generation) is not PdfStm stream)
            throw new PdfOperationException("The cross-reference stream is damaged.");

        var dict = stream.Dict;
        if (dict.GetArr("W") is not { Count: >= 3 } w)
            throw new PdfOperationException("The cross-reference stream has no /W.");
        int w0 = (int)w.Number(0), w1 = (int)w.Number(1), w2 = (int)w.Number(2);
        if (w0 is < 0 or > 8 || w1 is < 0 or > 8 || w2 is < 0 or > 8 || w0 + w1 + w2 == 0)
            throw new PdfOperationException("The cross-reference stream has an invalid /W.");
        var rows = DecodeStructure(stream);
        var rowLength = w0 + w1 + w2;
        var size = dict.GetInt("Size");
        var index = dict.GetArr("Index");
        var sections = index is null ? 1 : index.Count / 2;
        var row = 0;
        for (var s = 0; s < sections; s++)
        {
            var first = index is null ? 0 : (long)index.Number(s * 2);
            var count = index is null ? size : (long)index.Number(s * 2 + 1);
            for (long i = 0; i < count && row + rowLength <= rows.Length; i++, row += rowLength)
            {
                var type = w0 == 0 ? 1 : Field(rows, row, w0);
                var f1 = Field(rows, row + w0, w1);
                var f2 = Field(rows, row + w0 + w1, w2);
                switch (type)
                {
                    case 0:
                        AddEntry(first + i, Free, 0, 0);
                        break;
                    case 1:
                        AddEntry(first + i, InUse, f1, f2);
                        break;
                    case 2:
                        AddEntry(first + i, Compressed, f1, f2);
                        break;
                }
            }
        }
        return dict;

        static long Field(byte[] data, int start, int width)
        {
            long v = 0;
            for (var k = 0; k < width; k++)
                v = v << 8 | data[start + k];
            return v & long.MaxValue;
        }
    }

    // ---------------------------------------------------------------- recovery

    /// <summary>
    /// Rebuilds the cross-reference data by scanning the file for "N G obj"; for an object written several times the
    /// last one counts (incremental updates append).
    /// </summary>
    private void Recover(bool keepTrailer)
    {
        _recovered = true;
        Array.Clear(_type);
        _objectStreams = null;
        // Objects that could not be found before may be found now.
        foreach (var slot in _objects)
            slot?.ForgetNull();
        var data = _data;
        var span = data.AsSpan();
        var from = 0;
        while (true)
        {
            var hit = span[from..].IndexOf("obj"u8);
            if (hit < 0)
                break;
            var p = from + hit;
            from = p + 3;
            if (p + 3 < data.Length && PdfParser.IsRegular(data[p + 3]))
                continue;
            var q = p - 1;
            if (q < 0 || !PdfParser.IsWhite(data[q]))
                continue;
            while (q >= 0 && PdfParser.IsWhite(data[q]))
                q--;
            var generationEnd = q;
            while (q >= 0 && (uint)(data[q] - '0') <= 9)
                q--;
            if (q == generationEnd || q < 0 || !PdfParser.IsWhite(data[q]))
                continue;
            while (q >= 0 && PdfParser.IsWhite(data[q]))
                q--;
            var numberEnd = q;
            long number = 0;
            long scale = 1;
            while (q >= 0 && (uint)(data[q] - '0') <= 9 && numberEnd - q < 10)
            {
                number += (data[q] - '0') * scale;
                scale *= 10;
                q--;
            }
            if (q == numberEnd || (q >= 0 && PdfParser.IsRegular(data[q])))
                continue;
            var offset = q + 1 - _base;
            if (offset <= 0 || number <= 0 || number > data.Length)
                continue;
            var n = (int)number;
            EnsureEntries(n + 1);
            _type[n] = InUse;
            _field1[n] = offset;
            _field2[n] = 0;
        }

        // Objects in file order: later ones are newer.
        var order = new List<(int Offset, int Number)>();
        for (var n = 0; n < _type.Length; n++)
            if (_type[n] == InUse)
                order.Add((_field1[n], n));
        order.Sort();

        PdfDict? trailer = keepTrailer && Trailer.GetRaw("Root") is PdfIndirect ? Trailer : null;
        if (trailer is null)
        {
            // Classic trailers, newest first.
            var end = data.Length;
            while (end > 0)
            {
                var hit = span[..end].LastIndexOf("trailer"u8);
                if (hit < 0)
                    break;
                end = hit;
                PdfDict? found = null;
                try
                {
                    var parser = new PdfParser(data, hit + 7, data.Length, this);
                    found = ParseCounted(ref parser) as PdfDict;
                }
                catch (PdfOperationException e) when (e is not DecodedSizeException)
                {
                }
                if (found is null)
                    continue;
                if (trailer is null)
                    trailer = found;
                else
                    Complete(trailer, found);
            }
        }

        // Object streams and (without a usable trailer) cross-reference stream dictionaries and the catalog.
        var needTrailer = trailer?.GetRaw("Root") is not PdfIndirect;
        var hasObjectStreams = span.IndexOf("ObjStm"u8) >= 0;
        _recoveredObjectStreams = null;
        if (needTrailer || hasObjectStreams)
        {
            PdfDict? fromXref = null;
            PdfIndirect? catalog = null;
            foreach (var (offset, number) in order)
            {
                PdfDict? dict;
                try
                {
                    var parser = new PdfParser(data, _base + offset, data.Length, this);
                    if (!parser.TryReadUInt(out _) || !parser.TryReadUInt(out _) || !parser.TryKeyword("obj"u8))
                        continue;
                    dict = ParseCounted(ref parser) as PdfDict;
                }
                catch (PdfOperationException e) when (e is not DecodedSizeException)
                {
                    continue;
                }
                if (dict is null)
                    continue;
                switch ((dict.GetRaw("Type") as PdfName)?.Value)
                {
                    case "ObjStm":
                        (_recoveredObjectStreams ??= []).Add(number);
                        break;
                    case "XRef" when dict.GetRaw("Root") is PdfIndirect:
                        if (fromXref is not null)
                            Complete(dict, fromXref);
                        fromXref = dict;
                        break;
                    case "Catalog":
                        catalog = GetIndirect(number);
                        break;
                }
            }
            if (needTrailer)
            {
                if (fromXref is not null)
                {
                    if (trailer is not null)
                        Complete(fromXref, trailer);
                    trailer = fromXref;
                }
                else if (catalog is not null)
                    (trailer ??= new PdfDict()).Set("Root", catalog);
            }
        }
        Trailer = trailer ?? new PdfDict();
    }

    /// <summary>
    /// Second step of a recovery, after the encryption is set up (object streams are encrypted): lists the objects of
    /// the object streams found, and looks there for the catalog when no trailer names it.
    /// </summary>
    private void RegisterRecoveredObjectStreams()
    {
        if (_recoveredObjectStreams is not { } streams)
            return;
        _recoveredObjectStreams = null;
        foreach (var number in streams)
        {
            if (GetObjectStream(number) is not { } stream)
                continue;
            for (var i = 0; i < stream.Numbers.Length; i++)
            {
                var n = stream.Numbers[i];
                if (n <= 0 || n > _data.Length)
                    continue;
                EnsureEntries(n + 1);
                if (_type[n] == InUse)
                    continue; // written as a normal object as well: an update, which wins
                _type[n] = Compressed;
                _field1[n] = number;
                _field2[n] = i;
            }
        }
        if (Trailer.GetRaw("Root") is PdfIndirect)
            return;
        for (var n = 1; n < _type.Length; n++)
        {
            if (_type[n] == Compressed && GetIndirect(n).Resolve() is PdfDict dict && dict.GetName("Type") == "Catalog")
            {
                Trailer.Set("Root", GetIndirect(n));
                return;
            }
        }
    }

    // ---------------------------------------------------------------- pages

    /// <summary>
    /// The pages in document order. The inheritable attributes (Resources, MediaBox, CropBox, Rotate) are copied
    /// into each page dictionary, so a page can be moved to another page tree.
    /// </summary>
    public List<PdfIndirect> Pages { get; }

    private static readonly string[] Inheritable = ["Resources", "MediaBox", "CropBox", "Rotate"];

    /// <param name="nodes">Every node of the page tree: the pages and the /Pages nodes above them.</param>
    private static List<PdfIndirect> ReadPages(PdfDict catalog, out HashSet<PdfIndirect> nodes)
    {
        var pages = new List<PdfIndirect>();
        nodes = [];
        if (catalog.GetRaw("Pages") is { } root)
            ReadPageNode(root, new PdfObj?[Inheritable.Length], pages, nodes, 0);
        return pages;
    }

    private static void ReadPageNode(PdfObj node, PdfObj?[] inherited, List<PdfIndirect> pages, HashSet<PdfIndirect> nodes, int depth)
    {
        if (node.Resolve() is not PdfDict dict)
            return;
        var slot = node as PdfIndirect ?? new PdfIndirect(dict);
        if (depth > 256 || !nodes.Add(slot))
            return; // a loop in the page tree

        var kids = dict.GetArr("Kids");
        var isPage = dict.GetName("Type") switch
        {
            "Page" => true,
            "Pages" => false,
            _ => kids is null,
        };
        if (isPage)
        {
            for (var i = 0; i < Inheritable.Length; i++)
                if (inherited[i] is { } value && !dict.Contains(Inheritable[i]))
                    dict.Set(Inheritable[i], value);
            pages.Add(slot);
            return;
        }
        if (kids is null)
            return;
        var passed = inherited;
        for (var i = 0; i < Inheritable.Length; i++)
        {
            if (dict.GetRaw(Inheritable[i]) is { } value)
            {
                if (ReferenceEquals(passed, inherited))
                    passed = (PdfObj?[])inherited.Clone();
                passed[i] = value;
            }
        }
        foreach (var kid in kids.Items)
            ReadPageNode(kid, passed, pages, nodes, depth + 1);
    }
}
