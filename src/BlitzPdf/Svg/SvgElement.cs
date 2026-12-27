using BlitzPdf.Fonts;
using BlitzPdf.Images;
using BlitzPdf.Layout;

namespace BlitzPdf.Svg;

/// <summary>
/// An SVG image in the layout: sized like a raster image (by its aspect ratio), never split across pages.
/// The drawing is written once per document as a form XObject and placed with a transformation.
/// </summary>
internal sealed class SvgElement(SvgImage svg, ImageScaling scaling, FontLibrary fonts, string fallbackFamily) : Element
{
    private const double Epsilon = 1e-3;

    /// <summary>One form per image, font library and fallback font (text depends on them).</summary>
    private readonly record struct FormKey(int Svg, FontLibrary Fonts, string Family);

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        var (w, h) = Size(width, height);
        if (w <= width + Epsilon && h <= height + Epsilon)
            return SpacePlan.Full(w, h);
        page.Diagnostics?.Because($"The SVG image is {w:0.##} × {h:0.##} pt at this place; ImageFit.Area makes it as large as fits, and a fixed width or height also limits it.");
        return SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        var (w, h) = Size(width, height);
        var drawing = svg.Drawing;
        var form = context.Document.GetForm(new FormKey(svg.Id, fonts, fallbackFamily), drawing.Width, drawing.Height,
            cs => new SvgRenderer(context.Document, fonts, fallbackFamily, context.Trace, context.Page.PageNumber).Render(cs, drawing));

        // The viewport goes into the box; when the box has another shape (fit = stretch) the SVG's own
        // preserveAspectRatio decides, as it would for a resized viewport.
        var map = Math.Abs(w / h - svg.AspectRatio) < 1e-6
            ? Matrix.Scale(w / drawing.Width, h / drawing.Height)
            : SvgValues.ViewBox((0, 0, drawing.Width, drawing.Height), w, h, drawing.PreserveAspectRatio);
        var cs = context.Canvas;
        cs.SaveState();
        cs.Rectangle(x, y, w, h);
        cs.Clip();
        cs.Transform(map.A, map.B, map.C, map.D, x + map.E, y + map.F);
        cs.DrawXObject(form.Name);
        cs.RestoreState();
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();

    private (double Width, double Height) Size(double width, double height)
    {
        var ratio = svg.AspectRatio;
        var mode = double.IsInfinity(height) ? ImageScaling.FitWidth : scaling;
        return mode switch
        {
            ImageScaling.FitWidth => (width, width / ratio),
            ImageScaling.FitHeight => (height * ratio, height),
            ImageScaling.FitArea => width / ratio <= height ? (width, width / ratio) : (height * ratio, height),
            _ => (width, height),
        };
    }
}
