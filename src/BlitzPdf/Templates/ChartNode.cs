using System.Globalization;
using BlitzPdf.Charts;
using BlitzPdf.Data;

namespace BlitzPdf.Templates;

/// <summary>A &lt;series&gt; of a &lt;chart&gt; (or the chart's own single-series attributes).</summary>
internal sealed class ChartSeriesSpec
{
    public required SourceLocation Location { get; init; }
    public required ChartSeriesType Type { get; init; }
    public required Expr Data { get; init; }
    public required string[] Argument { get; init; }
    public required string[] Value { get; init; }
    public string[]? SeriesBy { get; init; }
    public string? ArgumentFormat { get; init; }
    public Interpolation? Name { get; init; }
    public Color? Color { get; init; }
    public bool Dashed { get; init; }
    public bool? Markers { get; init; }
    public double? LineWidth { get; init; }
    public bool Labels { get; init; }
    public string? LabelFormat { get; init; }
    public double Donut { get; init; }
}

/// <summary>Chart-wide options of a &lt;chart&gt;.</summary>
internal sealed class ChartSpec
{
    public Interpolation? Title { get; init; }
    public ChartLegendPosition Legend { get; init; }
    public ChartStacking Stacking { get; init; }
    public double? AspectRatio { get; init; }
    public Color[]? Palette { get; init; }
    public AxisSpec ValueAxis { get; init; } = new();
    public AxisSpec ArgumentAxis { get; init; } = new();
}

internal sealed class AxisSpec
{
    public Interpolation? Title { get; init; }
    public string? Format { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public bool? GridLines { get; init; }

    public void ApplyTo(ChartAxis axis, Scope? scope, RenderContext ctx)
    {
        if (Title is not null)
            axis.Title(Title.Evaluate(scope, ctx));
        if (Format is not null)
            axis.Format(Format);
        if (Min is { } min)
            axis.Min(min);
        if (Max is { } max)
            axis.Max(max);
        if (GridLines is { } grid)
            axis.GridLines(grid);
    }
}

/// <summary>&lt;chart&gt;: describes the chart through the public <see cref="Box.Chart"/> API.</summary>
internal sealed class ChartNode(SourceLocation location, PatchProgram patch, ChartSpec spec, ChartSeriesSpec[] series) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx)
    {
        // Data first, so errors point at the series that caused them.
        var data = series.Select(s => (Spec: s, Items: Items(s, scope, ctx))).ToList();
        try
        {
            box.Chart(chart =>
            {
                chart.Culture(ctx.Culture);
                if (spec.Title is not null)
                    chart.Title(spec.Title.Evaluate(scope, ctx));
                chart.Legend(spec.Legend);
                chart.Stacking(spec.Stacking);
                if (spec.AspectRatio is { } aspect)
                    chart.AspectRatio(aspect);
                if (spec.Palette is { } palette)
                    chart.Palette(palette);
                spec.ValueAxis.ApplyTo(chart.ValueAxis, scope, ctx);
                spec.ArgumentAxis.ApplyTo(chart.ArgumentAxis, scope, ctx);
                foreach (var (s, items) in data)
                    AddSeries(chart, s, items, scope, ctx);
            });
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            throw new TemplateException($"<chart>: {e.Message}", Location, e);
        }
    }

    private static List<DataItem> Items(ChartSeriesSpec s, Scope? scope, RenderContext ctx)
    {
        var list = s.Data.Eval(scope, ctx);
        if (list.Kind != DataKind.List)
            throw new TemplateException(list.IsNull
                ? "The chart data is empty (null); expected a list."
                : "The chart data is not a list.", s.Location);
        return [.. list.Items];
    }

    private static void AddSeries(ChartBuilder chart, ChartSeriesSpec s, List<DataItem> items, Scope? scope, RenderContext ctx)
    {
        if (s.SeriesBy is { } by)
        {
            var groups = new List<(string Name, List<DataItem> Items)>();
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                var name = Values.ToText(Field(item, by), null, ctx.Culture);
                if (!index.TryGetValue(name, out var i))
                {
                    index[name] = i = groups.Count;
                    groups.Add((name, []));
                }
                groups[i].Items.Add(item);
            }
            foreach (var (name, group) in groups)
                Configure(Add(chart, s, group, ctx), s, scope, ctx).Name(name);
            return;
        }
        var series = Configure(Add(chart, s, items, ctx), s, scope, ctx);
        if (s.Name is not null)
            series.Name(s.Name.Evaluate(scope, ctx));
    }

    private static ChartSeries Add(ChartBuilder chart, ChartSeriesSpec s, List<DataItem> items, RenderContext ctx)
    {
        if (s.Type == ChartSeriesType.Scatter)
        {
            // For scatter series the arguments are numbers: their format is the x axis format.
            if (s.ArgumentFormat is not null)
                chart.ArgumentAxis.Format(s.ArgumentFormat);
            return chart.Scatter(items, i => Number(i, s.Argument, s), i => Number(i, s.Value, s));
        }
        Func<DataItem, string> argument = i => Values.ToText(Field(i, s.Argument), s.ArgumentFormat, ctx.Culture);
        Func<DataItem, double> value = i => Number(i, s.Value, s);
        return s.Type switch
        {
            ChartSeriesType.Column => chart.Column(items, argument, value),
            ChartSeriesType.Bar => chart.Bar(items, argument, value),
            ChartSeriesType.Line => chart.Line(items, argument, value),
            ChartSeriesType.Area => chart.Area(items, argument, value),
            _ => chart.Pie(items, argument, value),
        };
    }

    private static ChartSeries Configure(ChartSeries series, ChartSeriesSpec s, Scope? scope, RenderContext ctx)
    {
        if (s.Color is { } color)
            series.Color(color);
        if (s.Dashed)
            series.Dashed();
        if (s.Markers is { } markers)
            series.Markers(markers);
        if (s.LineWidth is { } width)
            series.LineWidth(width);
        if (s.Labels)
            series.Labels(s.LabelFormat);
        if (s.Donut > 0)
            series.Donut(s.Donut);
        return series;
    }

    internal static DataItem Field(DataItem item, string[] path)
    {
        foreach (var name in path)
            item = item[name];
        return item;
    }

    private static double Number(DataItem item, string[] path, ChartSeriesSpec s) =>
        ToNumber(Field(item, path), string.Join('.', path), "<chart>", s.Location);

    /// <summary>A data value as a number: empty = NaN (a gap), numbers and invariant numeric text convert.</summary>
    internal static double ToNumber(DataItem value, string name, string element, SourceLocation location)
    {
        var scalar = value.Scalar;
        if (value.IsNull || scalar is null || scalar is string { Length: 0 })
            return double.NaN;
        if (Values.TryNumber(scalar, out var number))
            return number.Double;
        if (scalar is string text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        throw new TemplateException($"{element}: '{name}' = '{Values.ToText(value, null, CultureInfo.InvariantCulture)}' is not a number.", location);
    }
}

/// <summary>Options of a &lt;sparkline&gt;.</summary>
internal sealed class SparklineSpec
{
    public required Interpolation Values { get; init; }
    public string[]? Value { get; init; }
    public SparklineType Type { get; init; }
    public Color? Color { get; init; }
    public Color? NegativeColor { get; init; }
    public SparklinePoints Highlight { get; init; }
    public Color? HighlightColor { get; init; }
    public double? LineWidth { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Reference { get; init; }
}

/// <summary>&lt;sparkline&gt;: describes the sparkline through the public <see cref="Box.Sparkline{TValue}"/> API.</summary>
internal sealed class SparklineNode(SourceLocation location, PatchProgram patch, SparklineSpec spec) : BoxNode(location, patch)
{
    protected override void Fill(Box box, Scope? scope, RenderContext ctx)
    {
        var values = ReadValues(spec.Values.EvaluateItem(scope, ctx));
        try
        {
            box.Sparkline(values, s =>
            {
                s.Type(spec.Type);
                if (spec.Color is { } color)
                    s.Color(color);
                if (spec.NegativeColor is { } negative)
                    s.NegativeColor(negative);
                if (spec.Highlight != SparklinePoints.None)
                    s.Highlight(spec.Highlight, spec.HighlightColor);
                if (spec.LineWidth is { } width)
                    s.LineWidth(width);
                if (spec.Min is not null || spec.Max is not null)
                    s.Range(spec.Min, spec.Max);
                if (spec.Reference is { } reference)
                    s.ReferenceLine(reference);
            });
        }
        catch (ArgumentException e)
        {
            throw new TemplateException($"<sparkline>: {e.Message}", Location, e);
        }
    }

    /// <summary>A list (of numbers, or of items with the 'value' field) or a text with comma-separated numbers.</summary>
    private List<double> ReadValues(DataItem item)
    {
        if (item.Kind == DataKind.List)
        {
            var list = new List<double>();
            foreach (var element in item.Items)
                list.Add(ChartNode.ToNumber(spec.Value is { } path ? ChartNode.Field(element, path) : element,
                    spec.Value is { } p ? string.Join('.', p) : "value", "<sparkline>", Location));
            return list;
        }
        if (item.IsNull)
            return [];
        if (spec.Value is not null)
            throw new TemplateException("<sparkline values> is not a list (required with 'value').", Location);
        var text = Values.ToText(item, null, CultureInfo.InvariantCulture);
        return [.. text.Split(',', StringSplitOptions.TrimEntries).Where(t => t.Length > 0).Select(t =>
            t is "NaN" or "-" ? double.NaN
            : double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v
            : throw new TemplateException($"<sparkline values>: '{t}' is not a number.", Location))];
    }
}
