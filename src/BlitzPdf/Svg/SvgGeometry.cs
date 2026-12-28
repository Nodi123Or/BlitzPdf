using System.Globalization;

namespace BlitzPdf.Svg;

/// <summary>Affine transformation <c>[a b c d e f]</c>: x' = a·x + c·y + e, y' = b·x + d·y + f (as in SVG and PDF).</summary>
internal readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
{
    public static readonly Matrix Identity = new(1, 0, 0, 1, 0, 0);

    public bool IsIdentity => this == Identity;

    public static Matrix Translate(double x, double y) => new(1, 0, 0, 1, x, y);

    public static Matrix Scale(double x, double y) => new(x, 0, 0, y, 0, 0);

    public static Matrix Rotate(double degrees)
    {
        var r = degrees * Math.PI / 180;
        var (cos, sin) = (Math.Cos(r), Math.Sin(r));
        return new Matrix(cos, sin, -sin, cos, 0, 0);
    }

    /// <summary><paramref name="inner"/> first, then this.</summary>
    public Matrix Then(Matrix inner) => new(
        A * inner.A + C * inner.B,
        B * inner.A + D * inner.B,
        A * inner.C + C * inner.D,
        B * inner.C + D * inner.D,
        A * inner.E + C * inner.F + E,
        B * inner.E + D * inner.F + F);

    public (double X, double Y) Apply(double x, double y) => (A * x + C * y + E, B * x + D * y + F);

    /// <summary>How much lengths grow on average (for stroke widths when a path is flattened into another space).</summary>
    public double MeanScale => Math.Sqrt(Math.Abs(A * D - B * C));
}

/// <summary>Path geometry: moves, lines, cubic curves and closes (all other SVG commands are converted to these).</summary>
internal sealed class SvgPath
{
    public const byte Move = 0, Line = 1, Cubic = 2, Close = 3;

    private readonly List<byte> _ops = [];
    private readonly List<double> _coords = [];

    public IReadOnlyList<byte> Ops => _ops;
    public IReadOnlyList<double> Coords => _coords;
    public bool IsEmpty => _ops.Count == 0;

    public void MoveTo(double x, double y) { _ops.Add(Move); _coords.Add(x); _coords.Add(y); }
    public void LineTo(double x, double y) { _ops.Add(Line); _coords.Add(x); _coords.Add(y); }

    public void CubicTo(double x1, double y1, double x2, double y2, double x, double y)
    {
        _ops.Add(Cubic);
        _coords.Add(x1); _coords.Add(y1); _coords.Add(x2); _coords.Add(y2); _coords.Add(x); _coords.Add(y);
    }

    public void ClosePath() => _ops.Add(Close);

    /// <summary>Operations that end inside a segment of the source (an arc becomes several curves): not a place for a marker.</summary>
    private HashSet<int>? _joints;

    /// <summary>
    /// The points where markers go, with the angle (degrees) of the path there: halfway between the direction the path
    /// arrives in and the one it leaves in (SVG 2, 13.7.4).
    /// </summary>
    public List<(double X, double Y, double Angle)> Vertices()
    {
        var points = new List<(double X, double Y, double? In, double? Out)>();
        double x = 0, y = 0, startX = 0, startY = 0;
        var start = 0;
        double? arriving = null;
        var c = 0;
        for (var i = 0; i < _ops.Count; i++)
        {
            switch (_ops[i])
            {
                case Move:
                    (x, y) = (_coords[c], _coords[c + 1]);
                    (startX, startY) = (x, y);
                    start = points.Count;
                    points.Add((x, y, null, null));
                    arriving = null;
                    c += 2;
                    break;
                case Line:
                {
                    var (toX, toY) = (_coords[c], _coords[c + 1]);
                    var angle = Direction(x, y, toX, toY);
                    Leave(angle);
                    Arrive(toX, toY, angle);
                    c += 2;
                    break;
                }
                case Cubic:
                {
                    var (x1, y1, x2, y2, toX, toY) = (_coords[c], _coords[c + 1], _coords[c + 2], _coords[c + 3], _coords[c + 4], _coords[c + 5]);
                    if (points.Count > 0 && _joints?.Contains(i - 1) != true)
                        Leave(Direction(x, y, x1, y1) ?? Direction(x, y, x2, y2) ?? Direction(x, y, toX, toY));
                    var angle = Direction(x2, y2, toX, toY) ?? Direction(x1, y1, toX, toY) ?? Direction(x, y, toX, toY);
                    if (_joints?.Contains(i) == true)
                        (x, y, arriving) = (toX, toY, angle);
                    else
                        Arrive(toX, toY, angle);
                    c += 6;
                    break;
                }
                default:
                {
                    var angle = Direction(x, y, startX, startY) ?? arriving;
                    if (points.Count == 0)
                        break;
                    Leave(angle);
                    // The path closes: its first and last points are the same place with the same direction.
                    var first = points[start];
                    points[start] = first with { In = angle };
                    Arrive(startX, startY, angle);
                    points[^1] = points[^1] with { Out = first.Out };
                    break;
                }
            }
        }
        return [.. points.Select(p => (p.X, p.Y, Middle(p.In, p.Out)))];

        void Leave(double? angle)
        {
            // A segment without length has the direction of its neighbor.
            if (points.Count > 0 && points[^1].Out is null)
                points[^1] = points[^1] with { Out = angle ?? points[^1].In };
        }

        void Arrive(double toX, double toY, double? angle)
        {
            arriving = angle ?? arriving;
            (x, y) = (toX, toY);
            points.Add((x, y, arriving, null));
        }

        static double? Direction(double x1, double y1, double x2, double y2) =>
            Math.Abs(x2 - x1) < 1e-9 && Math.Abs(y2 - y1) < 1e-9 ? null : Math.Atan2(y2 - y1, x2 - x1) * 180 / Math.PI;

        static double Middle(double? arriving, double? leaving)
        {
            if (arriving is not { } a)
                return leaving ?? 0;
            if (leaving is not { } b)
                return a;
            var turn = (b - a) % 360;
            if (turn > 180)
                turn -= 360;
            else if (turn < -180)
                turn += 360;
            return a + turn / 2;
        }
    }

    /// <summary>Bounds of all points (control points included: never smaller than the shape).</summary>
    public (double X, double Y, double Width, double Height) Bounds()
    {
        if (_coords.Count == 0)
            return (0, 0, 0, 0);
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        for (var i = 0; i < _coords.Count; i += 2)
        {
            minX = Math.Min(minX, _coords[i]);
            maxX = Math.Max(maxX, _coords[i]);
            minY = Math.Min(minY, _coords[i + 1]);
            maxY = Math.Max(maxY, _coords[i + 1]);
        }
        return (minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>Appends this path to <paramref name="target"/>, transformed (Bézier curves stay exact under affine maps).</summary>
    public void AppendTo(SvgPath target, Matrix m)
    {
        var c = 0;
        foreach (var op in _ops)
        {
            switch (op)
            {
                case Move:
                {
                    var (x, y) = m.Apply(_coords[c], _coords[c + 1]);
                    target.MoveTo(x, y);
                    c += 2;
                    break;
                }
                case Line:
                {
                    var (x, y) = m.Apply(_coords[c], _coords[c + 1]);
                    target.LineTo(x, y);
                    c += 2;
                    break;
                }
                case Cubic:
                {
                    var (x1, y1) = m.Apply(_coords[c], _coords[c + 1]);
                    var (x2, y2) = m.Apply(_coords[c + 2], _coords[c + 3]);
                    var (x, y) = m.Apply(_coords[c + 4], _coords[c + 5]);
                    target.CubicTo(x1, y1, x2, y2, x, y);
                    c += 6;
                    break;
                }
                default:
                    target.ClosePath();
                    break;
            }
        }
    }

    // ---- Shapes ------------------------------------------------------------------------------------

    private const double Kappa = 0.5522847498307936; // 4/3·(√2 − 1): a quarter circle as one cubic curve

    public static SvgPath Rectangle(double x, double y, double w, double h, double rx, double ry)
    {
        var p = new SvgPath();
        rx = Math.Min(rx, w / 2);
        ry = Math.Min(ry, h / 2);
        if (rx <= 0 || ry <= 0)
        {
            p.MoveTo(x, y);
            p.LineTo(x + w, y);
            p.LineTo(x + w, y + h);
            p.LineTo(x, y + h);
            p.ClosePath();
            return p;
        }
        double kx = rx * Kappa, ky = ry * Kappa;
        p.MoveTo(x + rx, y);
        p.LineTo(x + w - rx, y);
        p.CubicTo(x + w - rx + kx, y, x + w, y + ry - ky, x + w, y + ry);
        p.LineTo(x + w, y + h - ry);
        p.CubicTo(x + w, y + h - ry + ky, x + w - rx + kx, y + h, x + w - rx, y + h);
        p.LineTo(x + rx, y + h);
        p.CubicTo(x + rx - kx, y + h, x, y + h - ry + ky, x, y + h - ry);
        p.LineTo(x, y + ry);
        p.CubicTo(x, y + ry - ky, x + rx - kx, y, x + rx, y);
        p.ClosePath();
        return p;
    }

    public static SvgPath Ellipse(double cx, double cy, double rx, double ry)
    {
        var p = new SvgPath();
        double kx = rx * Kappa, ky = ry * Kappa;
        p.MoveTo(cx + rx, cy);
        p.CubicTo(cx + rx, cy + ky, cx + kx, cy + ry, cx, cy + ry);
        p.CubicTo(cx - kx, cy + ry, cx - rx, cy + ky, cx - rx, cy);
        p.CubicTo(cx - rx, cy - ky, cx - kx, cy - ry, cx, cy - ry);
        p.CubicTo(cx + kx, cy - ry, cx + rx, cy - ky, cx + rx, cy);
        p.ClosePath();
        return p;
    }

    /// <summary>Polyline or polygon from a list of numbers (x,y pairs; an odd last number is ignored, as in SVG).</summary>
    public static SvgPath Poly(string? points, bool close)
    {
        var p = new SvgPath();
        var numbers = new List<double>();
        var scanner = new NumberScanner(points ?? "");
        while (scanner.TryNumber(out var v))
            numbers.Add(v);
        for (var i = 0; i + 1 < numbers.Count; i += 2)
        {
            if (i == 0)
                p.MoveTo(numbers[i], numbers[i + 1]);
            else
                p.LineTo(numbers[i], numbers[i + 1]);
        }
        if (close && numbers.Count >= 4)
            p.ClosePath();
        return p;
    }

    // ---- Path data ---------------------------------------------------------------------------------

    /// <summary>
    /// Parses SVG path data (all commands, absolute and relative; arcs and quadratic curves become cubic curves).
    /// As SVG requires, an error ends the path: everything before it is kept.
    /// </summary>
    public static SvgPath Parse(string? data)
    {
        var p = new SvgPath();
        if (string.IsNullOrEmpty(data))
            return p;
        var s = new NumberScanner(data);
        double x = 0, y = 0, startX = 0, startY = 0;
        double lastCtrlX = 0, lastCtrlY = 0; // reflection point for S/s and T/t
        var previous = ' ';
        var command = ' ';
        while (true)
        {
            s.SkipSeparators();
            if (s.AtEnd)
                break;
            var c = s.Peek;
            if (char.IsLetter(c))
            {
                command = c;
                s.Advance();
            }
            else if (command == ' ')
            {
                break; // numbers before the first command
            }
            else if (command is 'M')
            {
                command = 'L'; // further pairs after a move are lines
            }
            else if (command is 'm')
            {
                command = 'l';
            }
            else if (command is 'Z' or 'z')
            {
                break;
            }

            var relative = char.IsLower(command);
            double ox = relative ? x : 0, oy = relative ? y : 0;
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    if (!s.TryNumber(out var mx) || !s.TryNumber(out var my))
                        return p;
                    x = ox + mx;
                    y = oy + my;
                    startX = x;
                    startY = y;
                    p.MoveTo(x, y);
                    break;
                case 'L':
                    if (!s.TryNumber(out var lx) || !s.TryNumber(out var ly))
                        return p;
                    EnsureStart(p, x, y);
                    x = ox + lx;
                    y = oy + ly;
                    p.LineTo(x, y);
                    break;
                case 'H':
                    if (!s.TryNumber(out var hx))
                        return p;
                    EnsureStart(p, x, y);
                    x = ox + hx;
                    p.LineTo(x, y);
                    break;
                case 'V':
                    if (!s.TryNumber(out var vy))
                        return p;
                    EnsureStart(p, x, y);
                    y = oy + vy;
                    p.LineTo(x, y);
                    break;
                case 'C':
                {
                    if (!s.TryNumber(out var x1) || !s.TryNumber(out var y1) || !s.TryNumber(out var x2) || !s.TryNumber(out var y2)
                        || !s.TryNumber(out var cx) || !s.TryNumber(out var cy))
                        return p;
                    EnsureStart(p, x, y);
                    p.CubicTo(ox + x1, oy + y1, ox + x2, oy + y2, ox + cx, oy + cy);
                    (lastCtrlX, lastCtrlY) = (ox + x2, oy + y2);
                    (x, y) = (ox + cx, oy + cy);
                    break;
                }
                case 'S':
                {
                    if (!s.TryNumber(out var x2) || !s.TryNumber(out var y2) || !s.TryNumber(out var cx) || !s.TryNumber(out var cy))
                        return p;
                    EnsureStart(p, x, y);
                    var smooth = char.ToUpperInvariant(previous) is 'C' or 'S';
                    double x1 = smooth ? 2 * x - lastCtrlX : x, y1 = smooth ? 2 * y - lastCtrlY : y;
                    p.CubicTo(x1, y1, ox + x2, oy + y2, ox + cx, oy + cy);
                    (lastCtrlX, lastCtrlY) = (ox + x2, oy + y2);
                    (x, y) = (ox + cx, oy + cy);
                    break;
                }
                case 'Q':
                {
                    if (!s.TryNumber(out var qx) || !s.TryNumber(out var qy) || !s.TryNumber(out var cx) || !s.TryNumber(out var cy))
                        return p;
                    EnsureStart(p, x, y);
                    Quadratic(p, x, y, ox + qx, oy + qy, ox + cx, oy + cy);
                    (lastCtrlX, lastCtrlY) = (ox + qx, oy + qy);
                    (x, y) = (ox + cx, oy + cy);
                    break;
                }
                case 'T':
                {
                    if (!s.TryNumber(out var cx) || !s.TryNumber(out var cy))
                        return p;
                    EnsureStart(p, x, y);
                    var smooth = char.ToUpperInvariant(previous) is 'Q' or 'T';
                    double qx = smooth ? 2 * x - lastCtrlX : x, qy = smooth ? 2 * y - lastCtrlY : y;
                    Quadratic(p, x, y, qx, qy, ox + cx, oy + cy);
                    (lastCtrlX, lastCtrlY) = (qx, qy);
                    (x, y) = (ox + cx, oy + cy);
                    break;
                }
                case 'A':
                {
                    if (!s.TryNumber(out var rx) || !s.TryNumber(out var ry) || !s.TryNumber(out var rotation)
                        || !s.TryFlag(out var large) || !s.TryFlag(out var sweep) || !s.TryNumber(out var ax) || !s.TryNumber(out var ay))
                        return p;
                    EnsureStart(p, x, y);
                    Arc(p, x, y, rx, ry, rotation, large, sweep, ox + ax, oy + ay);
                    (x, y) = (ox + ax, oy + ay);
                    break;
                }
                case 'Z':
                    if (!p.IsEmpty)
                        p.ClosePath();
                    (x, y) = (startX, startY);
                    // After a close, a drawing command starts at the start point (a new subpath).
                    s.SkipSeparators();
                    if (!s.AtEnd && !char.IsLetter(s.Peek))
                        return p;
                    if (!s.AtEnd && char.ToUpperInvariant(s.Peek) != 'M' && char.ToUpperInvariant(s.Peek) != 'Z')
                        p.MoveTo(x, y);
                    break;
                default:
                    return p; // unknown command
            }
            previous = command;
        }
        return p;
    }

    private static void EnsureStart(SvgPath p, double x, double y)
    {
        if (p.IsEmpty)
            p.MoveTo(x, y);
    }

    private static void Quadratic(SvgPath p, double x0, double y0, double qx, double qy, double x, double y) =>
        p.CubicTo(x0 + 2.0 / 3 * (qx - x0), y0 + 2.0 / 3 * (qy - y0), x + 2.0 / 3 * (qx - x), y + 2.0 / 3 * (qy - y), x, y);

    /// <summary>Elliptical arc (SVG implementation notes, B.2.4: endpoint to center parameterization).</summary>
    public static void Arc(SvgPath p, double x1, double y1, double rx, double ry, double rotation, bool large, bool sweep, double x2, double y2)
    {
        if (x1 == x2 && y1 == y2)
            return;
        rx = Math.Abs(rx);
        ry = Math.Abs(ry);
        if (rx == 0 || ry == 0)
        {
            p.LineTo(x2, y2);
            return;
        }
        var phi = rotation * Math.PI / 180;
        var (cos, sin) = (Math.Cos(phi), Math.Sin(phi));
        var dx = (x1 - x2) / 2;
        var dy = (y1 - y2) / 2;
        var x1p = cos * dx + sin * dy;
        var y1p = -sin * dx + cos * dy;

        // Radii too small for the endpoints are scaled up.
        var lambda = x1p * x1p / (rx * rx) + y1p * y1p / (ry * ry);
        if (lambda > 1)
        {
            var root = Math.Sqrt(lambda);
            rx *= root;
            ry *= root;
        }
        var numerator = rx * rx * ry * ry - rx * rx * y1p * y1p - ry * ry * x1p * x1p;
        var denominator = rx * rx * y1p * y1p + ry * ry * x1p * x1p;
        var coefficient = denominator == 0 ? 0 : Math.Sqrt(Math.Max(0, numerator / denominator));
        if (large == sweep)
            coefficient = -coefficient;
        var cxp = coefficient * rx * y1p / ry;
        var cyp = -coefficient * ry * x1p / rx;
        var cx = cos * cxp - sin * cyp + (x1 + x2) / 2;
        var cy = sin * cxp + cos * cyp + (y1 + y2) / 2;

        var start = Angle(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry);
        var delta = Angle((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry);
        if (!sweep && delta > 0)
            delta -= 2 * Math.PI;
        else if (sweep && delta < 0)
            delta += 2 * Math.PI;

        var segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI / 2) - 1e-9));
        var step = delta / segments;
        var k = 4.0 / 3.0 * Math.Tan(step / 4);
        var a = start;
        for (var i = 0; i < segments; i++)
        {
            var b = a + step;
            var (cosA, sinA, cosB, sinB) = (Math.Cos(a), Math.Sin(a), Math.Cos(b), Math.Sin(b));
            // Points on the unrotated ellipse, then rotated and moved to the center.
            (double X, double Y) Point(double ex, double ey) => (cos * ex * rx - sin * ey * ry + cx, sin * ex * rx + cos * ey * ry + cy);
            var c1 = Point(cosA - k * sinA, sinA + k * cosA);
            var c2 = Point(cosB + k * sinB, sinB - k * cosB);
            var end = i == segments - 1 ? (x2, y2) : Point(cosB, sinB);
            p.CubicTo(c1.X, c1.Y, c2.X, c2.Y, end.Item1, end.Item2);
            if (i < segments - 1)
                (p._joints ??= []).Add(p._ops.Count - 1);
            a = b;
        }

        static double Angle(double ux, double uy, double vx, double vy)
        {
            var angle = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
            return angle;
        }
    }
}

/// <summary>Reads numbers from SVG attribute text: separators are whitespace and commas, and "1-2" or "0.5.5" are two numbers.</summary>
internal ref struct NumberScanner(ReadOnlySpan<char> text)
{
    private readonly ReadOnlySpan<char> _text = text;
    private int _pos;

    public readonly bool AtEnd => _pos >= _text.Length;

    public readonly char Peek => _text[_pos];

    public void Advance() => _pos++;

    public void SkipSeparators()
    {
        while (_pos < _text.Length && (_text[_pos] is ' ' or ',' or '\t' or '\n' or '\r' or '\f'))
            _pos++;
    }

    public bool TryNumber(out double value)
    {
        SkipSeparators();
        value = 0;
        var start = _pos;
        var i = _pos;
        if (i < _text.Length && _text[i] is '+' or '-')
            i++;
        var digits = false;
        while (i < _text.Length && char.IsAsciiDigit(_text[i])) { i++; digits = true; }
        if (i < _text.Length && _text[i] == '.')
        {
            i++;
            while (i < _text.Length && char.IsAsciiDigit(_text[i])) { i++; digits = true; }
        }
        if (!digits)
            return false;
        if (i < _text.Length && _text[i] is 'e' or 'E')
        {
            var e = i + 1;
            if (e < _text.Length && _text[e] is '+' or '-')
                e++;
            if (e < _text.Length && char.IsAsciiDigit(_text[e]))
            {
                while (e < _text.Length && char.IsAsciiDigit(_text[e]))
                    e++;
                i = e;
            }
        }
        if (!double.TryParse(_text[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
            return false;
        _pos = i;
        return true;
    }

    /// <summary>An arc flag: a single '0' or '1', which needs no separator after it.</summary>
    public bool TryFlag(out bool value)
    {
        SkipSeparators();
        value = false;
        if (_pos >= _text.Length || _text[_pos] is not ('0' or '1'))
            return false;
        value = _text[_pos] == '1';
        _pos++;
        return true;
    }
}
