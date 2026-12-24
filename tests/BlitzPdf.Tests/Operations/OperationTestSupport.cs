using System.Reflection;
using System.Text;
using BlitzPdf.Tests.Infrastructure;
using Docnet.Core;
using Docnet.Core.Models;

namespace BlitzPdf.Tests.Operations;

/// <summary>Documents and checks shared by the tests of <see cref="PdfOperation"/>.</summary>
internal static class Ops
{
    // PDFium is not thread-safe: the same lock as PdfRasterizer, which does not open files with a password.
    private static readonly Lock Pdfium = (Lock)typeof(PdfRasterizer)
        .GetField("Sync", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    /// <summary>A document with one line of text "{label} {n}" per page.</summary>
    public static PdfDocument Document(int pages, string label = "Page", bool objectStreams = true, bool bookmarks = false, PageSize? size = null)
    {
        var doc = new PdfDocument
        {
            ObjectStreams = objectStreams,
            Info = { Title = "Operations <test>", Author = "BlitzPdf", CreationDate = new DateTimeOffset(2026, 3, 1, 10, 30, 0, TimeSpan.FromHours(1)) },
        };
        for (var i = 1; i <= pages; i++)
        {
            var text = $"{label} {i}";
            doc.AddPage(size ?? PageSize.A4, 40, page =>
            {
                var box = page.Content;
                if (bookmarks)
                    box.Bookmark($"Chapter {i}");
                box.Text(text, s => s.WithSize(24));
            });
        }
        return doc;
    }

    public static byte[] Pdf(int pages, string label = "Page", bool objectStreams = true, bool bookmarks = false, PageSize? size = null) =>
        Document(pages, label, objectStreams, bookmarks, size).ToArray();

    /// <summary>The text of every page, read by PDFium.</summary>
    public static string[] Texts(byte[] pdf, string? password = null)
    {
        lock (Pdfium)
        {
            using var doc = password is null
                ? DocLib.Instance.GetDocReader(pdf, new PageDimensions(1.0))
                : DocLib.Instance.GetDocReader(pdf, password, new PageDimensions(1.0));
            var texts = new string[doc.GetPageCount()];
            for (var i = 0; i < texts.Length; i++)
            {
                using var page = doc.GetPageReader(i);
                texts[i] = page.GetText().Replace("\r\n", "\n").Trim();
            }
            return texts;
        }
    }

    /// <summary>PDFium refuses the file (wrong password, damaged).</summary>
    public static bool PdfiumRejects(byte[] pdf, string? password = null)
    {
        lock (Pdfium)
        {
            try
            {
                using var doc = password is null
                    ? DocLib.Instance.GetDocReader(pdf, new PageDimensions(1.0))
                    : DocLib.Instance.GetDocReader(pdf, password, new PageDimensions(1.0));
                return doc.GetPageCount() <= 0;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }

    public static string Latin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    public static string[] Labels(string label, params int[] numbers) => [.. numbers.Select(n => $"{label} {n}")];
}

/// <summary>
/// Writes small PDF files by hand, with a classic cross-reference table: for features of the reader that
/// BlitzPdf's own writer never produces (other filters, indirect lengths, named destinations, form fields…).
/// </summary>
internal sealed class RawPdf
{
    private readonly MemoryStream _out = new();
    private readonly SortedDictionary<int, long> _offsets = [];

    public RawPdf(string version = "1.4") => Write($"%PDF-{version}\n%\u00E2\u00E3\u00CF\u00D3\n");

    public long Position => _out.Length;

    public void Write(string latin1) => _out.Write(Encoding.Latin1.GetBytes(latin1));

    public void Write(byte[] bytes) => _out.Write(bytes);

    public RawPdf Object(int number, string body)
    {
        _offsets[number] = _out.Length;
        Write($"{number} 0 obj\n{body}\nendobj\n");
        return this;
    }

    /// <summary>A stream object; <paramref name="dictionary"/> is the inside of the dictionary without /Length.</summary>
    public RawPdf Stream(int number, string dictionary, byte[] data, string? length = null)
    {
        _offsets[number] = _out.Length;
        Write($"{number} 0 obj\n<<{dictionary}/Length {length ?? data.Length.ToString()}>>\nstream\n");
        Write(data);
        Write("\nendstream\nendobj\n");
        return this;
    }

    public RawPdf Stream(int number, string dictionary, string data) => Stream(number, dictionary, Encoding.Latin1.GetBytes(data));

    /// <summary>A page that shows <paramref name="text"/> in Helvetica; uses the objects number and number + 1.</summary>
    public RawPdf Page(int number, int parent, string text, string extra = "")
    {
        Object(number, $"<</Type/Page/Parent {parent} 0 R/Contents {number + 1} 0 R{extra}>>");
        return Stream(number + 1, "", $"BT /F1 24 Tf 72 700 Td ({text}) Tj ET");
    }

    public const string PageTreeAttributes = "/MediaBox[0 0 612 792]/Resources<</Font<</F1<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>>>>>";

    /// <summary>Writes the cross-reference table and trailer; returns the file.</summary>
    public byte[] Finish(string trailerExtra = "/Root 1 0 R", long? previous = null, bool brokenXref = false, int minSize = 0)
    {
        var xref = _out.Length;
        var size = Math.Max(minSize, _offsets.Keys.Max() + 1);
        var sb = new StringBuilder();
        sb.Append("xref\n");
        if (previous is null)
        {
            sb.Append($"0 {size}\n0000000000 65535 f \n");
            for (var n = 1; n < size; n++)
                sb.Append(_offsets.TryGetValue(n, out var offset)
                    ? $"{(brokenXref ? offset + 7 : offset):0000000000} 00000 n \n"
                    : "0000000000 65535 f \n");
        }
        else
        {
            // An incremental update lists only its own objects.
            foreach (var (n, offset) in _offsets)
                sb.Append($"{n} 1\n{offset:0000000000} 00000 n \n");
        }
        sb.Append($"trailer\n<</Size {size}{trailerExtra}{(previous is { } p ? $"/Prev {p}" : "")}>>\nstartxref\n{xref}\n%%EOF\n");
        Write(sb.ToString());
        return _out.ToArray();
    }

    /// <summary>Starts an incremental update on top of a finished file.</summary>
    public static RawPdf Update(byte[] original)
    {
        var pdf = new RawPdf();
        pdf._out.SetLength(0);
        pdf._out.Write(original);
        return pdf;
    }

    /// <summary>The offset of the last "startxref" value of a file.</summary>
    public static long StartXref(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var at = text.LastIndexOf("startxref", StringComparison.Ordinal);
        return long.Parse(text[(at + 9)..].Split('\n', StringSplitOptions.RemoveEmptyEntries)[0].Trim());
    }
}
