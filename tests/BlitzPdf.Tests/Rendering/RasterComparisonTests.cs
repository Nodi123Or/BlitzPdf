using BlitzPdf.Charts;
using BlitzPdf.Images;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Charts;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Rendering;

/// <summary>
/// The rasterizer against PDFium: the same document as PDF through PDFium and through BlitzPdf's own renderer, at
/// the same size. The two use different anti-aliasing and glyph rendering, so edges differ slightly; shapes, colors
/// and positions must agree.
/// </summary>
public sealed class RasterComparisonTests(ITestOutputHelper output)
{
    private const double Scale = 2.0; // 144 DPI

    private void AssertClose(PdfDocument document, string name, double maxMean = 8.0, double maxDiffering = 0.05, double maxBlock = 24, double scale = Scale)
    {
        var differences = RenderingTestSupport.Compare(document, scale, name);
        Assert.NotEmpty(differences);
        for (var i = 0; i < differences.Count; i++)
        {
            var d = differences[i];
            output.WriteLine($"{name} page {i + 1}: {d}");
            Assert.True(d.MeanAbsolute <= maxMean, $"{name} page {i + 1}: mean difference {d.MeanAbsolute:0.###} > {maxMean}");
            Assert.True(d.DifferingRatio <= maxDiffering, $"{name} page {i + 1}: {d.DifferingRatio:P3} of pixels differ strongly");
            Assert.True(d.WorstBlock <= maxBlock, $"{name} page {i + 1}: the average color of a 16×16 block differs by {d.WorstBlock:0.#}");
        }
    }

    [Fact]
    public void Invoice_matches_pdfium() =>
        AssertClose(InvoiceDocument.Create(SampleData.Invoice(), Image.FromBytes(SampleImages.Logo())), "invoice");

    [Fact]
    public void Report_matches_pdfium() =>
        AssertClose(ReportDocument.Create(SampleData.Report(3), Image.FromBytes(SampleImages.Figure())), "report");

    [Fact]
    public void Shops_table_matches_pdfium() =>
        AssertClose(ShopsDocument.Create(ShopsDocument.LoadXlsx(TestFiles.Data("shops.xlsx")), "shops.xlsx", SampleData.FixedDate), "shops");

    [Fact]
    public void Charts_match_pdfium() => AssertClose(ChartsDocument(), "charts");

    [Fact]
    public void Codes_match_pdfium() => AssertClose(CodesDocument(), "codes");

    [Fact]
    public void Svg_features_match_pdfium() => AssertClose(SvgDocument(), "svg");

    [Fact]
    public void Shapes_match_pdfium() => AssertClose(ShapesDocument(), "shapes");

    [Fact]
    public void Cff_font_matches_pdfium() => AssertClose(CffDocument(), "cff");

    internal static PdfDocument ChartsDocument() => new PdfDocument().AddPage(page =>
    {
        page.Size = new PageSize(500, 760);
        page.Margin = 24;
        page.Content.Column(col =>
        {
            col.Spacing = 12;
            col.Item().Chart(chart =>
            {
                chart.Title("Revenue and target");
                chart.Legend(ChartLegendPosition.Bottom);
                chart.Column(ChartTests.Months, m => m.Month, m => m.Revenue).Name("Revenue").Labels();
                chart.Line(ChartTests.Months, m => m.Month, m => m.Target).Name("Target").Dashed().Markers();
            });
            col.Item().Row(row =>
            {
                row.Spacing = 12;
                row.Relative().Chart(chart =>
                {
                    chart.Pie(ChartTests.Months, m => m.Month, m => m.Revenue).Donut().Labels();
                });
                row.Relative().Chart(chart =>
                {
                    chart.Area(ChartTests.Months, m => m.Month, m => m.Revenue).Name("Area");
                    chart.Line(ChartTests.Months, m => m.Month, m => m.Target).Name("Line").Markers();
                });
            });
        });
    });

    internal static PdfDocument CodesDocument() => new PdfDocument().AddPage(page =>
    {
        page.Size = new PageSize(360, 300);
        page.Margin = 20;
        page.Content.Column(col =>
        {
            col.Spacing = 14;
            col.Item().Row(row =>
            {
                row.Spacing = 20;
                row.Constant(110).QrCode("https://example.org/invoice/2026-118");
                row.Relative().Column(c =>
                {
                    c.Spacing = 10;
                    c.Item().Code128("BLITZ-2026-118");
                    c.Item().Width(140).Ean13("590123412345");
                });
            });
            col.Item().Text("Scan to pay", s => s.WithSize(9).Italicized());
        });
    });

    internal static PdfDocument SvgDocument() => new PdfDocument().AddPage(page =>
    {
        page.Size = new PageSize(340, 520);
        page.Margin = 20;
        page.Content.Column(col =>
        {
            col.Spacing = 10;
            col.Item().Svg(SvgImage.FromFile(Path.Combine(AppContext.BaseDirectory, "TestSvg", "features.svg")));
            col.Item().Svg("""
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 300 200">
                  <defs>
                    <linearGradient id="l" x1="0" y1="0" x2="1" y2="1">
                      <stop offset="0" stop-color="#e15759"/><stop offset="0.5" stop-color="#f1ce63"/><stop offset="1" stop-color="#4e79a7"/>
                    </linearGradient>
                    <radialGradient id="r" cx="0.5" cy="0.5" r="0.5" fx="0.3" fy="0.3">
                      <stop offset="0" stop-color="#ffffff"/><stop offset="1" stop-color="#2e5e4e"/>
                    </radialGradient>
                    <clipPath id="c"><circle cx="230" cy="140" r="45"/></clipPath>
                  </defs>
                  <rect x="10" y="10" width="130" height="80" rx="12" fill="url(#l)"/>
                  <circle cx="220" cy="50" r="40" fill="url(#r)"/>
                  <rect x="170" y="90" width="120" height="100" fill="#59a14f" clip-path="url(#c)"/>
                  <path d="M20 110 L140 110 L80 190 Z M60 130 L100 130 L80 160 Z" fill="#b07aa1" fill-rule="evenodd" stroke="#333" stroke-width="3" stroke-linejoin="round"/>
                  <path d="M20 100 C 60 60, 100 140, 150 100" fill="none" stroke="#f28e2b" stroke-width="5" stroke-linecap="round" stroke-dasharray="12 7"/>
                  <rect x="100" y="120" width="90" height="60" fill="#000" fill-opacity="0.35" transform="rotate(12 145 150)"/>
                </svg>
                """);
        });
    });

    internal static PdfDocument ShapesDocument() => new PdfDocument().AddPage(page =>
    {
        page.Size = new PageSize(320, 260);
        page.Margin = 16;
        page.Content.Svg("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 320 240">
              <g fill="none" stroke="#1f4e79" stroke-width="8">
                <polyline points="20,40 60,15 100,40 140,15" stroke-linejoin="miter"/>
                <polyline points="20,80 60,55 100,80 140,55" stroke-linejoin="round" stroke-linecap="round"/>
                <polyline points="20,120 60,95 100,120 140,95" stroke-linejoin="bevel" stroke-linecap="square"/>
              </g>
              <g stroke="#c0392b" stroke-width="4" fill="none">
                <line x1="170" y1="20" x2="300" y2="20" stroke-dasharray="10 5"/>
                <line x1="170" y1="40" x2="300" y2="40" stroke-dasharray="1 8" stroke-linecap="round"/>
                <line x1="170" y1="60" x2="300" y2="60" stroke-dasharray="14 4 2 4" stroke-dashoffset="6"/>
                <ellipse cx="235" cy="105" rx="60" ry="22" stroke-dasharray="6 4"/>
              </g>
              <g fill-opacity="0.5">
                <circle cx="60" cy="180" r="38" fill="#e15759"/>
                <circle cx="100" cy="180" r="38" fill="#4e79a7"/>
                <circle cx="80" cy="210" r="38" fill="#59a14f"/>
              </g>
              <path d="M180 150 h110 v80 h-110 z M200 165 v50 h70 v-50 z" fill="#555" fill-rule="evenodd"/>
              <path d="M215 175 l40 0 l-20 30 z" fill="#f1ce63" stroke="#000" stroke-width="0.75"/>
            </svg>
            """);
    });

    internal static PdfDocument CffDocument()
    {
        var fonts = BlitzPdf.Fonts.FontLibrary.Default.Clone();
        var face = fonts.Register(TestFiles.TestFont("SourceSans3-Regular.otf"));
        var doc = new PdfDocument { Fonts = fonts };
        doc.TextStyle = doc.TextStyle.WithFont(face.FamilyName);
        doc.AddPage(page =>
        {
            page.Size = new PageSize(360, 200);
            page.Margin = 20;
            page.Content.Column(col =>
            {
                col.Spacing = 6;
                col.Item().Text("Hamburgefonstiv 0123456789", s => s.WithSize(22));
                col.Item().Text("The quick brown fox jumps over the lazy dog. Sphinx of black quartz, judge my vow: @ & % § ß æ ø é ñ ç", s => s.WithSize(11));
                col.Item().Text("fi fl ffi — “quotes” ‘single’ … € £ ¥ © ® ™", s => s.WithSize(14).WithColor("#2E5E4E"));
            });
        });
        return doc;
    }
}
