using BlitzPdf.Charts;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Charts;

public sealed class SparklineTests
{
    private static readonly double[] Trend = [3, 5, 4, 8, 6, 9, 7, 12, 10, 11];
    private static readonly double[] Mixed = [4, -2, 6, 0, -5, 3, 7, -1];

    private static byte[] Render(Action<Box> content, double width = 200, double height = 100) =>
        new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(width, height);
            page.Margin = 10;
            content(page.Content);
        }).ToArray();

    /// <summary>Count of pixels close to <paramref name="color"/> (scale 4: 1 pt = 4 px).</summary>
    private static int Pixels(RasterPage page, Color color, int tolerance = 40)
    {
        var count = 0;
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
            {
                var (r, g, b) = page.Pixel(x, y);
                if (Math.Abs(r - color.R) + Math.Abs(g - color.G) + Math.Abs(b - color.B) <= tolerance)
                    count++;
            }
        return count;
    }

    /// <summary>Rows (in pt from the page top) that contain non-white pixels.</summary>
    private static (double Top, double Bottom) InkRows(RasterPage page, double scale)
    {
        int top = -1, bottom = -1;
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
            {
                var (r, g, b) = page.Pixel(x, y);
                if (r + g + b < 700)
                {
                    if (top < 0) top = y;
                    bottom = y;
                    break;
                }
            }
        return (top / scale, (bottom + 1) / scale);
    }

    [Fact]
    public void Column_sparkline_uses_positive_negative_and_highlight_colors()
    {
        var pdf = Render(c => c.Height(30).Sparkline(Mixed, s => s.Column().Highlight(SparklinePoints.High)));
        var page = PdfRasterizer.Render(pdf, 0, 4);
        Assert.True(Pixels(page, SparklineBuilder.DefaultColor) > 500);
        Assert.True(Pixels(page, SparklineBuilder.DefaultNegativeColor) > 500);
        Assert.True(Pixels(page, SparklineBuilder.DefaultHighlightColor) > 100); // the highest column (7)
    }

    [Fact]
    public void Default_height_is_one_line_of_the_inherited_text()
    {
        var pdf = Render(c => c.TextStyle(s => s.WithSize(10)).Sparkline(Trend, s => s.Column()));
        var (top, bottom) = InkRows(PdfRasterizer.Render(pdf, 0, 4), 4);
        Assert.InRange(top, 9.5, 11);           // page margin 10
        Assert.InRange(bottom, 21, 22.5);       // 10 + 1.2 × 10
    }

    [Fact]
    public void Box_height_sets_the_size_and_the_range_is_shared()
    {
        // With the same fixed range, a value of 5 reaches the same height in every row.
        var pdf = Render(c => c.Column(col =>
        {
            col.Item().Height(40).Sparkline(new[] { 0.0, 5 }, s => s.Column().Range(0, 10));
            col.Item().Height(40).Sparkline(new[] { 0.0, 5, 10 }, s => s.Column().Range(0, 10));
        }), height: 120);
        var page = PdfRasterizer.Render(pdf, 0, 4);
        Assert.True(Pixels(page, SparklineBuilder.DefaultColor) > 1000);
        // The "5" columns are 20 pt tall in both rows: the first ink row of the first sparkline is at 10 + 20.
        var (top, _) = InkRows(page, 4);
        Assert.InRange(top, 29, 31);
    }

    [Theory]
    [InlineData(SparklineType.Line)]
    [InlineData(SparklineType.Area)]
    [InlineData(SparklineType.Column)]
    [InlineData(SparklineType.WinLoss)]
    public void Every_type_draws_gaps_flat_single_and_empty_data(SparklineType type)
    {
        double[][] cases = [Trend, Mixed, [5, 5, 5], [7], [], [double.NaN, 2, double.NaN, 4, 5, double.NaN], [double.NaN]];
        foreach (var values in cases)
        {
            var pdf = Render(c => c.Height(20).Sparkline(values, s => s.Type(type).Highlight(SparklinePoints.High | SparklinePoints.Low | SparklinePoints.Negative | SparklinePoints.Last)));
            var ink = PdfRasterizer.Render(pdf, 0).InkRatio();
            if (values.All(double.IsNaN) || type == SparklineType.WinLoss && values.All(v => v == 0 || double.IsNaN(v)))
                Assert.Equal(0, ink);
            else
                Assert.True(ink > 0, $"{type} [{string.Join(", ", values)}] drew nothing.");
        }
    }

    [Fact]
    public void Line_marks_isolated_points_and_highlights()
    {
        // A point between two gaps has no line, so it gets a marker even without highlights.
        var pdf = Render(c => c.Height(30).Sparkline(new[] { 1, double.NaN, 5, double.NaN, 2 }));
        Assert.True(Pixels(PdfRasterizer.Render(pdf, 0, 4), SparklineBuilder.DefaultColor) > 30);

        var highlighted = Render(c => c.Height(30).Sparkline(Trend, s => s.Area().Highlight(SparklinePoints.First | SparklinePoints.Last, Color.FromHex("#00AA00"))));
        Assert.True(Pixels(PdfRasterizer.Render(highlighted, 0, 4), Color.FromHex("#00AA00")) > 20);
    }

    [Fact]
    public void Reference_line_and_options_are_written()
    {
        var pdf = Render(c => c.Height(30).Sparkline(Trend, s => s.LineWidth(2).Color("#123456").ReferenceLine(6)));
        var s = PdfStructure.Parse(pdf);
        var content = string.Concat(s.FindObjects("/Length").Select(n => { try { return s.StreamText(n); } catch { return ""; } }));
        Assert.Contains("2 w", content);
        Assert.Contains("[1.5 1.5] 0 d", content);
        Assert.Contains("0.071 0.204 0.337 RG", content);
    }

    [Fact]
    public void Sparklines_fit_table_cells()
    {
        var rows = Enumerable.Range(0, 300).Select(i => Enumerable.Range(0, 12).Select(k => Math.Sin(i + k * 0.7) * 10 + k).ToArray()).ToList();
        var document = new PdfDocument().AddPage(page =>
        {
            page.Margin = 30;
            page.Content.Table(t =>
            {
                t.Columns("40", "*", "80");
                foreach (var (values, i) in rows.Select((v, i) => (v, i)))
                {
                    t.Cell().Padding(2).Text($"#{i}");
                    t.Cell().Padding(2).Sparkline(values, s => s.Highlight(SparklinePoints.Last));
                    t.Cell().Padding(2).Sparkline(values, s => s.WinLoss());
                }
            });
        });
        var pdf = document.ToArray();
        Assert.True(PdfRasterizer.PageCount(pdf) > 5);
        Assert.Contains("#299", PdfRasterizer.PageText(pdf, PdfRasterizer.PageCount(pdf) - 1));
    }

    [Fact]
    public void Description_is_validated()
    {
        var box = new Box();
        Assert.Throws<ArgumentException>(() => box.Sparkline(new[] { 1, double.PositiveInfinity }));
        Assert.Throws<ArgumentNullException>(() => new Box().Sparkline((double[])null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Box().Sparkline(Trend, s => s.LineWidth(0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Box().Sparkline(Trend, s => s.Type((SparklineType)9)));
        Assert.Throws<ArgumentException>(() => new Box().Sparkline(Trend, s => s.Range(5, 5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Box().Sparkline(Trend, s => s.ReferenceLine(double.NaN)));
        var full = new Box();
        full.Sparkline(new[] { 1m, 2m, 3m });
        Assert.Throws<InvalidOperationException>(() => full.Text("x"));
    }

    [Fact]
    public void Template_matches_the_csharp_api_byte_for_byte()
    {
        var data = new
        {
            shops = new[]
            {
                new { Name = "A", Sales = new[] { 3.0, 5, 4, 8 }, Months = new[] { new { Amount = 1.0 }, new { Amount = -2.0 }, new { Amount = 3.0 } } },
            },
        };
        var template = PdfTemplate.Parse("""
            <document><page size="200 100" margin="10"><content><column spacing="4">
              <foreach item="shop" in="{shops}">
                <sparkline values="{shop.Sales}" type="column" color="#123456" highlight="high, last" highlight-color="#00AA00" height="20" />
                <sparkline values="{shop.Months}" value="Amount" type="winloss" negative-color="#AA0000" />
                <sparkline values="1, 4, NaN, 2, 6" type="area" line-width="1.5" min="0" max="8" reference="3" />
              </foreach>
            </column></content></page></document>
            """).CreateDocument(data).ToArray();
        var code = new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(200, 100);
            page.Margin = 10;
            page.Content.Column(col =>
            {
                col.Spacing = 4;
                col.Item().Height(20).Sparkline(new[] { 3.0, 5, 4, 8 }, s => s.Column().Color("#123456").Highlight(SparklinePoints.High | SparklinePoints.Last, Color.FromHex("#00AA00")));
                col.Item().Sparkline(new[] { 1.0, -2, 3 }, s => s.WinLoss().NegativeColor("#AA0000"));
                col.Item().Sparkline(new[] { 1, 4, double.NaN, 2, 6 }, s => s.Area().LineWidth(1.5).Range(0, 8).ReferenceLine(3));
            });
        }).ToArray();
        Assert.Equal(code, template);
    }

    [Theory]
    [InlineData("""<sparkline />""", "requires the 'values' attribute")]
    [InlineData("""<sparkline values="1,2" type="pie" />""", "expected line, area, column or winloss")]
    [InlineData("""<sparkline values="1,2" highlight="top" />""", "expected a comma-separated list of high")]
    [InlineData("""<sparkline values="1,2" line-width="20" />""", "expected a width from 0.1 to 10")]
    [InlineData("""<sparkline values="1,2" min="5" max="1" />""", "'min' must be less than 'max'")]
    [InlineData("""<sparkline values="1,2" value="9x" />""", "expected a field name")]
    [InlineData("""<sparkline values="1,2"><text /></sparkline>""", "")]
    public void Template_errors_point_at_the_line(string xml, string message)
    {
        var e = Assert.Throws<TemplateException>(() => PdfTemplate.Parse($"<document><page><content>\n{xml}</content></page></document>", name: "t.blitzpdf.xml"));
        Assert.Contains(message, e.Message);
        Assert.Contains("t.blitzpdf.xml(2,", e.Message);
    }

    [Theory]
    [InlineData("""<sparkline values="1, lots, 3" />""", "'lots' is not a number")]
    [InlineData("""<sparkline values="{items}" value="Amount" />""", "'Amount' = 'many' is not a number")]
    [InlineData("""<sparkline values="{name}" value="Amount" />""", "is not a list")]
    public void Template_data_errors(string xml, string message)
    {
        var data = new { items = new[] { new { Amount = "many" } }, name = "x" };
        var e = Assert.Throws<TemplateException>(() => PdfTemplate.Parse($"<document><page><content>\n{xml}</content></page></document>", name: "t.blitzpdf.xml").CreateDocument(data).ToArray());
        Assert.Contains(message, e.Message);
    }
}

public sealed class DashboardSampleTests
{
    [Fact]
    public void Dashboard_renders_charts_logo_and_table_from_excel()
    {
        var shops = BlitzPdf.Data.XlsxReader.Read(Path.Combine(AppContext.BaseDirectory, "TestData", "shops.xlsx"), new BlitzPdf.Data.XlsxOptions { Trim = true })
            .Rename(("Shop", "Name"), ("Web page", "Website"), ("What they sell", "Products"), ("Remark", "Note"))
            .Where(r => r["Name"] is not null);
        var template = PdfTemplate.Load(Path.Combine(AppContext.BaseDirectory, "samples", "dashboard", "dashboard.blitzpdf.xml"));
        var variables = new Dictionary<string, object?> { ["source"] = "shops.xlsx", ["now"] = new DateTime(2026, 1, 1, 12, 0, 0) };
        var trace = new List<BlitzPdf.Text.TextTrace>();
        var stream = new MemoryStream();
        template.CreateDocument(new Dictionary<string, object?> { ["shops"] = shops }, variables).WriteTo(stream, trace);
        var pdf = stream.ToArray();

        var first = string.Join(" ", trace.Where(t => t.Page == 1).Select(t => t.Text));
        Assert.Contains("Shops per category", first);
        Assert.Contains("Share of all shops", first);
        Assert.Contains("109", first);                                   // shops
        Assert.Contains("14", first);                                    // categories
        Assert.Contains("Beauty & skincare", first);
        Assert.Contains(trace, t => t.Text.Contains("Aurora Store"));
        Assert.True(PdfRasterizer.PageCount(pdf) >= 4);
        Assert.Single(PdfStructure.Parse(pdf).FindObjects("/Subtype/Form"));   // the SVG logo, written once
        Assert.Equal(pdf, template.CreateDocument(new Dictionary<string, object?> { ["shops"] = shops }, variables).ToArray());
    }
}
