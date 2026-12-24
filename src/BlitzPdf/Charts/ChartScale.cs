namespace BlitzPdf.Charts;

/// <summary>A numeric axis range with "nice" tick values (1, 2 or 5 × a power of ten).</summary>
internal sealed class ChartScale
{
    private ChartScale(double min, double max, double step, double[] ticks)
    {
        Min = min;
        Max = max;
        Step = step;
        Ticks = ticks;
    }

    public double Min { get; }
    public double Max { get; }
    public double Step { get; }
    public double[] Ticks { get; }

    /// <summary>Position of <paramref name="value"/> between <paramref name="from"/> (at Min) and <paramref name="to"/> (at Max).</summary>
    public double Map(double value, double from, double to) => from + (value - Min) / (Max - Min) * (to - from);

    /// <summary>Digits after the decimal point that the tick values need.</summary>
    public int Decimals => Step >= 1 ? 0 : Math.Min(15, (int)Math.Ceiling(-Math.Log10(Step) - 1e-9));

    /// <summary>
    /// "Nice numbers" (after Heckbert) for the data range [<paramref name="dataMin"/>, <paramref name="dataMax"/>]
    /// with about <paramref name="targetTicks"/> ticks. Fixed ends replace the computed ones.
    /// </summary>
    public static ChartScale Create(double dataMin, double dataMax, int targetTicks, double? fixedMin = null, double? fixedMax = null, bool includeZero = false)
    {
        var lo = fixedMin ?? dataMin;
        var hi = fixedMax ?? dataMax;
        if (!double.IsFinite(lo) || !double.IsFinite(hi) || lo > hi)
        {
            // No data: 0..1, or the fixed end and a default span.
            lo = fixedMin ?? (fixedMax is { } m1 ? Math.Min(0, m1 - 1) : 0);
            hi = fixedMax ?? Math.Max(lo + 1, 1);
        }
        if (includeZero)
        {
            if (fixedMin is null)
                lo = Math.Min(lo, 0);
            if (fixedMax is null)
                hi = Math.Max(hi, 0);
        }
        if (hi <= lo)
        {
            // A single value: a span around it (or next to a fixed end).
            var delta = lo == 0 ? 1 : Math.Abs(lo) * 0.1;
            if (fixedMin is null && fixedMax is null)
                (lo, hi) = (lo - delta, hi + delta);
            else if (fixedMax is null)
                hi = lo + delta;
            else
                lo = hi - delta;
        }

        targetTicks = Math.Clamp(targetTicks, 2, 20);
        var step = Nice((hi - lo) / (targetTicks - 1), round: true);
        var min = fixedMin ?? Math.Floor(lo / step + 1e-9) * step;
        var max = fixedMax ?? Math.Ceiling(hi / step - 1e-9) * step;
        if (max <= min)
            max = min + step;

        var ticks = new List<double>();
        for (var k = Math.Ceiling(min / step - 1e-9); ticks.Count < 1000; k++)
        {
            var v = k * step;
            if (v > max + step * 1e-9)
                break;
            ticks.Add(Math.Abs(v) < step * 1e-9 ? 0 : Math.Round(v, 12));
        }
        return new ChartScale(min, max, step, [.. ticks]);
    }

    /// <summary>The nice number (1, 2, 5 or 10 × 10ⁿ) closest to <paramref name="x"/> (round) or not below it.</summary>
    public static double Nice(double x, bool round)
    {
        if (!(x > 0) || !double.IsFinite(x))
            return 1;
        var exponent = Math.Floor(Math.Log10(x));
        var power = Math.Pow(10, exponent);
        var fraction = x / power;
        double nice = round
            ? fraction < 1.5 ? 1 : fraction < 3 ? 2 : fraction < 7 ? 5 : 10
            : fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10;
        return nice * power;
    }
}
