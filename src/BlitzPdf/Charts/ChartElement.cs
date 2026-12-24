using System.Globalization;
using BlitzPdf.Fonts;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Text;

namespace BlitzPdf.Charts;

/// <summary>
/// Draws a chart into the space it gets. Never split across pages: with a box height it fills that height,
/// otherwise it takes width × aspect ratio and moves to the next page when that does not fit.
/// </summary>
internal sealed class ChartElement(ChartBuilder chart, TextStyle style, FontLibrary fonts, bool fillHeight) : Element
{
    private static readonly Color GridColor = Color.FromHex("#DDDDDD");
    private static readonly Color AxisColor = Color.FromHex("#9A9A9A");
    private static readonly Color EmptyColor = Color.FromHex("#D0D0D0");

    /// <summary>
    /// The texts known before layout (title, legend, categories, axis titles), shaped when the element is built.
    /// Elements are built ahead of drawing, in parallel with other content, so this keeps the shaping off the
    /// single thread that draws the pages.
    /// </summary>
    private readonly PreparedText _prepared = new(chart, style, fonts);

    private double Aspect => chart.Aspect ?? (chart.Series.Count == 1 && chart.Series[0].Type == ChartSeriesType.Pie ? 0.75 : 0.6);

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        if (width <= 0 || height <= 0)
            return SpacePlan.Wrap;
        if (fillHeight && double.IsFinite(height))
            return SpacePlan.Full(width, height);
        var desired = width * Aspect;
        return desired <= height + 1e-6 ? SpacePlan.Full(width, desired) : SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        // Containers may hand a leaf more space than it asked for (e.g. the rest of the page).
        if (!fillHeight || !double.IsFinite(height))
            height = Math.Min(height, width * Aspect);
        new Renderer(chart, style, fonts, context, _prepared).Render(x, y, width, height);
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();

    // ---- Rendering ---------------------------------------------------------------------------------

    private sealed class Label(TextLayout layout)
    {
        public TextLayout Layout { get; } = layout;
        public double Width => Layout.Width;
        public double Height => Layout.Height;
    }

    private sealed class PreparedText
    {
        private const int CategoryLimit = 100;

        public PreparedText(ChartBuilder chart, TextStyle style, FontLibrary fonts)
        {
            Small = style.WithSize(style.FontSize * 0.85);
            if (chart.TitleText is { } title)
                Title = new TextBlock(title, style.Bold().WithSize(style.FontSize * 1.2), TextAlignment.Center, fonts);
            var texts = new List<string> { "0" };
            if (chart.ValueAxis.TitleText is { } valueTitle)
                texts.Add(valueTitle);
            if (chart.ArgumentAxis.TitleText is { } argumentTitle)
                texts.Add(argumentTitle);
            for (var i = 0; i < chart.Series.Count; i++)
            {
                var series = chart.Series[i];
                if (series.Type == ChartSeriesType.Pie)
                {
                    for (var k = 0; k < series.Arguments.Count; k++)
                        if (series.Values[k] > 0)
                            texts.Add(series.Arguments[k]);
                }
                else
                {
                    texts.Add(series.SeriesName ?? $"Series {i + 1}");
                    if (series.Type != ChartSeriesType.Scatter && series.Arguments.Count <= CategoryLimit)
                        texts.AddRange(series.Arguments);
                }
            }
            foreach (var text in texts)
                if (!Labels.ContainsKey(text))
                    Labels[text] = new Label(new TextBlock(text, Small, TextAlignment.Left, fonts).Layout(1e6));
        }

        public TextStyle Small { get; }

        public TextBlock? Title { get; }

        /// <summary>Labels in the small text style, by text. Only read after the constructor.</summary>
        public Dictionary<string, Label> Labels { get; } = new(StringComparer.Ordinal);
    }

    private readonly record struct LegendEntry(Label Text, Color Color, bool Line, bool Dashed);

    /// <summary>Per-category values of one series, after stacking (Lower..Upper is what is drawn).</summary>
    private sealed class Plotted(ChartSeries series, Color color, int count)
    {
        public ChartSeries Series { get; } = series;
        public Color Color { get; } = color;
        public double[] Lower { get; } = new double[count];
        public double[] Upper { get; } = new double[count];
        public bool Stacked { get; set; }
    }

    private sealed class Renderer(ChartBuilder chart, TextStyle style, FontLibrary fonts, DrawContext context, PreparedText prepared)
    {
        private readonly ContentStream _cs = context.Canvas;
        private readonly CultureInfo _culture = chart.FormatCulture;
        private readonly double _fs = style.FontSize;
        private readonly TextStyle _small = prepared.Small;
        private readonly double _gap = style.FontSize * 0.5;

        private Color SeriesColor(int index) => chart.Series[index].SeriesColor ?? chart.Colors[index % chart.Colors.Length];

        private Color SliceColor(int index) => chart.Colors[index % chart.Colors.Length];

        public void Render(double x, double y, double w, double h)
        {
            double top = y, bottom = y + h, left = x, right = x + w;

            if (chart.TitleText is { } title)
            {
                var layout = (prepared.Title ?? new TextBlock(title, style.Bold().WithSize(_fs * 1.2), TextAlignment.Center, fonts)).Layout(w);
                TextRenderer.Draw(_cs, context.Document, layout, 0, layout.Lines.Length, x, top, w, TextAlignment.Center, context.Trace, context.Page.PageNumber);
                top += layout.Height + _gap;
            }

            var isPie = chart.Series.Count == 1 && chart.Series[0].Type == ChartSeriesType.Pie;
            var entries = LegendEntries(isPie);
            var position = chart.LegendPosition;
            if (position == ChartLegendPosition.Auto)
                position = isPie || chart.Series.Count > 1 ? ChartLegendPosition.Bottom : ChartLegendPosition.None;
            if (entries.Count > 0 && position != ChartLegendPosition.None)
                DrawLegend(entries, position, ref top, ref bottom, ref right, left);

            if (right - left < 1 || bottom - top < 1)
                return;
            if (isPie)
                DrawPie(chart.Series[0], left, top, right - left, bottom - top);
            else if (chart.Series.Count > 0 && chart.Series.All(s => s.Type == ChartSeriesType.Scatter))
                DrawScatter(left, top, right, bottom);
            else
                DrawCategories(left, top, right, bottom);
        }

        // ---- Text --------------------------------------------------------------------------------

        private Label Text(string text, TextStyle? textStyle = null) =>
            textStyle is null && prepared.Labels.TryGetValue(text, out var label)
                ? label
                : new(new TextBlock(text, textStyle ?? _small, TextAlignment.Left, fonts).Layout(1e6));

        private void Draw(Label label, double x, double y)
        {
            if (label.Layout.Lines.Length == 0)
                return;
            TextRenderer.Draw(_cs, context.Document, label.Layout, 0, label.Layout.Lines.Length, x, y, label.Width,
                TextAlignment.Left, context.Trace, context.Page.PageNumber);
        }

        /// <summary>Draws <paramref name="label"/> turned counter-clockwise by <paramref name="degrees"/> around (px, py), offset by (dx, dy) before turning.</summary>
        private void DrawRotated(Label label, double px, double py, double degrees, double dx, double dy)
        {
            var a = degrees * Math.PI / 180;
            var (cos, sin) = (Math.Cos(a), Math.Sin(a));
            _cs.SaveState();
            _cs.Transform(cos, -sin, sin, cos, px, py);
            Draw(label, dx, dy);
            _cs.RestoreState();
        }

        private static double MaxWidth(List<Label> labels) => labels.Count > 0 ? labels.Max(x => x.Width) : 0;

        private string Format(double value, string format) => value.ToString(format, _culture);

        private static Color Contrast(Color c) =>
            0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 150 ? Color.FromHex("#222222") : Color.White;

        private Label ColoredText(string text, Color color) => Text(text, _small.WithColor(color));

        // ---- Legend ------------------------------------------------------------------------------

        private List<LegendEntry> LegendEntries(bool isPie)
        {
            var entries = new List<LegendEntry>();
            if (isPie)
            {
                var pie = chart.Series[0];
                for (var i = 0; i < pie.Arguments.Count; i++)
                    if (pie.Values[i] > 0)
                        entries.Add(new LegendEntry(Text(pie.Arguments[i]), SliceColor(i), false, false));
                return entries;
            }
            for (var i = 0; i < chart.Series.Count; i++)
            {
                var s = chart.Series[i];
                entries.Add(new LegendEntry(Text(s.SeriesName ?? $"Series {i + 1}"), SeriesColor(i), s.Type == ChartSeriesType.Line, s.IsDashed));
            }
            return entries;
        }

        private void DrawLegend(List<LegendEntry> entries, ChartLegendPosition position, ref double top, ref double bottom, ref double right, double left)
        {
            var swatch = _small.FontSize * 0.8;
            var inner = _gap * 0.7;
            var rowHeight = Math.Max(swatch, entries.Max(e => e.Text.Height));
            double ItemWidth(LegendEntry e) => (e.Line ? swatch * 1.8 : swatch) + inner + e.Text.Width;

            if (position == ChartLegendPosition.Right)
            {
                var width = entries.Max(ItemWidth);
                var total = entries.Count * rowHeight + (entries.Count - 1) * _gap * 0.4;
                var lx = right - width;
                var ly = top + Math.Max(0, (bottom - top - total) / 2);
                foreach (var e in entries)
                {
                    DrawLegendItem(e, lx, ly, rowHeight, swatch, inner);
                    ly += rowHeight + _gap * 0.4;
                }
                right = lx - _gap * 1.5;
                return;
            }

            // Top or bottom: items flow in centered rows.
            var available = right - left;
            var spacing = _fs;
            var rows = new List<List<LegendEntry>>();
            var current = new List<LegendEntry>();
            var used = 0.0;
            foreach (var e in entries)
            {
                var iw = ItemWidth(e);
                if (current.Count > 0 && used + spacing + iw > available)
                {
                    rows.Add(current);
                    current = [];
                    used = 0;
                }
                used += (current.Count > 0 ? spacing : 0) + iw;
                current.Add(e);
            }
            rows.Add(current);
            var height = rows.Count * rowHeight + (rows.Count - 1) * _gap * 0.4;
            var y = position == ChartLegendPosition.Top ? top : bottom - height;
            foreach (var row in rows)
            {
                var rowWidth = row.Sum(ItemWidth) + (row.Count - 1) * spacing;
                var x = left + Math.Max(0, (available - rowWidth) / 2);
                foreach (var e in row)
                {
                    DrawLegendItem(e, x, y, rowHeight, swatch, inner);
                    x += ItemWidth(e) + spacing;
                }
                y += rowHeight + _gap * 0.4;
            }
            if (position == ChartLegendPosition.Top)
                top += height + _gap;
            else
                bottom -= height + _gap;
        }

        private void DrawLegendItem(LegendEntry e, double x, double y, double rowHeight, double swatch, double inner)
        {
            var mid = y + rowHeight / 2;
            double swatchWidth;
            if (e.Line)
            {
                swatchWidth = swatch * 1.8;
                _cs.SaveState();
                StrokeStyle(e.Color, 1.5, e.Dashed);
                _cs.MoveTo(x, mid);
                _cs.LineTo(x + swatchWidth, mid);
                _cs.Stroke();
                _cs.RestoreState();
            }
            else
            {
                swatchWidth = swatch;
                _cs.FillRectangle(x, mid - swatch / 2, swatch, swatch, e.Color);
            }
            Draw(e.Text, x + swatchWidth + inner, mid - e.Text.Height / 2);
        }

        private void StrokeStyle(Color color, double width, bool dashed)
        {
            _cs.SetStrokeColor(color);
            _cs.SetLineWidth(width);
            _cs.SetLineCap(1);
            _cs.SetLineJoin(1);
            if (dashed)
            {
                _cs.SetLineCap(0);
                _cs.SetDash([Math.Max(3, width * 3), Math.Max(2, width * 2)]);
            }
        }

        // ---- Pie ---------------------------------------------------------------------------------

        private void DrawPie(ChartSeries pie, double x, double y, double w, double h)
        {
            var r = Math.Min(w, h) / 2 - 1;
            if (r <= 1)
                return;
            var (cx, cy) = (x + w / 2, y + h / 2);
            var inner = r * pie.Hole;
            var total = pie.Values.Where(v => v > 0).Sum();
            if (!(total > 0))
            {
                _cs.SaveState();
                StrokeStyle(EmptyColor, 1, false);
                _cs.Arc(cx, cy, r, r, 0, 2 * Math.PI, move: true);
                _cs.ClosePath();
                _cs.Stroke();
                _cs.RestoreState();
                return;
            }

            _cs.SaveState();
            _cs.SetStrokeColor(Color.White);
            _cs.SetLineWidth(Math.Min(1.5, r * 0.02));
            _cs.SetLineJoin(1);
            var single = pie.Values.Count(v => v > 0) == 1;
            var angle = -Math.PI / 2;
            for (var i = 0; i < pie.Values.Count; i++)
            {
                var v = pie.Values[i];
                if (!(v > 0))
                    continue;
                var sweep = v / total * 2 * Math.PI;
                _cs.SetFillColor(SliceColor(i));
                if (inner > 0)
                {
                    _cs.Arc(cx, cy, r, r, angle, sweep, move: true);
                    _cs.Arc(cx, cy, inner, inner, angle + sweep, -sweep);
                }
                else
                {
                    _cs.MoveTo(cx, cy);
                    _cs.Arc(cx, cy, r, r, angle, sweep);
                }
                _cs.ClosePath();
                if (single)
                    _cs.Fill();
                else
                    _cs.FillAndStroke();
                angle += sweep;
            }
            _cs.RestoreState();

            if (!pie.ShowLabels)
                return;
            angle = -Math.PI / 2;
            var format = pie.LabelFormat ?? chart.ValueAxis.NumberFormat ?? "#,##0.##";
            var share = format.StartsWith('P') || format.StartsWith('p');
            for (var i = 0; i < pie.Values.Count; i++)
            {
                var v = pie.Values[i];
                if (!(v > 0))
                    continue;
                var sweep = v / total * 2 * Math.PI;
                var mid = angle + sweep / 2;
                angle += sweep;
                var radius = inner > 0 ? (r + inner) / 2 : r * 0.62;
                var label = ColoredText(Format(share ? v / total : v, format), Contrast(SliceColor(i)));
                if (sweep * radius < label.Width * 1.1)
                    continue; // the slice is too narrow for its label
                Draw(label, cx + radius * Math.Cos(mid) - label.Width / 2, cy + radius * Math.Sin(mid) - label.Height / 2);
            }
        }

        // ---- Axes --------------------------------------------------------------------------------

        private static int TargetTicks(double length, double spacing) => Math.Clamp((int)(length / Math.Max(spacing, 1)), 2, 10);

        private string ValueFormat(ChartScale scale, bool percent) =>
            chart.ValueAxis.NumberFormat ?? (percent ? $"P{Math.Max(0, scale.Decimals - 2)}" : $"N{scale.Decimals}");

        private string ArgumentFormat(ChartScale scale) => chart.ArgumentAxis.NumberFormat ?? $"N{scale.Decimals}";

        private void GridLine(double x1, double y1, double x2, double y2)
        {
            _cs.MoveTo(x1, y1);
            _cs.LineTo(x2, y2);
        }

        private void BeginGrid()
        {
            _cs.SaveState();
            _cs.SetStrokeColor(GridColor);
            _cs.SetLineWidth(0.5);
        }

        private void EndLines()
        {
            _cs.Stroke();
            _cs.RestoreState();
        }

        private void AxisLine(double x1, double y1, double x2, double y2)
        {
            _cs.StrokeLine(x1, y1, x2, y2, 0.75, AxisColor);
        }

        private void ClipTo(double l, double t, double r, double b, double pad)
        {
            _cs.SaveState();
            _cs.Rectangle(l - pad, t - pad, r - l + 2 * pad, b - t + 2 * pad);
            _cs.Clip();
        }

        // ---- Category charts (column, bar, line, area) ---------------------------------------------------

        private void DrawCategories(double left, double top, double right, double bottom)
        {
            var horizontal = chart.Series.Count > 0 && chart.Series.All(s => s.Type == ChartSeriesType.Bar);
            var categories = new List<string>();
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var s in chart.Series)
                foreach (var a in s.Arguments)
                    if (index.TryAdd(a, categories.Count))
                        categories.Add(a);
            var n = categories.Count;

            // Values per category, stacked where requested.
            var percent = chart.StackingMode == ChartStacking.Percent;
            var plotted = new List<Plotted>();
            for (var i = 0; i < chart.Series.Count; i++)
            {
                var s = chart.Series[i];
                var p = new Plotted(s, SeriesColor(i), n);
                Array.Fill(p.Upper, double.NaN);
                for (var k = 0; k < s.Arguments.Count; k++)
                    p.Upper[index[s.Arguments[k]]] = s.Values[k];
                p.Stacked = chart.StackingMode != ChartStacking.None && s.Type != ChartSeriesType.Line;
                plotted.Add(p);
            }
            foreach (var group in plotted.Where(p => p.Stacked).GroupBy(p => p.Series.Type))
            {
                var members = group.ToList();
                for (var c = 0; c < n; c++)
                {
                    var total = percent ? members.Sum(m => double.IsNaN(m.Upper[c]) ? 0 : Math.Abs(m.Upper[c])) : 1;
                    double positive = 0, negative = 0;
                    foreach (var m in members)
                    {
                        var v = double.IsNaN(m.Upper[c]) ? 0 : m.Upper[c];
                        if (percent)
                            v = total > 0 ? v / total : 0;
                        if (v >= 0)
                        {
                            m.Lower[c] = positive;
                            m.Upper[c] = positive += v;
                        }
                        else
                        {
                            m.Lower[c] = negative;
                            m.Upper[c] = negative += v;
                        }
                    }
                }
            }

            double dataMin = double.PositiveInfinity, dataMax = double.NegativeInfinity;
            foreach (var p in plotted)
                for (var c = 0; c < n; c++)
                {
                    foreach (var v in (ReadOnlySpan<double>)[p.Upper[c], p.Stacked ? p.Lower[c] : p.Upper[c]])
                        if (!double.IsNaN(v))
                        {
                            dataMin = Math.Min(dataMin, v);
                            dataMax = Math.Max(dataMax, v);
                        }
                }
            var includeZero = chart.Series.Any(s => s.Type is ChartSeriesType.Column or ChartSeriesType.Bar or ChartSeriesType.Area);
            var axis = chart.ValueAxis;
            var lineHeight = Text("0").Height;

            var valueTitle = axis.TitleText is { } vt ? Text(vt) : null;
            var argumentTitle = chart.ArgumentAxis.TitleText is { } at ? Text(at) : null;
            var categoryLabels = new CategoryLabels(this, categories);
            var labelGap = _gap * 0.6;

            double l = left, t = top + lineHeight / 2, r = right, b = bottom;
            ChartScale scale;
            List<Label> tickLabels;
            if (!horizontal)
            {
                if (argumentTitle is not null)
                    b -= argumentTitle.Height + labelGap;
                b -= lineHeight + labelGap;
                scale = ChartScale.Create(dataMin, dataMax, TargetTicks(b - t, lineHeight * 2.5), axis.MinValue, axis.MaxValue, includeZero);
                var format = ValueFormat(scale, percent);
                tickLabels = [.. scale.Ticks.Select(v => Text(Format(v, format)))];
                if (valueTitle is not null)
                    l += valueTitle.Height + labelGap;
                l += MaxWidth(tickLabels) + labelGap;

                // Category labels: horizontal when they fit their slots, otherwise turned 45° (and thinned out).
                b += lineHeight;
                var slot = n > 0 ? (r - l) / n : r - l;
                var widest = categoryLabels.Widest;
                var rotate = widest > slot * 0.92;
                var every = 1;
                if (rotate)
                {
                    var extent = Math.Min((widest + lineHeight) * 0.7071, (b - t) * 0.45);
                    b -= extent;
                    var first = n > 0 ? categoryLabels[0].Width * 0.7071 - slot / 2 : 0;
                    if (first > l - left)
                    {
                        l = left + first;
                        slot = n > 0 ? (r - l) / n : r - l;
                    }
                    every = Math.Max(1, (int)Math.Ceiling(lineHeight * 1.1 / (slot * 0.7071)));
                }
                else
                {
                    b -= lineHeight;
                }
                if (b - t < 4 || r - l < 4)
                    return;

                // The value labels were sized for an estimated height; the final one only spaces them.
                DrawValueGrid(scale, tickLabels, horizontal: false, l, t, r, b, labelGap);
                DrawSeries(plotted, scale, horizontal: false, n, l, t, r, b, percent);

                for (var c = 0; c < n; c += every)
                {
                    var center = l + slot * (c + 0.5);
                    var label = categoryLabels[c];
                    if (rotate)
                        DrawRotated(label, center - lineHeight * 0.35, b + labelGap, 45, -label.Width, 0);
                    else
                        Draw(label, center - label.Width / 2, b + labelGap);
                }
                if (valueTitle is not null)
                    DrawRotated(valueTitle, left, (t + b) / 2, 90, -valueTitle.Width / 2, 0);
                if (argumentTitle is not null)
                    Draw(argumentTitle, (l + r) / 2 - argumentTitle.Width / 2, bottom - argumentTitle.Height);
            }
            else
            {
                t = top;
                if (argumentTitle is not null)
                    l += argumentTitle.Height + labelGap;
                var widest = n > 0 ? Math.Min(categoryLabels.Widest, (r - l) * 0.4) : 0;
                l += widest + labelGap;
                if (valueTitle is not null)
                    b -= valueTitle.Height + labelGap;
                b -= lineHeight + labelGap;
                scale = ChartScale.Create(dataMin, dataMax, 6, axis.MinValue, axis.MaxValue, includeZero);
                var format = ValueFormat(scale, percent);
                var sample = Math.Max(Text(Format(scale.Min, format)).Width, Text(Format(scale.Max, format)).Width);
                scale = ChartScale.Create(dataMin, dataMax, TargetTicks(r - l, sample * 1.8 + _gap), axis.MinValue, axis.MaxValue, includeZero);
                format = ValueFormat(scale, percent);
                tickLabels = [.. scale.Ticks.Select(v => Text(Format(v, format)))];
                r -= tickLabels.Count > 0 ? tickLabels[^1].Width / 2 : 0;
                if (b - t < 4 || r - l < 4)
                    return;

                DrawValueGrid(scale, tickLabels, horizontal: true, l, t, r, b, labelGap);
                DrawSeries(plotted, scale, horizontal: true, n, l, t, r, b, percent);

                var slot = n > 0 ? (b - t) / n : b - t;
                var every = Math.Max(1, (int)Math.Ceiling(lineHeight / Math.Max(slot, 1e-6)));
                for (var c = 0; c < n; c += every)
                {
                    var label = categoryLabels[c];
                    var center = t + slot * (c + 0.5);
                    Draw(label, l - labelGap - label.Width, center - label.Height / 2);
                }
                if (argumentTitle is not null)
                    DrawRotated(argumentTitle, left, (t + b) / 2, 90, -argumentTitle.Width / 2, 0);
                if (valueTitle is not null)
                    Draw(valueTitle, (l + r) / 2 - valueTitle.Width / 2, bottom - valueTitle.Height);
            }
        }

        /// <summary>
        /// Category labels, laid out when they are needed: a chart with thousands of categories draws only every
        /// n-th label. <see cref="Widest"/> lays out all labels of up to <see cref="ExactLimit"/> categories, and
        /// otherwise the longest texts only (the widest label is one of them).
        /// </summary>
        private sealed class CategoryLabels(Renderer renderer, List<string> texts)
        {
            private const int ExactLimit = 100;
            private const int LongestSample = 24;
            private readonly Label?[] _labels = new Label?[texts.Count];
            private double? _widest;

            public Label this[int index] => _labels[index] ??= renderer.Text(texts[index]);

            public double Widest => _widest ??= Measure();

            private double Measure()
            {
                if (texts.Count == 0)
                    return 0;
                if (texts.Count <= ExactLimit)
                    return Enumerable.Range(0, texts.Count).Max(i => this[i].Width);
                return Enumerable.Range(0, texts.Count)
                    .OrderByDescending(i => texts[i].Length).ThenBy(i => i)
                    .Take(LongestSample)
                    .Max(i => this[i].Width);
            }
        }

        /// <summary>Gridlines at the value ticks and their labels (left of a vertical axis, below a horizontal one).</summary>
        private void DrawValueGrid(ChartScale scale, List<Label> labels, bool horizontal, double l, double t, double r, double b, double labelGap)
        {
            if (chart.ValueAxis.ShowGridLines)
            {
                BeginGrid();
                foreach (var v in scale.Ticks)
                {
                    if (horizontal)
                    {
                        var px = scale.Map(v, l, r);
                        GridLine(px, t, px, b);
                    }
                    else
                    {
                        var py = scale.Map(v, b, t);
                        GridLine(l, py, r, py);
                    }
                }
                EndLines();
            }
            for (var i = 0; i < scale.Ticks.Length; i++)
            {
                var label = labels[i];
                if (horizontal)
                    Draw(label, scale.Map(scale.Ticks[i], l, r) - label.Width / 2, b + labelGap);
                else
                    Draw(label, l - labelGap - label.Width, scale.Map(scale.Ticks[i], b, t) - label.Height / 2);
            }
        }

        private void DrawSeries(List<Plotted> plotted, ChartScale scale, bool horizontal, int n, double l, double t, double r, double b, bool percent)
        {
            var slot = n > 0 ? (horizontal ? b - t : r - l) / n : 0;
            double V(double v) => horizontal ? scale.Map(v, l, r) : scale.Map(v, b, t);
            double C(int c) => horizontal ? t + slot * (c + 0.5) : l + slot * (c + 0.5);
            (double X, double Y) P(int c, double v) => horizontal ? (V(v), C(c)) : (C(c), V(v));
            var zero = Math.Clamp(0, scale.Min, scale.Max);
            var format = ValueFormat(scale, percent);

            // Areas first (behind everything), then bars, then lines and markers.
            ClipTo(l, t, r, b, 0);
            foreach (var p in plotted.Where(p => p.Series.Type == ChartSeriesType.Area))
                DrawArea(p, n, P, zero);
            var bars = plotted.Where(p => p.Series.Type is ChartSeriesType.Column or ChartSeriesType.Bar).ToList();
            var stackedBars = bars.Count > 0 && bars[0].Stacked;
            var group = slot * (bars.Count == 1 || stackedBars ? 0.6 : 0.75);
            var barWidth = stackedBars ? group : bars.Count > 0 ? group / bars.Count : 0;
            for (var j = 0; j < bars.Count; j++)
            {
                var p = bars[j];
                var offset = -group / 2 + (stackedBars ? 0 : j * barWidth);
                _cs.SetFillColor(p.Color);
                var any = false;
                for (var c = 0; c < n; c++)
                {
                    var upper = p.Upper[c];
                    if (double.IsNaN(upper))
                        continue;
                    var lower = p.Stacked ? p.Lower[c] : zero;
                    var (a, e) = (V(lower), V(upper));
                    var start = C(c) + offset;
                    if (horizontal)
                        _cs.Rectangle(Math.Min(a, e), start, Math.Abs(e - a), barWidth);
                    else
                        _cs.Rectangle(start, Math.Min(a, e), barWidth, Math.Abs(e - a));
                    any = true;
                }
                if (any)
                    _cs.Fill();
            }
            _cs.RestoreState();

            var lines = plotted.Where(p => p.Series.Type is ChartSeriesType.Line or ChartSeriesType.Area).ToList();
            ClipTo(l, t, r, b, 8);
            foreach (var p in lines)
                DrawLine(p, n, P);
            _cs.RestoreState();

            // Baseline at zero (or the axis end nearest to it).
            var baseline = V(zero);
            if (horizontal)
                AxisLine(baseline, t, baseline, b);
            else
                AxisLine(l, baseline, r, baseline);

            // Data labels.
            for (var j = 0; j < plotted.Count; j++)
            {
                var p = plotted[j];
                if (!p.Series.ShowLabels)
                    continue;
                var labelFormat = p.Series.LabelFormat ?? format;
                var bar = p.Series.Type is ChartSeriesType.Column or ChartSeriesType.Bar;
                var barIndex = bars.IndexOf(p);
                for (var c = 0; c < n; c++)
                {
                    var upper = p.Upper[c];
                    if (double.IsNaN(upper))
                        continue;
                    var lower = p.Stacked ? p.Lower[c] : 0;
                    var value = upper - lower;
                    if (bar && p.Stacked)
                    {
                        var label = ColoredText(Format(value, labelFormat), Contrast(p.Color));
                        var (a, e) = (V(lower), V(upper));
                        var size = Math.Abs(e - a);
                        if (size < (horizontal ? label.Width + 2 : label.Height))
                            continue;
                        if (horizontal)
                            Draw(label, (a + e) / 2 - label.Width / 2, C(c) - label.Height / 2);
                        else
                            Draw(label, C(c) - label.Width / 2, (a + e) / 2 - label.Height / 2);
                    }
                    else if (bar)
                    {
                        var label = Text(Format(value, labelFormat));
                        var center = C(c) - group / 2 + (barIndex + 0.5) * barWidth;
                        var end = V(upper);
                        if (horizontal)
                            Draw(label, value >= 0 ? end + 2 : end - 2 - label.Width, center - label.Height / 2);
                        else
                            Draw(label, center - label.Width / 2, value >= 0 ? end - label.Height - 1 : end + 1);
                    }
                    else
                    {
                        var label = Text(Format(p.Stacked ? value : upper, labelFormat));
                        var (x, y) = P(c, upper);
                        Draw(label, x - label.Width / 2, y - label.Height - Math.Max(2, p.Series.Thickness * 2));
                    }
                }
            }
        }

        private void DrawArea(Plotted p, int n, Func<int, double, (double X, double Y)> point, double zero)
        {
            _cs.SaveState();
            if (!p.Stacked)
                _cs.SetGraphicsState(context.Document.GetAlphaState(0.4, 1));
            _cs.SetFillColor(p.Color);
            var c = 0;
            var any = false;
            while (c < n)
            {
                if (double.IsNaN(p.Upper[c]))
                {
                    c++;
                    continue;
                }
                var start = c;
                while (c < n && !double.IsNaN(p.Upper[c]))
                    c++;
                if (c - start < 2)
                    continue;
                for (var k = start; k < c; k++)
                {
                    var (x, y) = point(k, p.Upper[k]);
                    if (k == start)
                        _cs.MoveTo(x, y);
                    else
                        _cs.LineTo(x, y);
                }
                for (var k = c - 1; k >= start; k--)
                {
                    var (x, y) = point(k, p.Stacked ? p.Lower[k] : zero);
                    _cs.LineTo(x, y);
                }
                _cs.ClosePath();
                any = true;
            }
            if (any)
                _cs.Fill();
            _cs.RestoreState();
        }

        private void DrawLine(Plotted p, int n, Func<int, double, (double X, double Y)> point)
        {
            var s = p.Series;
            if (s.Thickness > 0)
            {
                _cs.SaveState();
                StrokeStyle(p.Color, s.Thickness, s.IsDashed);
                var any = false;
                var open = false;
                for (var c = 0; c < n; c++)
                {
                    if (double.IsNaN(p.Upper[c]))
                    {
                        open = false;
                        continue;
                    }
                    var (x, y) = point(c, p.Upper[c]);
                    if (open)
                    {
                        _cs.LineTo(x, y);
                        any = true;
                    }
                    else
                    {
                        _cs.MoveTo(x, y);
                        open = true;
                    }
                }
                if (any)
                    _cs.Stroke();
                else
                    _cs.EndPath();
                _cs.RestoreState();
            }

            var markers = s.ShowMarkers ?? (s.Type == ChartSeriesType.Line && n <= 20);
            // A point with gaps on both sides has no line, so it always gets a marker.
            var radius = Math.Max(2.2, s.Thickness * 1.6);
            _cs.SaveState();
            _cs.SetFillColor(p.Color);
            _cs.SetStrokeColor(Color.White);
            _cs.SetLineWidth(0.75);
            var drawn = false;
            for (var c = 0; c < n; c++)
            {
                if (double.IsNaN(p.Upper[c]))
                    continue;
                var isolated = (c == 0 || double.IsNaN(p.Upper[c - 1])) && (c == n - 1 || double.IsNaN(p.Upper[c + 1]));
                if (!markers && !isolated)
                    continue;
                var (x, y) = point(c, p.Upper[c]);
                Circle(x, y, radius);
                drawn = true;
            }
            if (drawn)
                _cs.FillAndStroke();
            _cs.RestoreState();
        }

        private void Circle(double x, double y, double radius)
        {
            _cs.Arc(x, y, radius, radius, 0, 2 * Math.PI, move: true);
            _cs.ClosePath();
        }

        // ---- Scatter ---------------------------------------------------------------------------------

        private void DrawScatter(double left, double top, double right, double bottom)
        {
            double xMin = double.PositiveInfinity, xMax = double.NegativeInfinity, yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;
            foreach (var s in chart.Series)
                for (var i = 0; i < s.Xs.Count; i++)
                {
                    xMin = Math.Min(xMin, s.Xs[i]);
                    xMax = Math.Max(xMax, s.Xs[i]);
                    yMin = Math.Min(yMin, s.Values[i]);
                    yMax = Math.Max(yMax, s.Values[i]);
                }
            var lineHeight = Text("0").Height;
            var labelGap = _gap * 0.6;
            var valueTitle = chart.ValueAxis.TitleText is { } vt ? Text(vt) : null;
            var argumentTitle = chart.ArgumentAxis.TitleText is { } at ? Text(at) : null;

            double l = left, t = top + lineHeight / 2, r = right, b = bottom;
            if (argumentTitle is not null)
                b -= argumentTitle.Height + labelGap;
            b -= lineHeight + labelGap;
            var yScale = ChartScale.Create(yMin, yMax, TargetTicks(b - t, lineHeight * 2.5), chart.ValueAxis.MinValue, chart.ValueAxis.MaxValue);
            var yFormat = ValueFormat(yScale, false);
            var yLabels = yScale.Ticks.Select(v => Text(Format(v, yFormat))).ToList();
            if (valueTitle is not null)
                l += valueTitle.Height + labelGap;
            l += MaxWidth(yLabels) + labelGap;

            var xScale = ChartScale.Create(xMin, xMax, 6, chart.ArgumentAxis.MinValue, chart.ArgumentAxis.MaxValue);
            var sample = Math.Max(Text(Format(xScale.Min, ArgumentFormat(xScale))).Width, Text(Format(xScale.Max, ArgumentFormat(xScale))).Width);
            xScale = ChartScale.Create(xMin, xMax, TargetTicks(r - l, sample * 1.8 + _gap), chart.ArgumentAxis.MinValue, chart.ArgumentAxis.MaxValue);
            var xFormat = ArgumentFormat(xScale);
            var xLabels = xScale.Ticks.Select(v => Text(Format(v, xFormat))).ToList();
            if (xLabels.Count > 0)
            {
                r -= xLabels[^1].Width / 2;
                l = Math.Max(l, left + xLabels[0].Width / 2);
            }
            if (b - t < 4 || r - l < 4)
                return;

            if (chart.ValueAxis.ShowGridLines || chart.ArgumentAxis.ShowGridLines)
            {
                BeginGrid();
                if (chart.ValueAxis.ShowGridLines)
                    foreach (var v in yScale.Ticks)
                        GridLine(l, yScale.Map(v, b, t), r, yScale.Map(v, b, t));
                if (chart.ArgumentAxis.ShowGridLines)
                    foreach (var v in xScale.Ticks)
                        GridLine(xScale.Map(v, l, r), t, xScale.Map(v, l, r), b);
                EndLines();
            }
            for (var i = 0; i < yLabels.Count; i++)
                Draw(yLabels[i], l - labelGap - yLabels[i].Width, yScale.Map(yScale.Ticks[i], b, t) - yLabels[i].Height / 2);
            for (var i = 0; i < xLabels.Count; i++)
                Draw(xLabels[i], xScale.Map(xScale.Ticks[i], l, r) - xLabels[i].Width / 2, b + labelGap);
            AxisLine(l, b, r, b);
            AxisLine(l, t, l, b);

            ClipTo(l, t, r, b, 6);
            for (var i = 0; i < chart.Series.Count; i++)
            {
                var s = chart.Series[i];
                if (s.Xs.Count == 0)
                    continue;
                var radius = Math.Max(1.5, 2 + s.Thickness);
                _cs.SaveState();
                _cs.SetGraphicsState(context.Document.GetAlphaState(0.75, 1));
                _cs.SetFillColor(SeriesColor(i));
                for (var k = 0; k < s.Xs.Count; k++)
                    Circle(xScale.Map(s.Xs[k], l, r), yScale.Map(s.Values[k], b, t), radius);
                _cs.Fill();
                _cs.RestoreState();
            }
            _cs.RestoreState();

            for (var i = 0; i < chart.Series.Count; i++)
            {
                var s = chart.Series[i];
                if (!s.ShowLabels)
                    continue;
                var format = s.LabelFormat ?? yFormat;
                for (var k = 0; k < s.Xs.Count; k++)
                {
                    var label = Text(Format(s.Values[k], format));
                    Draw(label, xScale.Map(s.Xs[k], l, r) - label.Width / 2, yScale.Map(s.Values[k], b, t) - label.Height - 4);
                }
            }

            if (valueTitle is not null)
                DrawRotated(valueTitle, left, (t + b) / 2, 90, -valueTitle.Width / 2, 0);
            if (argumentTitle is not null)
                Draw(argumentTitle, (l + r) / 2 - argumentTitle.Width / 2, bottom - argumentTitle.Height);
        }
    }
}
