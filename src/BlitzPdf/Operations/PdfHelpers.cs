using System.Text;

namespace BlitzPdf.Operations;

/// <summary>
/// Page selections in the notation of qpdf: comma-separated pages and ranges ("1-3,5"), <c>z</c> for the last page,
/// <c>rN</c> for the N-th page from the end, descending ranges ("z-1") and a final ":even" / ":odd" that keeps every
/// second page of the selection.
/// </summary>
internal static class PageSelector
{
    /// <summary>The selected pages as indexes (0-based), in selection order; a page can occur several times.</summary>
    public static List<int> Parse(string selector, int pageCount)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var text = selector.AsSpan().Trim();
        var keep = 0; // 1 = odd positions, 2 = even positions
        if (text.EndsWith(":odd", StringComparison.OrdinalIgnoreCase))
        {
            keep = 1;
            text = text[..^4];
        }
        else if (text.EndsWith(":even", StringComparison.OrdinalIgnoreCase))
        {
            keep = 2;
            text = text[..^5];
        }
        if (text.IsWhiteSpace())
            throw Invalid(selector, "it is empty");

        var result = new List<int>();
        for (var from = 0; from <= text.Length;)
        {
            var comma = text[from..].IndexOf(',');
            var to = comma < 0 ? text.Length : from + comma;
            var part = text[from..to].Trim();
            from = to + 1;
            if (part.IsEmpty)
                throw Invalid(selector, "it has an empty part");
            var position = 0;
            var first = ReadPage(part, ref position, pageCount, selector);
            var last = first;
            if (position < part.Length)
            {
                if (part[position] != '-')
                    throw Invalid(selector, $"unexpected '{part[position]}'");
                position++;
                last = ReadPage(part, ref position, pageCount, selector);
                if (position < part.Length)
                    throw Invalid(selector, $"unexpected '{part[position]}'");
            }
            if (first <= last)
                for (var p = first; p <= last; p++)
                    result.Add(p - 1);
            else
                for (var p = first; p >= last; p--)
                    result.Add(p - 1);
        }
        if (keep == 0)
            return result;
        var filtered = new List<int>((result.Count + 1) / 2);
        for (var i = keep - 1; i < result.Count; i += 2)
            filtered.Add(result[i]);
        return filtered;
    }

    private static int ReadPage(ReadOnlySpan<char> part, ref int position, int pageCount, string selector)
    {
        while (position < part.Length && part[position] == ' ')
            position++;
        if (position >= part.Length)
            throw Invalid(selector, "a page number is missing");
        int page;
        if (part[position] is 'z' or 'Z')
        {
            position++;
            page = pageCount;
        }
        else
        {
            var fromEnd = part[position] is 'r' or 'R';
            if (fromEnd)
                position++;
            var start = position;
            long value = 0;
            while (position < part.Length && char.IsAsciiDigit(part[position]) && position - start < 10)
                value = value * 10 + (part[position++] - '0');
            if (position == start)
                throw Invalid(selector, position < part.Length ? $"unexpected '{part[position]}'" : "a page number is missing");
            page = (int)Math.Min(fromEnd ? pageCount + 1 - value : value, int.MaxValue);
            if (fromEnd && value == 0)
                page = 0;
        }
        while (position < part.Length && part[position] == ' ')
            position++;
        if (page < 1 || page > pageCount)
            throw new PdfOperationException($"The page selection \"{selector}\" refers to page {page}, but the document has {pageCount} page(s).");
        return page;
    }

    private static PdfOperationException Invalid(string selector, string reason) =>
        new($"The page selection \"{selector}\" is not valid: {reason}. Examples: \"1-3,5\", \"z-1\", \"1-z:even\".");
}

/// <summary>Text strings (PDFDocEncoding or UTF-16BE) and dates.</summary>
internal static class PdfText
{
    // PDFDocEncoding differs from Latin-1 in 0x18–0x1F and 0x80–0x9F (ISO 32000-1, D.2).
    private const string Low = "\u02D8\u02C7\u02C6\u02D9\u02DD\u02DB\u02DA\u02DC";
    private const string High = "\u2022\u2020\u2021\u2026\u2014\u2013\u0192\u2044\u2039\u203A\u2212\u2030\u201E\u201C\u201D\u2018\u2019\u201A\u2122\uFB01\uFB02\u0141\u0152\u0160\u0178\u017D\u0131\u0142\u0153\u0161\u017E\uFFFD";

    public static string Decode(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
            return "";
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return string.Create(bytes.Length, bytes, static (span, src) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var b = src[i];
                span[i] = b is >= 0x18 and <= 0x1F ? Low[b - 0x18] : b is >= 0x80 and <= 0x9F ? High[b - 0x80] : (char)b;
            }
        });
    }

    public static PdfStr Encode(string text)
    {
        var ascii = true;
        foreach (var c in text)
        {
            if (c is < ' ' or > '~')
            {
                ascii = false;
                break;
            }
        }
        if (ascii)
            return new PdfStr(Encoding.ASCII.GetBytes(text));
        var bytes = new byte[2 + text.Length * 2];
        bytes[0] = 0xFE;
        bytes[1] = 0xFF;
        Encoding.BigEndianUnicode.GetBytes(text, bytes.AsSpan(2));
        return new PdfStr(bytes);
    }

    /// <summary>D:YYYYMMDDHHmmSS+HH'mm'</summary>
    public static PdfStr Date(DateTimeOffset value)
    {
        var offset = value.Offset;
        var zone = offset == TimeSpan.Zero
            ? "Z"
            : $"{(offset < TimeSpan.Zero ? '-' : '+')}{Math.Abs(offset.Hours):00}'{Math.Abs(offset.Minutes):00}'";
        return new PdfStr(Encoding.ASCII.GetBytes($"D:{value:yyyyMMddHHmmss}{zone}"));
    }

    /// <summary>A PDF date as ISO 8601 (for XMP); null when it cannot be read.</summary>
    public static string? DateToIso(string date)
    {
        var s = date.AsSpan().Trim();
        if (s.StartsWith("D:"))
            s = s[2..];
        var digits = 0;
        while (digits < s.Length && digits < 14 && char.IsAsciiDigit(s[digits]))
            digits++;
        if (digits < 4)
            return null;
        Span<char> full = stackalloc char[14];
        "00000101000000".CopyTo(full);
        s[..digits].CopyTo(full);
        var zone = "Z";
        var rest = s[digits..];
        if (rest.Length >= 3 && rest[0] is '+' or '-' && char.IsAsciiDigit(rest[1]) && char.IsAsciiDigit(rest[2]))
        {
            var minutes = rest.Length >= 6 && char.IsAsciiDigit(rest[4]) && char.IsAsciiDigit(rest[5]) ? rest.Slice(4, 2) : "00";
            zone = $"{rest[0]}{rest.Slice(1, 2)}:{minutes}";
        }
        return $"{full[..4]}-{full.Slice(4, 2)}-{full.Slice(6, 2)}T{full.Slice(8, 2)}:{full.Slice(10, 2)}:{full.Slice(12, 2)}{zone}";
    }

    /// <summary>The bytes of a name-tree key or name as a string (one char per byte), for lookups.</summary>
    public static string Key(byte[] bytes) => Encoding.Latin1.GetString(bytes);
}

/// <summary>Name trees (ISO 32000-1, 7.9.6): read all entries, write a new tree.</summary>
internal static class NameTree
{
    public static List<KeyValuePair<byte[], PdfObj>> Read(PdfDict? root)
    {
        var entries = new List<KeyValuePair<byte[], PdfObj>>();
        if (root is not null)
            Read(root, entries, 0, []);
        return entries;
    }

    private static void Read(PdfDict node, List<KeyValuePair<byte[], PdfObj>> entries, int depth, HashSet<PdfDict> seen)
    {
        if (depth > 64 || !seen.Add(node))
            return;
        if (node.GetArr("Names") is { } names)
        {
            for (var i = 0; i + 1 < names.Count; i += 2)
                if (names[i] is PdfStr key)
                    entries.Add(new(key.Value, names.Items[i + 1]));
        }
        if (node.GetArr("Kids") is { } kids)
        {
            for (var i = 0; i < kids.Count; i++)
                if (kids[i] is PdfDict kid)
                    Read(kid, entries, depth + 1, seen);
        }
    }

    /// <summary>A new tree for the entries (sorted here): one node, or leaf nodes of 64 entries under a root.</summary>
    public static PdfDict Build(List<KeyValuePair<byte[], PdfObj>> entries)
    {
        entries.Sort(static (a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key));
        const int leafSize = 64;
        var root = new PdfDict(2);
        if (entries.Count <= leafSize)
        {
            root.Set("Names", Leaf(entries, 0, entries.Count));
            return root;
        }
        var kids = new PdfArr();
        for (var start = 0; start < entries.Count; start += leafSize)
        {
            var count = Math.Min(leafSize, entries.Count - start);
            var leaf = new PdfDict(2);
            leaf.Set("Limits", new PdfArr([new PdfStr(entries[start].Key), new PdfStr(entries[start + count - 1].Key)]));
            leaf.Set("Names", Leaf(entries, start, count));
            kids.Add(new PdfIndirect(leaf));
        }
        root.Set("Kids", kids);
        return root;
    }

    private static PdfArr Leaf(List<KeyValuePair<byte[], PdfObj>> entries, int start, int count)
    {
        var names = new PdfArr(count * 2);
        for (var i = start; i < start + count; i++)
        {
            names.Add(new PdfStr(entries[i].Key));
            names.Add(entries[i].Value);
        }
        return names;
    }
}

/// <summary>The named destinations of a document: the /Dests dictionary (names) and the /Names /Dests name tree (strings).</summary>
internal sealed class DestinationTable
{
    private readonly Dictionary<string, PdfObj> _names = [];
    private readonly Dictionary<string, PdfObj> _strings = [];

    public DestinationTable(PdfDict catalog)
    {
        if (catalog.GetDict("Dests") is { } dests)
            for (var i = 0; i < dests.Count; i++)
                _names.TryAdd(dests.KeyAt(i), dests.ValueAt(i));
        foreach (var entry in NameTree.Read(catalog.GetDict("Names")?.GetDict("Dests")))
            _strings.TryAdd(PdfText.Key(entry.Key), entry.Value);
    }

    /// <summary>The explicit destination (an array) for a destination of any form; null when it cannot be found.</summary>
    public PdfArr? Explicit(PdfObj? destination)
    {
        for (var depth = 0; depth < 8 && destination is not null; depth++)
        {
            switch (destination.Resolve())
            {
                case PdfArr array:
                    return array;
                case PdfDict dict:
                    destination = dict.GetRaw("D");
                    break;
                case PdfName name:
                    destination = _names.GetValueOrDefault(name.Value);
                    break;
                case PdfStr text:
                    destination = _strings.GetValueOrDefault(PdfText.Key(text.Value));
                    break;
                default:
                    return null;
            }
        }
        return null;
    }

    /// <summary>The destination leads to a page that is not part of the output (or to nothing).</summary>
    public bool IsDead(PdfObj? destination) =>
        Explicit(destination) is { Count: > 0 } array && array.Items[0] is PdfIndirect page && (page.IsDead || page.Value is PdfNull);

    /// <summary>The annotation or outline item (with /Dest or a GoTo action) leads to a removed page.</summary>
    public bool IsDeadLink(PdfDict item)
    {
        if (item.GetRaw("Dest") is { } destination && IsDead(destination))
            return true;
        return item.GetDict("A") is { } action && action.GetName("S") == "GoTo" && IsDead(action.GetRaw("D"));
    }
}
