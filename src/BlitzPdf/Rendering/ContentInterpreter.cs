using BlitzPdf.Fonts;

namespace BlitzPdf.Rendering;

/// <summary>
/// What a content stream draws, in terms a renderer implements. Paths and transformations arrive in user space with
/// the transformation to the output (pixels for a raster, points for SVG); state is saved and restored in pairs.
/// One call per drawing operation, never per pixel.
/// </summary>
internal abstract class RenderBackend
{
    /// <summary>Saves the clip (the interpreter keeps the rest of the graphics state itself).</summary>
    public abstract void Save();

    public abstract void Restore();

    /// <summary>Intersects the clip with a path.</summary>
    public abstract void Clip(PathData path, in Affine transform, bool evenOdd);

    public abstract void Fill(PathData path, in Affine transform, bool evenOdd, Color color, double alpha);

    public abstract void Stroke(PathData path, in Affine transform, in StrokeStyle style, Color color, double alpha);

    public virtual void FillAndStroke(PathData path, in Affine transform, bool evenOdd, Color fill, double fillAlpha,
        in StrokeStyle style, Color stroke, double strokeAlpha)
    {
        Fill(path, transform, evenOdd, fill, fillAlpha);
        Stroke(path, transform, style, stroke, strokeAlpha);
    }

    /// <summary>
    /// A run of glyphs on one baseline. Glyph i is its outline (font units, y up) scaled by
    /// <paramref name="fontSize"/> / unitsPerEm, moved right by <paramref name="offsets"/>[i], then transformed by
    /// <paramref name="textTransform"/>.
    /// </summary>
    public abstract void DrawGlyphs(GlyphOutlineCache font, double fontSize, in Affine textTransform,
        ReadOnlySpan<ushort> glyphs, ReadOnlySpan<double> offsets, Color color, double alpha);

    /// <summary>An image over the unit square of <paramref name="transform"/> (its top row at y = 1).</summary>
    public abstract void DrawImage(CapturedImage image, in Affine transform, double alpha);

    /// <summary>A shading over the whole clip; <paramref name="transform"/> maps the shading's space to the output.</summary>
    public abstract void PaintShading(CapturedShading shading, in Affine transform, double alpha);
}

/// <summary>
/// Interprets the content streams BlitzPdf writes (a known, closed subset of PDF: see <c>ContentStream</c>) and
/// drives a <see cref="RenderBackend"/>. Glyphs are two-byte glyph ids of embedded fonts (Identity-H).
/// </summary>
internal sealed class ContentInterpreter(PageCapture resources, RenderBackend backend)
{
    private struct GState
    {
        public Affine Ctm;
        public Color Fill, Stroke;
        public CapturedPattern? Pattern;
        public double FillAlpha, StrokeAlpha;
        public StrokeStyle Line;
        public GlyphOutlineCache? Font;
        public Pdf.EmbeddedFont? Codes;
        public double FontSize, CharSpacing;
    }

    private const int MaxFormDepth = 12;

    private GState _gs;
    private GState[] _stack = new GState[16];
    private int _depth;
    private readonly PathData _path = new();
    private int _pendingClip; // 0 = none, 1 = nonzero, 2 = even-odd
    private Affine _textMatrix = Affine.Identity;
    private Affine _lineMatrix = Affine.Identity;
    private int _formDepth;
    private Affine _base = Affine.Identity; // the coordinates the current stream started with: patterns lie in them

    // The operands of a text-showing operator: glyphs, and for each the adjustment (1/1000 em) that precedes it.
    private ushort[] _glyphs = new ushort[256];
    private double[] _adjust = new double[256];
    private double[] _offsets = new double[256];
    private int _glyphCount;
    private double _pendingAdjust;
    private double[] _arrayNumbers = new double[16];
    private int _arrayCount;

    /// <summary>Starts a page: default graphics state with <paramref name="baseTransform"/> from PDF page space to the output.</summary>
    public void Begin(in Affine baseTransform)
    {
        _gs = new GState
        {
            Ctm = baseTransform,
            Fill = Color.Black,
            Stroke = Color.Black,
            FillAlpha = 1,
            StrokeAlpha = 1,
            Line = new StrokeStyle { Width = 1, MiterLimit = 10 },
        };
        _base = baseTransform;
        _depth = 0;
        _path.Clear();
        _pendingClip = 0;
        _formDepth = 0;
    }

    public void Run(ReadOnlySpan<byte> s)
    {
        Span<double> nums = stackalloc double[12];
        var n = 0;
        ReadOnlySpan<byte> name = default;
        var inArray = false;
        var i = 0;
        while (i < s.Length)
        {
            var b = s[i];
            if (b <= 32)
            {
                i++;
                continue;
            }
            if (b is >= (byte)'0' and <= (byte)'9' or (byte)'-' or (byte)'.' or (byte)'+')
            {
                var v = ParseNumber(s, ref i);
                if (inArray)
                {
                    _pendingAdjust += v;
                    if (_arrayCount == _arrayNumbers.Length)
                        Array.Resize(ref _arrayNumbers, _arrayCount * 2);
                    _arrayNumbers[_arrayCount++] = v;
                }
                else if (n < nums.Length)
                {
                    nums[n++] = v;
                }
                continue;
            }

            switch (b)
            {
                case (byte)'/':
                {
                    var start = ++i;
                    while (i < s.Length && !IsDelimiter(s[i]))
                        i++;
                    name = s[start..i];
                    continue;
                }
                case (byte)'(':
                    if (!inArray)
                        BeginString();
                    i = ReadLiteralString(s, i + 1);
                    continue;
                case (byte)'<':
                    if (i + 1 < s.Length && s[i + 1] == (byte)'<')
                    {
                        i += 2; // a dictionary (not written by BlitzPdf): its tokens are skipped as operands
                        continue;
                    }
                    if (!inArray)
                        BeginString();
                    i = ReadHexString(s, i + 1);
                    continue;
                case (byte)'>':
                    i++;
                    continue;
                case (byte)'[':
                    inArray = true;
                    BeginString();
                    _arrayCount = 0;
                    i++;
                    continue;
                case (byte)']':
                    inArray = false;
                    i++;
                    continue;
                case (byte)'%':
                    while (i < s.Length && s[i] != (byte)'\n' && s[i] != (byte)'\r')
                        i++;
                    continue;
            }

            // An operator: letters, with * ' " as part of some names.
            var opStart = i;
            while (i < s.Length && !IsDelimiter(s[i]))
                i++;
            if (i == opStart)
            {
                i++; // a stray delimiter
                continue;
            }
            var op = s[opStart..i];
            var code = op.Length switch
            {
                1 => op[0],
                2 => op[0] | op[1] << 8,
                3 => op[0] | op[1] << 8 | op[2] << 16,
                _ => 0,
            };
            Execute(code, nums[..n], name);
            n = 0;
        }
    }

    private static bool IsDelimiter(byte b) =>
        b <= 32 || b is (byte)'/' or (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'%';

    private static ReadOnlySpan<double> NegativePowers =>
        [1, 1e-1, 1e-2, 1e-3, 1e-4, 1e-5, 1e-6, 1e-7, 1e-8, 1e-9, 1e-10, 1e-11, 1e-12, 1e-13, 1e-14, 1e-15];

    private static double ParseNumber(ReadOnlySpan<byte> s, ref int i)
    {
        var negative = false;
        if (s[i] == (byte)'-')
        {
            negative = true;
            i++;
        }
        else if (s[i] == (byte)'+')
        {
            i++;
        }
        double value = 0;
        while (i < s.Length && (uint)(s[i] - '0') <= 9)
            value = value * 10 + (s[i++] - '0');
        if (i < s.Length && s[i] == (byte)'.')
        {
            i++;
            long fraction = 0;
            var digits = 0;
            while (i < s.Length && (uint)(s[i] - '0') <= 9)
            {
                if (digits < 15)
                {
                    fraction = fraction * 10 + (s[i] - '0');
                    digits++;
                }
                i++;
            }
            value += fraction * NegativePowers[digits];
        }
        return negative ? -value : value;
    }

    // ---- Strings (glyph ids, two bytes each) -------------------------------------------------------

    private bool _hasHighByte;
    private int _highByte;

    private void BeginString()
    {
        _glyphCount = 0;
        _pendingAdjust = 0;
        _hasHighByte = false;
    }

    private void AddByte(int value)
    {
        if (!_hasHighByte)
        {
            _highByte = value;
            _hasHighByte = true;
            return;
        }
        _hasHighByte = false;
        if (_glyphCount == _glyphs.Length)
        {
            Array.Resize(ref _glyphs, _glyphCount * 2);
            Array.Resize(ref _adjust, _glyphCount * 2);
        }
        _glyphs[_glyphCount] = (ushort)(_highByte << 8 | value);
        _adjust[_glyphCount] = _pendingAdjust;
        _pendingAdjust = 0;
        _glyphCount++;
    }

    private int ReadLiteralString(ReadOnlySpan<byte> s, int i)
    {
        _hasHighByte = false;
        var nesting = 0;
        while (i < s.Length)
        {
            var b = s[i++];
            switch (b)
            {
                case (byte)')':
                    if (nesting == 0)
                        return i;
                    nesting--;
                    AddByte(b);
                    break;
                case (byte)'(':
                    nesting++;
                    AddByte(b);
                    break;
                case (byte)'\\':
                {
                    if (i >= s.Length)
                        return i;
                    var e = s[i++];
                    switch (e)
                    {
                        case (byte)'n': AddByte('\n'); break;
                        case (byte)'r': AddByte('\r'); break;
                        case (byte)'t': AddByte('\t'); break;
                        case (byte)'b': AddByte('\b'); break;
                        case (byte)'f': AddByte('\f'); break;
                        case (byte)'\r':
                            if (i < s.Length && s[i] == (byte)'\n')
                                i++;
                            break;
                        case (byte)'\n':
                            break;
                        case >= (byte)'0' and <= (byte)'7':
                        {
                            var value = e - '0';
                            for (var k = 0; k < 2 && i < s.Length && s[i] is >= (byte)'0' and <= (byte)'7'; k++)
                                value = value * 8 + (s[i++] - '0');
                            AddByte(value & 0xFF);
                            break;
                        }
                        default: AddByte(e); break;
                    }
                    break;
                }
                default:
                    AddByte(b);
                    break;
            }
        }
        return i;
    }

    private int ReadHexString(ReadOnlySpan<byte> s, int i)
    {
        _hasHighByte = false;
        var high = -1;
        while (i < s.Length)
        {
            var b = s[i++];
            if (b == (byte)'>')
                break;
            int digit;
            if ((uint)(b - '0') <= 9) digit = b - '0';
            else if ((uint)((b | 0x20) - 'a') <= 5) digit = (b | 0x20) - 'a' + 10;
            else continue;
            if (high < 0)
            {
                high = digit;
            }
            else
            {
                AddByte(high << 4 | digit);
                high = -1;
            }
        }
        if (high >= 0)
            AddByte(high << 4);
        return i;
    }

    // ---- Operators ---------------------------------------------------------------------------------

    private const int OpQ = 'q', OpBigQ = 'Q', OpCm = 'c' | 'm' << 8, OpW = 'w', OpBigJ = 'J', OpJ = 'j', OpBigM = 'M', OpD = 'd',
        OpRg = 'r' | 'g' << 8, OpBigRg = 'R' | 'G' << 8, OpG = 'g', OpBigG = 'G', OpRe = 'r' | 'e' << 8, OpM = 'm', OpL = 'l', OpC = 'c',
        OpH = 'h', OpF = 'f', OpBigF = 'F', OpFStar = 'f' | '*' << 8, OpBigS = 'S', OpS = 's', OpBigB = 'B', OpBigBStar = 'B' | '*' << 8,
        OpB = 'b', OpBStar = 'b' | '*' << 8, OpN = 'n', OpBigW = 'W', OpBigWStar = 'W' | '*' << 8, OpBt = 'B' | 'T' << 8,
        OpEt = 'E' | 'T' << 8, OpTf = 'T' | 'f' << 8, OpTm = 'T' | 'm' << 8, OpTd = 'T' | 'd' << 8, OpTc = 'T' | 'c' << 8,
        OpTw = 'T' | 'w' << 8, OpTj = 'T' | 'j' << 8, OpBigTj = 'T' | 'J' << 8, OpDo = 'D' | 'o' << 8, OpGs = 'g' | 's' << 8,
        OpScn = 's' | 'c' << 8 | 'n' << 16, OpSh = 's' | 'h' << 8, OpV = 'v', OpY = 'y';

    private void Execute(int op, ReadOnlySpan<double> a, ReadOnlySpan<byte> name)
    {
        switch (op)
        {
            case OpRe when a.Length >= 4:
                _path.Rectangle(a[0], a[1], a[2], a[3]);
                break;
            case OpF or OpBigF:
                Paint(fill: true, stroke: false, evenOdd: false, close: false);
                break;
            case OpRg when a.Length >= 3:
                _gs.Fill = ToColor(a[0], a[1], a[2]);
                _gs.Pattern = null;
                break;
            case OpQ:
                if (_depth == _stack.Length)
                    Array.Resize(ref _stack, _depth * 2);
                _stack[_depth++] = _gs;
                backend.Save();
                break;
            case OpBigQ:
                if (_depth > 0)
                {
                    _gs = _stack[--_depth];
                    backend.Restore();
                }
                break;
            case OpCm when a.Length >= 6:
                _gs.Ctm = new Affine(a[0], a[1], a[2], a[3], a[4], a[5]).Then(_gs.Ctm);
                break;
            case OpM when a.Length >= 2:
                _path.MoveTo(a[0], a[1]);
                break;
            case OpL when a.Length >= 2:
                _path.LineTo(a[0], a[1]);
                break;
            case OpC when a.Length >= 6:
                _path.CurveTo(a[0], a[1], a[2], a[3], a[4], a[5]);
                break;
            case OpV when a.Length >= 4:
            {
                // The first control point is the current point: the path's last coordinates.
                var c = _path.Coords;
                if (c.Length >= 2)
                    _path.CurveTo(c[^2], c[^1], a[0], a[1], a[2], a[3]);
                break;
            }
            case OpY when a.Length >= 4:
                _path.CurveTo(a[0], a[1], a[2], a[3], a[2], a[3]);
                break;
            case OpH:
                _path.ClosePath();
                break;
            case OpFStar:
                Paint(true, false, true, false);
                break;
            case OpBigS:
                Paint(false, true, false, false);
                break;
            case OpS:
                Paint(false, true, false, true);
                break;
            case OpBigB:
                Paint(true, true, false, false);
                break;
            case OpBigBStar:
                Paint(true, true, true, false);
                break;
            case OpB:
                Paint(true, true, false, true);
                break;
            case OpBStar:
                Paint(true, true, true, true);
                break;
            case OpN:
                Paint(false, false, false, false);
                break;
            case OpBigW:
                _pendingClip = 1;
                break;
            case OpBigWStar:
                _pendingClip = 2;
                break;
            case OpW when a.Length >= 1:
                _gs.Line.Width = a[0];
                break;
            case OpBigJ when a.Length >= 1:
                _gs.Line.Cap = (int)a[0];
                break;
            case OpJ when a.Length >= 1:
                _gs.Line.Join = (int)a[0];
                break;
            case OpBigM when a.Length >= 1:
                _gs.Line.MiterLimit = a[0];
                break;
            case OpD:
                _gs.Line.Dash = _arrayCount > 0 ? _arrayNumbers.AsSpan(0, _arrayCount).ToArray() : null;
                _gs.Line.DashPhase = a.Length >= 1 ? a[0] : 0;
                _arrayCount = 0;
                break;
            case OpBigRg when a.Length >= 3:
                _gs.Stroke = ToColor(a[0], a[1], a[2]);
                break;
            case OpG when a.Length >= 1:
                _gs.Fill = ToColor(a[0], a[0], a[0]);
                _gs.Pattern = null;
                break;
            case OpScn:
                _gs.Pattern = resources.Pattern(name);
                break;
            case OpBigG when a.Length >= 1:
                _gs.Stroke = ToColor(a[0], a[0], a[0]);
                break;
            case OpBt:
                _textMatrix = _lineMatrix = Affine.Identity;
                break;
            case OpEt:
                break;
            case OpTf when a.Length >= 1:
                (_gs.Font, _gs.Codes) = resources.Font(name);
                _gs.FontSize = a[0];
                break;
            case OpTm when a.Length >= 6:
                _textMatrix = _lineMatrix = new Affine(a[0], a[1], a[2], a[3], a[4], a[5]);
                break;
            case OpTd when a.Length >= 2:
                _textMatrix = _lineMatrix = new Affine(1, 0, 0, 1, a[0], a[1]).Then(_lineMatrix);
                break;
            case OpTc when a.Length >= 1:
                _gs.CharSpacing = a[0];
                break;
            case OpTw:
                break; // word spacing applies to the one-byte code 32 only, which two-byte glyph ids never are
            case OpTj or OpBigTj:
                ShowGlyphs();
                break;
            case OpDo:
                DrawXObject(name);
                break;
            case OpGs:
                if (resources.AlphaState(name, out var fillAlpha, out var strokeAlpha))
                {
                    // A negative value leaves that opacity as it is (states that set only one of them).
                    if (fillAlpha >= 0)
                        _gs.FillAlpha = fillAlpha;
                    if (strokeAlpha >= 0)
                        _gs.StrokeAlpha = strokeAlpha;
                }
                break;
            case OpSh:
                if (resources.Shading(name) is { } shading)
                    backend.PaintShading(shading, _gs.Ctm, _gs.FillAlpha);
                break;
        }
    }

    private static Color ToColor(double r, double g, double b) => new(Channel(r), Channel(g), Channel(b));

    private static byte Channel(double v) => (byte)Math.Clamp((int)(v * 255 + 0.5), 0, 255);

    private void Paint(bool fill, bool stroke, bool evenOdd, bool close)
    {
        if (close)
            _path.ClosePath();
        if (fill && _gs.Pattern is { } pattern && !_path.IsEmpty)
        {
            FillWithPattern(pattern, evenOdd); // BlitzPdf neither strokes nor clips with the same path
            return;
        }
        if (!_path.IsEmpty)
        {
            if (fill && stroke)
                backend.FillAndStroke(_path, _gs.Ctm, evenOdd, _gs.Fill, _gs.FillAlpha, _gs.Line, _gs.Stroke, _gs.StrokeAlpha);
            else if (fill)
                backend.Fill(_path, _gs.Ctm, evenOdd, _gs.Fill, _gs.FillAlpha);
            else if (stroke)
                backend.Stroke(_path, _gs.Ctm, _gs.Line, _gs.Stroke, _gs.StrokeAlpha);
            if (_pendingClip != 0)
                backend.Clip(_path, _gs.Ctm, _pendingClip == 2);
        }
        _pendingClip = 0;
        _path.Clear();
    }

    private void ShowGlyphs()
    {
        var count = _glyphCount;
        var trailing = _pendingAdjust;
        _glyphCount = 0;
        _pendingAdjust = 0;
        _arrayCount = 0;
        if (_gs.Font is not { } font)
            return;

        if (_offsets.Length < count)
            _offsets = new double[_glyphs.Length];
        var size = _gs.FontSize;
        var face = font.Face;
        var unit = size / face.UnitsPerEm;
        var thousandth = size / 1000;
        var spacing = _gs.CharSpacing;
        var x = 0.0;
        for (var i = 0; i < count; i++)
        {
            x -= _adjust[i] * thousandth;
            _offsets[i] = x;
            if (_glyphs[i] >= face.NumGlyphs)
                _glyphs[i] = _gs.Codes!.GlyphOf(_glyphs[i]);
            x += face.GetAdvance(_glyphs[i]) * unit + spacing;
        }
        x -= trailing * thousandth;

        if (face.Colors is { } colors)
        {
            // Emoji are empty glyphs in the text; their drawing follows as a form.
            var kept = 0;
            for (var i = 0; i < count; i++)
            {
                if (colors.Contains(_glyphs[i]))
                    continue;
                (_glyphs[kept], _offsets[kept]) = (_glyphs[i], _offsets[i]);
                kept++;
            }
            count = kept;
        }

        if (count > 0 && _gs.FillAlpha > 0)
            backend.DrawGlyphs(font, size, _textMatrix.Then(_gs.Ctm), _glyphs.AsSpan(0, count), _offsets.AsSpan(0, count), _gs.Fill, _gs.FillAlpha);
        _textMatrix = new Affine(1, 0, 0, 1, x, 0).Then(_textMatrix);
    }

    private void DrawXObject(ReadOnlySpan<byte> name)
    {
        if (resources.Image(name) is { } image)
        {
            if (_gs.FillAlpha > 0)
                backend.DrawImage(image, _gs.Ctm, _gs.FillAlpha);
            return;
        }
        if (resources.Form(name) is not { } form || _formDepth >= MaxFormDepth)
            return;

        Draw(form);
    }

    private const int MaxTiles = 1_000_000;

    /// <summary>Draws the tiles that touch the path, clipped to it.</summary>
    private void FillWithPattern(CapturedPattern pattern, bool evenOdd)
    {
        var saved = _gs;
        var place = pattern.Matrix.Then(_base);
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        var determinant = place.A * place.D - place.B * place.C;
        var coords = _path.Coords;
        for (var i = 0; i + 1 < coords.Length; i += 2)
        {
            // The point in the coordinates of the tiles.
            var dx = _gs.Ctm.X(coords[i], coords[i + 1]) - place.E;
            var dy = _gs.Ctm.Y(coords[i], coords[i + 1]) - place.F;
            var x = (dx * place.D - dy * place.C) / determinant;
            var y = (dy * place.A - dx * place.B) / determinant;
            (minX, maxX) = (Math.Min(minX, x), Math.Max(maxX, x));
            (minY, maxY) = (Math.Min(minY, y), Math.Max(maxY, y));
        }
        backend.Save();
        backend.Clip(_path, _gs.Ctm, evenOdd);
        _path.Clear();
        _pendingClip = 0;
        var tile = pattern.Tile;
        var (firstX, lastX) = (Math.Floor(minX / tile.Width + 1e-6), Math.Ceiling(maxX / tile.Width - 1e-6));
        var (firstY, lastY) = (Math.Floor(minY / tile.Height + 1e-6), Math.Ceiling(maxY / tile.Height - 1e-6));
        if (_formDepth < MaxFormDepth && (lastX - firstX) * (lastY - firstY) <= MaxTiles)
        {
            for (var row = firstY; row < lastY; row++)
            {
                for (var column = firstX; column < lastX; column++)
                {
                    _gs = new GState
                    {
                        Ctm = new Affine(1, 0, 0, 1, column * tile.Width, row * tile.Height).Then(place),
                        Fill = Color.Black,
                        Stroke = Color.Black,
                        FillAlpha = 1,
                        StrokeAlpha = 1,
                        Line = new StrokeStyle { Width = 1, MiterLimit = 10 },
                    };
                    Draw(tile);
                }
            }
        }
        backend.Restore();
        _gs = saved;
    }

    /// <summary>Draws a form or the tile of a pattern in a copy of the graphics state, clipped to its bounding box.</summary>
    private void Draw(CapturedForm form)
    {
        var saved = _gs;
        var savedBase = _base;
        _base = _gs.Ctm;
        _gs.Pattern = null;
        var savedDepth = _depth;
        var (savedText, savedLine) = (_textMatrix, _lineMatrix);
        backend.Save();
        _path.Clear();
        _path.Rectangle(0, 0, form.Width, form.Height);
        backend.Clip(_path, _gs.Ctm, false);
        _path.Clear();
        _formDepth++;
        Run(form.Content);
        _formDepth--;
        // Unbalanced q in the form (never written by BlitzPdf) must not leak into the page.
        while (_depth > savedDepth)
        {
            _depth--;
            backend.Restore();
        }
        backend.Restore();
        _gs = saved;
        _base = savedBase;
        (_textMatrix, _lineMatrix) = (savedText, savedLine);
        _path.Clear();
        _pendingClip = 0;
    }
}
