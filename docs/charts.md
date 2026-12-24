# Charts

Charts are drawn as vector graphics in the text style of the surrounding document. A series takes a list of items and
two functions: one for the category (the *argument*) and one for the number (the *value*).

- [Columns and lines](#columns-and-lines)
- [One series per group](#one-series-per-group)
- [Bars](#bars)
- [Areas](#areas)
- [Pies and donuts](#pies-and-donuts)
- [Scatter charts](#scatter-charts)
- [Size](#size)
- [Axes, legend and colors](#axes-legend-and-colors)
- [Rules for the data](#rules-for-the-data)
- [Sparklines](#sparklines)

## Columns and lines

<!-- snippet kind=fragment image=chart-combined.png width=460 -->
```csharp
var months = new[]
{
    (Name: "Jan", Revenue: 42_300, Target: 40_000), (Name: "Feb", Revenue: 39_800, Target: 41_000),
    (Name: "Mar", Revenue: 47_500, Target: 43_000), (Name: "Apr", Revenue: 51_200, Target: 45_000),
};

container.Chart(chart =>
{
    chart.Title("Revenue against target");
    chart.Column(months, m => m.Name, m => m.Revenue).Name("Revenue");
    chart.Line(months, m => m.Name, m => m.Target).Name("Target").Color("#E15759").Dashed();
    chart.ValueAxis.Format("N0");
});
```

![Columns with a dashed line](images/chart-combined.png)

Several column series stand side by side. Column, line and area series can share a chart. The value can be any number
type.

## One series per group

`SeriesBy` splits one list into series:

<!-- snippet kind=fragment image=chart-stacked.png width=460 -->
```csharp
var sales = new[]
{
    (Month: "Jan", Region: "North", Amount: 18.2), (Month: "Jan", Region: "South", Amount: 14.1),
    (Month: "Feb", Region: "North", Amount: 16.9), (Month: "Feb", Region: "South", Amount: 13.5),
    (Month: "Mar", Region: "North", Amount: 20.3), (Month: "Mar", Region: "South", Amount: 15.8),
};

container.Chart(chart =>
{
    chart.SeriesBy(ChartSeriesType.Column, sales, s => s.Region, s => s.Month, s => s.Amount);
    chart.Stacked();
});
```

![Stacked columns](images/chart-stacked.png)

`Stacked()` puts the series on top of each other, and `Stacked100()` shows their shares.

## Bars

Horizontal bars suit long names:

<!-- snippet kind=fragment image=chart-bars.png width=460 -->
```csharp
var costs = new[] { ("Salaries", 118_400), ("Rent", 36_000), ("Marketing", 24_900), ("Software", 15_300) };

container.Chart(chart =>
{
    chart.Bar(costs, c => c.Item1, c => c.Item2).Labels("N0");
    chart.ValueAxis.Format("N0").GridLines(false);
});
```

![Bars with values](images/chart-bars.png)

`Labels(format)` writes the value next to each bar, column or point. Bars can be combined only with other bars.

## Areas

<!-- snippet kind=fragment image=chart-areas.png width=460 -->
```csharp
var visits = Enumerable.Range(1, 12).Select(week => (Week: $"W{week}", Count: 400 + 25 * week + 90 * Math.Sin(week))).ToArray();

container.Height(150).Chart(chart => chart.Area(visits, v => v.Week, v => v.Count));
```

![An area chart](images/chart-areas.png)

## Pies and donuts

<!-- snippet kind=fragment image=chart-pies.png width=460 -->
```csharp
var shares = new[] { ("Web", 62), ("Store", 27), ("Phone", 11) };

container.Row(row =>
{
    row.Spacing = 20;
    row.Relative().Chart(chart => chart.Pie(shares, s => s.Item1, s => s.Item2).Labels("P0"));
    row.Relative().Chart(chart => chart.Pie(shares, s => s.Item1, s => s.Item2).Donut().Labels("P0"));
});
```

![A pie and a donut](images/chart-pies.png)

A percent format (`P0`, `P1`) shows the share of a slice, any other format its value. A pie is the only series of its
chart and has no negative values.

## Scatter charts

<!-- snippet kind=fragment image=chart-scatter.png width=460 -->
```csharp
var random = new Random(7);
var trips = Enumerable.Range(0, 40).Select(_ => 2 + random.NextDouble() * 38)
    .Select(km => (Km: km, Minutes: 12 + km * 1.8 + random.NextDouble() * 15)).ToArray();

container.Chart(chart =>
{
    chart.Scatter(trips, t => t.Km, t => t.Minutes);
    chart.ArgumentAxis.Title("Distance (km)").GridLines();
    chart.ValueAxis.Title("Time (min)");
});
```

![Points on two numeric axes](images/chart-scatter.png)

## Size

A chart takes the full width of its box, and 60 % of the width as its height (75 % for a pie). `AspectRatio(0.3)`
changes the proportion, and `Height(150)` on the box sets the height directly. A chart is never split over two pages.

## Axes, legend and colors

| | |
|---|---|
| `ValueAxis`, `ArgumentAxis` | `Title(text)`, `Format("N0")`, `Min(value)`, `Max(value)`, `GridLines(show)` |
| `Legend(position)` | `Auto`, `Top`, `Bottom`, `Right`, `None`. `Auto` shows it for several series and for pies. |
| `Palette("#1F4E79", "#2E86C1")` | Colors of the series, or of the slices of a pie, in order. |
| `Culture(culture)` | Formats the numbers. The default is the current culture. |
| Series | `Name`, `Color`, `Labels`, `LineWidth`, `Dashed`, `Markers`, `Donut` |

Columns, bars and areas always include zero. Lines do not have to. To change the font, size or color of all text in a
chart, set the text style of its box: `box.TextStyle(s => s.WithSize(8)).Chart(...)`.

## Rules for the data

- `double.NaN` is a gap. For nullable values write `x => x.Amount ?? double.NaN`.
- A category that appears twice in a series is added up.
- Categories appear in the order of the data. Sort the list first if needed.
- The data is read when `Chart` runs.

## Sparklines

A sparkline is a chart as small as a word, for a table cell:

<!-- snippet kind=fragment image=sparklines.png width=420 -->
```csharp
var products = new[]
{
    (Name: "Office chair", Weeks: new[] { 31, 34, 29, 36, 38, 35, 41, 44 }),
    (Name: "Standing desk", Weeks: new[] { 22, 21, 25, 24, 20, 19, 23, 18 }),
};

container.Table(table =>
{
    table.Columns("*", "110", "110");
    foreach (var product in products)
    {
        table.Cell().Padding(4).Text(product.Name);
        table.Cell().Padding(4).Sparkline(product.Weeks, s => s.Highlight(SparklinePoints.High | SparklinePoints.Last));
        table.Cell().Padding(4).Sparkline(product.Weeks, s => s.Column().Range(0, 50));
    }
});
```

![Sparklines in a table](images/sparklines.png)

It is one line of text high unless the box has a `Height`. There are four kinds (`Line`, `Area`, `Column`, `WinLoss`).
`Range(min, max)` gives several sparklines the same scale, and `ReferenceLine(value)` marks a target.
