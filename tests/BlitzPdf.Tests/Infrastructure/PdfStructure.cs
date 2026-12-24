using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace BlitzPdf.Tests.Infrastructure;

/// <summary>
/// Independent (minimal) PDF structure reader for tests ONLY: verifies the xref table and trailer
/// and exposes object contents and decompressed streams. Intentionally does not use BlitzPdf code.
/// </summary>
public sealed partial class PdfStructure
{
    private readonly byte[] _pdf;
    private readonly Dictionary<int, long> _offsets = [];
    private readonly Dictionary<int, (int Stream, int Index)> _compressed = [];
    private readonly Dictionary<int, string[]> _objectStreams = [];

    /// <summary>The xref is a stream (PDF 1.5) rather than a classic table.</summary>
    public bool HasXrefStream { get; }

    /// <summary>All objects from the xref: in the file and in object streams.</summary>
    public IEnumerable<int> Objects => _offsets.Keys.Concat(_compressed.Keys).Order();

    public string Version { get; }
    public int Size { get; }
    public int RootObject { get; }
    public int? InfoObject { get; }
    public string Trailer { get; }
    public IReadOnlyDictionary<int, long> Offsets => _offsets;

    private PdfStructure(byte[] pdf)
    {
        _pdf = pdf;
        var text = Encoding.Latin1.GetString(pdf);

        var header = HeaderRegex().Match(text);
        Require(header.Success && header.Index == 0, "File does not start with %PDF-x.y");
        Version = header.Groups[1].Value;

        Require(text.TrimEnd().EndsWith("%%EOF"), "Missing %%EOF at the end.");
        var startXref = StartXrefRegex().Matches(text);
        Require(startXref.Count > 0, "Missing startxref.");
        var xrefOffset = int.Parse(startXref[^1].Groups[1].Value);

        if (!text.AsSpan(xrefOffset).StartsWith("xref"))
        {
            // Xref stream: "N 0 obj <</Type/XRef ...>> stream".
            var objectHeader = Regex.Match(text[xrefOffset..Math.Min(text.Length, xrefOffset + 20)], @"^(\d+) 0 obj");
            Require(objectHeader.Success, $"startxref ({xrefOffset}) points to neither 'xref' nor an object.");
            HasXrefStream = true;
            var xrefNumber = int.Parse(objectHeader.Groups[1].Value);
            _offsets[xrefNumber] = xrefOffset;
            Trailer = DictionaryOf(xrefNumber);
            Require(Trailer.Contains("/Type/XRef"), "Xref stream has no /Type/XRef.");
            Size = int.Parse(Regex.Match(Trailer, @"/Size\s+(\d+)").Groups[1].Value);
            var w = Regex.Match(Trailer, @"/W\s*\[\s*(\d+)\s+(\d+)\s+(\d+)\s*\]");
            Require(w.Success, "Xref stream has no /W.");
            int w1 = int.Parse(w.Groups[1].Value), w2 = int.Parse(w.Groups[2].Value), w3 = int.Parse(w.Groups[3].Value);
            var rows = StreamData(xrefNumber);
            var rowSize = w1 + w2 + w3;
            Require(rows.Length == Size * rowSize, $"Xref stream has {rows.Length} bytes, expected {Size} × {rowSize}.");
            for (var i = 0; i < Size; i++)
            {
                long Field(int start, int width)
                {
                    long v = 0;
                    for (var k = 0; k < width; k++)
                        v = v << 8 | rows[i * rowSize + start + k];
                    return v;
                }
                var type = w1 == 0 ? 1 : Field(0, w1);
                var f2 = Field(w1, w2);
                var f3 = Field(w1 + w2, w3);
                switch (type)
                {
                    case 0:
                        break;
                    case 1:
                        Require(text.AsSpan((int)f2).StartsWith($"{i} 0 obj"), $"Xref for object {i} points to {f2}, but '{i} 0 obj' is not there.");
                        _offsets[i] = f2;
                        break;
                    case 2:
                        _compressed[i] = ((int)f2, (int)f3);
                        break;
                    default:
                        Require(false, $"Unknown xref entry type {type} (object {i}).");
                        break;
                }
            }
            foreach (var (number, (stream, index)) in _compressed)
                Require(ObjectStreamObjects(stream)[index] is not null && _objectStreamNumbers[stream][index] == number,
                    $"Object {number} is not at index {index} in object stream {stream}.");
        }
        else
        {
            Trailer = ParseXrefTable(text, xrefOffset);
            Size = int.Parse(Regex.Match(Trailer, @"/Size\s+(\d+)").Groups[1].Value);
        }

        RootObject = int.Parse(Regex.Match(Trailer, @"/Root\s+(\d+)\s+0\s+R").Groups[1].Value);
        var info = Regex.Match(Trailer, @"/Info\s+(\d+)\s+0\s+R");
        InfoObject = info.Success ? int.Parse(info.Groups[1].Value) : null;

        Require(Objects.Contains(RootObject), "/Root does not exist in the xref.");
        Require(Body(RootObject).Contains("/Type/Catalog") || Body(RootObject).Contains("/Type /Catalog"), "/Root is not a catalog.");
    }

    private readonly Dictionary<int, int[]> _objectStreamNumbers = [];

    /// <summary>Objects of an object stream (ISO 32000-1, 7.5.7): "number offset" pairs, then bodies from /First.</summary>
    private string[] ObjectStreamObjects(int stream)
    {
        if (_objectStreams.TryGetValue(stream, out var cached))
            return cached;
        var dict = DictionaryOf(stream);
        Require(dict.Contains("/Type/ObjStm"), $"Object {stream} is not /Type/ObjStm.");
        var n = int.Parse(Regex.Match(dict, @"/N\s+(\d+)").Groups[1].Value);
        var first = int.Parse(Regex.Match(dict, @"/First\s+(\d+)").Groups[1].Value);
        var data = StreamText(stream);
        var pairs = data[..first].Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
        Require(pairs.Length == 2 * n, $"Object stream {stream}: /N {n}, but there are {pairs.Length / 2} pairs.");
        var bodies = new string[n];
        var numbers = new int[n];
        for (var i = 0; i < n; i++)
        {
            var start = first + pairs[2 * i + 1];
            var end = i + 1 < n ? first + pairs[2 * i + 3] : data.Length;
            numbers[i] = pairs[2 * i];
            bodies[i] = data[start..end].Trim();
            Require(!bodies[i].Contains("stream"), $"Object stream {stream} contains stream object {numbers[i]}.");
        }
        _objectStreamNumbers[stream] = numbers;
        return _objectStreams[stream] = bodies;
    }

    private string ParseXrefTable(string text, int xrefOffset)
    {
        var section = XrefSectionRegex().Match(text, xrefOffset);
        Require(section.Success && section.Index == xrefOffset, "Invalid xref section header.");
        var first = int.Parse(section.Groups[1].Value);
        var count = int.Parse(section.Groups[2].Value);
        Require(first == 0, "Xref must start at object 0.");

        var entryStart = section.Index + section.Length;
        for (var i = 0; i < count; i++)
        {
            var entry = text.Substring(entryStart + i * 20, 20);
            Require(XrefEntryRegex().IsMatch(entry), $"Xref entry {i} is not 20 bytes in the correct format: '{entry}'");
            if (entry[17] != 'n')
                continue;

            var offset = long.Parse(entry[..10]);
            Require(text.AsSpan((int)offset).StartsWith($"{i} 0 obj"), $"Xref for object {i} points to {offset}, but '{i} 0 obj' is not there.");
            _offsets[i] = offset;
        }

        var trailerStart = entryStart + count * 20;
        Require(text.AsSpan(trailerStart).StartsWith("trailer"), "'trailer' must follow the xref table.");
        var trailerEnd = text.IndexOf("startxref", trailerStart, StringComparison.Ordinal);
        var trailer = text[trailerStart..trailerEnd];
        var size = int.Parse(Regex.Match(trailer, @"/Size\s+(\d+)").Groups[1].Value);
        Require(size == count, $"/Size ({size}) != number of xref entries ({count}).");
        return trailer;
    }

    public static PdfStructure Parse(byte[] pdf) => new(pdf);

    /// <summary>Object text between "N 0 obj" and "endobj" (stream data as Latin1).</summary>
    public string Body(int number)
    {
        if (_compressed.TryGetValue(number, out var location))
            return ObjectStreamObjects(location.Stream)[location.Index];
        var start = (int)_offsets[number];
        var headerEnd = IndexOf(_pdf, "obj"u8, start) + 3;
        var end = IndexOf(_pdf, "endobj"u8, headerEnd);
        return Encoding.Latin1.GetString(_pdf, headerEnd, end - headerEnd).Trim();
    }

    /// <summary>All objects whose dictionary contains the given text (e.g. "/Type/Page/").</summary>
    public IEnumerable<int> FindObjects(string contains) =>
        Objects.Where(n => DictionaryOf(n).Contains(contains));

    /// <summary>The object dictionary only (without stream data).</summary>
    public string DictionaryOf(int number)
    {
        var body = Body(number);
        var stream = body.IndexOf("stream", StringComparison.Ordinal);
        return stream < 0 ? body : body[..stream];
    }

    /// <summary>Decoded stream object data (FlateDecode is decompressed).</summary>
    public byte[] StreamData(int number)
    {
        var start = (int)_offsets[number];
        var dict = DictionaryOf(number);
        var length = int.Parse(Regex.Match(dict, @"/Length\s+(\d+)").Groups[1].Value);

        var marker = IndexOf(_pdf, "stream"u8, start);
        var dataStart = marker + "stream".Length;
        if (_pdf[dataStart] == '\r') dataStart++;
        if (_pdf[dataStart] == '\n') dataStart++;

        Require(Encoding.Latin1.GetString(_pdf, dataStart + length, 12).TrimStart('\r', '\n').StartsWith("endstream"),
            $"/Length of object {number} ({length}) does not end at 'endstream'.");

        var raw = _pdf.AsSpan(dataStart, length).ToArray();
        if (!dict.Contains("/FlateDecode"))
            return raw;

        using var z = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress);
        using var result = new MemoryStream();
        z.CopyTo(result);
        return result.ToArray();
    }

    public string StreamText(int number) => Encoding.Latin1.GetString(StreamData(number));

    private static int IndexOf(byte[] data, ReadOnlySpan<byte> value, int from) =>
        from + data.AsSpan(from).IndexOf(value);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidDataException("Invalid PDF: " + message);
    }

    [GeneratedRegex(@"^%PDF-(\d\.\d)")]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"startxref\s+(\d+)\s+%%EOF")]
    private static partial Regex StartXrefRegex();

    [GeneratedRegex(@"xref\s*\n(\d+) (\d+)\s*\n")]
    private static partial Regex XrefSectionRegex();

    [GeneratedRegex(@"^\d{10} \d{5} [nf](\r\n| \n| \r)$")]
    private static partial Regex XrefEntryRegex();
}
