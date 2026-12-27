using System.Text;

namespace BlitzPdf.Pdf;

/// <summary>
/// Builds the content of a single page (content stream, ISO 32000-1, chapters 8 and 9).
/// Coordinates are in the PDF system: unit = 1 pt (1/72 inch), origin at the BOTTOM LEFT.
/// Conversion from layout coordinates (top left) is done by the layout layer.
/// </summary>
internal sealed class ContentStream : IDisposable
{
    private readonly ByteBuffer _b;

    // The fill color and font last written, so that setting the same one again writes nothing (a table cell sets
    // them for every text). Unknown at the start and after Q, which restores whatever was set before the matching q.
    private Color _fillColor;
    private bool _fillColorKnown;
    private PdfFontResource? _font;
    private double _fontSize;

    // Opacity of fills and strokes (255 = opaque), with the values saved by q, so that it is always known:
    // an opaque document then never writes a graphics state.
    private byte _fillAlpha = 255;
    private byte _strokeAlpha = 255;
    private ushort[] _alphaStack = new ushort[16];
    private int _depth;

    public ContentStream(int initialCapacity = 16 * 1024) => _b = new ByteBuffer(initialCapacity);

    /// <summary>The document whose resources (graphics states for opacity) this content uses; without it colors are opaque.</summary>
    public PdfDocumentWriter? Resources { get; set; }

    public ReadOnlySpan<byte> Bytes => _b.WrittenSpan;

    public int Length => _b.Length;

    public void Clear()
    {
        _b.Clear();
        ForgetState();
        _fillAlpha = _strokeAlpha = 255;
        _depth = 0;
    }

    /// <summary>Appends already written content (e.g. a part that was drawn aside while measuring).</summary>
    public void Append(ReadOnlySpan<byte> content)
    {
        _b.Write(content);
        ForgetState();
    }

    private void ForgetState()
    {
        _fillColorKnown = false;
        _font = null;
    }

    public void Dispose() => _b.Dispose();

    // ---- Marked content (tagged PDF; used only by Pdf/StructureTree.cs) -------------------------

    /// <summary>Where the open <c>/Artifact</c> sequence of this stream starts, or -1 (see <see cref="StructureBuilder"/>).</summary>
    internal int ArtifactStart = -1;

    /// <summary>Length of the operator that opened the artifact sequence at <see cref="ArtifactStart"/>.</summary>
    internal int ArtifactOpenLength;

    /// <summary>Writes operators as they are (marked-content operators do not touch the graphics state).</summary>
    internal void Raw(ReadOnlySpan<byte> operators) => _b.Write(operators);

    /// <summary><c>/Tag &lt;&lt;/MCID n&gt;&gt; BDC</c>.</summary>
    internal void BeginMarkedContent(string tag, int mcid)
    {
        _b.Write((byte)'/');
        _b.WriteAscii(tag);
        _b.Write("<</MCID "u8);
        _b.WriteInt(mcid);
        _b.Write(">>BDC\n"u8);
    }

    /// <summary>Drops everything written after <paramref name="length"/> (only marked-content operators are ever dropped).</summary>
    internal void Truncate(int length) => _b.Truncate(length);

    // ---- Graphics state ------------------------------------------------------------------------

    public void SaveState()
    {
        _b.Write("q\n"u8);
        if (_depth == _alphaStack.Length)
            Array.Resize(ref _alphaStack, _depth * 2);
        _alphaStack[_depth++] = (ushort)(_fillAlpha << 8 | _strokeAlpha);
    }

    public void RestoreState()
    {
        _b.Write("Q\n"u8);
        ForgetState();
        if (_depth > 0)
        {
            var saved = _alphaStack[--_depth];
            _fillAlpha = (byte)(saved >> 8);
            _strokeAlpha = (byte)saved;
        }
    }

    /// <summary>Concatenates a transformation onto the CTM (<c>a b c d e f cm</c>).</summary>
    public void Transform(double a, double b, double c, double d, double e, double f)
    {
        Factor(a); Factor(b); Factor(c); Factor(d); Real(e); Real(f);
        _b.Write("cm\n"u8);
    }

    /// <summary>A scale or rotation: it multiplies large coordinates, so a small one keeps more than three decimals.</summary>
    private void Factor(double value)
    {
        _b.WriteFactor(value);
        _b.Write((byte)' ');
    }

    public void SetLineWidth(double width)
    {
        Real(width);
        _b.Write("w\n"u8);
    }

    /// <summary>0 = butt, 1 = round, 2 = projecting square.</summary>
    public void SetLineCap(int cap)
    {
        _b.WriteInt(cap);
        _b.Write(" J\n"u8);
    }

    /// <summary>0 = miter, 1 = round, 2 = bevel.</summary>
    public void SetLineJoin(int join)
    {
        _b.WriteInt(join);
        _b.Write(" j\n"u8);
    }

    /// <summary>Dashed line; an empty array = solid line.</summary>
    public void SetDash(ReadOnlySpan<double> pattern, double phase = 0)
    {
        _b.Write((byte)'[');
        for (var i = 0; i < pattern.Length; i++)
        {
            if (i > 0)
                _b.Write((byte)' ');
            _b.WriteReal(pattern[i]);
        }
        _b.Write((byte)']');
        _b.Write((byte)' ');
        Real(phase);
        _b.Write("d\n"u8);
    }

    public void SetFillColor(Color color)
    {
        if (_fillColorKnown && _fillColor == color)
            return;
        _fillColor = color;
        _fillColorKnown = true;
        if (color.A != _fillAlpha)
            SetFillAlpha(color.A);
        WriteColor(color);
        _b.Write("rg\n"u8);
    }

    public void SetStrokeColor(Color color)
    {
        if (color.A != _strokeAlpha)
            SetStrokeAlpha(color.A);
        WriteColor(color);
        _b.Write("RG\n"u8);
    }

    private void SetFillAlpha(byte alpha)
    {
        if (Resources is not { } resources)
            return;
        _fillAlpha = alpha;
        SetGraphicsState(resources.GetFillAlphaState(alpha));
    }

    private void SetStrokeAlpha(byte alpha)
    {
        if (Resources is not { } resources)
            return;
        _strokeAlpha = alpha;
        SetGraphicsState(resources.GetStrokeAlphaState(alpha));
    }

    /// <summary>Opacity (0–1) of everything painted until the matching <see cref="RestoreState"/>: call right after <see cref="SaveState"/>.</summary>
    public void SetOpacity(double opacity)
    {
        if (Resources is { } resources)
            SetGraphicsState(resources.GetAlphaState(opacity, opacity));
    }

    // ---- Paths ---------------------------------------------------------------------------------

    public void MoveTo(double x, double y)
    {
        Real(x); Real(y);
        _b.Write("m\n"u8);
    }

    public void LineTo(double x, double y)
    {
        Real(x); Real(y);
        _b.Write("l\n"u8);
    }

    public void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        Real(x1); Real(y1); Real(x2); Real(y2); Real(x3); Real(y3);
        _b.Write("c\n"u8);
    }

    public void ClosePath() => _b.Write("h\n"u8);

    public void Rectangle(double x, double y, double width, double height)
    {
        Real(x); Real(y); Real(width); Real(height);
        _b.Write("re\n"u8);
    }

    /// <summary>
    /// A rectangle with rounded corners (radii: top left, top right, bottom right, bottom left; clockwise in coordinates
    /// where y points down). Zero radii give a plain rectangle.
    /// </summary>
    public void RoundedRectangle(double x, double y, double width, double height, double tl, double tr, double br, double bl)
    {
        if (tl <= 0 && tr <= 0 && br <= 0 && bl <= 0)
        {
            Rectangle(x, y, width, height);
            return;
        }
        const double K = 0.5522847498307936; // distance of the control points for a quarter circle
        double right = x + width, bottom = y + height;
        MoveTo(x + tl, y);
        LineTo(right - tr, y);
        if (tr > 0) CurveTo(right - tr + tr * K, y, right, y + tr - tr * K, right, y + tr);
        LineTo(right, bottom - br);
        if (br > 0) CurveTo(right, bottom - br + br * K, right - br + br * K, bottom, right - br, bottom);
        LineTo(x + bl, bottom);
        if (bl > 0) CurveTo(x + bl - bl * K, bottom, x, bottom - bl + bl * K, x, bottom - bl);
        LineTo(x, y + tl);
        if (tl > 0) CurveTo(x, y + tl - tl * K, x + tl - tl * K, y, x + tl, y);
        ClosePath();
    }

    public void Fill() => _b.Write("f\n"u8);

    public void Stroke() => _b.Write("S\n"u8);

    public void FillAndStroke() => _b.Write("B\n"u8);

    public void EndPath() => _b.Write("n\n"u8);

    /// <summary>Sets the current path as the clipping path (nonzero) and ends it.</summary>
    public void Clip() => _b.Write("W n\n"u8);

    /// <summary>Rectangle filled with a color (the most common operation: cell backgrounds).</summary>
    public void FillRectangle(double x, double y, double width, double height, Color color)
    {
        SetFillColor(color);

        // "x y w h re\nf\n" in one piece (the same bytes as Rectangle + Fill, with one capacity check).
        var span = _b.GetSpan(4 * (ByteBuffer.MaxRealLength + 1) + 5);
        var n = 0;
        if (TryReal(span, ref n, x) && TryReal(span, ref n, y) && TryReal(span, ref n, width) && TryReal(span, ref n, height))
        {
            "re\nf\n"u8.CopyTo(span[n..]);
            _b.Advance(n + 5);
            return;
        }
        Rectangle(x, y, width, height);
        Fill();
    }

    /// <summary>A number and a space into <paramref name="span"/>; false (nothing kept) for a number outside the usual range.</summary>
    private static bool TryReal(Span<byte> span, ref int position, double value)
    {
        var written = ByteBuffer.FormatReal(ref span[position], value);
        if (written == 0)
            return false;
        position += written;
        span[position++] = (byte)' ';
        return true;
    }

    /// <summary>Line from (x1,y1) to (x2,y2) with the given color and width.</summary>
    public void StrokeLine(double x1, double y1, double x2, double y2, double width, Color color)
    {
        SetStrokeColor(color);
        SetLineWidth(width);
        MoveTo(x1, y1);
        LineTo(x2, y2);
        Stroke();
    }

    // ---- Text ----------------------------------------------------------------------------------

    public void BeginText() => _b.Write("BT\n"u8);

    public void EndText() => _b.Write("ET\n"u8);

    public void SetFont(PdfFontResource font, double size)
    {
        if (ReferenceEquals(_font, font) && _fontSize == size)
            return;
        _font = font;
        _fontSize = size;
        _b.Write((byte)'/');
        _b.Write(font.ResourceName);
        _b.Write((byte)' ');
        Real(size);
        _b.Write("Tf\n"u8);
    }

    /// <summary>Absolute position of the text start (<c>1 0 0 1 x y Tm</c>).</summary>
    public void SetTextPosition(double x, double y)
    {
        _b.Write("1 0 0 1 "u8);
        Real(x); Real(y);
        _b.Write("Tm\n"u8);
    }

    /// <summary>
    /// Text position when the page is flipped so that y points down (<c>1 0 0 -1 0 H cm</c>):
    /// <c>1 0 0 -1 x y Tm</c> turns the glyphs upright again, and (x, y) is the baseline.
    /// </summary>
    public void SetTextPositionFlipped(double x, double y)
    {
        _b.Write("1 0 0 -1 "u8);
        Real(x); Real(y);
        _b.Write("Tm\n"u8);
    }

    public void SetCharacterSpacing(double spacing)
    {
        Real(spacing);
        _b.Write("Tc\n"u8);
    }

    public void SetWordSpacing(double spacing)
    {
        Real(spacing);
        _b.Write("Tw\n"u8);
    }

    /// <summary>
    /// Shows text in one of the standard 14 fonts (WinAnsiEncoding). Characters missing from the
    /// WinAnsi code page become '?'. Full Unicode uses an embedded TrueType font.
    /// </summary>
    public void ShowTextWinAnsi(ReadOnlySpan<char> text)
    {
        _b.Write((byte)'(');
        Span<byte> one = stackalloc byte[1];
        foreach (var c in text)
        {
            one[0] = WinAnsi.Encode(c);
            PdfSyntax.WriteEscapedStringBody(_b, one);
        }
        _b.Write(")Tj\n"u8);
    }

    /// <summary>
    /// Shows glyphs of an embedded font (Identity-H: 2 bytes per glyph, <c>&lt;00120045&gt;Tj</c>).
    /// Glyphs are obtained from <see cref="EmbeddedFont.Encode"/>.
    /// </summary>
    public void ShowGlyphs(ReadOnlySpan<ushort> glyphs)
    {
        var span = _b.GetSpan(glyphs.Length * 4 + 4);
        var hex = ByteBuffer.HexDigits;
        span[0] = (byte)'<';
        var p = 1;
        foreach (var g in glyphs)
        {
            span[p++] = hex[g >> 12];
            span[p++] = hex[(g >> 8) & 0xF];
            span[p++] = hex[(g >> 4) & 0xF];
            span[p++] = hex[g & 0xF];
        }
        span[p++] = (byte)'>';
        span[p++] = (byte)'T';
        span[p++] = (byte)'j';
        span[p++] = (byte)'\n';
        _b.Advance(p);
    }

    /// <summary>
    /// Glyphs with adjustments (<c>[(..) -120.5 (....)]TJ</c>, two bytes per glyph). <paramref name="adjustAfter"/>[i]
    /// is the adjustment AFTER glyph i, in 1/1000 em (positive = to the left, negative = to the right); the last one is ignored.
    /// </summary>
    /// <remarks>
    /// The glyphs are a literal string of raw bytes, half the size of the hexadecimal form: less to write and to compress.
    /// </remarks>
    public void ShowGlyphsAdjusted(ReadOnlySpan<ushort> glyphs, ReadOnlySpan<double> adjustAfter)
    {
        // Per glyph at most: two escaped bytes, then ")", the adjustment and "(".
        const int PerGlyph = 4 + 2 + ByteBuffer.MaxRealLength;
        var span = _b.GetSpan(glyphs.Length * PerGlyph + 8);
        span[0] = (byte)'[';
        span[1] = (byte)'(';
        var p = 2;
        var last = glyphs.Length - 1;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var g = glyphs[i];
            p = WriteStringByte(span, p, (byte)(g >> 8));
            p = WriteStringByte(span, p, (byte)g);
            if (i < last && Math.Abs(adjustAfter[i]) >= 0.0005)
            {
                span[p++] = (byte)')';
                var written = ByteBuffer.FormatReal(ref span[p], adjustAfter[i]);
                if (written == 0)
                {
                    // A number outside the usual range: written by the buffer itself, then the span is taken again.
                    _b.Advance(p);
                    _b.WriteReal(adjustAfter[i]);
                    span = _b.GetSpan((glyphs.Length - i) * PerGlyph + 8);
                    p = 0;
                }
                p += written;
                span[p++] = (byte)'(';
            }
        }
        ")]TJ\n"u8.CopyTo(span[p..]);
        _b.Advance(p + 5);
    }

    /// <summary>
    /// One byte of a literal string (ISO 32000-1, 7.3.4.2): the parentheses and the backslash are escaped, and so are
    /// the line ends, which a reader would otherwise normalize.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static int WriteStringByte(Span<byte> span, int p, byte value)
    {
        // A table instead of comparisons: glyph bytes are effectively random, so comparisons would be mispredicted.
        if (EscapedStringBytes[value] != 0)
        {
            span[p++] = (byte)'\\';
            if (value == (byte)'\n') value = (byte)'n';
            else if (value == (byte)'\r') value = (byte)'r';
        }
        span[p] = value;
        return p + 1;
    }

    /// <summary>Nonzero for the bytes of a literal string that are written with a backslash.</summary>
    private static ReadOnlySpan<byte> EscapedStringBytes =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    ];

    // ---- XObject (images, forms) ---------------------------------------------------------------

    /// <summary>
    /// Draws an image into the rectangle (x, y, width, height) in coordinates where y points DOWN
    /// (the page layout transformation): the image is therefore flipped vertically.
    /// </summary>
    public void DrawImage(PdfImageResource image, double x, double y, double width, double height)
    {
        SaveState();
        Transform(width, 0, 0, -height, x, y + height);
        DrawXObject(image.Name);
        RestoreState();
    }

    /// <summary>Selects a graphics state resource (e.g. from <see cref="PdfDocumentWriter.GetAlphaState"/>).</summary>
    public void SetGraphicsState(ReadOnlySpan<byte> resourceName)
    {
        _b.Write((byte)'/');
        _b.Write(resourceName);
        _b.Write(" gs\n"u8);
    }

    /// <summary>Fills with a tiling pattern (from <see cref="PdfDocumentWriter.GetPattern"/>) until the state is restored.</summary>
    public void SetFillPattern(ReadOnlySpan<byte> resourceName)
    {
        _b.Write("/Pattern cs/"u8);
        _b.Write(resourceName);
        _b.Write(" scn\n"u8);
    }

    /// <summary>Paints a shading over the current clip (<c>/Sh1 sh</c>).</summary>
    public void PaintShading(ReadOnlySpan<byte> resourceName)
    {
        _b.Write((byte)'/');
        _b.Write(resourceName);
        _b.Write(" sh\n"u8);
    }

    /// <summary>Sets the current path as the clipping path with the even-odd rule and ends it.</summary>
    public void ClipEvenOdd() => _b.Write("W* n\n"u8);

    /// <summary>Strokes and fills the path with the even-odd rule.</summary>
    public void FillEvenOddAndStroke() => _b.Write("B*\n"u8);

    public void SetMiterLimit(double limit)
    {
        Real(limit);
        _b.Write("M\n"u8);
    }

    /// <summary>Fills the path with the even-odd rule.</summary>
    public void FillEvenOdd() => _b.Write("f*\n"u8);

    /// <summary>
    /// Appends an elliptical arc to the path as cubic Bézier segments of at most 90°. Angles are in radians,
    /// measured in the current coordinate space from the +x axis towards +y. Starts with a line (or move,
    /// when <paramref name="move"/> is set) to the arc's first point.
    /// </summary>
    public void Arc(double cx, double cy, double rx, double ry, double start, double sweep, bool move = false)
    {
        var segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
        var step = sweep / segments;
        var k = 4.0 / 3.0 * Math.Tan(step / 4);
        var a = start;
        var (x0, y0) = (cx + rx * Math.Cos(a), cy + ry * Math.Sin(a));
        if (move)
            MoveTo(x0, y0);
        else
            LineTo(x0, y0);
        for (var i = 0; i < segments; i++)
        {
            var b = a + step;
            var (cosA, sinA, cosB, sinB) = (Math.Cos(a), Math.Sin(a), Math.Cos(b), Math.Sin(b));
            CurveTo(cx + rx * (cosA - k * sinA), cy + ry * (sinA + k * cosA),
                cx + rx * (cosB + k * sinB), cy + ry * (sinB - k * cosB),
                cx + rx * cosB, cy + ry * sinB);
            a = b;
        }
    }

    public void DrawXObject(ReadOnlySpan<byte> resourceName)
    {
        _b.Write((byte)'/');
        _b.Write(resourceName);
        _b.Write(" Do\n"u8);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    private void Real(double value)
    {
        _b.WriteReal(value);
        _b.Write((byte)' ');
    }

    private void WriteColor(Color color)
    {
        _b.Write(ColorComponents[color.R]);
        _b.Write(ColorComponents[color.G]);
        _b.Write(ColorComponents[color.B]);
    }

    /// <summary>Preformatted values 0–255 → "0.612 " (no per-call computation).</summary>
    private static readonly byte[][] ColorComponents = BuildColorComponents();

    private static byte[][] BuildColorComponents()
    {
        var table = new byte[256][];
        using var b = new ByteBuffer(16);
        for (var i = 0; i < 256; i++)
        {
            b.Clear();
            b.WriteReal(i / 255.0);
            b.Write((byte)' ');
            table[i] = b.ToArray();
        }
        return table;
    }
}

/// <summary>A font registered in the document resources; referenced by name in the content stream (<c>/F1</c>).</summary>
internal class PdfFontResource(byte[] resourceName, PdfRef reference)
{
    public byte[] ResourceName { get; } = resourceName;

    public PdfRef Reference { get; } = reference;

    public string Name => Encoding.ASCII.GetString(ResourceName);
}

/// <summary>Windows-1252 (WinAnsiEncoding) without a dependency on the CodePages provider.</summary>
internal static class WinAnsi
{
    public static byte Encode(char c)
    {
        if (c is >= ' ' and <= '~' or >= '\u00A0' and <= '\u00FF')
            return (byte)c;

        return c switch
        {
            '€' => 0x80, '‚' => 0x82, 'ƒ' => 0x83, '„' => 0x84, '…' => 0x85, '†' => 0x86, '‡' => 0x87,
            'ˆ' => 0x88, '‰' => 0x89, 'Š' => 0x8A, '‹' => 0x8B, 'Œ' => 0x8C, 'Ž' => 0x8E,
            '‘' => 0x91, '’' => 0x92, '“' => 0x93, '”' => 0x94, '•' => 0x95, '–' => 0x96, '—' => 0x97,
            '˜' => 0x98, '™' => 0x99, 'š' => 0x9A, '›' => 0x9B, 'œ' => 0x9C, 'ž' => 0x9E, 'Ÿ' => 0x9F,
            _ => (byte)'?',
        };
    }
}
