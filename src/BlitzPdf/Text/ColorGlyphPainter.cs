using BlitzPdf.Fonts;
using BlitzPdf.Pdf;
using BlitzPdf.Svg;

namespace BlitzPdf.Text;

/// <summary>
/// The color glyphs (emoji) of a paragraph. The text itself contains them as empty glyphs of the right width, so that it
/// can be searched and copied; their drawings are placed above when the text is written. Each drawing is in the file once.
/// </summary>
internal sealed class ColorGlyphPainter
{
    private readonly record struct Key(int Face, ushort Glyph, Color Text);

    private readonly List<(ColorGlyph Drawing, Key Key, double X, double Baseline, double Scale)> _glyphs = [];

    /// <summary>Notes the glyph if it has colors.</summary>
    public static void Add(ref ColorGlyphPainter? painter, GlyphRun run, ushort glyph, double x, double baseline)
    {
        var colors = run.Face.Colors!;
        if (colors.Contains(glyph) && colors.Get(glyph, run.Style.Color) is { } drawing)
            (painter ??= new ColorGlyphPainter())._glyphs.Add((drawing, new Key(run.Face.Id, glyph, run.Style.Color), x, baseline, run.Scale));
    }

    public void Paint(ContentStream cs, PdfDocumentWriter doc)
    {
        foreach (var (glyph, key, x, baseline, scale) in _glyphs)
        {
            var drawing = glyph.Drawing;
            var form = doc.GetForm(key, drawing.Width, drawing.Height,
                content => new SvgRenderer(doc, FontLibrary.Default, FontLibrary.DefaultFamily, null, 0).Render(content, drawing));
            cs.SaveState();
            cs.Transform(scale, 0, 0, scale, x + glyph.Left * scale, baseline - glyph.Top * scale);
            cs.DrawXObject(form.Name);
            cs.RestoreState();
        }
    }
}
