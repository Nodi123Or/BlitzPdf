using System.Globalization;
using System.Text;

namespace BlitzPdf.Data;

/// <summary>CSV reading options.</summary>
public sealed class CsvOptions
{
    /// <summary>Delimiter; null = automatic (',' ';' or tab, based on the first line).</summary>
    public char? Delimiter { get; init; }

    /// <summary>The first row contains column names (otherwise Column1, Column2…).</summary>
    public bool HasHeader { get; init; } = true;

    /// <summary>
    /// Converts values to numbers, bool and ISO dates (invariant culture). Without it all values are
    /// text (safe for codes with leading zeros, phone numbers…).
    /// </summary>
    public bool InferTypes { get; init; }

    /// <summary>Trim whitespace around values.</summary>
    public bool Trim { get; init; }

    /// <summary>Skip completely empty rows.</summary>
    public bool SkipEmptyRows { get; init; } = true;
}

/// <summary>CSV per RFC 4180: quotes, "" inside quotes, newlines inside fields, BOM, CRLF/LF.</summary>
public static class CsvReader
{
    /// <summary>Reads a CSV file. The text is UTF-8 unless the file starts with a byte order mark of another Unicode encoding.</summary>
    public static TabularData Read(string path, CsvOptions? options = null)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Read(reader, options);
    }

    /// <summary>Reads CSV from a stream (UTF-8 unless it starts with a byte order mark), to its end. The stream is left open.</summary>
    public static TabularData Read(Stream stream, CsvOptions? options = null)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return Read(reader, options);
    }

    /// <summary>Reads CSV from a string that holds the text itself (not a path).</summary>
    public static TabularData ReadText(string csv, CsvOptions? options = null) => Read(new StringReader(csv), options);

    /// <summary>Reads CSV from a reader, to its end. The reader is not disposed. Null <paramref name="options"/> = the defaults of <see cref="CsvOptions"/>.</summary>
    public static TabularData Read(TextReader reader, CsvOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        options ??= new CsvOptions();
        var text = reader.ReadToEnd();
        var delimiter = options.Delimiter ?? DetectDelimiter(text);

        var records = Parse(text, delimiter);
        if (options.SkipEmptyRows)
            records.RemoveAll(r => r.All(string.IsNullOrWhiteSpace));

        string[] columns;
        var start = 0;
        if (options.HasHeader && records.Count > 0)
        {
            columns = [.. records[0].Select(c => c.Trim())];
            start = 1;
        }
        else
        {
            var width = records.Count == 0 ? 0 : records.Max(r => r.Count);
            columns = [.. Enumerable.Range(1, width).Select(i => $"Column{i}")];
        }

        var rows = new List<object?[]>(Math.Max(0, records.Count - start));
        for (var r = start; r < records.Count; r++)
        {
            var values = new object?[columns.Length];
            var record = records[r];
            for (var c = 0; c < values.Length && c < record.Count; c++)
            {
                var v = options.Trim ? record[c].Trim() : record[c];
                values[c] = v.Length == 0 ? null : options.InferTypes ? Infer(v) : v;
            }
            rows.Add(values);
        }
        return new TabularData(columns, rows);
    }

    private static char DetectDelimiter(string text)
    {
        var end = text.IndexOfAny(['\r', '\n']);
        var firstLine = end < 0 ? text : text[..end];
        var candidates = new[] { ',', ';', '\t', '|' };
        return candidates.MaxBy(c => firstLine.Count(ch => ch == c));
    }

    private static List<List<string>> Parse(string text, char delimiter)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var i = 0;
        if (text.Length > 0 && text[0] == '\uFEFF')
            i = 1;

        var inQuotes = false;
        var fieldStarted = false;
        for (; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
                continue;
            }

            if (ch == '"' && field.Length == 0)
            {
                inQuotes = true;
                fieldStarted = true;
            }
            else if (ch == delimiter)
            {
                record.Add(field.ToString());
                field.Clear();
                fieldStarted = true;
            }
            else if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                record.Add(field.ToString());
                field.Clear();
                records.Add(record);
                record = [];
                fieldStarted = false;
            }
            else
            {
                field.Append(ch);
                fieldStarted = true;
            }
        }
        if (inQuotes)
            throw new FormatException("CSV: unclosed quote.");
        if (fieldStarted || field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            records.Add(record);
        }
        return records;
    }

    private static object Infer(string v)
    {
        var inv = CultureInfo.InvariantCulture;
        if (long.TryParse(v, NumberStyles.AllowLeadingSign, inv, out var l) && !(v.Length > 1 && v[0] == '0'))
            return l;
        if (decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, inv, out var d) && v.Contains('.') && !v.StartsWith('.'))
            return d;
        if (bool.TryParse(v, out var b))
            return b;
        if (v.Length >= 10 && v[4] == '-' && v[7] == '-' && DateTime.TryParse(v, inv, DateTimeStyles.RoundtripKind, out var dt))
            return dt;
        return v;
    }
}
