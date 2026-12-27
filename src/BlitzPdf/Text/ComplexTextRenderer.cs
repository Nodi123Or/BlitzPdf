using BlitzPdf.Pdf;
using BlitzPdf.Text.Shaping;

namespace BlitzPdf.Text;

/// <summary>
/// Draws paragraphs shaped by <see cref="ComplexTextShaper"/>: the glyphs of a line are put in visual order
/// (UAX #9, rule L2) and placed one after another, marks displaced by their offsets.
/// </summary>
internal static class ComplexTextRenderer
{
    /// <summary>A piece of one run on one line, in the order it is drawn: glyphs <c>order[First..End)</c>.</summary>
    private readonly record struct Piece(int Line, int Run, int First, int End, double X, double Width);

    public static void Draw(ContentStream cs, PdfDocumentWriter doc, TextLayout layout, int firstLine, int endLine,
        double x, double y, double width, TextAlignment alignment, List<TextTrace>? trace, int tracePage, Layout.DrawContext? context, TextRenderer.ShadowCollector? collector)
    {
        var p = layout.Paragraph;
        var complex = p.Complex!;
        var g = p.Glyphs;
        var runs = p.Runs;
        var levels = complex.Levels;

        // Pass 1: the visual order of every line and the place of every piece.
        var order = new int[p.Count];
        var pieces = new List<Piece>(endLine - firstLine + 4);
        var lineJustify = new double[endLine - firstLine];
        for (var lineIndex = firstLine; lineIndex < endLine; lineIndex++)
        {
            var line = layout.Lines[lineIndex];
            var n = line.VisibleEnd - line.Start;
            if (n <= 0)
                continue;
            var lineOrder = order.AsSpan(line.Start, n);
            if (complex.AnyRightToLeft)
            {
                BidiAlgorithm.ReorderVisual(levels.AsSpan(line.Start, n), lineOrder);
                for (var v = 0; v < n; v++)
                    lineOrder[v] += line.Start;
            }
            else
            {
                for (var v = 0; v < n; v++)
                    lineOrder[v] = line.Start + v;
            }

            var free = width - line.Width - layout.IndentOf(lineIndex);
            // The indentation is on the side the paragraph starts at.
            var indentLeft = complex.RightToLeft ? 0 : layout.IndentOf(lineIndex);
            var cx = x + indentLeft + alignment switch
            {
                TextAlignment.Center => free / 2,
                TextAlignment.Right => free,
                _ => 0,
            };
            var justify = alignment == TextAlignment.Justify && !line.IsHardEnd && line.SpaceCount > 0 && free > 0 ? free / line.SpaceCount : 0;
            lineJustify[lineIndex - firstLine] = justify;
            var lastVisible = line.VisibleEnd - 1;
            var hyphenAt = HyphenAt(g, line);

            var v0 = 0;
            while (v0 < n)
            {
                var runIndex = p.RunAt(lineOrder[v0]);
                var run = runs[runIndex];
                int runFirst = p.RunStart(runIndex), runEnd = p.RunEnd(runIndex);
                var v1 = v0 + 1;
                while (v1 < n && lineOrder[v1] >= runFirst && lineOrder[v1] < runEnd)
                    v1++;
                var pieceWidth = 0.0;
                for (var v = v0; v < v1; v++)
                    pieceWidth += run.IsTab ? layout.Tabs![lineOrder[v]].Width : Advance(p, run, lineOrder[v], lastVisible, hyphenAt, justify);
                pieces.Add(new Piece(lineIndex, runIndex, line.Start + v0, line.Start + v1, cx, pieceWidth));
                cx += pieceWidth;
                v0 = v1;
            }
        }

        // Backgrounds are below all glyphs.
        if (p.HasBackground)
        {
            var top = y;
            var at = 0;
            for (var lineIndex = firstLine; lineIndex < endLine; lineIndex++)
            {
                var line = layout.Lines[lineIndex];
                for (; at < pieces.Count && pieces[at].Line == lineIndex; at++)
                    if (runs[pieces[at].Run].Style.BackgroundColor is { } background)
                        cs.FillRectangle(pieces[at].X, top, pieces[at].Width, line.Height, background);
                top += line.Height;
            }
        }

        // Pass 2: glyphs.
        List<TextRenderer.Decoration>? decorations = null;
        ColorGlyphPainter? painter = null;
        Span<ushort> one = stackalloc ushort[1];
        Span<double> none = stackalloc double[1];
        var glyphBuffer = new ushort[64];
        var adjustBuffer = new double[64];
        EmbeddedFont? currentFont = null;
        var currentSize = -1.0;
        Color? currentColor = null;
        var currentCharSpacing = 0.0;
        var ellipsisLine = layout.Ellipsis is not null ? layout.Lines.Length - 1 : -1;

        cs.BeginText();
        {
            var top = y;
            var at = 0;
            for (var lineIndex = firstLine; lineIndex < endLine; lineIndex++)
            {
                var line = layout.Lines[lineIndex];
                var baseline = top + line.Baseline;
                var lastVisible = line.VisibleEnd - 1;
                var hyphenAt = HyphenAt(g, line);
                var justify = lineJustify[lineIndex - firstLine];
                var lineEndX = x + (complex.RightToLeft ? 0 : layout.IndentOf(lineIndex));

                for (; at < pieces.Count && pieces[at].Line == lineIndex; at++)
                {
                    var piece = pieces[at];
                    var run = runs[piece.Run];
                    lineEndX = piece.X + piece.Width;
                    if (run.Inline is not null)
                    {
                        (decorations ??= []).Add(new TextRenderer.Decoration(run, piece.X, piece.Width, baseline, top, line.Height));
                        continue;
                    }
                    if (run.IsTab)
                    {
                        if (layout.Tabs![order[piece.First]].Leader is { Length: > 0 } leader && collector is null)
                        {
                            TextRenderer.DrawLeader(cs, doc, run, leader, x, piece.X, piece.Width, baseline, ref painter);
                            (currentFont, currentSize, currentColor, currentCharSpacing) = (null, -1, null, run.LetterSpacing);
                        }
                        if (run.HasExtras)
                            (decorations ??= []).Add(new TextRenderer.Decoration(run, piece.X, piece.Width, baseline, top, line.Height));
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

                    var scale = run.Scale;
                    var toThousandths = -1000.0 / run.FontSize;
                    var colored = collector is null && face.Colors is not null;
                    var textY = baseline - run.BaselineShift;
                    var pen = piece.X;
                    var n = 0;
                    var count = piece.End - piece.First;
                    if (glyphBuffer.Length < count)
                    {
                        glyphBuffer = new ushort[count];
                        adjustBuffer = new double[count];
                    }
                    for (var v = piece.First; v < piece.End; v++)
                    {
                        var k = order[v];
                        ref readonly var glyph = ref g[k];
                        var flags = glyph.Flags;
                        if ((flags & (GlyphFlags.Newline | GlyphFlags.Invisible)) != 0 || ((flags & GlyphFlags.SoftHyphen) != 0 && k != hyphenAt))
                            continue;
                        var advance = Advance(p, run, k, lastVisible, hyphenAt, justify);
                        var code = complex.Ligatures is { } ligatures && ligatures.TryGetValue(k, out var text)
                            ? font.MarkUsed(glyph.Glyph, glyph.CodePoint, text)
                            : font.MarkUsed(glyph.Glyph, glyph.CodePoint);

                        int xo = complex.XOffsets[k], yo = complex.YOffsets[k];
                        collector?.Add(run, glyph.Glyph, pen + xo * scale + charSpacing / 2, textY - yo * scale);
                        if (colored)
                            ColorGlyphPainter.Add(ref painter, run, glyph.Glyph, pen + xo * scale + charSpacing / 2, textY - yo * scale);
                        if (xo != 0 || yo != 0)
                        {
                            // A displaced glyph (a mark) is placed on its own.
                            Flush(cs, glyphBuffer, adjustBuffer, ref n);
                            cs.SetTextPositionFlipped(pen + xo * scale + charSpacing / 2, textY - yo * scale);
                            one[0] = code;
                            cs.ShowGlyphsAdjusted(one, none);
                        }
                        else
                        {
                            if (n == 0)
                                cs.SetTextPositionFlipped(pen + charSpacing / 2, textY);
                            glyphBuffer[n] = code;
                            // What the advance differs by from the font's own width (kerning, justification, word spacing).
                            adjustBuffer[n] = (advance - (face.GetAdvance(glyph.Glyph) * scale + charSpacing)) * toThousandths;
                            n++;
                        }
                        pen += advance;
                    }
                    Flush(cs, glyphBuffer, adjustBuffer, ref n);

                    if (trace is not null)
                        trace.Add(new TextTrace(tracePage, piece.X + charSpacing / 2, textY, SourceText(p, complex, order, piece, hyphenAt), face.PostScriptName, run.FontSize));
                    if (run.HasExtras)
                        (decorations ??= []).Add(new TextRenderer.Decoration(run, piece.X, piece.Width, baseline, top, line.Height));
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
                    cs.SetTextPositionFlipped(lineEndX + run.LetterSpacing / 2, baseline - run.BaselineShift);
                    for (var k = 0; k < ellipsis.Glyphs.Length; k++)
                        font.MarkUsed(ellipsis.Glyphs[k], ellipsis.CodePoints[k]);
                    cs.ShowGlyphs(ellipsis.Glyphs);
                    trace?.Add(new TextTrace(tracePage, lineEndX + run.LetterSpacing / 2, baseline - run.BaselineShift,
                        string.Concat(ellipsis.CodePoints.Select(char.ConvertFromUtf32)), run.Face.PostScriptName, run.FontSize));
                }
                top += line.Height;
            }
        }
        if (currentCharSpacing != 0)
            cs.SetCharacterSpacing(0);
        cs.EndText();
        painter?.Paint(cs, doc);

        if (collector is not null)
            collector.Decorations = decorations ?? [];
        else if (decorations is not null)
            TextRenderer.DrawDecorations(cs, decorations, context);
    }

    private static void Flush(ContentStream cs, ushort[] glyphs, double[] adjusts, ref int n)
    {
        if (n > 0)
            cs.ShowGlyphsAdjusted(glyphs.AsSpan(0, n), adjusts.AsSpan(0, n));
        n = 0;
    }

    /// <summary>The soft hyphen the line was broken after (the only one that is drawn), or -1.</summary>
    private static int HyphenAt(ShapedGlyph[] g, in TextLine line)
    {
        var lastVisible = line.VisibleEnd - 1;
        return !line.IsHardEnd && line.End == line.VisibleEnd && lastVisible >= line.Start
               && (g[lastVisible].Flags & GlyphFlags.SoftHyphen) != 0 ? lastVisible : -1;
    }

    /// <summary>Width of glyph <paramref name="k"/> on its line: the same sum the line breaker measured, plus justification.</summary>
    private static double Advance(ShapedParagraph p, GlyphRun run, int k, int lastVisible, int hyphenAt, double justify)
    {
        if (run.Inline is not null)
            return run.LetterSpacing;
        ref readonly var glyph = ref p.Glyphs[k];
        var flags = glyph.Flags;
        if ((flags & (GlyphFlags.Newline | GlyphFlags.Invisible)) != 0)
            return 0;
        if ((flags & GlyphFlags.SoftHyphen) != 0)
            return k == hyphenAt ? p.HyphenAdvance(k) : 0;
        var advance = run.Face.GetAdvance(glyph.Glyph) * run.Scale + run.LetterSpacing;
        if (k != lastVisible)
            advance += glyph.KernUnits * run.Scale;
        if ((flags & GlyphFlags.Space) != 0)
            advance += run.WordSpacing + justify;
        return advance;
    }

    /// <summary>The characters a piece was shaped from, in reading order (for tests and diagnostics).</summary>
    private static string SourceText(ShapedParagraph p, ComplexGlyphs complex, int[] order, in Piece piece, int hyphenAt)
    {
        int low = int.MaxValue, high = -1;
        for (var v = piece.First; v < piece.End; v++)
        {
            low = Math.Min(low, order[v]);
            high = Math.Max(high, order[v]);
        }
        var from = complex.Clusters[low];
        var to = high + 1 < p.Count ? complex.Clusters[high + 1] : complex.Text.Length;
        var text = complex.Text[from..Math.Max(from, to)].Replace("\u00AD", "", StringComparison.Ordinal);
        return hyphenAt >= low && hyphenAt <= high ? text + "-" : text;
    }
}
