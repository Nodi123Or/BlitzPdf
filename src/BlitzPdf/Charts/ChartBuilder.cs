using System.Globalization;
using System.Numerics;

namespace BlitzPdf.Charts;

/// <summary>Kind of a chart series.</summary>
public enum ChartSeriesType
{
    /// <summary>Vertical bars, one per category.</summary>
    Column,

    /// <summary>Horizontal bars, one per category (categories run top to bottom).</summary>
    Bar,

    /// <summary>Points joined by straight lines.</summary>
    Line,

    /// <summary>A line with the space below it filled.</summary>
    Area,

    /// <summary>Slices of a circle (or a ring, see <see cref="ChartSeries.Donut"/>).</summary>
    Pie,

    /// <summary>Points at numeric (x, y) positions.</summary>
    Scatter,
}

/// <summary>Where the legend is drawn.</summary>
public enum ChartLegendPosition
{
    /// <summary>At the bottom when the chart has several series or is a pie; otherwise no legend.</summary>
    Auto,

    /// <summary>Above the plot.</summary>
    Top,
    /// <summary>Below the plot.</summary>
    Bottom,
    /// <summary>To the right of the plot.</summary>
    Right,
    /// <summary>No legend.</summary>
    None,
}

/// <summary>How column, bar and area series share a category.</summary>
public enum ChartStacking
{
    /// <summary>Side by side (columns, bars) or overlapping (areas).</summary>
    None,

    /// <summary>On top of each other: the total is the sum of the values.</summary>
    Stacked,

    /// <summary>On top of each other, scaled so every category adds up to 100 %.</summary>
    Percent,
}

/// <summary>
/// Describes a chart: its series and options. Used by <see cref="Box.Chart"/>:
/// <code>
/// box.Chart(chart =>
/// {
///     chart.Title("Revenue by month");
///     chart.Column(sales, s => s.Month, s => s.Revenue).Name("Revenue");
///     chart.Line(sales, s => s.Month, s => s.Target).Name("Target").Dashed();
/// });
/// </code>
/// The data is read when <see cref="Box.Chart"/> runs; later changes to the source collections have no effect.
/// </summary>
public sealed class ChartBuilder
{
    /// <summary>Default series colors, used in order.</summary>
    public static IReadOnlyList<Color> DefaultPalette { get; } =
    [
        Color.FromHex("#4E79A7"), Color.FromHex("#F28E2B"), Color.FromHex("#E15759"), Color.FromHex("#76B7B2"),
        Color.FromHex("#59A14F"), Color.FromHex("#EDC948"), Color.FromHex("#B07AA1"), Color.FromHex("#FF9DA7"),
    ];

    internal ChartBuilder()
    {
    }

    internal List<ChartSeries> Series { get; } = [];
    internal string? TitleText { get; private set; }
    internal ChartLegendPosition LegendPosition { get; private set; }
    internal ChartStacking StackingMode { get; private set; }
    internal Color[] Colors { get; private set; } = [.. DefaultPalette];
    internal double? Aspect { get; private set; }
    internal CultureInfo FormatCulture { get; private set; } = CultureInfo.CurrentCulture;

    /// <summary>The value axis (vertical; horizontal for bar charts; the y axis of a scatter chart).</summary>
    public ChartAxis ValueAxis { get; } = new();

    /// <summary>The category axis (horizontal; vertical for bar charts; the x axis of a scatter chart).</summary>
    public ChartAxis ArgumentAxis { get; } = new() { ShowGridLines = false };

    /// <summary>Title above the chart (bold, 1.2 × the inherited font size).</summary>
    public ChartBuilder Title(string? title)
    {
        TitleText = string.IsNullOrWhiteSpace(title) ? null : title;
        return this;
    }

    /// <summary>Where the legend is drawn (default <see cref="ChartLegendPosition.Auto"/>).</summary>
    public ChartBuilder Legend(ChartLegendPosition position)
    {
        LegendPosition = Enum.IsDefined(position) ? position : throw new ArgumentOutOfRangeException(nameof(position));
        return this;
    }

    /// <summary>How column, bar and area series share a category (default <see cref="ChartStacking.None"/>).</summary>
    public ChartBuilder Stacking(ChartStacking stacking)
    {
        StackingMode = Enum.IsDefined(stacking) ? stacking : throw new ArgumentOutOfRangeException(nameof(stacking));
        return this;
    }

    /// <summary>Stacks column, bar and area series on top of each other.</summary>
    public ChartBuilder Stacked() => Stacking(ChartStacking.Stacked);

    /// <summary>Stacks column, bar and area series so that every category adds up to 100 %.</summary>
    public ChartBuilder Stacked100() => Stacking(ChartStacking.Percent);

    /// <summary>Series colors (and pie slice colors), used in order and repeated: the n-th series gets the n-th color unless it has its own.</summary>
    public ChartBuilder Palette(params Color[] colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Length == 0)
            throw new ArgumentException("The palette needs at least one color.", nameof(colors));
        Colors = [.. colors];
        return this;
    }

    /// <summary>Palette from hex colors (<c>#RRGGBB</c>).</summary>
    public ChartBuilder Palette(params string[] colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        return Palette([.. colors.Select(Color.FromHex)]);
    }

    /// <summary>
    /// Height as a fraction of the width (default 0.6; 0.75 for pies) when the box has no height of its own.
    /// With <see cref="Box.Height"/> the chart fills that height instead.
    /// </summary>
    public ChartBuilder AspectRatio(double heightToWidth)
    {
        Aspect = heightToWidth is > 0 and <= 10 && double.IsFinite(heightToWidth)
            ? heightToWidth
            : throw new ArgumentOutOfRangeException(nameof(heightToWidth), heightToWidth, "Expected a ratio greater than 0 and at most 10.");
        return this;
    }

    /// <summary>Culture for numbers on the axes and in labels (default: the current culture when the chart is described).</summary>
    public ChartBuilder Culture(CultureInfo culture)
    {
        FormatCulture = culture ?? throw new ArgumentNullException(nameof(culture));
        return this;
    }

    // ---- Series --------------------------------------------------------------------------------------

    /// <summary>Adds a series of vertical columns: one per item, <paramref name="argument"/> gives its category and <paramref name="value"/> its height.</summary>
    public ChartSeries Column<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value)
        where TValue : INumberBase<TValue> => Add(ChartSeriesType.Column, items, argument, value);

    /// <summary>Adds a series of horizontal bars: one per item, <paramref name="argument"/> gives its category and <paramref name="value"/> its length.</summary>
    public ChartSeries Bar<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value)
        where TValue : INumberBase<TValue> => Add(ChartSeriesType.Bar, items, argument, value);

    /// <summary>Adds a line series: one point per item, <paramref name="argument"/> gives its category and <paramref name="value"/> its height.</summary>
    public ChartSeries Line<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value)
        where TValue : INumberBase<TValue> => Add(ChartSeriesType.Line, items, argument, value);

    /// <summary>Adds an area series (a line with the area below it filled): one point per item, <paramref name="argument"/> gives its category and <paramref name="value"/> its height.</summary>
    public ChartSeries Area<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value)
        where TValue : INumberBase<TValue> => Add(ChartSeriesType.Area, items, argument, value);

    /// <summary>Pie (or donut) chart: one slice per category. A pie is the only series of its chart.</summary>
    public ChartSeries Pie<T, TValue>(IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value)
        where TValue : INumberBase<TValue> => Add(ChartSeriesType.Pie, items, argument, value);

    /// <summary>Points at numeric positions. Scatter series can only be combined with other scatter series.</summary>
    public ChartSeries Scatter<T, TX, TY>(IEnumerable<T> items, Func<T, TX> x, Func<T, TY> y)
        where TX : INumberBase<TX> where TY : INumberBase<TY>
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        var series = new ChartSeries(ChartSeriesType.Scatter);
        foreach (var item in items)
        {
            var px = ToDouble(x(item), "x");
            var py = ToDouble(y(item), "y");
            if (double.IsNaN(px) || double.IsNaN(py))
                continue;
            series.Xs.Add(px);
            series.Values.Add(py);
        }
        Series.Add(series);
        return series;
    }

    /// <summary>
    /// One series per distinct <paramref name="seriesName"/> (in order of first appearance), each named after it:
    /// e.g. revenue per region with one column per region in every month.
    /// </summary>
    public IReadOnlyList<ChartSeries> SeriesBy<T, TValue>(ChartSeriesType type, IEnumerable<T> items, Func<T, string> seriesName,
        Func<T, string> argument, Func<T, TValue> value) where TValue : INumberBase<TValue>
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(seriesName);
        if (type is ChartSeriesType.Pie or ChartSeriesType.Scatter)
            throw new ArgumentException("SeriesBy supports column, bar, line and area series.", nameof(type));
        var groups = new List<(string Name, List<T> Items)>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var name = seriesName(item) ?? "";
            if (!index.TryGetValue(name, out var i))
            {
                index[name] = i = groups.Count;
                groups.Add((name, []));
            }
            groups[i].Items.Add(item);
        }
        return [.. groups.Select(g => Add(type, g.Items, argument, value).Name(g.Name))];
    }

    private ChartSeries Add<T, TValue>(ChartSeriesType type, IEnumerable<T> items, Func<T, string> argument, Func<T, TValue> value)
        where TValue : INumberBase<TValue>
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(argument);
        ArgumentNullException.ThrowIfNull(value);
        var series = new ChartSeries(type);
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var name = argument(item) ?? "";
            var v = ToDouble(value(item), "value");
            if (type == ChartSeriesType.Pie && v < 0)
                throw new ArgumentException($"A pie cannot show negative values ('{name}' = {v.ToString(CultureInfo.InvariantCulture)}).", nameof(value));
            if (positions.TryGetValue(name, out var at))
            {
                // A repeated category adds up (a gap counts as nothing).
                var old = series.Values[at];
                series.Values[at] = double.IsNaN(old) ? v : double.IsNaN(v) ? old : old + v;
                continue;
            }
            positions[name] = series.Arguments.Count;
            series.Arguments.Add(name);
            series.Values.Add(v);
        }
        Series.Add(series);
        return series;
    }

    private static double ToDouble<TValue>(TValue value, string what) where TValue : INumberBase<TValue>
    {
        if (value is null)
            return double.NaN;
        var v = double.CreateSaturating(value);
        if (double.IsInfinity(v))
            throw new ArgumentException($"Chart {what}s must be finite (got {v.ToString(CultureInfo.InvariantCulture)}).");
        return v;
    }

    /// <summary>Checks that the series can be drawn together.</summary>
    internal void Validate()
    {
        var kinds = Series.Select(s => s.Type).Distinct().ToList();
        if (kinds.Contains(ChartSeriesType.Pie) && Series.Count > 1)
            throw new InvalidOperationException("A pie chart has exactly one series; it cannot be combined with other series.");
        if (kinds.Contains(ChartSeriesType.Scatter) && kinds.Count > 1)
            throw new InvalidOperationException("Scatter series can only be combined with other scatter series.");
        if (kinds.Contains(ChartSeriesType.Bar) && kinds.Count > 1)
            throw new InvalidOperationException("Bar series can only be combined with other bar series (use column series to combine with lines and areas).");
        if (ValueAxis.MinValue >= ValueAxis.MaxValue)
            throw new InvalidOperationException("The value axis minimum must be less than its maximum.");
        if (ArgumentAxis.MinValue >= ArgumentAxis.MaxValue)
            throw new InvalidOperationException("The argument axis minimum must be less than its maximum.");
    }
}

/// <summary>One series of a chart; the methods return the series, so they can be chained.</summary>
public sealed class ChartSeries
{
    internal ChartSeries(ChartSeriesType type) => Type = type;

    /// <summary>Kind of the series; set by the <see cref="ChartBuilder"/> method that created it.</summary>
    public ChartSeriesType Type { get; }

    internal List<string> Arguments { get; } = [];
    internal List<double> Values { get; } = [];
    internal List<double> Xs { get; } = [];

    internal string? SeriesName { get; private set; }
    internal Color? SeriesColor { get; private set; }
    internal bool IsDashed { get; private set; }
    internal bool? ShowMarkers { get; private set; }
    internal double Thickness { get; private set; } = 1.5;
    internal bool ShowLabels { get; private set; }
    internal string? LabelFormat { get; private set; }
    internal double Hole { get; private set; }

    /// <summary>Name in the legend.</summary>
    public ChartSeries Name(string? name)
    {
        SeriesName = name;
        return this;
    }

    /// <summary>Series color (default: the palette color at the series' position). Pie slices always use the chart palette.</summary>
    public ChartSeries Color(Color color)
    {
        SeriesColor = color;
        return this;
    }

    /// <summary>Series color from hex notation (see <see cref="BlitzPdf.Color.FromHex"/>).</summary>
    public ChartSeries Color(string hex) => Color(BlitzPdf.Color.FromHex(hex));

    /// <summary>Dashed line (line and area series).</summary>
    public ChartSeries Dashed(bool dashed = true)
    {
        IsDashed = dashed;
        return this;
    }

    /// <summary>Dots at the data points (line, area). By default, lines with at most 20 points have them.</summary>
    public ChartSeries Markers(bool show = true)
    {
        ShowMarkers = show;
        return this;
    }

    /// <summary>Line thickness in points (line, area, scatter outline; default 1.5).</summary>
    public ChartSeries LineWidth(double width)
    {
        Thickness = width is >= 0 and <= 50 && double.IsFinite(width)
            ? width
            : throw new ArgumentOutOfRangeException(nameof(width), width, "Expected a width from 0 to 50.");
        return this;
    }

    /// <summary>
    /// Shows the values next to the points, bars or slices, formatted with <paramref name="format"/>
    /// (a .NET numeric format such as <c>N0</c> or <c>C</c>). For a pie, a percent format (<c>P0</c>, <c>P1</c>)
    /// shows each slice's share of the total.
    /// </summary>
    public ChartSeries Labels(string? format = null)
    {
        ShowLabels = true;
        LabelFormat = string.IsNullOrWhiteSpace(format) ? null : format;
        return this;
    }

    /// <summary>Turns a pie into a ring; <paramref name="hole"/> is the inner radius as a fraction of the outer one.</summary>
    public ChartSeries Donut(double hole = 0.55)
    {
        if (Type != ChartSeriesType.Pie)
            throw new InvalidOperationException("Donut applies only to pie series.");
        Hole = hole is >= 0 and < 1 ? hole : throw new ArgumentOutOfRangeException(nameof(hole), hole, "Expected a fraction from 0 to below 1.");
        return this;
    }
}

/// <summary>Options of one chart axis; the methods return the axis, so they can be chained.</summary>
public sealed class ChartAxis
{
    internal ChartAxis()
    {
    }

    internal string? TitleText { get; private set; }
    internal string? NumberFormat { get; private set; }
    internal double? MinValue { get; private set; }
    internal double? MaxValue { get; private set; }
    internal bool ShowGridLines { get; set; } = true;

    /// <summary>Axis title (drawn rotated next to a vertical axis).</summary>
    public ChartAxis Title(string? title)
    {
        TitleText = string.IsNullOrWhiteSpace(title) ? null : title;
        return this;
    }

    /// <summary>.NET numeric format of the axis labels (e.g. <c>N0</c>, <c>C0</c>, <c>0.0</c>); also the default for data labels.</summary>
    public ChartAxis Format(string? format)
    {
        NumberFormat = string.IsNullOrWhiteSpace(format) ? null : format;
        return this;
    }

    /// <summary>Fixed lower end (numeric axes). By default it comes from the data (column, bar and area charts include 0).</summary>
    public ChartAxis Min(double value)
    {
        MinValue = double.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
        return this;
    }

    /// <summary>Fixed upper end (numeric axes).</summary>
    public ChartAxis Max(double value)
    {
        MaxValue = double.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
        return this;
    }

    /// <summary>Light lines across the plot at the axis ticks (on by default for the value axis).</summary>
    public ChartAxis GridLines(bool show = true)
    {
        ShowGridLines = show;
        return this;
    }
}
