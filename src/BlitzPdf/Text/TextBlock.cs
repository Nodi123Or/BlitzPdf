using BlitzPdf.Fonts;
using BlitzPdf.Pdf;

namespace BlitzPdf.Text;

/// <summary>
/// A paragraph prepared for layout and drawing: shaped once, then laid out (broken) for any
/// width. The last layout is cached, because the layout engine often measures and draws the same width.
/// </summary>
internal sealed class TextBlock
{
    private TextLayout? _lastLayout;

    public TextBlock(ReadOnlySpan<TextSpan> spans, TextAlignment alignment = TextAlignment.Left, FontLibrary? library = null)
    {
        Paragraph = TextShaper.Shape(spans, library ?? FontLibrary.Default);
        Alignment = alignment;
    }

    public TextBlock(string text, TextStyle style, TextAlignment alignment = TextAlignment.Left, FontLibrary? library = null)
        : this([new TextSpan(text, style)], alignment, library)
    {
    }

    public ShapedParagraph Paragraph { get; }

    public TextAlignment Alignment { get; }

    public TextLayout Layout(double maxWidth)
    {
        var last = _lastLayout;
        if (last is not null && last.MaxWidth == maxWidth)
            return last;
        return _lastLayout = LineBreaker.Layout(Paragraph, maxWidth);
    }

    /// <summary>
    /// Draws the paragraph with its top left corner at (<paramref name="x"/>, <paramref name="y"/>).
    /// The content stream must be in coordinates where y points DOWN (<c>1 0 0 -1 0 H cm</c>).
    /// </summary>
    /// <param name="width">Width of the box used for alignment (usually the width it was laid out for).</param>
    public void Draw(ContentStream cs, PdfDocumentWriter doc, TextLayout layout, double x, double y, double width)
        => TextRenderer.Draw(cs, doc, layout, 0, layout.Lines.Length, x, y, width, Alignment, null);
}

/// <summary>A drawn piece of text (one run of one line) — for tests and diagnostics.</summary>
internal readonly record struct TextTrace(int Page, double X, double Baseline, string Text, string FontName, double FontSize);

/// <summary>Draws a laid-out paragraph into a content stream (text + underline/strikethrough).</summary>
internal static class TextRenderer
{
    /// <summary>A drawn piece of one run on one line, kept for what is painted after the glyphs.</summary>
    internal readonly record struct Decoration(GlyphRun Run, double X, double Width, double Baseline, double Top, double Height);

    /// <summary>Draws lines [<paramref name="firstLine"/>, <paramref name="endLine"/>); the first drawn line starts at <paramref name="y"/>.</summary>
    /// <param name="context">Needed for links and for elements placed in the text; without it those are skipped.</param>
    public static void Draw(ContentStream cs, PdfDocumentWriter doc, TextLayout layout, int firstLine, int endLine,
        double x, double y, double width, TextAlignment alignment, List<TextTrace>? trace, int tracePage = 0,
        Layout.DrawContext? context = null, ShadowCollector? collector = null)
    {
        var p = layout.Paragraph;
        var g = p.Glyphs;
        if (p.Count == 0)
            return;

        if (alignment >= TextAlignment.Start)
        {
            // Start and end follow the reading direction of the content, or of the paragraph itself.
            var rightToLeft = (p.Complex is { RightToLeft: true }) || (context is not null && context.Page.RightToLeft);
            alignment = (alignment == TextAlignment.Start) != rightToLeft ? TextAlignment.Left : TextAlignment.Right;
        }

        if (collector is null && HasShadow(p))
        {
            // Shadows are below all text of the paragraph: it is drawn aside first, to know where every glyph goes.
            collector = new ShadowCollector();
            using (var aside = new ContentStream(4096) { Resources = cs.Resources })
                Draw(aside, doc, layout, firstLine, endLine, x, y, width, alignment, null, tracePage, null, collector);
            collector.Paint(cs);
            collector = null;
        }

        if (p.Complex is not null)
        {
            ComplexTextRenderer.Draw(cs, doc, layout, firstLine, endLine, x, y, width, alignment, trace, tracePage, context, collector);
            return;
        }

        if (p.HasBackground)
            DrawBackgrounds(cs, layout, firstLine, endLine, x, y, width, alignment);

        // Scratch buffers per thread (Draw does not re-enter itself).
        var glyphBuffer = t_glyphs is { } gb && gb.Length >= p.Count ? gb : t_glyphs = new ushort[Math.Max(p.Count, 256)];
        var adjustBuffer = t_adjusts is { } ab && ab.Length >= p.Count ? ab : t_adjusts = new double[Math.Max(p.Count, 256)];
        List<Decoration>? decorations = null;
        ColorGlyphPainter? painter = null;
        var runs = p.Runs;

        var ellipsisLine = layout.Ellipsis is not null ? layout.Lines.Length - 1 : -1;
        EmbeddedFont? currentFont = null;
        var currentSize = -1.0;
        Color? currentColor = null;
        var currentCharSpacing = 0.0;

        {
            cs.BeginText();
            var top = y;
            for (var lineIndex = firstLine; lineIndex < endLine; lineIndex++)
            {
                var line = layout.Lines[lineIndex];
                var baseline = top + line.Baseline;
                var lineIndent = layout.IndentOf(lineIndex);
                var free = width - line.Width - lineIndent;
                var cx = x + lineIndent + alignment switch
                {
                    TextAlignment.Center => free / 2,
                    TextAlignment.Right => free,
                    _ => 0,
                };
                var justifying = alignment == TextAlignment.Justify && !line.IsHardEnd && line.SpaceCount > 0;
                if (justifying)
                {
                    // In a justified line a space loses its kerning towards the next character (e.g. " v"),
                    // so the natural width is larger and the extra per space smaller.
                    for (var k = line.Start; k < line.VisibleEnd; k++)
                        if ((g[k].Flags & GlyphFlags.Space) != 0)
                            free += p.Kern(k);
                    // The kerning of the last visible glyph towards the trimmed space after it (e.g. "r ", "y ")
                    // still counts in the natural width, so the extra per space changes by it.
                    if (line.VisibleEnd < p.Count && (g[line.VisibleEnd].Flags & GlyphFlags.Space) != 0)
                        free -= p.Kern(line.VisibleEnd - 1);
                }
                var justify = justifying && free > 0 ? free / line.SpaceCount : 0;
                var lastVisible = line.VisibleEnd - 1;
                // A soft hyphen is drawn only where the line was broken after it.
                var hyphenAt = !line.IsHardEnd && line.End == line.VisibleEnd && lastVisible >= line.Start
                               && (g[lastVisible].Flags & GlyphFlags.SoftHyphen) != 0 ? lastVisible : -1;

                var i = line.Start;
                while (i < line.VisibleEnd)
                {
                    var runIndex = p.RunAt(i);
                    var run = runs[runIndex];
                    var end = Math.Min(line.VisibleEnd, p.RunEnd(runIndex));

                    if (run.Inline is not null)
                    {
                        // An element in the line: drawn after the text object is closed.
                        if (decorations is null)
                        {
                            decorations = t_decorations ??= new List<Decoration>(4);
                            decorations.Clear();
                        }
                        decorations.Add(new Decoration(run, cx, run.LetterSpacing, baseline, top, line.Height));
                        cx += run.LetterSpacing * (end - i);
                        i = end;
                        continue;
                    }

                    if (run.IsTab)
                    {
                        var tab = layout.Tabs![i];
                        if (tab.Leader is { Length: > 0 } leader && collector is null)
                        {
                            DrawLeader(cs, doc, run, leader, x, cx, tab.Width, baseline, ref painter);
                            (currentFont, currentSize, currentColor, currentCharSpacing) = (null, -1, null, run.LetterSpacing);
                        }
                        if (run.HasExtras)
                        {
                            if (decorations is null)
                            {
                                decorations = t_decorations ??= new List<Decoration>(4);
                                decorations.Clear();
                            }
                            decorations.Add(new Decoration(run, cx, tab.Width, baseline, top, line.Height));
                        }
                        cx += tab.Width;
                        i = end;
                        continue;
                    }

                    var face = run.Face;
                    var font = currentFont is not null && currentFont.Face == face ? currentFont : doc.GetFont(face);
                    if (font != currentFont || run.FontSize != currentSize)
                    {
                        cs.SetFont(font, run.FontSize);
                        currentFont = font;
                        currentSize = run.FontSize;
                    }
                    if (currentColor != run.Style.Color)
                    {
                        cs.SetFillColor(run.Style.Color);
                        currentColor = run.Style.Color;
                    }
                    var charSpacing = run.LetterSpacing;
                    if (charSpacing != currentCharSpacing)
                    {
                        cs.SetCharacterSpacing(charSpacing);
                        currentCharSpacing = charSpacing;
                    }

                    // Letter spacing is split half before, half after a character: the first character starts half a spacing to the right.
                    cs.SetTextPositionFlipped(cx + charSpacing / 2, baseline - run.BaselineShift);

                    var n = 0;
                    var segmentWidth = 0.0;
                    var toThousandths = -1000.0 / run.FontSize;
                    var scale = run.Scale;
                    var letterSpacing = run.LetterSpacing;
                    var spaceExtra = justify + run.WordSpacing;
                    var colored = collector is null && face.Colors is not null;
                    // The width of the piece is needed only to place the next piece of the line, a decoration or an emoji.
                    var special = colored || collector is not null;
                    var needWidth = special || end < line.VisibleEnd || run.HasExtras || lineIndex == ellipsisLine;
                    for (var k = i; k < end; k++)
                    {
                        ref readonly var glyph = ref g[k];
                        var flags = glyph.Flags;
                        if ((flags & (GlyphFlags.SoftHyphen | GlyphFlags.Invisible)) != 0 && k != hyphenAt)
                            continue;
                        var isSpace = (flags & GlyphFlags.Space) != 0;
                        var kernUnits = glyph.KernUnits;
                        var glyphKern = kernUnits * scale; // 0 without kerning; no branch, since kerning comes and goes per glyph
                        var kern = k == lastVisible || (justifying && isSpace) ? 0 : glyphKern;
                        var extra = isSpace ? spaceExtra : 0;

                        if (special)
                        {
                            collector?.Add(run, glyph.Glyph, cx + charSpacing / 2 + segmentWidth, baseline - run.BaselineShift);
                            if (colored)
                                ColorGlyphPainter.Add(ref painter, run, glyph.Glyph, cx + charSpacing / 2 + segmentWidth, baseline - run.BaselineShift);
                        }
                        // The same expression as ShapedParagraph.Advance, so the doubles are identical.
                        if (needWidth)
                        {
                            var advance = 0.0;
                            if ((flags & GlyphFlags.Newline) == 0)
                            {
                                advance = face.GetAdvance(glyph.Glyph) * scale + letterSpacing + glyphKern;
                            }
                            segmentWidth += advance - glyphKern + kern + extra;
                        }

                        glyphBuffer[n] = font.MarkUsed(glyph.Glyph, glyph.CodePoint);
                        adjustBuffer[n] = (kern + extra) * toThousandths;
                        n++;
                    }

                    if (n > 0)
                        cs.ShowGlyphsAdjusted(glyphBuffer.AsSpan(0, n), adjustBuffer.AsSpan(0, n));

                    if (trace is not null)
                    {
                        var sb = new System.Text.StringBuilder(end - i);
                        for (var k = i; k < end; k++)
                            if ((g[k].Flags & GlyphFlags.SoftHyphen) == 0)
                                sb.Append(char.ConvertFromUtf32(g[k].CodePoint));
                            else if (k == hyphenAt)
                                sb.Append('-');
                        trace.Add(new TextTrace(tracePage, cx + charSpacing / 2, baseline - run.BaselineShift, sb.ToString(), run.Face.PostScriptName, run.FontSize));
                    }

                    if (run.HasExtras)
                    {
                        if (decorations is null)
                        {
                            decorations = t_decorations ??= new List<Decoration>(4);
                            decorations.Clear();
                        }
                        decorations.Add(new Decoration(run, cx, segmentWidth, baseline, top, line.Height));
                    }

                    cx += segmentWidth;
                    i = end;
                }

                if (lineIndex == ellipsisLine)
                {
                    var ellipsis = layout.Ellipsis!;
                    var run = ellipsis.Run;
                    var font = currentFont is not null && currentFont.Face == run.Face ? currentFont : doc.GetFont(run.Face);
                    cs.SetFont(font, run.FontSize);
                    currentFont = font;
                    currentSize = run.FontSize;
                    if (currentColor != run.Style.Color)
                    {
                        cs.SetFillColor(run.Style.Color);
                        currentColor = run.Style.Color;
                    }
                    if (run.LetterSpacing != currentCharSpacing)
                    {
                        cs.SetCharacterSpacing(run.LetterSpacing);
                        currentCharSpacing = run.LetterSpacing;
                    }
                    cs.SetTextPositionFlipped(cx + run.LetterSpacing / 2, baseline - run.BaselineShift);
                    for (var k = 0; k < ellipsis.Glyphs.Length; k++)
                        font.MarkUsed(ellipsis.Glyphs[k], ellipsis.CodePoints[k]);
                    cs.ShowGlyphs(ellipsis.Glyphs);
                    trace?.Add(new TextTrace(tracePage, cx + run.LetterSpacing / 2, baseline - run.BaselineShift,
                        string.Concat(ellipsis.CodePoints.Select(char.ConvertFromUtf32)), run.Face.PostScriptName, run.FontSize));
                }
                top += line.Height;
            }

            if (currentCharSpacing != 0)
                cs.SetCharacterSpacing(0); // Tc is part of the graphics state and survives ET
            cs.EndText();
            painter?.Paint(cs, doc);

            if (collector is not null)
            {
                collector.Decorations = decorations is null ? [] : [.. decorations];
                decorations?.Clear();
            }
            else if (decorations is not null)
            {
                // Elements in the text may draw text themselves: the list is taken over first.
                t_decorations = null;
                try
                {
                    DrawDecorations(cs, decorations, context);
                }
                finally
                {
                    decorations.Clear(); // do not keep fonts and styles alive
                    t_decorations = decorations;
                }
            }
        }
    }

    [ThreadStatic]
    private static List<Decoration>? t_decorations;

    [ThreadStatic]
    private static ushort[]? t_glyphs;

    [ThreadStatic]
    private static double[]? t_adjusts;

    /// <summary>
    /// Background colors of runs, painted before the glyphs. A separate pass with the same positions as
    /// <see cref="Draw"/>; it runs only for paragraphs that have a background.
    /// </summary>
    private static void DrawBackgrounds(ContentStream cs, TextLayout layout, int firstLine, int endLine,
        double x, double y, double width, TextAlignment alignment)
    {
        var p = layout.Paragraph;
        var g = p.Glyphs;
        var top = y;
        for (var lineIndex = firstLine; lineIndex < endLine; lineIndex++)
        {
            var line = layout.Lines[lineIndex];
            var lineIndent = layout.IndentOf(lineIndex);
            var free = width - line.Width - lineIndent;
            var cx = x + lineIndent + alignment switch
            {
                TextAlignment.Center => free / 2,
                TextAlignment.Right => free,
                _ => 0,
            };
            var justifying = alignment == TextAlignment.Justify && !line.IsHardEnd && line.SpaceCount > 0;
            if (justifying)
            {
                for (var k = line.Start; k < line.VisibleEnd; k++)
                    if ((g[k].Flags & GlyphFlags.Space) != 0)
                        free += p.Kern(k);
                if (line.VisibleEnd < p.Count && (g[line.VisibleEnd].Flags & GlyphFlags.Space) != 0)
                    free -= p.Kern(line.VisibleEnd - 1);
            }
            var justify = justifying && free > 0 ? free / line.SpaceCount : 0;
            var lastVisible = line.VisibleEnd - 1;
            var hyphenAt = !line.IsHardEnd && line.End == line.VisibleEnd && lastVisible >= line.Start
                           && (g[lastVisible].Flags & GlyphFlags.SoftHyphen) != 0 ? lastVisible : -1;

            var i = line.Start;
            while (i < line.VisibleEnd)
            {
                var runIndex = p.RunAt(i);
                var run = p.Runs[runIndex];
                var end = Math.Min(line.VisibleEnd, p.RunEnd(runIndex));
                var segmentWidth = 0.0;
                if (run.Inline is not null)
                {
                    segmentWidth = run.LetterSpacing * (end - i);
                }
                else if (run.IsTab)
                {
                    segmentWidth = layout.Tabs![i].Width;
                }
                else
                {
                    for (var k = i; k < end; k++)
                    {
                        var flags = g[k].Flags;
                        if ((flags & (GlyphFlags.SoftHyphen | GlyphFlags.Invisible)) != 0 && k != hyphenAt)
                            continue;
                        var isSpace = (flags & GlyphFlags.Space) != 0;
                        var glyphKern = g[k].KernUnits * run.Scale;
                        var kern = k == lastVisible || (justifying && isSpace) ? 0 : glyphKern;
                        var advance = (flags & GlyphFlags.Newline) != 0 ? 0 : run.Face.GetAdvance(g[k].Glyph) * run.Scale + run.LetterSpacing + glyphKern;
                        segmentWidth += advance - glyphKern + kern + (isSpace ? justify + run.WordSpacing : 0);
                    }
                }
                if (run.Style.BackgroundColor is { } background)
                    cs.FillRectangle(cx, top, segmentWidth, line.Height, background);
                cx += segmentWidth;
                i = end;
            }
            top += line.Height;
        }
    }

    internal static void DrawDecorations(ContentStream cs, List<Decoration> decorations, Layout.DrawContext? context)
    {
        for (var index = 0; index < decorations.Count; index++)
        {
            var (run, x, width, baseline, top, height) = decorations[index];
            if (run.Inline is { } inline)
            {
                if (context is not null)
                    inline.Draw(context, x, baseline - run.Ascent, width, run.InlineHeight);
                continue;
            }

            DecorationLines(cs, run, x, width, baseline, run.Style.DecorationColor ?? run.Style.Color);
            if (run.Link is { } link && context is not null)
                context.AddLink(x, top, width, height, link, run.IsSectionLink);
        }
    }

    /// <summary>Underline, strikethrough and overline of a piece of text.</summary>
    internal static void DecorationLines(ContentStream cs, GlyphRun run, double x, double width, double baseline, Color color)
    {
        var face = run.Face;
        var scale = run.Scale;
        var style = run.Style;
        baseline -= run.BaselineShift;
        // OpenType: post.underlinePosition and OS/2.yStrikeoutPosition are the position of the TOP edge
        // of the line relative to the baseline (negative = below).
        if (style.Underline)
            DecorationLine(cs, style, color, x, baseline - face.UnderlinePosition * scale, width, face.UnderlineThickness * scale);
        if (style.Strikethrough)
            DecorationLine(cs, style, color, x, baseline - face.StrikeoutPosition * scale, width, face.StrikeoutSize * scale);
        if (style.Overline)
            DecorationLine(cs, style, color, x, baseline - face.Ascender * scale, width, face.UnderlineThickness * scale);
    }

    /// <summary>
    /// Fills the gap of a tab with repeated characters. They stand at multiples of their width from the left edge of the
    /// text, so the dots of all lines are above each other.
    /// </summary>
    internal static void DrawLeader(ContentStream cs, PdfDocumentWriter doc, GlyphRun run, string leader, double left, double x, double width, double baseline, ref ColorGlyphPainter? painter)
    {
        var font = doc.GetFont(run.Face);
        var glyphs = new ushort[leader.Length];
        var count = font.Encode(leader, glyphs);
        var step = 0.0;
        for (var i = 0; i < count; i++)
            step += run.Face.GetAdvance(glyphs[i]) * run.Scale + run.LetterSpacing;
        if (step <= 0)
            return;
        var gap = run.FontSize * 0.15; // between the text and the first character
        var first = Math.Ceiling((x - left + gap) / step);
        var repeat = (int)Math.Floor((x - left + width - gap) / step - first);
        if (repeat <= 0)
            return;
        cs.SetFont(font, run.FontSize);
        cs.SetFillColor(run.Style.Color);
        cs.SetCharacterSpacing(run.LetterSpacing);
        cs.SetTextPositionFlipped(left + first * step, baseline - run.BaselineShift);
        var all = new ushort[repeat * count]; // one piece of text, so that readers do not take every dot for a line
        for (var i = 0; i < repeat; i++)
            glyphs.AsSpan(0, count).CopyTo(all.AsSpan(i * count));
        cs.ShowGlyphs(all);
        if (run.Face.Colors is null)
            return;
        var at = left + first * step + run.LetterSpacing / 2;
        foreach (var glyph in all)
        {
            ColorGlyphPainter.Add(ref painter, run, glyph, at, baseline - run.BaselineShift);
            at += run.Face.GetAdvance(glyph) * run.Scale + run.LetterSpacing;
        }
    }

    private static bool HasShadow(ShapedParagraph p)
    {
        foreach (var run in p.Runs)
            if (run.Style.Shadow is not null)
                return true;
        return false;
    }

    /// <summary>
    /// The places of the glyphs that have a shadow. It is painted as shapes, not as text, so the text is not found and copied twice.
    /// </summary>
    internal sealed class ShadowCollector
    {
        private readonly List<(GlyphRun Run, ushort Glyph, double X, double Baseline)> _glyphs = [];

        public List<Decoration> Decorations { get; set; } = [];

        public void Add(GlyphRun run, ushort glyph, double x, double baseline)
        {
            if (run.Style.Shadow is not null)
                _glyphs.Add((run, glyph, x, baseline));
        }

        public void Paint(ContentStream cs)
        {
            foreach (var decoration in Decorations)
                if (decoration.Run is { Inline: null, Style.Shadow: { } shadow })
                    DecorationLines(cs, decoration.Run, decoration.X + shadow.OffsetX, decoration.Width, decoration.Baseline + shadow.OffsetY, shadow.Color);
            for (var i = 0; i < _glyphs.Count;)
            {
                // One path per piece of text, so that a transparent shadow is even where letters touch.
                var run = _glyphs[i].Run;
                var shadow = run.Style.Shadow!;
                var outlines = Fonts.GlyphOutlineCache.For(run.Face);
                var any = false;
                cs.SetFillColor(shadow.Color);
                for (; i < _glyphs.Count && _glyphs[i].Run == run; i++)
                {
                    if (run.Face.Colors is { } colors && colors.Contains(_glyphs[i].Glyph))
                    {
                        if (colors.Get(_glyphs[i].Glyph, run.Style.Color) is not { } drawing)
                            continue;
                        var shape = new Svg.SvgPath();
                        var place = new Svg.Matrix(run.Scale, 0, 0, -run.Scale, _glyphs[i].X + shadow.OffsetX, _glyphs[i].Baseline + shadow.OffsetY);
                        foreach (var node in drawing.Drawing.Nodes)
                            Fonts.ColorGlyphs.Collect(node, place, shape);
                        Svg.SvgRenderer.WritePath(cs, shape);
                        any = true;
                        continue;
                    }
                    var outline = outlines.Get(_glyphs[i].Glyph);
                    any |= !outline.IsEmpty;
                    AddPath(cs, outline, _glyphs[i].X + shadow.OffsetX, _glyphs[i].Baseline + shadow.OffsetY, run.Scale);
                }
                if (any)
                    cs.Fill();
            }
        }

        private static void AddPath(ContentStream cs, Fonts.GlyphOutline outline, double x, double y, double scale)
        {
            var c = outline.Coords;
            var at = 0;
            double lastX = 0, lastY = 0;
            foreach (var verb in outline.Verbs)
            {
                switch (verb)
                {
                    case Fonts.GlyphOutline.Move:
                        (lastX, lastY) = Next();
                        cs.MoveTo(lastX, lastY);
                        break;
                    case Fonts.GlyphOutline.Line:
                        (lastX, lastY) = Next();
                        cs.LineTo(lastX, lastY);
                        break;
                    case Fonts.GlyphOutline.Quad:
                    {
                        var (cx, cy) = Next();
                        var (ex, ey) = Next();
                        cs.CurveTo(lastX + (cx - lastX) * 2 / 3, lastY + (cy - lastY) * 2 / 3, ex + (cx - ex) * 2 / 3, ey + (cy - ey) * 2 / 3, ex, ey);
                        (lastX, lastY) = (ex, ey);
                        break;
                    }
                    case Fonts.GlyphOutline.Cubic:
                    {
                        var (ax, ay) = Next();
                        var (bx, by) = Next();
                        (lastX, lastY) = Next();
                        cs.CurveTo(ax, ay, bx, by, lastX, lastY);
                        break;
                    }
                    default:
                        cs.ClosePath();
                        break;
                }
            }

            (double, double) Next() => (x + c[at++] * scale, y - c[at++] * scale);
        }
    }

    /// <summary>One decoration line whose top edge is at <paramref name="y"/>.</summary>
    private static void DecorationLine(ContentStream cs, TextStyle style, Color color, double x, double y, double width, double thickness)
    {
        var natural = thickness;
        thickness *= style.DecorationThickness;
        // A thicker line grows around the middle of the natural one.
        y -= (thickness - natural) / 2;
        switch (style.DecorationStyle)
        {
            case TextDecorationStyle.Solid:
                cs.FillRectangle(x, y, width, thickness, color);
                break;
            case TextDecorationStyle.Double:
                cs.FillRectangle(x, y - thickness, width, thickness, color);
                cs.FillRectangle(x, y + thickness, width, thickness, color);
                break;
            case TextDecorationStyle.Dotted:
            case TextDecorationStyle.Dashed:
            {
                var middle = y + thickness / 2;
                cs.SaveState();
                Span<double> dash = style.DecorationStyle == TextDecorationStyle.Dotted
                    ? [thickness, thickness]
                    : [thickness * 3, thickness * 2];
                cs.SetDash(dash);
                cs.StrokeLine(x, middle, x + width, middle, thickness, color);
                cs.RestoreState();
                break;
            }
            default:
            {
                // Wavy: half waves of cubic curves around the line.
                var amplitude = thickness * 1.5;
                var half = thickness * 3;
                var middle = y + thickness / 2;
                cs.SaveState();
                cs.Rectangle(x, middle - amplitude - thickness, width, 2 * (amplitude + thickness));
                cs.Clip();
                cs.SetStrokeColor(color);
                cs.SetLineWidth(thickness);
                cs.MoveTo(x, middle);
                var up = true;
                for (var wx = x; wx < x + width; wx += half, up = !up)
                {
                    var peak = up ? middle - amplitude * 1.33 : middle + amplitude * 1.33;
                    cs.CurveTo(wx + half / 3, peak, wx + half * 2 / 3, peak, wx + half, middle);
                }
                cs.Stroke();
                cs.RestoreState();
                break;
            }
        }
    }
}
