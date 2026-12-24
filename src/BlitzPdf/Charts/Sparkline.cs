using System.Globalization;
using System.Numerics;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;

namespace BlitzPdf.Charts;

/// <summary>How a sparkline draws its values.</summary>
public enum SparklineType
{
    /// <summary>A line through the values (default).</summary>
    Line,

    /// <summary>A line with the area below it filled.</summary>
    Area,

    /// <summary>One column per value, up from zero (down for negative values); zero draws nothing.</summary>
    Column,

    /// <summary>Equal bars up for positive values and down for negative ones; zero draws nothing.</summary>
    WinLoss,
}

/// <summary>Points of a sparkline that are marked (line, area) or colored (column, win/loss).</summary>
[Flags]
public enum SparklinePoints
{
    /// <summary>No points are marked (default).</summary>
    None = 0,

    /// <summary>The highest value.</summary>
    High = 1,

    /// <summary>The lowest value.</summary>
    Low = 2,

    /// <summary>The first value.</summary>
    First = 4,

    /// <summary>The last value.</summary>
    Last = 8,

    /// <summary>Values below zero.</summary>
    Negative = 16,

    /// <summary>Every value: a marker on every point of a line or area (columns and win/loss bars ignore it).</summary>
    All = 32,
}

/// <summary>
/// A word-sized chart without axes, for table cells and running text (<see cref="Box.Sparkline{TValue}"/>):
/// <code>
/// cell.Sparkline(shop.MonthlySales, s => s.Column().Highlight(SparklinePoints.High | SparklinePoints.Low));
/// </code>
/// The values are read when <see cref="Box.Sparkline{TValue}"/> runs. <see cref="double.NaN"/> leaves a gap.
/// </summary>
public sealed class SparklineBuilder
{
    /// <summary>Default color of the line, area or columns.</summary>
    public static Color DefaultColor { get; } = BlitzPdf.Color.FromHex("#4E79A7");

    /// <summary>Default color of negative columns and win/loss bars.</summary>
    public static Color DefaultNegativeColor { get; } = BlitzPdf.Color.FromHex("#E15759");

    /// <summary>Default color of highlighted points.</summary>
    public static Color DefaultHighlightColor { get; } = BlitzPdf.Color.FromHex("#F28E2B");

    internal SparklineBuilder(double[] values) => Values = values;

    internal double[] Values { get; }
    internal SparklineType Kind { get; private set; }
    internal Color LineColor { get; private set; } = DefaultColor;
    internal Color NegativeFill { get; private set; } = DefaultNegativeColor;
    internal Color HighlightFill { get; private set; } = DefaultHighlightColor;
    internal SparklinePoints Highlighted { get; private set; }
    internal double Width { get; private set; } = 1;
    internal double? RangeMin { get; private set; }
    internal double? RangeMax { get; private set; }
    internal double? Reference { get; private set; }

    /// <summary>How the values are drawn (default <see cref="SparklineType.Line"/>).</summary>
    public SparklineBuilder Type(SparklineType type)
    {
        Kind = Enum.IsDefined(type) ? type : throw new ArgumentOutOfRangeException(nameof(type));
        return this;
    }

    /// <summary>Draws a line through the values (<see cref="SparklineType.Line"/>, the default).</summary>
    public SparklineBuilder Line() => Type(SparklineType.Line);

    /// <summary>Draws a line with the area below it filled (<see cref="SparklineType.Area"/>).</summary>
    public SparklineBuilder Area() => Type(SparklineType.Area);

    /// <summary>Draws one column per value (<see cref="SparklineType.Column"/>).</summary>
    public SparklineBuilder Column() => Type(SparklineType.Column);

    /// <summary>Draws equal bars up for positive and down for negative values (<see cref="SparklineType.WinLoss"/>).</summary>
    public SparklineBuilder WinLoss() => Type(SparklineType.WinLoss);

    /// <summary>Color of the line, area or (positive) columns.</summary>
    public SparklineBuilder Color(Color color)
    {
        LineColor = color;
        return this;
    }

    /// <summary>Color of the line, area or (positive) columns from hex notation (see <see cref="BlitzPdf.Color.FromHex"/>).</summary>
    public SparklineBuilder Color(string hex) => Color(BlitzPdf.Color.FromHex(hex));

    /// <summary>Color of negative columns and win/loss bars (and of <see cref="SparklinePoints.Negative"/> markers).</summary>
    public SparklineBuilder NegativeColor(Color color)
    {
        NegativeFill = color;
        return this;
    }

    /// <summary>Color of negative columns and win/loss bars from hex notation (see <see cref="BlitzPdf.Color.FromHex"/>).</summary>
    public SparklineBuilder NegativeColor(string hex) => NegativeColor(BlitzPdf.Color.FromHex(hex));

    /// <summary>
    /// Marks points: a dot on a line or area, a different color for a column or win/loss bar. Negative points use
    /// <see cref="NegativeColor(BlitzPdf.Color)"/>; the others <paramref name="color"/> (default orange).
    /// </summary>
    public SparklineBuilder Highlight(SparklinePoints points, Color? color = null)
    {
        Highlighted = points;
        if (color is { } c)
            HighlightFill = c;
        return this;
    }

    /// <summary>Line width in pt (default 1; 0.1 to 10).</summary>
    public SparklineBuilder LineWidth(double width)
    {
        Width = width is >= 0.1 and <= 10 ? width : throw new ArgumentOutOfRangeException(nameof(width), width, "Expected a line width from 0.1 to 10.");
        return this;
    }

    /// <summary>
    /// Fixed value range instead of the range of the data, e.g. the same scale in every row of a table.
    /// Either end may be <c>null</c> (taken from the data). Values outside the range are cut off.
    /// </summary>
    public SparklineBuilder Range(double? min, double? max)
    {
        if (min is { } a && !double.IsFinite(a) || max is { } b && !double.IsFinite(b))
            throw new ArgumentOutOfRangeException(nameof(min), "The range must be finite.");
        if (min >= max)
            throw new ArgumentException("The range minimum must be less than the maximum.", nameof(min));
        (RangeMin, RangeMax) = (min, max);
        return this;
    }

    /// <summary>A thin horizontal line at <paramref name="value"/> (a target or an average).</summary>
    public SparklineBuilder ReferenceLine(double value)
    {
        Reference = double.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The reference value must be finite.");
        return this;
    }

    internal static double[] ToValues<TValue>(IEnumerable<TValue> values) where TValue : INumberBase<TValue>
    {
        ArgumentNullException.ThrowIfNull(values);
        var list = new List<double>();
        foreach (var value in values)
        {
            var v = value is null ? double.NaN : double.CreateSaturating(value);
            if (double.IsInfinity(v))
                throw new ArgumentException($"Sparkline values must be finite (got {v.ToString(CultureInfo.InvariantCulture)}).", nameof(values));
            list.Add(v);
        }
        return [.. list];
    }
}

/// <summary>
/// Draws a sparkline into the full width it gets. Its height is the box height when one is set, otherwise
/// 1.2 × the inherited font size (one line of text).
/// </summary>
internal sealed class SparklineElement(SparklineBuilder spark, double naturalHeight, bool fillHeight) : Element
{
    private static readonly Color ReferenceColor = Color.FromHex("#9A9A9A");

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        if (width <= 0 || height <= 0)
            return SpacePlan.Wrap;
        if (fillHeight && double.IsFinite(height))
            return SpacePlan.Full(width, height);
        return naturalHeight <= height + 1e-6 ? SpacePlan.Full(width, naturalHeight) : SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        if (!fillHeight || !double.IsFinite(height))
            height = Math.Min(height, naturalHeight);
        Render(context, x, y, width, height);
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();

    private void Render(DrawContext context, double x, double y, double w, double h)
    {
        var values = spark.Values;
        var n = values.Length;
        var cs = context.Canvas;
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        int first = -1, last = -1, high = -1, low = -1;
        for (var i = 0; i < n; i++)
        {
            var v = values[i];
            if (double.IsNaN(v))
                continue;
            if (first < 0)
                first = i;
            last = i;
            if (v > max) (max, high) = (v, i);
            if (v < min) (min, low) = (v, i);
        }
        if (first < 0 || w <= 0 || h <= 0)
            return;

        var bars = spark.Kind is SparklineType.Column or SparklineType.WinLoss;
        if (spark.Kind == SparklineType.WinLoss)
            (min, max) = (-1, 1);
        else if (spark.Kind == SparklineType.Column)
            (min, max) = (Math.Min(min, 0), Math.Max(max, 0));
        if (spark.Kind != SparklineType.WinLoss)
        {
            min = spark.RangeMin ?? min;
            max = spark.RangeMax ?? max;
        }
        if (!(max > min))
            (min, max) = (min - 1, max + 1); // a flat line sits in the middle

        // Lines and markers need room so they are not cut at the edges.
        var marker = Math.Max(1.25, spark.Width * 1.25);
        var markers = spark.Highlighted != SparklinePoints.None;
        var pad = bars ? 0 : Math.Min(Math.Min(w, h) / 4, markers ? marker + 0.5 : spark.Width / 2 + 0.25);
        double left = x + pad, right = x + w - pad, top = y + pad, bottom = y + h - pad;
        double Y(double v) => bottom - (Math.Clamp(v, min, max) - min) / (max - min) * (bottom - top);
        var zero = Y(Math.Clamp(0, min, max));

        cs.SaveState();
        cs.Rectangle(x, y, w, h);
        cs.Clip();
        if (spark.Reference is { } reference && reference >= min && reference <= max && spark.Kind != SparklineType.WinLoss)
        {
            cs.SaveState();
            cs.SetDash([1.5, 1.5]);
            cs.StrokeLine(x, Y(reference), x + w, Y(reference), 0.5, ReferenceColor);
            cs.RestoreState();
        }

        if (bars)
        {
            var slot = w / n;
            var barWidth = Math.Max(slot * 0.75, Math.Min(slot, 0.5));
            var mid = (top + bottom) / 2;
            for (var i = 0; i < n; i++)
            {
                var v = values[i];
                if (double.IsNaN(v) || v == 0)
                    continue;
                double a, b;
                if (spark.Kind == SparklineType.WinLoss)
                    (a, b) = v > 0 ? (top, mid - h * 0.04) : (mid + h * 0.04, bottom);
                else
                    (a, b) = (Math.Min(Y(v), zero), Math.Max(Y(v), zero));
                if (b - a < 0.5)
                    (a, b) = v >= 0 ? (b - 0.5, b) : (a, a + 0.5); // a value close to zero stays visible
                cs.SetFillColor(BarColor(i, v, first, last, high, low));
                cs.Rectangle(x + slot * i + (slot - barWidth) / 2, a, barWidth, b - a);
                cs.Fill();
            }
            cs.RestoreState();
            return;
        }

        double X(int i) => n == 1 ? (left + right) / 2 : left + (right - left) * i / (n - 1);

        if (spark.Kind == SparklineType.Area)
        {
            cs.SaveState();
            cs.SetGraphicsState(context.Document.GetAlphaState(0.3, 1));
            cs.SetFillColor(spark.LineColor);
            var baseline = min <= 0 && max >= 0 ? zero : bottom;
            var any = false;
            for (var i = 0; i < n;)
            {
                if (double.IsNaN(values[i]))
                {
                    i++;
                    continue;
                }
                var start = i;
                while (i < n && !double.IsNaN(values[i]))
                    i++;
                cs.MoveTo(X(start), baseline);
                for (var k = start; k < i; k++)
                    cs.LineTo(X(k), Y(values[k]));
                cs.LineTo(X(i - 1), baseline);
                cs.ClosePath();
                any = true;
            }
            if (any)
                cs.Fill();
            else
                cs.EndPath();
            cs.RestoreState();
        }

        cs.SaveState();
        cs.SetStrokeColor(spark.LineColor);
        cs.SetLineWidth(spark.Width);
        cs.SetLineCap(1);
        cs.SetLineJoin(1);
        var open = false;
        var segments = false;
        for (var i = 0; i < n; i++)
        {
            if (double.IsNaN(values[i]))
            {
                open = false;
                continue;
            }
            if (open)
            {
                cs.LineTo(X(i), Y(values[i]));
                segments = true;
            }
            else
            {
                cs.MoveTo(X(i), Y(values[i]));
                open = true;
            }
        }
        if (segments)
            cs.Stroke();
        else
            cs.EndPath();
        cs.RestoreState();

        // Markers: highlighted points, and points without a neighbour (a line cannot show them).
        for (var i = 0; i < n; i++)
        {
            var v = values[i];
            if (double.IsNaN(v))
                continue;
            var isolated = (i == 0 || double.IsNaN(values[i - 1])) && (i == n - 1 || double.IsNaN(values[i + 1]));
            var color = PointColor(i, v, first, last, high, low);
            if (color is null && !isolated)
                continue;
            cs.SetFillColor(color ?? spark.LineColor);
            cs.Arc(X(i), Y(v), marker, marker, 0, 2 * Math.PI, move: true);
            cs.ClosePath();
            cs.Fill();
        }
        cs.RestoreState();
    }

    /// <summary>Marker color of a highlighted point, or null when the point is not highlighted.</summary>
    private Color? PointColor(int i, double v, int first, int last, int high, int low, bool bar = false)
    {
        var p = spark.Highlighted;
        if (bar)
            p &= ~SparklinePoints.All;
        if (p.HasFlag(SparklinePoints.Negative) && v < 0)
            return spark.NegativeFill;
        if (p.HasFlag(SparklinePoints.All)
            || p.HasFlag(SparklinePoints.High) && i == high || p.HasFlag(SparklinePoints.Low) && i == low
            || p.HasFlag(SparklinePoints.First) && i == first || p.HasFlag(SparklinePoints.Last) && i == last)
            return spark.HighlightFill;
        return null;
    }

    private Color BarColor(int i, double v, int first, int last, int high, int low)
    {
        if (v < 0)
            return spark.NegativeFill;
        return PointColor(i, v, first, last, high, low, bar: true) ?? spark.LineColor;
    }
}
