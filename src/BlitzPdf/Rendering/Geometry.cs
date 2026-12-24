namespace BlitzPdf.Rendering;

/// <summary>
/// An affine transformation in the PDF convention: a point (x, y) maps to (a·x + c·y + e, b·x + d·y + f).
/// </summary>
internal readonly struct Affine(double a, double b, double c, double d, double e, double f)
{
    public readonly double A = a, B = b, C = c, D = d, E = e, F = f;

    public static readonly Affine Identity = new(1, 0, 0, 1, 0, 0);

    /// <summary>This transformation applied first, then <paramref name="next"/> (PDF: <c>this × next</c>).</summary>
    public Affine Then(in Affine next) => new(
        A * next.A + B * next.C, A * next.B + B * next.D,
        C * next.A + D * next.C, C * next.B + D * next.D,
        E * next.A + F * next.C + next.E, E * next.B + F * next.D + next.F);

    public double X(double x, double y) => A * x + C * y + E;

    public double Y(double x, double y) => B * x + D * y + F;

    public double Determinant => A * D - B * C;

    public bool IsIdentity => A == 1 && B == 0 && C == 0 && D == 1 && E == 0 && F == 0;

    /// <summary>Whether axis-aligned rectangles stay axis-aligned (no rotation other than by quarter turns, no skew).</summary>
    public bool KeepsRectangles => (B == 0 && C == 0) || (A == 0 && D == 0);

    /// <summary>The mean scale factor (square root of the area scale): converts a tolerance in pixels to user units.</summary>
    public double MeanScale => Math.Sqrt(Math.Abs(Determinant));

    public bool TryInvert(out Affine inverse)
    {
        var det = Determinant;
        if (Math.Abs(det) < 1e-18 || double.IsNaN(det))
        {
            inverse = Identity;
            return false;
        }
        var i = 1 / det;
        inverse = new Affine(D * i, -B * i, -C * i, A * i, (C * F - D * E) * i, (B * E - A * F) * i);
        return true;
    }
}

/// <summary>
/// A path in user space: verbs and coordinates in two growing arrays that are reused from one path to the next.
/// </summary>
internal sealed class PathData
{
    public const byte Move = 0, Line = 1, Cubic = 2, Close = 3;

    private byte[] _verbs = new byte[64];
    private double[] _coords = new double[256];
    private int _verbCount;
    private int _coordCount;
    private bool _onlyRectangle;
    private double _startX, _startY, _x, _y;

    public ReadOnlySpan<byte> Verbs => _verbs.AsSpan(0, _verbCount);

    public ReadOnlySpan<double> Coords => _coords.AsSpan(0, _coordCount);

    public bool IsEmpty => _verbCount == 0;

    /// <summary>The path is exactly one rectangle added with <see cref="Rectangle"/> (x, y, width, height in the first coordinates).</summary>
    public bool IsRectangle => _onlyRectangle;

    public (double X, double Y, double Width, double Height) RectangleBounds =>
        (_coords[0], _coords[1], _coords[2] - _coords[0], _coords[5] - _coords[1]);

    public void Clear()
    {
        _verbCount = 0;
        _coordCount = 0;
        _onlyRectangle = false;
    }

    private void Reserve(int verbs, int coords)
    {
        if (_verbCount + verbs > _verbs.Length)
            Array.Resize(ref _verbs, Math.Max(_verbs.Length * 2, _verbCount + verbs));
        if (_coordCount + coords > _coords.Length)
            Array.Resize(ref _coords, Math.Max(_coords.Length * 2, _coordCount + coords));
    }

    public void MoveTo(double x, double y)
    {
        Reserve(1, 2);
        _verbs[_verbCount++] = Move;
        _coords[_coordCount++] = x;
        _coords[_coordCount++] = y;
        (_startX, _startY, _x, _y) = (x, y, x, y);
        _onlyRectangle = false;
    }

    public void LineTo(double x, double y)
    {
        if (_verbCount == 0)
        {
            MoveTo(x, y);
            return;
        }
        Reserve(1, 2);
        _verbs[_verbCount++] = Line;
        _coords[_coordCount++] = x;
        _coords[_coordCount++] = y;
        (_x, _y) = (x, y);
        _onlyRectangle = false;
    }

    public void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        if (_verbCount == 0)
            MoveTo(x1, y1);
        Reserve(1, 6);
        _verbs[_verbCount++] = Cubic;
        var c = _coords;
        var n = _coordCount;
        c[n] = x1; c[n + 1] = y1; c[n + 2] = x2; c[n + 3] = y2; c[n + 4] = x3; c[n + 5] = y3;
        _coordCount = n + 6;
        (_x, _y) = (x3, y3);
        _onlyRectangle = false;
    }

    public void ClosePath()
    {
        if (_verbCount == 0 || _verbs[_verbCount - 1] == Close)
            return;
        Reserve(1, 0);
        _verbs[_verbCount++] = Close;
        (_x, _y) = (_startX, _startY);
        _onlyRectangle = false;
    }

    public void Rectangle(double x, double y, double width, double height)
    {
        var first = _verbCount == 0;
        Reserve(5, 8);
        var v = _verbs;
        var n = _verbCount;
        v[n] = Move; v[n + 1] = Line; v[n + 2] = Line; v[n + 3] = Line; v[n + 4] = Close;
        _verbCount = n + 5;
        var c = _coords;
        var k = _coordCount;
        c[k] = x; c[k + 1] = y;
        c[k + 2] = x + width; c[k + 3] = y;
        c[k + 4] = x + width; c[k + 5] = y + height;
        c[k + 6] = x; c[k + 7] = y + height;
        _coordCount = k + 8;
        (_startX, _startY, _x, _y) = (x, y, x, y);
        _onlyRectangle = first;
    }
}

/// <summary>How a stroke is drawn (line width in user units, PDF codes for cap and join).</summary>
internal struct StrokeStyle
{
    public double Width;

    /// <summary>0 = butt, 1 = round, 2 = projecting square.</summary>
    public int Cap;

    /// <summary>0 = miter, 1 = round, 2 = bevel.</summary>
    public int Join;

    public double MiterLimit;

    /// <summary>Dash lengths (on, off, …); null or empty = solid.</summary>
    public double[]? Dash;

    public double DashPhase;
}
