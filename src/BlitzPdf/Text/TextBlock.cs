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
        Layout.DrawContext? context = null)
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

        if (p.Complex is not null)
        {
            ComplexTextRenderer.Draw(cs, doc, layout, firstLine, endLine, x, y, width, alignment, trace, tracePage, context);
            return;
        }

        if (p.HasBackground)
            DrawBackgrounds(cs, layout, firstLine, endLine, x, y, width, alignment);

        // Scratch buffers per thread (Draw does not re-enter itself).
        var glyphBuffer = t_glyphs is { } gb && gb.Length >= p.Count ? gb : t_glyphs = new ushort[Math.Max(p.Count, 256)];
        var adjustBuffer = t_adjusts is { } ab && ab.Length >= p.Count ? ab : t_adjusts = new double[Math.Max(p.Count, 256)];
        List<Decoration>? decorations = null;
        var runs = p.Runs;

        var ellipsisLine = layout.Ellipsis is not null ? layout.Lines.Length - 1 : -1;
        var firstIndent = layout.FirstLineIndent;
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
                var lineIndent = firstIndent != 0 && (lineIndex == 0 || layout.Lines[lineIndex - 1].IsHardEnd) ? firstIndent : 0;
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
                    // The width of the piece is needed only to place the next piece of the line or a decoration.
                    var needWidth = end < line.VisibleEnd || run.HasExtras || lineIndex == ellipsisLine;
                    for (var k = i; k < end; k++)
                    {
                        ref readonly var glyph = ref g[k];
                        var flags = glyph.Flags;
                        if ((flags & GlyphFlags.SoftHyphen) != 0 && k != hyphenAt)
                            continue;
                        var isSpace = (flags & GlyphFlags.Space) != 0;
                        var kernUnits = glyph.KernUnits;
                        var glyphKern = kernUnits * scale; // 0 without kerning; no branch, since kerning comes and goes per glyph
                        var kern = k == lastVisible || (justifying && isSpace) ? 0 : glyphKern;
                        var extra = isSpace ? spaceExtra : 0;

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

                        glyphBuffer[n] = glyph.Glyph;
                        adjustBuffer[n] = (kern + extra) * toThousandths;
                        font.MarkUsed(glyph.Glyph, glyph.CodePoint);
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

            if (decorations is not null)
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
                else
                {
                    for (var k = i; k < end; k++)
                    {
                        var flags = g[k].Flags;
                        if ((flags & GlyphFlags.SoftHyphen) != 0 && k != hyphenAt)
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

            var face = run.Face;
            var scale = run.Scale;
            var style = run.Style;
            baseline -= run.BaselineShift;
            if (style.Underline || style.Strikethrough || style.Overline)
            {
                var color = style.DecorationColor ?? style.Color;
                // OpenType: post.underlinePosition and OS/2.yStrikeoutPosition are the position of the TOP edge
                // of the line relative to the baseline (negative = below).
                if (style.Underline)
                    DecorationLine(cs, style, color, x, baseline - face.UnderlinePosition * scale, width, face.UnderlineThickness * scale);
                if (style.Strikethrough)
                    DecorationLine(cs, style, color, x, baseline - face.StrikeoutPosition * scale, width, face.StrikeoutSize * scale);
                if (style.Overline)
                    DecorationLine(cs, style, color, x, baseline - face.Ascender * scale, width, face.UnderlineThickness * scale);
            }
            if (run.Link is { } link && context is not null)
                context.AddLink(x, top, width, height, link, run.IsSectionLink);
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
