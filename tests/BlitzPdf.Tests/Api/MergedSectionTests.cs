using System.Text;
using System.Text.RegularExpressions;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Api;

/// <summary>Documents that are merged keep their own sections, also when several use the same names.</summary>
public class MergedSectionTests
{
    /// <summary>Two pages: contents with a link and page numbers of "chapter", and that chapter on the second page.</summary>
    private static PdfDocument Report(string title, string section = "chapter", int extraPages = 0)
    {
        var document = new PdfDocument();
        document.AddPage(new PageSize(300, 200), 20, page =>
        {
            page.Header.Text(t => { t.Span($"{title} header "); t.BeginPageNumberOfSection("chapter"); t.Span(";"); });
            page.Content.Column(c =>
            {
                c.Item().Text(t =>
                {
                    t.SectionLink("go", "chapter");
                    t.Span($" {title} contents ");
                    t.BeginPageNumberOfSection("chapter");
                    t.Span("-");
                    t.EndPageNumberOfSection("chapter");
                    t.Span(";");
                });
                for (var i = 0; i <= extraPages; i++)
                    c.Item().PageBreak();
                c.Item().Section(section).Text($"{title} {section}");
            });
        });
        return document;
    }

    private static byte[] Save(PdfDocument document)
    {
        document.ObjectStreams = false;
        return document.ToArray();
    }

    /// <summary>For every internal link, in order: the index of the page it leads to.</summary>
    private static int[] LinkTargets(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var kids = Regex.Match(text, @"/Kids\s*\[([^\]]*)\]").Groups[1].Value;
        var pages = Regex.Matches(kids, @"(\d+) 0 R").Select(m => m.Groups[1].Value).ToList();
        return [.. Regex.Matches(text, @"/Dest\[(\d+) 0 R").Select(m => pages.IndexOf(m.Groups[1].Value))];
    }

    private static string Text(byte[] pdf, int page) => PdfRasterizer.PageText(pdf, page);

    [Fact]
    public void The_same_section_name_in_every_document()
    {
        var pdf = Save(PdfDocument.Merge([Report("one"), Report("two", extraPages: 1), Report("three")], continuousPageNumbers: true));
        // Pages: one 0–1, two 2–4, three 5–6.
        Assert.Equal([1, 4, 6], LinkTargets(pdf).Order());
        Assert.Contains("one contents 2-2;", Text(pdf, 0), StringComparison.Ordinal);
        Assert.Contains("two contents 5-5;", Text(pdf, 2), StringComparison.Ordinal);
        Assert.Contains("three contents 7-7;", Text(pdf, 5), StringComparison.Ordinal);
        Assert.Contains("two header 5;", Text(pdf, 3), StringComparison.Ordinal); // headers are drawn after the content
    }

    [Fact]
    public void Links_to_sections_of_other_documents_still_work()
    {
        var pdf = Save(PdfDocument.Merge([Report("one", section: "other"), Report("two")], continuousPageNumbers: true));
        Assert.Equal([3, 3], LinkTargets(pdf));
        Assert.Contains("one contents 4-4;", Text(pdf, 0), StringComparison.Ordinal);
    }

    [Fact]
    public void Merged_documents_can_be_merged_again()
    {
        var part = PdfDocument.Merge(Report("one"), Report("two"));
        var pdf = Save(PdfDocument.Merge([part, Report("three"), part], continuousPageNumbers: true));
        Assert.Equal([1, 3, 5, 7, 9], LinkTargets(pdf).Order());
        Assert.Contains("two contents 10-10;", Text(pdf, 8), StringComparison.Ordinal);
    }

    [Fact]
    public void Inside_a_merged_part_its_own_documents_come_first()
    {
        // "two" has no chapter: the one of its neighbour in the same part is closer than the one of the first document.
        var part = PdfDocument.Merge(Report("two", section: "other"), Report("three"));
        var pdf = Save(PdfDocument.Merge([Report("one"), part], continuousPageNumbers: true));
        Assert.Equal([1, 5, 5], LinkTargets(pdf).Order());
    }
}
