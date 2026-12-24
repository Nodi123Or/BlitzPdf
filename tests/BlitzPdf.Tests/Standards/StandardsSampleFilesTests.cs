namespace BlitzPdf.Tests.Standards;

/// <summary>
/// Writes the sample document in every conformance to the temporary folder (<c>blitzpdf-standards</c>), where an
/// external validator (veraPDF) can check them; the validator itself is not part of the test suite.
/// </summary>
public class StandardsSampleFilesTests
{
    public static string Folder => Path.Combine(Path.GetTempPath(), "blitzpdf-standards");

    [Theory]
    [InlineData("2b", PdfAConformance.PdfA2B, PdfUAConformance.None)]
    [InlineData("2u", PdfAConformance.PdfA2U, PdfUAConformance.None)]
    [InlineData("2a", PdfAConformance.PdfA2A, PdfUAConformance.None)]
    [InlineData("3b", PdfAConformance.PdfA3B, PdfUAConformance.None)]
    [InlineData("3u", PdfAConformance.PdfA3U, PdfUAConformance.None)]
    [InlineData("3a", PdfAConformance.PdfA3A, PdfUAConformance.None)]
    [InlineData("ua1", PdfAConformance.None, PdfUAConformance.PdfUA1)]
    [InlineData("3a-ua1", PdfAConformance.PdfA3A, PdfUAConformance.PdfUA1)]
    [InlineData("2a-ua1", PdfAConformance.PdfA2A, PdfUAConformance.PdfUA1)]
    public void Sample_is_written_for_validation(string name, PdfAConformance pdfA, PdfUAConformance pdfUA)
    {
        var part3 = pdfA is PdfAConformance.PdfA3B or PdfAConformance.PdfA3U or PdfAConformance.PdfA3A;
        var pdf = StandardsSample.Create(pdfA, pdfUA, attachment: part3).ToArray();
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, $"sample-{name}.pdf"), pdf);

        Assert.True(BlitzPdf.Tests.Infrastructure.PdfRasterizer.PageCount(pdf) >= 3);
    }

    /// <summary>The same document without compression, for reading the structure in a text editor.</summary>
    [Fact]
    public void Uncompressed_sample_is_written_for_inspection()
    {
        var doc = StandardsSample.Create(PdfAConformance.PdfA3A, PdfUAConformance.PdfUA1, attachment: true, rows: 60);
        doc.Compression = System.IO.Compression.CompressionLevel.NoCompression;
        doc.ObjectStreams = false;
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, "sample-3a-ua1-plain.pdf"), doc.ToArray());
    }

    /// <summary>Content kinds the main sample lacks: CFF and other fonts, SVG, barcodes, charts outside figures, transformations.</summary>
    internal static PdfDocument EdgeCases(PdfAConformance pdfA, PdfUAConformance pdfUA)
    {
        var fonts = BlitzPdf.Fonts.FontLibrary.Default.Clone();
        fonts.Register(BlitzPdf.Tests.Infrastructure.TestFiles.TestFont("SourceSans3-Regular.otf"));
        fonts.Register(BlitzPdf.Tests.Infrastructure.TestFiles.TestFont("NotoSans-Regular.ttf"));
        fonts.Register(BlitzPdf.Tests.Infrastructure.TestFiles.TestFont("NotoSansArmenian-Regular.ttf"));
        var doc = new PdfDocument { PdfA = pdfA, PdfUA = pdfUA, Fonts = fonts, Info = { Title = "Edge cases", Language = "en" } };
        var jpeg = BlitzPdf.Images.Image.FromFile(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"));
        var svg = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestSvg", "features.svg"));
        doc.AddPage(PageSize.A4, 40, page =>
        {
            page.Header.Text("Edge cases", s => s.WithFont("Source Sans 3"));
            page.Footer.Row(r =>
            {
                r.Relative().Text(t => { t.PageNumber(); t.Span(" of "); t.TotalPages(); });
                r.Constant(60).Height(12).Code128("FOOT-1");
            });
            page.Content.Column(col =>
            {
                col.Spacing = 8;
                col.Item().SemanticHeading1().Text("Fonts", s => s.WithSize(18));
                col.Item().Text("An OpenType font with CFF outlines: Source Sans 3, office affine.", s => s.WithFont("Source Sans 3"));
                col.Item().Text("Noto Sans: Ελληνικά, Кириллица, Tiếng Việt.", s => s.WithFont("Noto Sans"));
                col.Item().Text("Հայերեն տեքստ", s => s.WithFont("Noto Sans Armenian"));
                col.Item().Text("Justified text. " + string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. ", 8)), alignment: BlitzPdf.Text.TextAlignment.Justify);
                col.Item().Text(t =>
                {
                    t.Span("Sub");
                    t.Span("script", s => s.Subscript());
                    t.Span(" and super");
                    t.Span("script", s => s.Superscript());
                    t.Span(", struck through", s => s.StruckThrough());
                    t.Span(", highlighted", s => s.WithBackground(Color.FromHex("#FFF2A8")));
                    t.Span(", spaced", s => s.WithLetterSpacing(0.1));
                    t.Span(" and an element ");
                    t.Element(e => e.Width(10).Height(10).Background(Color.FromHex("#CC0000")));
                    t.Span(" in the line.");
                });

                col.Item().SemanticHeading1().Text("Graphics", s => s.WithSize(18));
                col.Item().Row(row =>
                {
                    row.Spacing = 10;
                    row.Constant(80).SemanticImage("Four coloured quadrants").Image(jpeg);
                    row.Constant(80).SemanticFigure("A drawing with shapes and text").Svg(svg);
                    row.Constant(60).SemanticFigure("QR code with the address example.com").QrCode("https://example.com/");
                    row.Constant(100).Height(40).Code128("ABC-123", showText: true);
                    row.Constant(60).Height(30).Sparkline(new[] { 1.0, 3.0, 2.0, 5.0, 4.0 });
                });
                col.Item().Height(90).Chart(c => c.Column(new[] { ("a", 1.0), ("b", 3.0), ("c", 2.0) }, v => v.Item1, v => v.Item2));
                col.Item().Height(30).Placeholder("placeholder");
                col.Item().DebugArea("debug").Padding(4).Text("In a debug area");
                col.Item().LineHorizontal(2, [Color.FromHex("#1F4E79"), Color.FromHex("#C0392B")], [4, 2]);
                col.Item().Height(40).Layers(l =>
                {
                    l.Layer().Background(Color.FromHex("#EEEEEE"));
                    l.PrimaryLayer().Padding(6).Text("Layers with a z-index");
                    l.Layer().ZIndex(3).AlignRight().AlignMiddle().PaddingRight(6).Text("on top", s => s.WithColor(Color.FromHex("#C0392B").WithAlpha(0.6)));
                    l.Layer().ZIndex(-1).Background(Color.FromHex("#DDEEFF"));
                });
                col.Item().Height(50).Row(row =>
                {
                    row.Relative().Rotate(4).Text("rotated");
                    row.Relative().Scale(1.3).Text("scaled");
                    row.Relative().FlipHorizontal().Text("mirrored");
                    row.Relative().RotateRight().Text("turned");
                    row.Relative().Offset(3, 3).ScaleToFit().Text("fitted text that is too long for its box and shrinks");
                });
                col.Item().MultiColumn(m =>
                {
                    m.Columns = 3;
                    m.Spacing = 12;
                    m.BalanceHeight = true;
                    m.Spacer.AlignCenter().LineVertical(0.5, Color.FromHex("#999999"));
                    m.Content.Column(c =>
                    {
                        for (var i = 0; i < 9; i++)
                            c.Item().Text($"Column paragraph {i + 1}. The quick brown fox jumps over the lazy dog.");
                    });
                });
                col.Item().Inlined(inl =>
                {
                    inl.Spacing = 4;
                    foreach (var tag in new[] { "alpha", "beta", "gamma" })
                        inl.Item().Background(Color.FromHex("#E8F0F8")).CornerRadius(3).Padding(3).Text(tag);
                });
                col.Item().Decoration(d =>
                {
                    d.Before.Text("Decoration (repeated on every page)", s => s.SemiBold());
                    d.Content.Column(c =>
                    {
                        for (var i = 0; i < 45; i++)
                            c.Item().Text($"Line {i + 1}");
                    });
                    d.After.AlignRight().Text("continued");
                });
                col.Item().Table(t =>
                {
                    t.Columns("*", "*", "*");
                    t.HeaderCell(columnSpan: 3).Text("A table with spans");
                    t.Cell(rowSpan: 2).Text("two rows");
                    t.Cell(columnSpan: 2).Text("two columns");
                    t.Cell().Link("https://example.com/cell").Text("a link in a cell");
                    t.Cell().Image(jpeg);
                });
            });
        });
        return doc;
    }

    [Theory]
    [InlineData("2u", PdfAConformance.PdfA2U, PdfUAConformance.None)]
    [InlineData("3a-ua1", PdfAConformance.PdfA3A, PdfUAConformance.PdfUA1)]
    public void Edge_cases_are_written_for_validation(string name, PdfAConformance pdfA, PdfUAConformance pdfUA)
    {
        var pdf = EdgeCases(pdfA, pdfUA).ToArray();
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, $"edge-{name}.pdf"), pdf);
        if (pdfUA != PdfUAConformance.None)
            new TagTree(pdf).AssertConsistent();
    }
}
