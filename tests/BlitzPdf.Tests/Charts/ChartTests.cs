using System.Globalization;
using System.Text;
using BlitzPdf.Charts;
using BlitzPdf.Pdf;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Charts;

public sealed record MonthValue(string Month, decimal Revenue, decimal Target);

public sealed record RegionSale(string Month, string Region, double Revenue);

public sealed class ChartTests
{
    private static readonly CultureInfo EnUs = CultureInfo.GetCultureInfo("en-US");

    internal static readonly MonthValue[] Months =
    [
        new("Jan", 42_300m, 40_000m), new("Feb", 39_800m, 41_000m), new("Mar", 47_500m, 43_000m),
        new("Apr", 51_200m, 45_000m), new("May", 49_900m, 47_000m), new("Jun", 56_700m, 49_000m),
    ];

    internal static readonly RegionSale[] Sales =
    [
        new("Jan", "North", 18.2), new("Jan", "South", 14.1), new("Feb", "North", 16.9), new("Feb", "South", 13.5),
        new("Mar", "North", 20.3), new("Mar", "South", -2.5), new("Apr", "West", 7.5),
    ];

    private static PdfDocument Document(Action<Box> content, double width = 400, double height = 600) =>
        new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(width, height);
            page.Margin = 20;
            content(page.Content);
        });

    private static (byte[] Pdf, List<TextTrace> Trace) Render(PdfDocument document)
    {
        var trace = new List<TextTrace>();
        var stream = new MemoryStream();
        document.WriteTo(stream, trace);
        return (stream.ToArray(), trace);
    }

    private static (byte[] Pdf, List<TextTrace> Trace) Render(Action<ChartBuilder> describe, Action<Box>? box = null) =>
        Render(Document(c =>
        {
            box?.Invoke(c);
            c.Chart(chart =>
            {
                chart.Culture(EnUs);
                describe(chart);
            });
        }));

    private static ChartBuilder Describe(Action<ChartBuilder> describe)
    {
        ChartBuilder? result = null;
        new Box().Chart(chart =>
        {
            describe(chart);
            result = chart;
        });
        return result!;
    }

    // ---- Scale ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.3, 0.5)]
    [InlineData(1, 1)]
    [InlineData(1.2, 2)]
    [InlineData(2.5, 5)]
    [InlineData(5.1, 10)]
    [InlineData(1234, 2000)]
    [InlineData(0.034, 0.05)]
    public void Nice_numbers_round_up_to_1_2_5(double x, double expected) =>
        Assert.Equal(expected, ChartScale.Nice(x, round: false), 10);

    [Fact]
    public void Scale_has_round_ticks_and_includes_zero_when_asked()
    {
        var scale = ChartScale.Create(39_800, 56_700, 6, includeZero: true);
        Assert.Equal(0, scale.Min);
        Assert.Equal(60_000, scale.Max);
        Assert.Equal(10_000, scale.Step);
        Assert.Equal([0, 10_000, 20_000, 30_000, 40_000, 50_000, 60_000], scale.Ticks);

        var tight = ChartScale.Create(39_800, 56_700, 6);
        Assert.Equal(35_000, tight.Min);
        Assert.Equal(60_000, tight.Max);
    }

    [Fact]
    public void Scale_handles_negatives_fractions_and_flat_or_missing_data()
    {
        var mixed = ChartScale.Create(-3, 7, 6, includeZero: true);
        Assert.Equal(-4, mixed.Min);
        Assert.Equal(8, mixed.Max);
        Assert.Contains(0.0, mixed.Ticks);

        var fractions = ChartScale.Create(0, 1, 6);
        Assert.Equal([0, 0.2, 0.4, 0.6, 0.8, 1], fractions.Ticks);
        Assert.Equal(1, fractions.Decimals);

        var flat = ChartScale.Create(5, 5, 6);
        Assert.True(flat.Min < 5 && flat.Max > 5);

        var empty = ChartScale.Create(double.PositiveInfinity, double.NegativeInfinity, 6);
        Assert.Equal((0.0, 1.0), (empty.Min, empty.Max));
    }

    [Fact]
    public void Scale_respects_fixed_ends()
    {
        var scale = ChartScale.Create(0, 56_700, 6, fixedMin: 30_000, fixedMax: 65_000);
        Assert.Equal(30_000, scale.Min);
        Assert.Equal(65_000, scale.Max);
        Assert.All(scale.Ticks, t => Assert.InRange(t, 30_000, 65_000));

        // A fixed minimum above the data: the range still starts there.
        var above = ChartScale.Create(1, 5, 6, fixedMin: 10);
        Assert.Equal(10, above.Min);
        Assert.True(above.Max > 10);
    }

    // ---- Description ----------------------------------------------------------------------------------

    [Fact]
    public void Series_read_data_once_sum_repeated_categories_and_keep_gaps()
    {
        var chart = Describe(c => c.Column(new[] { ("A", 1.0), ("B", double.NaN), ("A", 2.5), ("C", 4.0) }, x => x.Item1, x => x.Item2));
        var series = Assert.Single(chart.Series);
        Assert.Equal(["A", "B", "C"], series.Arguments);
        Assert.Equal(3.5, series.Values[0]);
        Assert.True(double.IsNaN(series.Values[1]));
    }

    [Fact]
    public void SeriesBy_makes_one_named_series_per_value_in_order()
    {
        var chart = Describe(c => c.SeriesBy(ChartSeriesType.Line, Sales, s => s.Region, s => s.Month, s => s.Revenue));
        Assert.Equal(["North", "South", "West"], chart.Series.Select(s => s.SeriesName));
        Assert.Equal(["Jan", "Feb", "Mar"], chart.Series[0].Arguments);
        Assert.Throws<ArgumentException>(() => Describe(c => c.SeriesBy(ChartSeriesType.Pie, Sales, s => s.Region, s => s.Month, s => s.Revenue)));
    }

    [Fact]
    public void Invalid_values_and_combinations_are_rejected_when_described()
    {
        Assert.Throws<ArgumentException>(() => Describe(c => c.Line(new[] { 1.0, double.PositiveInfinity }, v => "x" + v, v => v)));
        Assert.Throws<ArgumentException>(() => Describe(c => c.Pie(new[] { 1, -2 }, v => "x" + v, v => v)));
        Assert.Throws<InvalidOperationException>(() => Describe(c => c.Column(Months, m => m.Month, m => m.Revenue).Donut()));
        Assert.Throws<InvalidOperationException>(() => Describe(c =>
        {
            c.Pie(Months, m => m.Month, m => m.Revenue);
            c.Column(Months, m => m.Month, m => m.Target);
        }));
        Assert.Throws<InvalidOperationException>(() => Describe(c =>
        {
            c.Bar(Months, m => m.Month, m => m.Revenue);
            c.Line(Months, m => m.Month, m => m.Target);
        }));
        Assert.Throws<InvalidOperationException>(() => Describe(c =>
        {
            c.Scatter(Months, m => m.Revenue, m => m.Target);
            c.Line(Months, m => m.Month, m => m.Target);
        }));
        Assert.Throws<InvalidOperationException>(() => Describe(c => c.ValueAxis.Min(10).Max(5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Describe(c => c.AspectRatio(0)));
        Assert.Throws<ArgumentException>(() => Describe(c => c.Palette(Array.Empty<Color>())));

        // A failed description does not leave the box with content.
        var box = new Box();
        Assert.Throws<InvalidOperationException>(() => box.Chart(c => c.ValueAxis.Min(1).Max(0)));
        box.Text("still empty");
    }

    // ---- Drawing --------------------------------------------------------------------------------------

    [Fact]
    public void Column_chart_draws_title_categories_ticks_and_legend()
    {
        var (pdf, trace) = Render(c =>
        {
            c.Title("Revenue by month");
            c.Column(Months, m => m.Month, m => m.Revenue).Name("Revenue");
            c.Line(Months, m => m.Month, m => m.Target).Name("Target").Dashed();
        });
        var texts = trace.Select(t => t.Text).ToList();
        Assert.Contains("Revenue by month", texts);
        Assert.All(Months, m => Assert.Contains(m.Month, texts));
        Assert.Contains("60,000", texts);
        Assert.Contains("0", texts);
        Assert.Contains("Revenue", texts);
        Assert.Contains("Target", texts);
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));

        // The title is bold and larger than the axis labels.
        var title = trace.Single(t => t.Text == "Revenue by month");
        var label = trace.First(t => t.Text == "Jan");
        Assert.True(title.FontSize > label.FontSize);
        Assert.Contains("Bold", title.FontName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Columns_are_filled_with_the_palette_color()
    {
        var (pdf, _) = Render(c => c.Column(new[] { 10, 10 }, v => "x" + v, v => v).Color("#E15759"));
        var page = PdfRasterizer.Render(pdf, 0);
        Assert.True(CountPixels(page, (0xE1, 0x57, 0x59)) > 1000);
    }

    [Fact]
    public void Pie_and_donut_fill_the_circle_and_leave_the_hole()
    {
        static (byte[], RasterPage) Pie(double hole) =>
            RenderPage(Document(c => c.Chart(chart =>
            {
                var series = chart.Pie(new[] { ("A", 1.0) }, x => x.Item1, x => x.Item2);
                if (hole > 0)
                    series.Donut(hole);
                chart.Legend(ChartLegendPosition.None).AspectRatio(1);
            })));

        var (_, pie) = Pie(0);
        var (_, donut) = Pie(0.6);
        // Center of the 360 × 360 chart area at (20 + 180, 20 + 180) pt.
        var (cx, cy) = ((int)(200 * PdfRasterizer.Dpi100), (int)(200 * PdfRasterizer.Dpi100));
        Assert.Equal((0x4E, 0x79, 0xA7), pie.Pixel(cx, cy));
        Assert.Equal((255, 255, 255), donut.Pixel(cx, cy));
        Assert.Equal((0x4E, 0x79, 0xA7), donut.Pixel(cx + (int)(150 * PdfRasterizer.Dpi100), cy));
    }

    [Fact]
    public void Pie_labels_show_shares_with_a_percent_format()
    {
        var (_, trace) = Render(c => c.Pie(new[] { ("A", 3.0), ("B", 1.0) }, x => x.Item1, x => x.Item2).Labels("P0"));
        var texts = trace.Select(t => t.Text).ToList();
        Assert.Contains("75%", texts);
        Assert.Contains("25%", texts);
        Assert.Contains("A", texts); // legend
    }

    [Fact]
    public void Transparent_areas_share_one_graphics_state()
    {
        var (pdf, _) = Render(c =>
        {
            c.Area(Months, m => m.Month, m => m.Revenue);
            c.Area(Months, m => m.Month, m => m.Target);
        });
        var text = AllText(pdf);
        Assert.Contains("/ExtGState<</GS1<</ca 0.4/CA 1>>>>", text);
        Assert.DoesNotContain("/GS2", text);
        Assert.Contains("/GS1 gs", text);
    }

    [Fact]
    public void Stacked_and_percent_charts_scale_the_value_axis()
    {
        var (_, stacked) = Render(c =>
        {
            c.SeriesBy(ChartSeriesType.Column, Sales, s => s.Region, s => s.Month, s => s.Revenue);
            c.Stacked();
        });
        // The January stack is the highest (32.3); South's -2.5 in March goes below zero.
        var ticks = stacked.Select(t => double.TryParse(t.Text, NumberStyles.Float, EnUs, out var v) ? v : double.NaN).Where(v => !double.IsNaN(v)).ToList();
        Assert.InRange(ticks.Max(), 32.3, 50);
        Assert.InRange(ticks.Min(), -10, -2.5);

        var (_, percent) = Render(c =>
        {
            c.SeriesBy(ChartSeriesType.Area, Sales.Where(s => s.Revenue > 0), s => s.Region, s => s.Month, s => s.Revenue);
            c.Stacked100();
        });
        Assert.Contains("100%", percent.Select(t => t.Text));
        Assert.DoesNotContain("120%", percent.Select(t => t.Text));
    }

    [Fact]
    public void Chart_without_height_moves_to_the_next_page_and_with_height_fills_it()
    {
        // 360 pt wide → 216 pt high; only 160 pt are left after the spacer.
        var (pdf, trace) = Render(Document(c => c.Column(column =>
        {
            column.Item().Height(400).Empty();
            column.Item().Chart(chart => chart.Title("Moved").Column(Months, m => m.Month, m => m.Revenue));
        })));
        Assert.Equal(2, PdfRasterizer.PageCount(pdf));
        Assert.Equal(2, trace.Single(t => t.Text == "Moved").Page);

        var (_, fixedHeight) = Render(Document(c => c.Column(column =>
        {
            column.Item().Height(80).Chart(chart => chart.Column(Months, m => m.Month, m => m.Revenue));
            column.Item().Text("After");
        })));
        var after = fixedHeight.Single(t => t.Text == "After");
        Assert.Equal(1, after.Page);
        Assert.InRange(after.Baseline, 100, 125);
        Assert.All(fixedHeight.Where(t => t.Text == "Jan"), t => Assert.True(t.Baseline < 100));
    }

    [Fact]
    public void Aspect_ratio_sets_the_height()
    {
        var (_, trace) = Render(Document(c => c.Column(column =>
        {
            column.Item().Chart(chart => chart.AspectRatio(0.25).Line(Months, m => m.Month, m => m.Revenue));
            column.Item().Text("After");
        })));
        // 360 × 0.25 = 90 pt below the top margin.
        Assert.InRange(trace.Single(t => t.Text == "After").Baseline, 110, 130);
    }

    [Fact]
    public void Crowded_category_labels_are_turned_and_thinned()
    {
        var items = Enumerable.Range(1, 60).Select(i => ($"Category number {i}", (double)i)).ToArray();
        var (pdf, trace) = Render(Document(c => c.Width(200).Chart(chart => chart.Column(items, x => x.Item1, x => x.Item2))));
        var shown = trace.Count(t => t.Text.StartsWith("Category number", StringComparison.Ordinal));
        Assert.InRange(shown, 2, 59);
        Assert.Contains("0.707107 -0.707107 0.707107 0.707107", AllText(pdf)); // labels turned by 45°
    }

    [Fact]
    public void Thousands_of_categories_draw_a_sample_of_labels_sized_for_the_longest()
    {
        // 5,000 short labels and one long label in the middle: the axis must leave room for the long one.
        var items = Enumerable.Range(0, 5_000).Select(i => (Label: i == 2_500 ? "A much longer category label" : i.ToString(EnUs), Value: Math.Sin(i / 300.0))).ToArray();
        var (pdf, trace) = Render(Document(c => c.Height(300).Chart(chart => chart.Line(items, x => x.Label, x => x.Value))));
        var shown = trace.Where(t => t.Text.Length > 0 && char.IsDigit(t.Text[0]) && !t.Text.Contains('.')).Select(t => t.Text).ToList();
        Assert.InRange(shown.Count, 5, 200);
        Assert.Contains("0", shown);

        // The same chart with only the short labels has a plot that reaches lower: less room for the labels.
        var shortItems = items.Select((x, i) => i == 2_500 ? (Label: "2500", x.Value) : x).ToArray();
        var (shortPdf, _) = Render(Document(c => c.Height(300).Chart(chart => chart.Line(shortItems, x => x.Label, x => x.Value))));
        Assert.NotEqual(AllText(pdf), AllText(shortPdf));
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));
    }

    [Fact]
    public void Chart_texts_prepared_ahead_give_the_same_document_every_time()
    {
        void DescribeRevenue(ChartBuilder chart)
        {
            chart.Culture(EnUs);
            chart.Title("Revenue");
            chart.ValueAxis.Title("k$");
            chart.ArgumentAxis.Title("Month");
            chart.Column(new[] { 3, 5, 2 }, v => $"M{v}", v => v).Name("Revenue").Labels();
            chart.Line(new[] { 3, 5, 2 }, v => $"M{v}", v => v + 1).Name("Target");
        }
        var pages = new PdfDocument();
        for (var i = 0; i < 40; i++)
            pages.AddPage(page => page.Content.Height(300).Chart(DescribeRevenue));
        var first = pages.ToArray();
        Assert.Equal(first, pages.ToArray());
        var single = Render(Document(c => c.Height(300).Chart(DescribeRevenue))).Trace.Select(t => t.Text).ToList();
        Assert.Contains("Revenue", single);
        Assert.Contains("k$", single);
        Assert.Contains("Month", single);
        Assert.Contains("M5", single);
        Assert.Contains("Target", single);
    }

    [Fact]
    public void Empty_charts_still_draw()
    {
        var (pdf, _) = Render(Document(c => c.Column(column =>
        {
            column.Item().Chart(_ => { });
            column.Item().Chart(chart => chart.Column(Array.Empty<int>(), v => "", v => v));
            column.Item().Chart(chart => chart.Pie(new[] { 0, 0 }, v => "x", v => v).Labels());
            column.Item().Chart(chart => chart.Scatter(Array.Empty<double>(), v => v, v => v));
            column.Item().Chart(chart => chart.Line(new[] { double.NaN, 1, double.NaN, 2, 3 }, v => "x" + v, v => v).Labels());
        }), height: 2000));
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));
    }

    [Fact]
    public void Scatter_draws_numeric_axes_and_titles()
    {
        var (_, trace) = Render(c =>
        {
            c.Scatter(Months, m => (double)m.Target, m => (double)m.Revenue).Name("Months");
            c.ArgumentAxis.Title("Target").Format("N0");
            c.ValueAxis.Title("Revenue");
        });
        var texts = trace.Select(t => t.Text).ToList();
        Assert.Contains("Target", texts);
        Assert.Contains("Revenue", texts);
        Assert.Contains("50,000", texts);
    }

    [Fact]
    public void Chart_text_uses_the_inherited_style()
    {
        var (_, trace) = Render(Document(c => c.TextStyle(s => s.WithSize(20)).Chart(chart => chart.Title("T").Column(Months, m => m.Month, m => m.Revenue))));
        Assert.Equal(24, trace.Single(t => t.Text == "T").FontSize, 6);
        Assert.Equal(17, trace.First(t => t.Text == "Jan").FontSize, 6);
    }

    [Fact]
    public void Numbers_use_the_chart_culture()
    {
        var (_, trace) = Render(Document(c => c.Chart(chart => chart.Culture(CultureInfo.GetCultureInfo("de-DE"))
            .Column(Months, m => m.Month, m => m.Revenue))));
        Assert.Contains("60.000", trace.Select(t => t.Text));
    }

    [Fact]
    public void Arc_uses_quarter_circle_segments()
    {
        var cs = new ContentStream();
        cs.Arc(0, 0, 10, 10, 0, 2 * Math.PI, move: true);
        var text = Encoding.ASCII.GetString(cs.Bytes);
        Assert.Equal(4, text.Split('\n').Count(l => l.EndsWith(" c", StringComparison.Ordinal)));
        Assert.StartsWith("10 0 m", text);
        // The circle closes on its start point.
        Assert.EndsWith("10 0 c\n", text);
    }

    // ---- Robustness ---------------------------------------------------------------------------------

    [Fact]
    public void Random_charts_render()
    {
        var random = new Random(1234);
        var types = Enum.GetValues<ChartSeriesType>();
        for (var round = 0; round < 120; round++)
        {
            var type = types[random.Next(types.Length)];
            var count = random.Next(0, 40);
            var values = Enumerable.Range(0, count).Select(_ => random.Next(6) switch
            {
                0 => double.NaN,
                1 => -random.NextDouble() * 1e6,
                2 => random.NextDouble() * 1e-6,
                3 => 0,
                _ => random.NextDouble() * Math.Pow(10, random.Next(-3, 9)),
            }).ToArray();
            if (type == ChartSeriesType.Pie)
                values = [.. values.Select(Math.Abs)];
            var width = 40 + random.NextDouble() * 320;
            var labels = random.Next(2) == 0;
            var stacking = (ChartStacking)random.Next(3);
            var legend = (ChartLegendPosition)random.Next(5);
            var seriesCount = type == ChartSeriesType.Pie ? 1 : random.Next(1, 4);
            var fixedHeight = random.Next(3) == 0 ? 1 + random.NextDouble() * 300 : (double?)null;
            var document = Document(c => (fixedHeight is { } h ? c.Width(width).Height(h) : c.Width(width)).Chart(chart =>
            {
                chart.Stacking(stacking).Legend(legend).Title(random.Next(2) == 0 ? null : "A rather long chart title that may wrap");
                for (var s = 0; s < seriesCount; s++)
                {
                    var items = values.Select((v, i) => (Name: new string('x', random.Next(1, 30)) + i, Value: v * (s + 1)));
                    var series = type == ChartSeriesType.Scatter
                        ? chart.Scatter(items, x => x.Value, x => x.Value * 0.5)
                        : type switch
                        {
                            ChartSeriesType.Column => chart.Column(items, x => x.Name, x => x.Value),
                            ChartSeriesType.Bar => chart.Bar(items, x => x.Name, x => x.Value),
                            ChartSeriesType.Line => chart.Line(items, x => x.Name, x => x.Value),
                            ChartSeriesType.Area => chart.Area(items, x => x.Name, x => x.Value),
                            _ => chart.Pie(items, x => x.Name, x => x.Value),
                        };
                    if (labels)
                        series.Labels();
                }
            }), height: 1200);
            var pdf = document.ToArray();
            Assert.True(PdfRasterizer.PageCount(pdf) >= 1, $"round {round}: {type}");
        }
    }

    // ---- Helpers ------------------------------------------------------------------------------------

    /// <summary>Every object of the PDF as text, with streams decompressed.</summary>
    private static string AllText(byte[] pdf)
    {
        var structure = PdfStructure.Parse(pdf);
        var text = new StringBuilder();
        foreach (var n in structure.Objects)
        {
            var dictionary = structure.DictionaryOf(n);
            text.AppendLine(dictionary);
            if (dictionary.Contains("/Length", StringComparison.Ordinal) && !structure.Body(n).Equals(dictionary, StringComparison.Ordinal))
                text.AppendLine(structure.StreamText(n));
        }
        return text.ToString();
    }

    private static (byte[], RasterPage) RenderPage(PdfDocument document)
    {
        var pdf = document.ToArray();
        return (pdf, PdfRasterizer.Render(pdf, 0));
    }

    private static int CountPixels(RasterPage page, (int R, int G, int B) color)
    {
        var count = 0;
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
                if (page.Pixel(x, y) == color)
                    count++;
        return count;
    }
}
