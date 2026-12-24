using System.IO.Compression;
using System.Text;
using BlitzPdf.Pdf;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Pdf;

public class PdfWriterTests
{
    private static readonly PageSize A4Landscape = PageSize.A4.Landscape();

    /// <summary>A simple document with N pages: rectangles, a line, text, a link.</summary>
    internal static byte[] BuildSample(int pages = 1, CompressionLevel compression = CompressionLevel.Fastest, Stream? target = null)
    {
        var output = target ?? new MemoryStream();
        using (var doc = new PdfDocumentWriter(output, new PdfWriterOptions { Compression = compression }))
        {
            doc.Metadata.Title = "Online shops – Café";
            doc.Metadata.Subject = "Writer test";
            doc.Metadata.Creator = "BlitzPdf.Tests";
            doc.Metadata.CreationDate = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(1));
            doc.Metadata.ModifiedDate = doc.Metadata.CreationDate;

            var regular = doc.GetStandardFont(StandardFont.Helvetica);
            var bold = doc.GetStandardFont(StandardFont.HelveticaBold);

            using var content = new ContentStream();
            for (var p = 1; p <= pages; p++)
            {
                content.Clear();
                var (w, h) = (A4Landscape.Width, A4Landscape.Height);

                // Header bar and line
                content.FillRectangle(28, h - 28 - 30, w - 56, 30, Color.FromHex("#9C2A5C"));
                content.StrokeLine(28, h - 70, w - 28, h - 70, 1.5, Color.FromHex("#9C2A5C"));
                // Square for pixel checks: (100,100)–(300,200)
                content.FillRectangle(100, 100, 200, 100, Color.FromHex("#1976D2"));

                content.BeginText();
                content.SetFont(bold, 20);
                content.SetTextPosition(36, h - 50);
                content.SetFillColor(Color.White);
                content.ShowTextWinAnsi("Hello BlitzPdf");
                content.SetFont(regular, 9);
                content.SetFillColor(Color.Black);
                content.SetTextPosition(28, 40);
                content.ShowTextWinAnsi($"Škoda & Žiguli – page {p} / {pages}");
                content.EndText();

                PdfLink[] links = [new PdfLink(100, 100, 200, 100, "https://example.ba/shop?id=" + p)];
                doc.AddPage(w, h, content, links);
            }

            doc.Close();
        }

        return output is MemoryStream ms ? ms.ToArray() : [];
    }

    [Fact]
    public void Produces_structurally_valid_pdf()
    {
        var pdf = BuildSample(pages: 3);
        var s = PdfStructure.Parse(pdf);

        Assert.Equal("1.7", s.Version);
        Assert.Equal(3, s.FindObjects("/Type/Page/").Count());
        Assert.Single(s.FindObjects("/Type/Pages"));
        Assert.Contains("/Count 3", s.DictionaryOf(s.FindObjects("/Type/Pages").Single()));
        Assert.Matches(@"/ID\[<[0-9A-F]{32}><[0-9A-F]{32}>\]", s.Trailer);
    }

    [Fact]
    public void Metadata_is_written_with_unicode_title()
    {
        var s = PdfStructure.Parse(BuildSample());
        var info = s.Body(s.InfoObject!.Value);

        // "Café" in UTF-16BE: 0043 0061 0066 00E9
        Assert.Contains("/Title<FEFF", info);
        Assert.Contains("00430061006600E9", info);
        Assert.Contains("/Subject(Writer test)", info);
        Assert.Contains("/Producer(BlitzPdf ", info);
        Assert.Contains("/CreationDate(D:20260101120000+01'00')", info);
    }

    [Fact]
    public void Content_streams_are_flate_compressed_and_decode_to_operators()
    {
        var s = PdfStructure.Parse(BuildSample());
        var contentRef = int.Parse(System.Text.RegularExpressions.Regex.Match(
            s.DictionaryOf(s.FindObjects("/Type/Page/").Single()), @"/Contents (\d+) 0 R").Groups[1].Value);

        Assert.Contains("/FlateDecode", s.DictionaryOf(contentRef));
        var ops = s.StreamText(contentRef);
        Assert.Contains("BT\n/F2 20 Tf\n", ops);
        Assert.Contains("(Hello BlitzPdf)Tj", ops);
    }

    [Fact]
    public void NoCompression_writes_plain_streams()
    {
        var s = PdfStructure.Parse(BuildSample(compression: CompressionLevel.NoCompression));
        var page = s.FindObjects("/Type/Page/").Single();
        var contentRef = int.Parse(System.Text.RegularExpressions.Regex.Match(s.DictionaryOf(page), @"/Contents (\d+) 0 R").Groups[1].Value);

        Assert.DoesNotContain("/Filter", s.DictionaryOf(contentRef));
        Assert.Contains("(Hello BlitzPdf)Tj", s.StreamText(contentRef));
    }

    [Fact]
    public void Incompressible_stream_is_stored_raw()
    {
        var random = new byte[4096];
        new Random(42).NextBytes(random);

        var ms = new MemoryStream();
        using (var w = new PdfWriter(ms, CompressionLevel.Optimal))
        {
            w.WriteHeader();
            var data = w.Allocate();
            w.WriteStream(data, random);
            var catalog = w.Allocate();
            w.BeginObject(catalog);
            w.Out.Write("<</Type/Catalog>>"u8);
            w.EndObject();
            w.Finish(catalog, default, default);
        }

        var s = PdfStructure.Parse(ms.ToArray());
        Assert.DoesNotContain("/Filter", s.DictionaryOf(1));
        Assert.Equal(random, s.StreamData(1));
    }

    [Fact]
    public void Link_annotations_point_to_uri()
    {
        var s = PdfStructure.Parse(BuildSample());
        var annot = s.FindObjects("/Subtype/Link").Single();
        var dict = s.DictionaryOf(annot);

        Assert.Contains("/Rect[100 100 300 200]", dict);
        Assert.Contains("/URI(https://example.ba/shop?id=1)", dict);
        Assert.Contains($"/Annots[{annot} 0 R]", s.DictionaryOf(s.FindObjects("/Type/Page/").Single()));
    }

    [Fact]
    public void Output_is_deterministic()
        => Assert.Equal(BuildSample(pages: 2), BuildSample(pages: 2));

    [Fact]
    public void Streaming_to_file_equals_in_memory_output()
    {
        var path = Path.Combine(Path.GetTempPath(), $"blitzpdf-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var file = File.Create(path))
                BuildSample(pages: 50, target: file);

            Assert.Equal(BuildSample(pages: 50), File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Large_document_flushes_in_chunks_and_stays_valid()
    {
        // ~2 000 pages cross the flush threshold (128 KB) several times, including the xref table.
        var pdf = BuildSample(pages: 2000, compression: CompressionLevel.NoCompression);
        Assert.True(pdf.Length > 1_000_000);

        var s = PdfStructure.Parse(pdf);
        Assert.Equal(2000, s.FindObjects("/Type/Page/").Count());
    }

    [Fact]
    public void Writer_rejects_invalid_usage()
    {
        using var w = new PdfWriter(new MemoryStream(), CompressionLevel.Fastest);
        w.WriteHeader();
        var a = w.Allocate();
        var never = w.Allocate();

        w.BeginObject(a);
        Assert.Throws<InvalidOperationException>(() => w.BeginObject(never)); // a is not closed
        w.Out.Write("<</Type/Catalog>>"u8);
        w.EndObject();
        Assert.Throws<InvalidOperationException>(() => w.BeginObject(a));     // already written
        Assert.Throws<InvalidOperationException>(() => w.Finish(a, default, default)); // 'never' was not written
    }

    [Fact]
    public void Document_without_pages_is_rejected()
    {
        using var doc = new PdfDocumentWriter(new MemoryStream());
        Assert.Throws<InvalidOperationException>(doc.Close);
    }

    [Fact]
    public void Writer_output_starts_with_binary_marker()
    {
        var pdf = BuildSample();
        Assert.Equal("%PDF-1.7\n%", Encoding.ASCII.GetString(pdf, 0, 10));
        Assert.True(pdf[10] > 127 && pdf[11] > 127 && pdf[12] > 127 && pdf[13] > 127);
    }
}

/// <summary>Checks with an independent viewer (PDFium): does our PDF open and look as it should.</summary>
public class PdfRenderingTests
{
    [Fact]
    public void Pdfium_opens_document_with_all_pages()
        => Assert.Equal(5, PdfRasterizer.PageCount(PdfWriterTests.BuildSample(pages: 5)));

    [Fact]
    public void Pdfium_extracts_text_including_winansi_diacritics()
    {
        var text = PdfRasterizer.PageText(PdfWriterTests.BuildSample(pages: 2), 1);

        Assert.Contains("Hello BlitzPdf", text);
        Assert.Contains("Škoda & Žiguli – page 2 / 2", text);
    }

    [Fact]
    public void Rendered_page_has_expected_size_and_colors()
    {
        // Scale 1.0: 1 px = 1 pt, A4 landscape ≈ 842 x 595 px. The image runs top to bottom.
        var page = PdfRasterizer.Render(PdfWriterTests.BuildSample(), 0, scale: 1.0);
        Assert.InRange(page.Width, 841, 843);
        Assert.InRange(page.Height, 594, 596);

        // Center of the blue square (PDF 200,150) → image (200, height - 150).
        AssertPixel(page, 200, page.Height - 150, Color.FromHex("#1976D2"));
        // Header bar (PDF y ≈ height - 43).
        AssertPixel(page, 400, 40, Color.FromHex("#9C2A5C"));
        // The empty part of the page is white.
        AssertPixel(page, 600, page.Height - 150, Color.White);
    }

    private static void AssertPixel(RasterPage page, int x, int y, Color expected)
    {
        var i = (y * page.Width + x) * 4;
        var alpha = page.Bgra[i + 3];
        int Channel(int c) => (page.Bgra[i + c] * alpha + 255 * (255 - alpha)) / 255;

        var (b, g, r) = (Channel(0), Channel(1), Channel(2));
        Assert.True(Math.Abs(r - expected.R) <= 2 && Math.Abs(g - expected.G) <= 2 && Math.Abs(b - expected.B) <= 2,
            $"Pixel ({x},{y}) is #{r:X2}{g:X2}{b:X2}, expected {expected}.");
    }
}
