namespace BlitzPdf.Rendering;

/// <summary>
/// Turns a stroked path into the outline to fill (nonzero rule), in the path's own space: curves are flattened,
/// dashes cut, and each piece is walked along its left side and back along its right side with the joins and caps
/// of the style. Inner corners go through the corner point, so an outline may overlap itself; the fill rule covers it.
/// </summary>
internal sealed class Stroker
{
    private double[] _points = new double[256]; // x, y pairs of the subpath being collected
    private int _count;                          // number of points
    private double[] _dash = new double[64];
    private int _dashCount;

    /// <summary>
    /// The dashes that may still be made (for a whole page): a line that is far longer than the page would have
    /// millions. The rest is drawn solid.
    /// </summary>
    private double _dashesLeft = 2_000_000;

    private PathData _out = null!;
    private double _half;
    private int _cap, _join;
    private double _miterLimit;
    private double _arcStep;
    private bool _first;

    /// <param name="tolerance">Largest distance between a curve and its polygon, in path units.</param>
    public void Stroke(PathData path, in StrokeStyle style, double tolerance, PathData output)
    {
        _out = output;
        _half = style.Width / 2;
        if (!(_half > 0))
            return;
        _cap = style.Cap;
        _join = style.Join;
        _miterLimit = style.MiterLimit > 0 ? style.MiterLimit : 10;
        _arcStep = tolerance < _half ? Math.Max(2 * Math.Acos(1 - tolerance / _half), 0.02) : Math.PI / 2;

        var dash = style.Dash;
        if (dash is { Length: > 0 })
        {
            double total = 0;
            foreach (var d in dash)
            {
                if (d < 0)
                    total = double.NaN;
                total += d;
            }
            if (!(total > 0))
                dash = null;
        }

        var coords = path.Coords;
        var c = 0;
        _count = 0;
        double x = 0, y = 0;
        foreach (var verb in path.Verbs)
        {
            switch (verb)
            {
                case PathData.Move:
                    Finish(false, dash, style.DashPhase);
                    x = coords[c]; y = coords[c + 1]; c += 2;
                    Add(x, y);
                    break;
                case PathData.Line:
                    x = coords[c]; y = coords[c + 1]; c += 2;
                    Add(x, y);
                    break;
                case PathData.Cubic:
                {
                    double x1 = coords[c], y1 = coords[c + 1], x2 = coords[c + 2], y2 = coords[c + 3], x3 = coords[c + 4], y3 = coords[c + 5];
                    c += 6;
                    var d1 = Math.Sqrt(Sq(x - 2 * x1 + x2) + Sq(y - 2 * y1 + y2));
                    var d2 = Math.Sqrt(Sq(x1 - 2 * x2 + x3) + Sq(y1 - 2 * y2 + y3));
                    var n = Math.Clamp((int)Math.Ceiling(Math.Sqrt(0.75 * Math.Max(d1, d2) / tolerance)), 1, 500);
                    for (var i = 1; i <= n; i++)
                    {
                        var t = i / (double)n;
                        var u = 1 - t;
                        double b0 = u * u * u, b1 = 3 * u * u * t, b2 = 3 * u * t * t, b3 = t * t * t;
                        Add(b0 * x + b1 * x1 + b2 * x2 + b3 * x3, b0 * y + b1 * y1 + b2 * y2 + b3 * y3);
                    }
                    x = x3; y = y3;
                    break;
                }
                default:
                    if (_count > 0)
                    {
                        (x, y) = (_points[0], _points[1]);
                        Finish(true, dash, style.DashPhase);
                        // PDF: after a close the current point is the subpath's start; a following line starts there.
                        Add(x, y);
                    }
                    break;
            }
        }
        Finish(false, dash, style.DashPhase);

        static double Sq(double v) => v * v;
    }

    private void Add(double x, double y)
    {
        // Points that repeat have no direction.
        if (_count > 0 && Math.Abs(_points[_count * 2 - 2] - x) < 1e-9 && Math.Abs(_points[_count * 2 - 1] - y) < 1e-9)
            return;
        if (_count * 2 == _points.Length)
            Array.Resize(ref _points, _points.Length * 2);
        _points[_count * 2] = x;
        _points[_count * 2 + 1] = y;
        _count++;
    }

    private void Finish(bool closed, double[]? dash, double phase)
    {
        var n = _count;
        _count = 0;
        if (n == 0)
            return;
        var points = _points.AsSpan(0, n * 2);
        if (closed && n > 1 && Math.Abs(points[0] - points[^2]) < 1e-9 && Math.Abs(points[1] - points[^1]) < 1e-9)
        {
            n--;
            points = points[..(n * 2)];
        }
        if (n == 1)
        {
            // A point: round caps make a dot, square caps a square, butt caps nothing. Only a closed or
            // zero-length subpath gets here with one point; a lone move draws nothing.
            if (closed)
                Dot(points[0], points[1]);
            return;
        }

        if (dash is not null && Affordable(points, n, closed, dash))
        {
            Dashes(points, n, closed, dash, phase);
        }
        else if (closed)
        {
            Side(points, n, reverse: false, closed: true);
            _out.ClosePath();
            Side(points, n, reverse: true, closed: true);
            _out.ClosePath();
        }
        else
        {
            Open(points, n);
        }
    }

    private void Dot(double x, double y)
    {
        if (_cap == 1)
        {
            _first = true;
            Arc(x, y, _half, 0, Math.PI * 2);
            _out.ClosePath();
        }
        else if (_cap == 2)
        {
            _out.Rectangle(x - _half, y - _half, _half * 2, _half * 2);
        }
    }

    /// <summary>An open polyline: left side forward, end cap, right side backward, start cap.</summary>
    private void Open(ReadOnlySpan<double> points, int n)
    {
        _first = true;
        Side(points, n, reverse: false, closed: false);
        Cap(points[(n - 1) * 2], points[(n - 1) * 2 + 1], points[(n - 2) * 2], points[(n - 2) * 2 + 1]);
        Side(points, n, reverse: true, closed: false);
        Cap(points[0], points[1], points[2], points[3]);
        _out.ClosePath();
    }

    private void Emit(double x, double y)
    {
        if (_first)
        {
            _out.MoveTo(x, y);
            _first = false;
        }
        else
        {
            _out.LineTo(x, y);
        }
    }

    /// <summary>The offset polyline on the left of the direction of travel, with a join at every inner vertex.</summary>
    private void Side(ReadOnlySpan<double> points, int n, bool reverse, bool closed)
    {
        if (closed)
            _first = true;
        var segments = closed ? n : n - 1;
        double previousX = 0, previousY = 0;
        var hasPrevious = false;
        // For a closed polygon the join at the first vertex needs the direction of the last segment.
        if (closed)
        {
            Direction(points, n, reverse, segments - 1, out _, out _, out previousX, out previousY);
            hasPrevious = true;
        }
        for (var s = 0; s < segments; s++)
        {
            Direction(points, n, reverse, s, out var px, out var py, out var dx, out var dy);
            if (hasPrevious)
                Join(px, py, previousX, previousY, dx, dy);
            else
                Emit(px - dy * _half, py + dx * _half);
            (previousX, previousY, hasPrevious) = (dx, dy, true);
            if (!closed && s == segments - 1)
            {
                var end = Index(n, reverse, s + 1);
                Emit(points[end * 2] - dy * _half, points[end * 2 + 1] + dx * _half);
            }
        }
    }

    private static int Index(int n, bool reverse, int i)
    {
        i %= n;
        return reverse ? n - 1 - i : i;
    }

    /// <summary>Start point and unit direction of segment <paramref name="s"/> in the order of travel.</summary>
    private static void Direction(ReadOnlySpan<double> points, int n, bool reverse, int s, out double x, out double y, out double dx, out double dy)
    {
        var a = Index(n, reverse, s);
        var b = Index(n, reverse, s + 1);
        x = points[a * 2];
        y = points[a * 2 + 1];
        dx = points[b * 2] - x;
        dy = points[b * 2 + 1] - y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length > 0)
        {
            dx /= length;
            dy /= length;
        }
    }

    /// <summary>The left-side join at (x, y) between a segment arriving in direction d0 and one leaving in d1.</summary>
    private void Join(double x, double y, double d0x, double d0y, double d1x, double d1y)
    {
        var h = _half;
        double n0x = -d0y * h, n0y = d0x * h, n1x = -d1y * h, n1y = d1x * h;
        var cross = d0x * d1y - d0y * d1x;
        var dot = d0x * d1x + d0y * d1y;
        Emit(x + n0x, y + n0y);
        if (Math.Abs(cross) < 1e-9 && dot > 0)
            return; // straight on
        if (cross > 0)
        {
            // The path turns towards this side: the inner corner, through the vertex itself.
            Emit(x, y);
        }
        else if (_join == 1)
        {
            var sweep = -Math.Acos(Math.Clamp(dot, -1, 1));
            Arc(x, y, h, Math.Atan2(n0y, n0x), sweep, endpoints: false);
        }
        else if (_join == 0)
        {
            double mx = (n0x + n1x) / h, my = (n0y + n1y) / h;
            var length2 = mx * mx + my * my;
            if (length2 > 1e-12 && length2 * _miterLimit * _miterLimit >= 4)
            {
                var k = 2 * h / length2;
                Emit(x + mx * k, y + my * k);
            }
        }
        Emit(x + n1x, y + n1y);
    }

    /// <summary>The cap at (x, y), the end of a segment that comes from (fromX, fromY); the outline arrives on the left side.</summary>
    private void Cap(double x, double y, double fromX, double fromY)
    {
        if (_cap == 0)
            return;
        double dx = x - fromX, dy = y - fromY;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (!(length > 0))
            return;
        dx /= length;
        dy /= length;
        var h = _half;
        if (_cap == 1)
        {
            Arc(x, y, h, Math.Atan2(dx, -dy), -Math.PI, endpoints: false);
        }
        else
        {
            Emit(x - dy * h + dx * h, y + dx * h + dy * h);
            Emit(x + dy * h + dx * h, y - dx * h + dy * h);
        }
    }

    private void Arc(double cx, double cy, double radius, double start, double sweep, bool endpoints = true)
    {
        var steps = Math.Clamp((int)Math.Ceiling(Math.Abs(sweep) / _arcStep), 1, 256);
        var from = endpoints ? 0 : 1;
        var to = endpoints ? steps : steps - 1;
        for (var i = from; i <= to; i++)
        {
            var a = start + sweep * i / steps;
            Emit(cx + radius * Math.Cos(a), cy + radius * Math.Sin(a));
        }
    }

    // ---- Dashes --------------------------------------------------------------------------------------

    private bool Affordable(ReadOnlySpan<double> points, int n, bool closed, double[] pattern)
    {
        double cycle = 0, length = 0;
        foreach (var d in pattern)
            cycle += d;
        for (var i = closed ? 0 : 1; i < n; i++)
        {
            var from = i == 0 ? n - 1 : i - 1;
            double dx = points[i * 2] - points[from * 2], dy = points[i * 2 + 1] - points[from * 2 + 1];
            length += Math.Sqrt(dx * dx + dy * dy);
        }
        var dashes = length / cycle * pattern.Length;
        if (!(dashes <= _dashesLeft))
            return false;
        _dashesLeft -= dashes;
        return true;
    }

    private void Dashes(ReadOnlySpan<double> points, int n, bool closed, double[] pattern, double phase)
    {
        var index = 0;
        var on = true;
        var remaining = pattern[0];
        // The phase starts the pattern part-way in.
        double cycle = 0;
        foreach (var d in pattern)
            cycle += d;
        if ((pattern.Length & 1) != 0)
            cycle *= 2;
        phase = phase > 0 ? phase % cycle : 0;
        while (phase > 0)
        {
            if (phase >= remaining)
            {
                phase -= remaining;
                index = (index + 1) % pattern.Length;
                remaining = pattern[index];
                on = !on;
            }
            else
            {
                remaining -= phase;
                phase = 0;
            }
        }

        _dashCount = 0;
        if (on)
            AddDash(points[0], points[1]);
        var segments = closed ? n : n - 1;
        var guard = 0;
        for (var s = 0; s < segments; s++)
        {
            var a = s;
            var b = (s + 1) % n;
            double ax = points[a * 2], ay = points[a * 2 + 1], bx = points[b * 2], by = points[b * 2 + 1];
            var length = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            var position = 0.0;
            while (length - position > remaining)
            {
                position += remaining;
                var t = position / length;
                double px = ax + (bx - ax) * t, py = ay + (by - ay) * t;
                if (on)
                {
                    AddDash(px, py);
                    FlushDash();
                }
                else
                {
                    _dashCount = 0;
                    AddDash(px, py);
                }
                on = !on;
                index = (index + 1) % pattern.Length;
                remaining = pattern[index];
                if (remaining <= 0 && ++guard > 100_000)
                    return;
            }
            remaining -= length - position;
            if (on)
                AddDash(bx, by);
        }
        if (on)
            FlushDash();
    }

    private void AddDash(double x, double y)
    {
        if (_dashCount * 2 == _dash.Length)
            Array.Resize(ref _dash, _dash.Length * 2);
        _dash[_dashCount * 2] = x;
        _dash[_dashCount * 2 + 1] = y;
        _dashCount++;
    }

    private void FlushDash()
    {
        var n = _dashCount;
        _dashCount = 0;
        if (n == 0)
            return;
        var points = _dash.AsSpan(0, n * 2);
        // Drop repeated points (a dash that starts or ends exactly on a vertex).
        var kept = 1;
        for (var i = 1; i < n; i++)
        {
            if (Math.Abs(points[i * 2] - points[kept * 2 - 2]) < 1e-9 && Math.Abs(points[i * 2 + 1] - points[kept * 2 - 1]) < 1e-9)
                continue;
            points[kept * 2] = points[i * 2];
            points[kept * 2 + 1] = points[i * 2 + 1];
            kept++;
        }
        if (kept == 1)
        {
            if (_cap == 1)
                Dot(points[0], points[1]); // a zero-length dash with round caps is a dot
            return;
        }
        Open(points[..(kept * 2)], kept);
    }
}
