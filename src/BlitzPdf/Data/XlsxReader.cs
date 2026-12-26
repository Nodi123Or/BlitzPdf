using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace BlitzPdf.Data;

/// <summary>XLSX sheet reading options.</summary>
public sealed class XlsxOptions
{
    /// <summary>Sheet by name; if not set, <see cref="SheetIndex"/> is used.</summary>
    public string? SheetName { get; init; }

    /// <summary>Sheet number (1-based).</summary>
    public int SheetIndex { get; init; } = 1;

    /// <summary>The first non-empty row contains column names.</summary>
    public bool HasHeader { get; init; } = true;

    /// <summary>Trim whitespace around text values.</summary>
    public bool Trim { get; init; }
}

/// <summary>
/// Built-in .xlsx (Office Open XML) reader using only the BCL: <see cref="ZipArchive"/> +
/// <see cref="XmlReader"/>. Reads cell values: shared/inline strings, numbers, bool,
/// errors, ISO dates and numbers formatted as dates (→ <see cref="DateTime"/>). Formulas are not
/// evaluated — the cached value from the file is used.
/// </summary>
public static class XlsxReader
{
    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Reads one sheet of an .xlsx file (the first one unless <paramref name="options"/> say otherwise).</summary>
    public static TabularData Read(string path, XlsxOptions? options = null)
    {
        using var stream = File.OpenRead(path);
        return Read(stream, options);
    }

    /// <summary>Reads one sheet of an .xlsx workbook from a stream, which is left open. Throws <see cref="FormatException"/> when the content is not a valid workbook.</summary>
    public static TabularData Read(Stream stream, XlsxOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= new XlsxOptions();
        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var zip = new Package(archive);
            var (sheetPath, date1904) = FindSheet(zip, options);
            var sharedStrings = ReadSharedStrings(zip);
            var dateStyles = ReadDateStyles(zip);
            var cells = ReadSheet(zip, sheetPath, sharedStrings, dateStyles, date1904, options.Trim);
            return ToTable(cells, options.HasHeader);
        }
        catch (InvalidDataException e)
        {
            throw new FormatException("XLSX: the file is not a valid ZIP archive.", e);
        }
        catch (IOException e) when (IsCorruptCompressedData(e))
        {
            throw new FormatException("XLSX: corrupt compressed part of the archive.", e);
        }
        catch (XmlException e)
        {
            throw new FormatException($"XLSX: invalid XML ({e.Message}).", e);
        }
    }

    /// <summary>
    /// Corrupt deflate stream: the runtime throws an internal <c>ZLibException</c> (derived from IOException), which must not
    /// be confused with a real I/O error of the source stream (e.g. network), so it is recognized by type name.
    /// </summary>
    private static bool IsCorruptCompressedData(IOException e) => e.GetType().Name == "ZLibException";

    /// <summary>Names of the sheets of an .xlsx file, in the order of the workbook.</summary>
    public static IReadOnlyList<string> SheetNames(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        try
        {
            using var archive = ZipFile.OpenRead(path);
            var zip = new Package(archive);
            return [.. ReadWorkbook(zip).Sheets.Select(s => s.Name)];
        }
        catch (InvalidDataException e)
        {
            throw new FormatException("XLSX: the file is not a valid ZIP archive.", e);
        }
        catch (IOException e) when (IsCorruptCompressedData(e))
        {
            throw new FormatException("XLSX: corrupt compressed part of the archive.", e);
        }
        catch (XmlException e)
        {
            throw new FormatException($"XLSX: invalid XML ({e.Message}).", e);
        }
    }

    private static (List<(string Name, string RelId)> Sheets, bool Date1904) ReadWorkbook(Package zip)
    {
        var sheets = new List<(string, string)>();
        var date1904 = false;
        using var xml = zip.Open("xl/workbook.xml");
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.NamespaceURI != MainNs)
                continue;
            if (xml.LocalName == "sheet")
                sheets.Add((xml.GetAttribute("name") ?? "", xml.GetAttribute("id", RelNs) ?? ""));
            else if (xml.LocalName == "workbookPr")
                date1904 = xml.GetAttribute("date1904") is "1" or "true";
        }
        return (sheets, date1904);
    }

    private static (string Path, bool Date1904) FindSheet(Package zip, XlsxOptions options)
    {
        var (sheets, date1904) = ReadWorkbook(zip);
        if (sheets.Count == 0)
            throw new FormatException("XLSX: the workbook has no sheets.");

        (string Name, string RelId) sheet;
        if (options.SheetName is { } name)
        {
            sheet = sheets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (sheet.Name is null)
                throw new KeyNotFoundException($"XLSX: sheet '{name}' does not exist. Sheets: {string.Join(", ", sheets.Select(s => s.Name))}.");
        }
        else
        {
            if (options.SheetIndex < 1 || options.SheetIndex > sheets.Count)
                throw new ArgumentOutOfRangeException(nameof(options), $"XLSX: sheet {options.SheetIndex} does not exist (there are {sheets.Count}).");
            sheet = sheets[options.SheetIndex - 1];
        }

        using var rels = zip.Open("xl/_rels/workbook.xml.rels");
        while (rels.Read())
        {
            if (rels.NodeType == XmlNodeType.Element && rels.LocalName == "Relationship" && rels.NamespaceURI == PackageRelNs
                && rels.GetAttribute("Id") == sheet.RelId)
            {
                var target = rels.GetAttribute("Target") ?? "";
                var path = target.StartsWith('/') ? target[1..] : "xl/" + target;
                return (path, date1904);
            }
        }
        throw new FormatException($"XLSX: file for sheet '{sheet.Name}' not found.");
    }

    private static List<string> ReadSharedStrings(Package zip)
    {
        var result = new List<string>();
        if (!zip.Contains("xl/sharedStrings.xml"))
            return result;
        using var xml = zip.Open("xl/sharedStrings.xml");
        var sb = new StringBuilder();
        var depthPhonetic = -1;
        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.Element && xml.NamespaceURI == MainNs)
            {
                switch (xml.LocalName)
                {
                    case "si":
                        sb.Clear();
                        if (xml.IsEmptyElement)
                            result.Add("");
                        break;
                    case "rPh": // phonetic run (Japanese) is not part of the text
                        if (!xml.IsEmptyElement)
                            depthPhonetic = xml.Depth;
                        break;
                    case "t" when depthPhonetic < 0:
                        sb.Append(xml.ReadElementContentAsString());
                        // ReadElementContentAsString has already moved the reader to the next node.
                        if (xml.NodeType == XmlNodeType.EndElement && xml.LocalName == "si")
                            result.Add(sb.ToString());
                        break;
                }
            }
            else if (xml.NodeType == XmlNodeType.EndElement && xml.NamespaceURI == MainNs)
            {
                if (xml.LocalName == "si")
                    result.Add(sb.ToString());
                else if (xml.LocalName == "rPh" && xml.Depth == depthPhonetic)
                    depthPhonetic = -1;
            }
        }
        return result;
    }

    /// <summary>Indices of cell styles (cellXfs) whose number format displays a date.</summary>
    private static HashSet<int> ReadDateStyles(Package zip)
    {
        var result = new HashSet<int>();
        if (!zip.Contains("xl/styles.xml"))
            return result;

        var customDate = new HashSet<int>();
        var xfIndex = 0;
        var inCellXfs = false;
        using var xml = zip.Open("xl/styles.xml");
        while (xml.Read())
        {
            if (xml.NamespaceURI != MainNs)
                continue;
            if (xml.NodeType == XmlNodeType.Element)
            {
                switch (xml.LocalName)
                {
                    case "numFmt":
                        if (int.TryParse(xml.GetAttribute("numFmtId"), CultureInfo.InvariantCulture, out var id) && IsDateFormat(xml.GetAttribute("formatCode") ?? ""))
                            customDate.Add(id);
                        break;
                    case "cellXfs":
                        inCellXfs = !xml.IsEmptyElement;
                        break;
                    case "xf" when inCellXfs:
                        if (int.TryParse(xml.GetAttribute("numFmtId"), CultureInfo.InvariantCulture, out var fmt)
                            && (fmt is >= 14 and <= 22 or >= 45 and <= 47 || customDate.Contains(fmt)))
                            result.Add(xfIndex);
                        xfIndex++;
                        break;
                }
            }
            else if (xml.NodeType == XmlNodeType.EndElement && xml.LocalName == "cellXfs")
            {
                inCellXfs = false;
            }
        }
        return result;
    }

    /// <summary>A format is a date format if it contains d, m, y, h or s outside quotes and square brackets (color, condition).</summary>
    internal static bool IsDateFormat(string code)
    {
        var inQuotes = false;
        var inBrackets = false;
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            if (c == '"') inQuotes = !inQuotes;
            else if (inQuotes) continue;
            else if (c == '\\') i++;
            else if (c == '[') inBrackets = true;
            else if (c == ']') inBrackets = false;
            else if (!inBrackets && "dmyhsDMYHS".Contains(c)) return true;
        }
        return false;
    }

    private static List<(int Row, int Column, object? Value)> ReadSheet(Package zip, string path, List<string> shared,
        HashSet<int> dateStyles, bool date1904, bool trim)
    {
        var cells = new List<(int, int, object?)>();
        using var xml = zip.Open(path);
        var currentRow = 0;
        var nextColumn = 0;
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.NamespaceURI != MainNs)
                continue;

            if (xml.LocalName == "row")
            {
                currentRow = int.TryParse(xml.GetAttribute("r"), CultureInfo.InvariantCulture, out var r) ? r : currentRow + 1;
                nextColumn = 1;
                continue;
            }
            if (xml.LocalName != "c")
                continue;

            var reference = xml.GetAttribute("r");
            var (row, column) = reference is null ? (currentRow, nextColumn) : ParseReference(reference);
            CheckCell(row, column, reference);
            nextColumn = column + 1;
            var type = xml.GetAttribute("t");
            var style = int.TryParse(xml.GetAttribute("s"), CultureInfo.InvariantCulture, out var s) ? s : 0;

            string? raw = null;
            StringBuilder? inline = null;
            if (!xml.IsEmptyElement)
            {
                var depth = xml.Depth;
                while (xml.Read() && !(xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth))
                {
                    if (xml.NodeType != XmlNodeType.Element || xml.NamespaceURI != MainNs)
                        continue;
                    if (xml.LocalName == "v")
                        raw = xml.ReadElementContentAsString();
                    else if (xml.LocalName == "t") // inline string: <is><t>…</t></is> (may have multiple runs)
                        (inline ??= new StringBuilder()).Append(xml.ReadElementContentAsString());
                    if (xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth)
                        break;
                }
            }

            object? value = type switch
            {
                "s" => raw is not null && int.TryParse(raw, CultureInfo.InvariantCulture, out var si) && si < shared.Count ? shared[si] : null,
                "inlineStr" => inline?.ToString(),
                "str" => raw,
                "b" => raw == "1",
                "e" => raw, // e.g. #N/A
                "d" => raw is not null && DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : raw,
                _ => raw is null ? null
                    : double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                        ? dateStyles.Contains(style) ? FromSerialDate(n, date1904) : Number(n)
                        : raw,
            };
            if (value is string text)
            {
                if (trim) text = text.Trim();
                value = text.Length == 0 ? null : text;
            }
            if (value is not null)
                cells.Add((row, column, value));
        }
        return cells;
    }

    /// <summary>Whole numbers as long (e.g. 3 instead of 3.0), others as double.</summary>
    private static object Number(double n) => n == Math.Floor(n) && Math.Abs(n) < 9e15 ? (object)(long)n : n;

    private static object FromSerialDate(double serial, bool date1904)
    {
        // Excel dates range from 1900 to 9999; a corrupt value stays a number instead of throwing.
        if (!double.IsFinite(serial) || serial < -657_435 || serial > 2_958_465)
            return Number(serial);
        return date1904 ? new DateTime(1904, 1, 1).AddDays(serial) : DateTime.FromOADate(serial);
    }

    /// <summary>Excel limits (and protection against a corrupt file that would request huge arrays).</summary>
    private const int MaxRows = 1_048_576, MaxColumns = 16_384;

    /// <summary>"AB12" → (12, 28).</summary>
    internal static (int Row, int Column) ParseReference(string reference)
    {
        var column = 0;
        var i = 0;
        for (; i < reference.Length && char.IsAsciiLetter(reference[i]) && column <= MaxColumns; i++)
            column = column * 26 + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
        if (!int.TryParse(reference.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture, out var row))
            throw new FormatException($"XLSX: invalid cell reference '{reference}'.");
        return (row, column);
    }

    private static void CheckCell(int row, int column, string? reference)
    {
        if (row is < 1 or > MaxRows || column is < 1 or > MaxColumns)
            throw new FormatException($"XLSX: cell '{reference ?? $"R{row}C{column}"}' is outside the sheet range.");
    }

    private static TabularData ToTable(List<(int Row, int Column, object? Value)> cells, bool hasHeader)
    {
        if (cells.Count == 0)
            return new TabularData([], []);

        var rowNumbers = cells.Select(c => c.Row).Distinct().Order().ToList();
        var width = cells.Max(c => c.Column);
        // One cell far to the right makes every row that wide: a small file could ask for gigabytes.
        if ((long)rowNumbers.Count * width * IntPtr.Size > ResourceLimits.MaxDecodedXlsxBytes)
            throw TooLarge($"a table with {rowNumbers.Count} rows and {width} columns takes");
        var byRow = cells.GroupBy(c => c.Row).ToDictionary(g => g.Key, g => g.ToList());

        string[] columns;
        var dataRows = rowNumbers;
        if (hasHeader)
        {
            columns = new string[width];
            foreach (var c in byRow[rowNumbers[0]])
                columns[c.Column - 1] = Convert.ToString(c.Value, CultureInfo.InvariantCulture)?.Trim() ?? "";
            for (var i = 0; i < width; i++)
                if (string.IsNullOrEmpty(columns[i]))
                    columns[i] = ColumnName(i + 1);
            dataRows = rowNumbers.Skip(1).ToList();
        }
        else
        {
            columns = [.. Enumerable.Range(1, width).Select(ColumnName)];
        }

        var rows = new List<object?[]>(dataRows.Count);
        foreach (var r in dataRows)
        {
            var values = new object?[width];
            foreach (var c in byRow[r])
                values[c.Column - 1] = c.Value;
            rows.Add(values);
        }
        return new TabularData(columns, rows);
    }

    /// <summary>1 → "A", 28 → "AB".</summary>
    private static string ColumnName(int column)
    {
        var sb = new StringBuilder();
        while (column > 0)
        {
            column--;
            sb.Insert(0, (char)('A' + column % 26));
            column /= 26;
        }
        return sb.ToString();
    }

    private static FormatException TooLarge(string what) =>
        new($"XLSX: {what} more than allowed ({ResourceLimits.MaxDecodedXlsxBytes} bytes, ResourceLimits.MaxDecodedXlsxBytes).");

    /// <summary>The parts of one workbook. Everything that is unpacked from them counts towards one limit.</summary>
    private sealed class Package(ZipArchive zip)
    {
        private long _remaining = ResourceLimits.MaxDecodedXlsxBytes;

        public bool Contains(string path) => zip.GetEntry(path) is not null;

        public XmlReader Open(string path)
        {
            var entry = zip.GetEntry(path) ?? throw new FormatException($"XLSX: missing part '{path}'.");
            return XmlReader.Create(new LimitedStream(entry.Open(), this), new XmlReaderSettings
            {
                IgnoreWhitespace = false,
                IgnoreComments = true,
                DtdProcessing = DtdProcessing.Prohibit,
                CloseInput = true,
            });
        }

        /// <summary>Counts what is really unpacked; the sizes written in the archive can be wrong.</summary>
        private sealed class LimitedStream(Stream inner, Package package) : Stream
        {
            public override int Read(Span<byte> buffer)
            {
                var read = inner.Read(buffer);
                if ((package._remaining -= read) < 0)
                    throw TooLarge("the file unpacks to");
                return read;
            }

            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    inner.Dispose();
                base.Dispose(disposing);
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
