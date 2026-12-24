using System.Globalization;
using BlitzPdf.Charts;

namespace BlitzPdf.Tests.Charts;

public sealed class ChartTemplateTests
{
    private static readonly CultureInfo EnUs = CultureInfo.GetCultureInfo("en-US");

    private static object Data => new
    {
        months = ChartTests.Months,
        sales = ChartTests.Sales,
        costs = new[] { new { Name = "Rent", Amount = 30.0 }, new { Name = "Staff", Amount = 90.0 }, new { Name = "Other", Amount = 10.0 } },
    };

    private static byte[] FromTemplate(string chart) =>
        PdfTemplate.Parse($"""<document culture="en-US"><page size="400 600" margin="20"><content>{chart}</content></page></document>""")
            .CreateDocument(Data).ToArray();

    private static byte[] FromCode(Action<ChartBuilder> describe, Action<Box>? box = null) =>
        new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(400, 600);
            page.Margin = 20;
            box?.Invoke(page.Content);
            page.Content.Chart(chart =>
            {
                chart.Culture(EnUs);
                describe(chart);
            });
        }).ToArray();

    [Fact]
    public void Template_with_series_matches_the_csharp_api_byte_for_byte()
    {
        var template = FromTemplate("""
            <chart title="Revenue" data="{months}" argument="Month" value-format="C0" value-title="USD" legend="top" height="250">
              <series type="column" value="Revenue" name="Revenue {count(months)}" labels="true" />
              <series type="line" value="Target" name="Target" color="#E15759" dash="true" markers="false" line-width="2" />
            </chart>
            """);
        var code = FromCode(chart =>
        {
            chart.Title("Revenue").Legend(ChartLegendPosition.Top);
            chart.ValueAxis.Title("USD").Format("C0");
            chart.Column(ChartTests.Months, m => m.Month, m => m.Revenue).Name("Revenue 6").Labels();
            chart.Line(ChartTests.Months, m => m.Month, m => m.Target).Name("Target").Color("#E15759").Dashed().Markers(false).LineWidth(2);
        }, box => box.Height(250));
        Assert.Equal(code, template);
    }

    [Fact]
    public void Template_shorthand_and_series_by_match_the_csharp_api()
    {
        Assert.Equal(
            FromCode(chart =>
            {
                chart.SeriesBy(ChartSeriesType.Area, ChartTests.Sales, s => s.Region, s => s.Month, s => s.Revenue);
                chart.Stacked().Palette("#1F4E79", "#2E86C1").AspectRatio(0.5);
            }),
            FromTemplate("""<chart type="area" data="{sales}" argument="Month" value="Revenue" series-by="Region" stacking="stacked" palette="#1F4E79, #2E86C1" aspect-ratio="0.5" />"""));

        Assert.Equal(
            FromCode(chart => chart.Pie(new[] { ("Rent", 30.0), ("Staff", 90.0), ("Other", 10.0) }, x => x.Item1, x => x.Item2).Donut(0.6).Labels("P0")),
            FromTemplate("""<chart type="pie" data="{costs}" argument="Name" value="Amount" donut="0.6" label-format="P0" />"""));

        Assert.Equal(
            FromCode(chart =>
            {
                chart.Scatter(ChartTests.Months, m => m.Target, m => m.Revenue);
                chart.ArgumentAxis.Format("N0").Min(35_000).GridLines();
                chart.ValueAxis.GridLines(false);
            }),
            FromTemplate("""<chart type="scatter" data="{months}" argument="Target" value="Revenue" argument-format="N0" argument-min="35000" argument-gridlines="true" value-gridlines="false" />"""));
    }

    [Fact]
    public void Missing_and_text_numbers_are_read()
    {
        var pdf = PdfTemplate.Parse("""<document><page><content><chart type="line" data="{rows}" argument="X" value="Y" /></content></page></document>""")
            .CreateDocument(new { rows = new object[] { new { X = "a", Y = (object?)"1.5" }, new { X = "b", Y = (object?)null }, new { X = "c", Y = (object?)3 } } })
            .ToArray();
        Assert.NotEmpty(pdf);
    }

    private static TemplateException Fails(string chart, object? data = null) =>
        Assert.Throws<TemplateException>(() => PdfTemplate.Parse($"<document><page><content>\n{chart}</content></page></document>", name: "t.blitzpdf.xml")
            .CreateDocument(data ?? Data));

    [Theory]
    [InlineData("""<chart type="donut" data="{months}" argument="Month" value="Revenue" />""", "expected column, bar, line, area, pie or scatter")]
    [InlineData("""<chart data="{months}" argument="Month"><series type="column" /></chart>""", "requires the 'value' attribute")]
    [InlineData("""<chart><series type="column" value="Revenue" /></chart>""", "requires the 'data' attribute")]
    [InlineData("""<chart />""", "<chart> needs a series")]
    [InlineData("""<chart data="{months}" argument="Month"><series type="pie" value="Revenue" /><series type="line" value="Target" /></chart>""", "A pie chart has exactly one series")]
    [InlineData("""<chart data="{months}" argument="Month"><series type="bar" value="Revenue" /><series type="line" value="Target" /></chart>""", "Bar series can only be combined")]
    [InlineData("""<chart data="{months}" argument="Month"><series type="scatter" value="Revenue" /><series type="line" value="Target" /></chart>""", "Scatter series can only be combined")]
    [InlineData("""<chart type="column" data="{months}" argument="Month" value="Revenue" donut="true" />""", "'donut' applies only to pie series")]
    [InlineData("""<chart type="column" data="{months}" argument="Month" value="Revenue" legend="left" />""", "expected auto, top, bottom, right or none")]
    [InlineData("""<chart type="column" data="{months}" argument="Month" value="Revenue" stacking="yes" />""", "expected none, stacked or percent")]
    [InlineData("""<chart type="column" data="{months}" argument="Month" value="Revenue" value-min="10" value-max="5" />""", "'value-min' must be less than 'value-max'")]
    [InlineData("""<chart type="column" data="{months}" argument="Month" value="Revenue" aspect-ratio="0" />""", "aspect-ratio")]
    [InlineData("""<chart type="column" data="{months}" argument="Month" value="Revenue {x}" />""", "expected a field name")]
    [InlineData("""<chart type="column" data="{months}" argument="Month" value="Revenue" serie-by="Month" />""", "Unknown attribute 'serie-by'")]
    [InlineData("""<chart data="{months}" argument="Month" labels="true"><series type="column" value="Revenue" /></chart>""", "needs 'type'")]
    [InlineData("""<chart data="{months}" argument="Month"><text>x</text></chart>""", "<chart> contains only <series> elements")]
    [InlineData("""<chart data="{months}" argument="Month"><series type="line" value="Target" bogus="1" /></chart>""", "Unknown attribute 'bogus' on <series>")]
    [InlineData("""<chart type="column" data="{months}" argument="Month" value="Revenue" series-by="Month" name="x" />""", "'name' cannot be combined with 'series-by'")]
    public void Errors_are_reported_when_loading(string chart, string message)
    {
        var e = Fails(chart);
        Assert.Equal(2, e.Line);
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Errors_in_data_are_reported_with_the_location()
    {
        var notNumber = Fails("""<chart type="column" data="{rows}" argument="X" value="Y" />""", new { rows = new[] { new { X = "a", Y = "lots" } } });
        Assert.Equal(2, notNumber.Line);
        Assert.Contains("'Y' = 'lots' is not a number", notNumber.Message);

        var notList = Fails("""<chart type="column" data="{value}" argument="X" value="Y" />""", new { value = 5 });
        Assert.Contains("not a list", notList.Message);

        var negativePie = Fails("""<chart type="pie" data="{rows}" argument="X" value="Y" />""", new { rows = new[] { new { X = "a", Y = -1 } } });
        Assert.Contains("negative", negativePie.Message);
        Assert.Equal(2, negativePie.Line);
    }
}
