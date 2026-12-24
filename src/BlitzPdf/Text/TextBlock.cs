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
    private readonly record struct Decoration(GlyphRun Run, double X, double Width, double Baseline);

    /// <summary>Draws lines [<paramref name="firstLine"/>, <paramref name="endLine"/>); the first drawn line starts at <paramref name="y"/>.</summary>
    public static void Draw(ContentStream cs, PdfDocumentWriter doc, TextLayout layout, int firstLine, int endLine,
        double x, double y, double width, TextAlignment alignment, List<TextTrace>? trace, int tracePage = 0)
    {
        var p = layout.Paragraph;
        var g = p.Glyphs;
        if (p.Count == 0)
            return;

        // Scratch buffers per thread (Draw does not re-enter itself).
        var glyphBuffer = t_glyphs is { } gb && gb.Length >= p.Count ? gb : t_glyphs = new ushort[Math.Max(p.Count, 256)];
        var adjustBuffer = t_adjusts is { } ab && ab.Length >= p.Count ? ab : t_adjusts = new double[Math.Max(p.Count, 256)];
        List<Decoration>? decorations = null;
        var runs = p.Runs;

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
                var free = width - line.Width;
                var cx = x + alignment switch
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

                var i = line.Start;
                while (i < line.VisibleEnd)
                {
                    var runIndex = p.RunAt(i);
                    var run = runs[runIndex];
                    var end = Math.Min(line.VisibleEnd, p.RunEnd(runIndex));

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
                    var charSpacing = run.Style.LetterSpacing * run.FontSize;
                    if (charSpacing != currentCharSpacing)
                    {
                        cs.SetCharacterSpacing(charSpacing);
                        currentCharSpacing = charSpacing;
                    }

                    // Letter spacing is split half before, half after a character: the first character starts half a spacing to the right.
                    cs.SetTextPositionFlipped(cx + charSpacing / 2, baseline);

                    var n = 0;
                    var segmentWidth = 0.0;
                    var toThousandths = -1000.0 / run.FontSize;
                    var scale = run.Scale;
                    var letterSpacing = run.LetterSpacing;
                    var lastVisible = line.VisibleEnd - 1;
                    // The width of the piece is needed only to place the next piece of the line or a decoration.
                    var needWidth = end < line.VisibleEnd || run.Style.Underline || run.Style.Strikethrough;
                    for (var k = i; k < end; k++)
                    {
                        ref readonly var glyph = ref g[k];
                        var flags = glyph.Flags;
                        var isSpace = (flags & GlyphFlags.Space) != 0;
                        var kernUnits = glyph.KernUnits;
                        var glyphKern = kernUnits * scale; // 0 without kerning; no branch, since kerning comes and goes per glyph
                        var kern = k == lastVisible || (justifying && isSpace) ? 0 : glyphKern;
                        var extra = isSpace ? justify : 0;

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

                    cs.ShowGlyphsAdjusted(glyphBuffer.AsSpan(0, n), adjustBuffer.AsSpan(0, n));

                    if (trace is not null)
                    {
                        var sb = new System.Text.StringBuilder(end - i);
                        for (var k = i; k < end; k++)
                            sb.Append(char.ConvertFromUtf32(g[k].CodePoint));
                        trace.Add(new TextTrace(tracePage, cx + charSpacing / 2, baseline, sb.ToString(), run.Face.PostScriptName, run.FontSize));
                    }

                    if (run.Style.Underline || run.Style.Strikethrough)
                    {
                        if (decorations is null)
                        {
                            decorations = t_decorations ??= new List<Decoration>(4);
                            decorations.Clear();
                        }
                        decorations.Add(new Decoration(run, cx, segmentWidth, baseline));
                    }

                    cx += segmentWidth;
                    i = end;
                }
                top += line.Height;
            }

            if (currentCharSpacing != 0)
                cs.SetCharacterSpacing(0); // Tc is part of the graphics state and survives ET
            cs.EndText();

            if (decorations is not null)
            {
                DrawDecorations(cs, decorations);
                decorations.Clear(); // do not keep fonts and styles alive
            }
        }
    }

    [ThreadStatic]
    private static List<Decoration>? t_decorations;

    [ThreadStatic]
    private static ushort[]? t_glyphs;

    [ThreadStatic]
    private static double[]? t_adjusts;

    private static void DrawDecorations(ContentStream cs, List<Decoration> decorations)
    {
        foreach (var (run, x, width, baseline) in decorations)
        {
            var face = run.Face;
            var scale = run.Scale;
            // OpenType: post.underlinePosition and OS/2.yStrikeoutPosition are the position of the TOP edge
            // of the line relative to the baseline (negative = below).
            if (run.Style.Underline)
                cs.FillRectangle(x, baseline - face.UnderlinePosition * scale, width, face.UnderlineThickness * scale, run.Style.Color);
            if (run.Style.Strikethrough)
                cs.FillRectangle(x, baseline - face.StrikeoutPosition * scale, width, face.StrikeoutSize * scale, run.Style.Color);
        }
    }
}
