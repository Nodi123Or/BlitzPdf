using BlitzPdf.Text;

namespace BlitzPdf.Layout;

/// <summary>Empty space (or an empty cell).</summary>
internal sealed class EmptyElement : Element
{
    public override SpacePlan Measure(PageContext page, double width, double height) => SpacePlan.Full(0, 0);

    public override void Draw(DrawContext context, double x, double y, double width, double height) => MarkDrawn();

    public override void Reset() => ResetDrawn();
}

/// <summary>Inner spacing around the child.</summary>
internal sealed class PaddingElement(Element child, double top, double right, double bottom, double left) : ContainerElement(child)
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var innerWidth = width - left - right;
        var innerHeight = height - top - bottom;
        if (innerWidth < 0)
            page.Diagnostics?.TooWide("The padding", left + right, width);
        if (innerWidth < 0 || innerHeight < 0)
            return SpacePlan.Wrap;

        var plan = Child.Measure(page, innerWidth, innerHeight);
        return plan.IsWrap ? plan : plan with { Width = plan.Width + left + right, Height = plan.Height + top + bottom };
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        Child.Draw(context, x + left, y + top, width - left - right, height - top - bottom);
    }
}

/// <summary>Background over the whole allocated space (not just the child's measured size).</summary>
internal sealed class BackgroundElement(Element child, Color color) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        context.Canvas.FillRectangle(x, y, width, height, color);
        Child.Draw(context, x, y, width, height);
    }
}

/// <summary>
/// Per-side border. It takes up no space: the line is drawn centered on the
/// edge of the allocated space (half inside, half outside).
/// </summary>
internal sealed class BorderElement(Element child, double top, double right, double bottom, double left, Color color) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        Child.Draw(context, x, y, width, height);

        var c = context.Canvas;
        if (top > 0) c.FillRectangle(x - left / 2, y - top / 2, width + (left + right) / 2, top, color);
        if (bottom > 0) c.FillRectangle(x - left / 2, y + height - bottom / 2, width + (left + right) / 2, bottom, color);
        if (left > 0) c.FillRectangle(x - left / 2, y - top / 2, left, height + (top + bottom) / 2, color);
        if (right > 0) c.FillRectangle(x + width - right / 2, y - top / 2, right, height + (top + bottom) / 2, color);
    }
}

/// <summary>Margin (M*), padding (P*) and border (B*) of a box: top, right, bottom, left.</summary>
internal class BoxEdges
{
    /// <summary>All zero; never modified.</summary>
    public static readonly BoxEdges None = new();

    public double MT, MR, MB, ML;
    public double PT, PR, PB, PL;
    public double BT, BR, BB, BL;
    public Color BorderColor = Color.Black;

    /// <summary>The sides whose color was given on its own (bit 0 = top, then clockwise).</summary>
    public byte ColoredSides;

    /// <summary>
    /// Rounded corners, gradients, shadow, border alignment: rare, so they live in <see cref="FancyBoxEdges"/>
    /// (a box per table cell stays small).
    /// </summary>
    public virtual BoxLook? Look => null;

    public double RTL => Look?.RTL ?? 0;
    public double RTR => Look?.RTR ?? 0;
    public double RBR => Look?.RBR ?? 0;
    public double RBL => Look?.RBL ?? 0;
    public BorderAlignment BorderAlign => Look?.BorderAlign ?? BorderAlignment.Middle;
    public LinearGradient? BackgroundGradient => Look?.BackgroundGradient;
    public LinearGradient? BorderGradient => Look?.BorderGradient;
    public BoxShadow? Shadow => Look?.Shadow;

    public bool HasRadius => Look is { } l && (l.RTL != 0 || l.RTR != 0 || l.RBR != 0 || l.RBL != 0);

    /// <summary>Anything beyond plain rectangles of one color (drawn by the slower, general path).</summary>
    public bool IsFancy => Look is { } l && (HasRadius || l.BorderAlign != BorderAlignment.Middle || l.SideColors is not null || l.BackgroundGradient is not null || l.BorderGradient is not null || l.Shadow is not null);
}

/// <summary>The rarely used parts of a box's appearance (see <see cref="BoxEdges.Look"/>).</summary>
/// <summary>Edges of a box that also has a <see cref="BoxLook"/>.</summary>
internal sealed class FancyBoxEdges : BoxEdges
{
    public FancyBoxEdges(BoxEdges? plain)
    {
        if (plain is null)
            return;
        (MT, MR, MB, ML) = (plain.MT, plain.MR, plain.MB, plain.ML);
        (PT, PR, PB, PL) = (plain.PT, plain.PR, plain.PB, plain.PL);
        (BT, BR, BB, BL) = (plain.BT, plain.BR, plain.BB, plain.BL);
        BorderColor = plain.BorderColor;
        ColoredSides = plain.ColoredSides;
    }

    public override BoxLook Look { get; } = new();
}

internal sealed class BoxLook
{
    /// <summary>Corner radii: top left, top right, bottom right, bottom left.</summary>
    public double RTL, RTR, RBR, RBL;
    public BorderAlignment BorderAlign;
    public LinearGradient? BackgroundGradient;
    public LinearGradient? BorderGradient;
    public BoxShadow? Shadow;

    /// <summary>Border colors of the top, right, bottom and left side when they are not all the same.</summary>
    public Color[]? SideColors;
}

/// <summary>Colors spread evenly along a line at an angle (0° = left to right, 90° = top to bottom).</summary>
internal sealed class LinearGradient(double angle, Color[] colors)
{
    public double Angle { get; } = angle;
    public Color[] Colors { get; } = colors;

    private string? _shading;

    /// <summary>A shading along the x axis from 0 to 1; <see cref="Paint"/> maps it onto a box.</summary>
    private string Shading
    {
        get
        {
            if (_shading is not null)
                return _shading;
            var sb = new System.Text.StringBuilder("<</ShadingType 2/ColorSpace/DeviceRGB/Coords[0 0 1 0]/Function ");
            if (Colors.Length == 2)
            {
                sb.Append($"<</FunctionType 2/Domain[0 1]/C0[{Rgb(Colors[0])}]/C1[{Rgb(Colors[1])}]/N 1>>");
            }
            else
            {
                sb.Append("<</FunctionType 3/Domain[0 1]/Functions[");
                for (var i = 0; i + 1 < Colors.Length; i++)
                    sb.Append($"<</FunctionType 2/Domain[0 1]/C0[{Rgb(Colors[i])}]/C1[{Rgb(Colors[i + 1])}]/N 1>>");
                sb.Append("]/Bounds[");
                for (var i = 1; i < Colors.Length - 1; i++)
                    sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"{(i > 1 ? " " : "")}{(double)i / (Colors.Length - 1):0.####}");
                sb.Append("]/Encode[");
                for (var i = 0; i < Colors.Length - 1; i++)
                    sb.Append(i > 0 ? " 0 1" : "0 1");
                sb.Append("]>>");
            }
            sb.Append("/Extend[true true]>>");
            return _shading = sb.ToString();

            static string Rgb(Color c) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{c.R / 255.0:0.###} {c.G / 255.0:0.###} {c.B / 255.0:0.###}");
        }
    }

    /// <summary>Paints the gradient of the box (x, y, width, height) over the current clip. Call between q and Q, after clipping.</summary>
    public void Paint(DrawContext context, double x, double y, double width, double height)
    {
        var radians = Angle * Math.PI / 180;
        var (cos, sin) = (Math.Cos(radians), Math.Sin(radians));
        // The gradient line goes through the center and is as long as the box seen along the angle (as in CSS).
        var length = Math.Abs(width * cos) + Math.Abs(height * sin);
        if (length <= 0)
            return;
        var startX = x + width / 2 - length / 2 * cos;
        var startY = y + height / 2 - length / 2 * sin;
        context.Canvas.Transform(length * cos, length * sin, -length * sin, length * cos, startX, startY);
        context.Canvas.PaintShading(context.Document.GetShading(Shading));
    }
}

/// <summary>
/// Margin, background, border and padding of one box in a single element. It measures and draws exactly like a
/// <see cref="PaddingElement"/> (margin) around a <see cref="BackgroundElement"/> around a <see cref="BorderElement"/>
/// around a <see cref="PaddingElement"/> (padding), with one object and one call per box instead of up to four.
/// The edges are read from the box description, which does not change while the document is rendered.
/// </summary>
internal sealed class BoxElement(Element child, BoxEdges edges, Color? background, bool padding, bool border, bool margin) : ContainerElement(child)
{
    private readonly Color _background = background ?? default;
    private readonly bool _hasBackground = background is not null;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var e = edges;
        if (margin)
        {
            if (width < e.ML + e.MR)
                page.Diagnostics?.TooWide("The margin", e.ML + e.MR, width);
            width = width - e.ML - e.MR;
            height = height - e.MT - e.MB;
            if (width < 0 || height < 0)
                return SpacePlan.Wrap;
        }
        if (padding)
        {
            if (width < e.PL + e.PR)
                page.Diagnostics?.TooWide("The padding", e.PL + e.PR, width);
            width = width - e.PL - e.PR;
            height = height - e.PT - e.PB;
            if (width < 0 || height < 0)
                return SpacePlan.Wrap;
        }

        var plan = Child.Measure(page, width, height);
        if (plan.IsWrap)
            return plan;

        var planWidth = plan.Width;
        var planHeight = plan.Height;
        if (padding)
        {
            planWidth = planWidth + e.PL + e.PR;
            planHeight = planHeight + e.PT + e.PB;
        }
        if (margin)
        {
            planWidth = planWidth + e.ML + e.MR;
            planHeight = planHeight + e.MT + e.MB;
        }
        return new SpacePlan(plan.Kind, planWidth, planHeight);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var e = edges;
        if (margin)
        {
            x += e.ML;
            y += e.MT;
            width = width - e.ML - e.MR;
            height = height - e.MT - e.MB;
        }
        if (edges is FancyBoxEdges)
        {
            DrawFancy(context, x, y, width, height);
            return;
        }
        if (_hasBackground)
            context.Canvas.FillRectangle(x, y, width, height, _background);

        if (padding)
            Child.Draw(context, x + e.PL, y + e.PT, width - e.PL - e.PR, height - e.PT - e.PB);
        else
            Child.Draw(context, x, y, width, height);

        if (border)
        {
            var c = context.Canvas;
            var color = e.BorderColor;
            if (e.BT > 0) c.FillRectangle(x - e.BL / 2, y - e.BT / 2, width + (e.BL + e.BR) / 2, e.BT, color);
            if (e.BB > 0) c.FillRectangle(x - e.BL / 2, y + height - e.BB / 2, width + (e.BL + e.BR) / 2, e.BB, color);
            if (e.BL > 0) c.FillRectangle(x - e.BL / 2, y - e.BT / 2, e.BL, height + (e.BT + e.BB) / 2, color);
            if (e.BR > 0) c.FillRectangle(x + width - e.BR / 2, y - e.BT / 2, e.BR, height + (e.BT + e.BB) / 2, color);
        }
    }

    /// <summary>Rounded corners, gradients, shadow and border alignment: paths instead of plain rectangles.</summary>
    private void DrawFancy(DrawContext context, double x, double y, double width, double height)
    {
        var e = edges;
        var c = context.Canvas;
        var limit = Math.Min(width, height) / 2;
        double tl = Math.Min(e.RTL, limit), tr = Math.Min(e.RTR, limit), br = Math.Min(e.RBR, limit), bl = Math.Min(e.RBL, limit);
        var rounded = e.HasRadius;

        if (e.Shadow is { } shadow)
            DrawShadow(c, shadow, x, y, width, height, tl, tr, br, bl);

        if (e.BackgroundGradient is { } gradient)
        {
            c.SaveState();
            c.RoundedRectangle(x, y, width, height, tl, tr, br, bl);
            c.Clip();
            gradient.Paint(context, x, y, width, height);
            c.RestoreState();
        }
        else if (_hasBackground)
        {
            if (rounded)
            {
                c.SetFillColor(_background);
                c.RoundedRectangle(x, y, width, height, tl, tr, br, bl);
                c.Fill();
            }
            else
            {
                c.FillRectangle(x, y, width, height, _background);
            }
        }

        if (rounded)
        {
            // Content does not paint outside the rounded corners.
            c.SaveState();
            c.RoundedRectangle(x, y, width, height, tl, tr, br, bl);
            c.Clip();
        }
        if (padding)
            Child.Draw(context, x + e.PL, y + e.PT, width - e.PL - e.PR, height - e.PT - e.PB);
        else
            Child.Draw(context, x, y, width, height);
        if (rounded)
            c.RestoreState();

        if (!border)
            return;
        // How much of each border lies outside the box: half by default, none or all with an alignment.
        var outside = e.BorderAlign switch { BorderAlignment.Inside => 0.0, BorderAlignment.Outside => 1.0, _ => 0.5 };
        var inside = 1 - outside;
        double ox = x - e.BL * outside, oy = y - e.BT * outside;
        double ow = width + (e.BL + e.BR) * outside, oh = height + (e.BT + e.BB) * outside;
        double ix = x + e.BL * inside, iy = y + e.BT * inside;
        double iw = width - (e.BL + e.BR) * inside, ih = height - (e.BT + e.BB) * inside;
        var borderGradient = e.BorderGradient;
        if (borderGradient is null && e.Look?.SideColors is { } sideColors)
        {
            DrawSides(sideColors);
            return;
        }
        if (borderGradient is not null)
            c.SaveState();
        else
            c.SetFillColor(e.BorderColor);
        Ring();
        if (borderGradient is not null)
        {
            c.ClipEvenOdd();
            borderGradient.Paint(context, ox, oy, ow, oh);
            c.RestoreState();
        }
        else
        {
            c.FillEvenOdd();
        }

        void Ring()
        {
            c.RoundedRectangle(ox, oy, ow, oh,
                Outer(tl, e.BT, e.BL), Outer(tr, e.BT, e.BR), Outer(br, e.BB, e.BR), Outer(bl, e.BB, e.BL));
            if (iw > 0 && ih > 0)
                c.RoundedRectangle(ix, iy, iw, ih,
                    Inner(tl, e.BT, e.BL), Inner(tr, e.BT, e.BR), Inner(br, e.BB, e.BR), Inner(bl, e.BB, e.BL));
        }

        // Every side in its own color; two sides meet in the corner along the line from the outer to the inner corner.
        void DrawSides(Color[] colors)
        {
            if (iw <= 0 || ih <= 0)
                (ix, iy, iw, ih) = (ox + ow / 2, oy + oh / 2, 0, 0); // borders wider than the box
            Span<(double X, double Y)> outer = [(ox, oy), (ox + ow, oy), (ox + ow, oy + oh), (ox, oy + oh)];
            Span<(double X, double Y)> inner = [(ix, iy), (ix + iw, iy), (ix + iw, iy + ih), (ix, iy + ih)];
            ReadOnlySpan<double> widths = [e.BT, e.BR, e.BB, e.BL];
            for (var side = 0; side < 4; side++)
            {
                if (widths[side] <= 0)
                    continue;
                var next = (side + 1) % 4;
                var (from, to) = (inner[side], inner[next]);
                if (rounded)
                {
                    // The ring is thicker in a rounded corner: the dividing line goes on to the middle of the box.
                    c.SaveState();
                    (from, to) = (Extend(outer[side], from), Extend(outer[next], to));
                }
                c.MoveTo(outer[side].X, outer[side].Y);
                c.LineTo(outer[next].X, outer[next].Y);
                c.LineTo(to.X, to.Y);
                c.LineTo(from.X, from.Y);
                c.ClosePath();
                if (rounded)
                {
                    c.Clip();
                    c.SetFillColor(colors[side]);
                    Ring();
                    c.FillEvenOdd();
                    c.RestoreState();
                }
                else
                {
                    c.SetFillColor(colors[side]);
                    c.Fill();
                }
            }

            (double X, double Y) Extend((double X, double Y) corner, (double X, double Y) through)
            {
                double dx = through.X - corner.X, dy = through.Y - corner.Y;
                var longest = Math.Min(dx == 0 ? double.MaxValue : ow / 2 / Math.Abs(dx), dy == 0 ? double.MaxValue : oh / 2 / Math.Abs(dy));
                return longest == double.MaxValue ? corner : (corner.X + dx * longest, corner.Y + dy * longest);
            }
        }

        double Outer(double radius, double a, double b) => radius <= 0 ? 0 : radius + Math.Max(a, b) * outside;
        double Inner(double radius, double a, double b) => Math.Max(0, radius - Math.Max(a, b) * inside);
    }

    private static void DrawShadow(Pdf.ContentStream c, BoxShadow shadow, double x, double y, double width, double height,
        double tl, double tr, double br, double bl)
    {
        var color = shadow.Color;
        if (color.A == 0)
            return;
        x += shadow.OffsetX - shadow.Spread;
        y += shadow.OffsetY - shadow.Spread;
        width += 2 * shadow.Spread;
        height += 2 * shadow.Spread;
        if (width <= 0 || height <= 0)
            return;
        double Grow(double radius, double by) => radius <= 0 && by <= 0 ? 0 : Math.Max(0, radius + shadow.Spread + by);

        if (shadow.Blur <= 0)
        {
            c.SetFillColor(color);
            c.RoundedRectangle(x, y, width, height, Grow(tl, 0), Grow(tr, 0), Grow(br, 0), Grow(bl, 0));
            c.Fill();
            return;
        }

        // The blur is approximated by nested shapes of low opacity, from the outer edge of the blur inwards;
        // together they reach the shadow's opacity where the blur ends.
        var steps = (int)Math.Clamp(Math.Ceiling(shadow.Blur * 1.5), 8, 28);
        var target = color.A / 255.0;
        var previous = 0.0;
        for (var i = 1; i <= steps; i++)
        {
            var t = (double)i / steps;
            var coverage = target * t * t * (3 - 2 * t); // smooth step: close to the profile of a Gaussian blur
            var alpha = previous >= 1 ? 0 : 1 - (1 - coverage) / (1 - previous);
            previous = coverage;
            var grow = shadow.Blur * (1 - 2 * (i - 0.5) / steps);
            double w = width + 2 * grow, h = height + 2 * grow;
            if (w <= 0 || h <= 0 || alpha <= 0)
                continue;
            c.SetFillColor(color.WithAlpha(Math.Clamp(alpha, 0, 1)));
            var r = Math.Min(w, h) / 2;
            c.RoundedRectangle(x - grow, y - grow, w, h,
                Math.Min(r, Grow(tl, grow + shadow.Blur / 2)), Math.Min(r, Grow(tr, grow + shadow.Blur / 2)),
                Math.Min(r, Grow(br, grow + shadow.Blur / 2)), Math.Min(r, Grow(bl, grow + shadow.Blur / 2)));
            c.Fill();
        }
    }
}

internal enum HorizontalAlignment : byte { Left, Center, Right, Start, End }

internal enum VerticalAlignment : byte { Top, Middle, Bottom }

/// <summary>The child takes only its measured size and is aligned within the allocated space.</summary>
internal sealed class AlignmentElement : ContainerElement
{
    private readonly HorizontalAlignment? horizontal;
    private readonly VerticalAlignment? vertical;

    public AlignmentElement(Element child, HorizontalAlignment? horizontal, VerticalAlignment? vertical) : base(child)
    {
        this.horizontal = horizontal;
        this.vertical = vertical;
        if (horizontal is { } h)
            PropagateTextAlignment(child, h switch
            {
                HorizontalAlignment.Center => TextAlignment.Center,
                HorizontalAlignment.Right => TextAlignment.Right,
                HorizontalAlignment.Start => TextAlignment.Start,
                HorizontalAlignment.End => TextAlignment.End,
                _ => TextAlignment.Left,
            });
    }

    /// <summary>
    /// Text without an explicit alignment inherits the alignment of the enclosing Align* container
    /// (visible when text wraps: all lines are right-aligned, not just the block).
    /// </summary>
    private static void PropagateTextAlignment(Element element, TextAlignment alignment)
    {
        switch (element)
        {
            case TextElement text:
                text.InheritAlignment(alignment);
                break;
            case AlignmentElement:
                break; // inner alignment takes precedence
            case ContainerElement container:
                PropagateTextAlignment(container.Child, alignment);
                break;
            case ColumnElement column:
                // Also for children of a lazy column that have not been built yet.
                column.Items.ForEach(item => PropagateTextAlignment(item, alignment));
                break;
        }
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(context.Page, width, height);
        if (plan.IsWrap)
            return;

        var childWidth = horizontal is null ? width : plan.Width;
        var childHeight = vertical is null ? height : plan.Height;
        var side = horizontal;
        if (side >= HorizontalAlignment.Start)
            side = (side == HorizontalAlignment.Start) != context.Page.RightToLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        var dx = side switch
        {
            HorizontalAlignment.Center => (width - childWidth) / 2,
            HorizontalAlignment.Right => width - childWidth,
            _ => 0,
        };
        var dy = vertical switch
        {
            VerticalAlignment.Middle => (height - childHeight) / 2,
            VerticalAlignment.Bottom => height - childHeight,
            _ => 0,
        };
        Child.Draw(context, x + dx, y + dy, childWidth, childHeight);
    }
}

/// <summary>Size constraints (fixed, minimum, maximum width/height).</summary>
internal class ConstrainedElement(Element child) : ContainerElement(child)
{
    public double? MinWidth { get; init; }
    public double? MaxWidth { get; init; }
    public double? MinHeight { get; init; }
    public double? MaxHeight { get; init; }

    /// <summary>The height is fixed (<see cref="Box.Height"/>): content that does not fit in it is an error, not a page break.</summary>
    public virtual bool FixedHeight => false;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        if (MinWidth > width + 1e-3 || MinHeight > height + 1e-3)
        {
            if (MinWidth > width + 1e-3)
                page.Diagnostics?.TooWide("The box", MinWidth.Value, width);
            else
                page.Diagnostics?.Because($"The box needs a height of {MinHeight:0.##} pt, but only {height:0.##} pt are available.");
            return SpacePlan.Wrap;
        }

        var plan = Child.Measure(page, Math.Min(width, MaxWidth ?? width), Math.Min(height, MaxHeight ?? height));
        if (FixedHeight && plan.Kind != PlanKind.Full && !(MinWidth > width))
            throw new LayoutException(
                $"Content does not fit in the fixed height of {MaxHeight:0.##} pt (width {Math.Min(width, MaxWidth ?? width):0.##} pt), page {page.PageNumber}. " +
                "Use MinHeight for \"at least this high\", or MaxHeight to let the content continue on the next page.");
        if (plan.IsWrap)
            return plan;

        return plan with
        {
            Width = Math.Clamp(plan.Width, MinWidth ?? 0, MaxWidth ?? double.MaxValue),
            Height = Math.Clamp(plan.Height, MinHeight ?? 0, MaxHeight ?? double.MaxValue),
        };
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        Child.Draw(context, x, y, Math.Min(width, MaxWidth ?? width), Math.Min(height, MaxHeight ?? height));
    }
}

/// <summary>A <see cref="ConstrainedElement"/> with a fixed height (a class of its own keeps the common one small).</summary>
internal sealed class FixedHeightElement(Element child) : ConstrainedElement(child)
{
    public override bool FixedHeight => true;
}

/// <summary>Clickable link over the child's area.</summary>
internal sealed class HyperlinkElement(Element child, string uri, bool isInternal = false) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        // The link covers the whole allocated space (in a table: the full row height without padding).
        if (context.Document.Tags is { } tags && tags.CanTag(context.IsDryRun, context.PdfPage))
        {
            // Tagged PDF: the content and the annotation belong to one Link element.
            var previous = tags.Current;
            var link = previous is { Type: "Link" } ? previous : tags.NewNode("Link");
            tags.Current = link;
            Child.Draw(context, x, y, width, height);
            tags.Current = previous;
            tags.PendingLink = link;
        }
        else
            Child.Draw(context, x, y, width, height);
        context.AddLink(x, y, width, height, uri, isInternal);
    }
}

/// <summary>The child is not split across pages: it fits whole or moves to the next one.</summary>
internal sealed class ShowEntireElement(Element child) : ContainerElement(child)
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(page, width, height);
        return plan.Kind == PlanKind.Full ? plan : SpacePlan.Wrap;
    }
}

/// <summary>
/// The child stays on one page when it can: it moves to the next page instead of being split. Only content that does
/// not fit on an empty page either is split (<see cref="PageContext.Relaxed"/>).
/// </summary>
internal sealed class KeepTogetherElement(Element child) : ContainerElement(child)
{
    private bool _started;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(page, width, height);
        return plan.Kind == PlanKind.Full || _started || page.Relaxed ? plan : SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        _started = true;
        Child.Draw(context, x, y, width, height);
    }

    public override void Reset()
    {
        _started = false;
        Child.Reset();
    }

    private sealed record State(bool Started, object? Child);

    public override object? Snapshot() => new State(_started, Child.Snapshot());

    public override void Rollback(object? state)
    {
        var s = (State)state!;
        _started = s.Started;
        Child.Rollback(s.Child);
    }
}

/// <summary>A page break before the child unless at least <paramref name="minHeight"/> of it fits here.</summary>
internal sealed class EnsureSpaceElement(Element child, double minHeight) : ContainerElement(child)
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(page, width, height);
        if (plan.Kind != PlanKind.Partial || page.Relaxed)
            return plan;
        if (height < minHeight - 1e-3)
            return SpacePlan.Wrap;
        // The part takes at least the height it asked for. Containers draw it with the height reported here: with less
        // than minHeight it would refuse to be drawn, on this page and on all that follow.
        return plan.Height < minHeight ? SpacePlan.Partial(plan.Width, Math.Min(minHeight, height)) : plan;
    }
}

/// <summary>Horizontal (or vertical) line of the given thickness.</summary>
internal sealed class LineElement(bool horizontal, double thickness, Color color, double[]? dash = null, LinearGradient? gradient = null) : Element
{
    public override SpacePlan Measure(PageContext page, double width, double height) =>
        horizontal
            ? thickness <= height ? SpacePlan.Full(0, thickness) : SpacePlan.Wrap
            : thickness <= width ? SpacePlan.Full(thickness, 0) : SpacePlan.Wrap;

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        if (dash is not null || gradient is not null)
            DrawStyled(context, x, y, width, height);
        else if (horizontal)
            context.Canvas.StrokeLine(x, y + thickness / 2, x + width, y + thickness / 2, thickness, color);
        else
            context.Canvas.StrokeLine(x + thickness / 2, y, x + thickness / 2, y + height, thickness, color);
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();

    private void DrawStyled(DrawContext context, double x, double y, double width, double height)
    {
        var c = context.Canvas;
        c.SaveState();
        var (x1, y1, x2, y2) = horizontal
            ? (x, y + thickness / 2, x + width, y + thickness / 2)
            : (x + thickness / 2, y, x + thickness / 2, y + height);
        if (gradient is null)
        {
            c.SetDash(dash);
            c.StrokeLine(x1, y1, x2, y2, thickness, color);
        }
        else
        {
            // The line (or its dashes) as a clip, filled with the gradient.
            var (lw, lh) = horizontal ? (width, thickness) : (thickness, height);
            if (dash is { Length: > 0 })
            {
                var length = horizontal ? width : height;
                var total = 0.0;
                foreach (var d in dash)
                    total += d;
                var position = 0.0;
                for (var i = 0; total > 0 && position < length; i++)
                {
                    var piece = Math.Min(dash[i % dash.Length], length - position);
                    // Odd pieces are gaps; an odd number of values repeats with the roles swapped, as in PDF.
                    if (i % 2 == 0 && piece > 0)
                    {
                        if (horizontal) c.Rectangle(x + position, y, piece, thickness);
                        else c.Rectangle(x, y + position, thickness, piece);
                    }
                    position += dash[i % dash.Length];
                }
            }
            else
            {
                c.Rectangle(x, y, lw, lh);
            }
            c.Clip();
            gradient.Paint(context, x, y, lw, lh);
        }
        c.RestoreState();
    }
}

/// <summary>Explicit page break: on first draw it takes up the rest of the page.</summary>
internal sealed class PageBreakElement : Element
{
    private bool _broken;

    public override SpacePlan Measure(PageContext page, double width, double height) =>
        _broken || double.IsInfinity(height) ? SpacePlan.Full(0, 0) : SpacePlan.Partial(0, height);

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        if (_broken)
            MarkDrawn();
        _broken = true;
    }

    public override bool IsComplete => _broken && base.IsComplete;

    public override bool OnlyPageBreakLeft => _broken;

    public override void Reset()
    {
        _broken = false;
        ResetDrawn();
    }

    public override object? Snapshot() => (_broken ? 1 : 0) | (DrawnOnce ? 2 : 0);

    public override void Rollback(object? state)
    {
        var bits = state is int value ? value : 0;
        _broken = (bits & 1) != 0;
        DrawnOnce = (bits & 2) != 0;
    }
}

/// <summary>How an image fits into the allocated space.</summary>
internal enum ImageScaling : byte
{
    /// <summary>Full width, height from the aspect ratio (default).</summary>
    FitWidth,

    /// <summary>Full height, width from the aspect ratio.</summary>
    FitHeight,

    /// <summary>Largest size that fits in the space, preserving the aspect ratio.</summary>
    FitArea,

    /// <summary>Stretch to fill the whole space (aspect ratio not preserved).</summary>
    Resize,

    /// <summary>Fill the whole space preserving the aspect ratio; what does not fit is cut off (centered).</summary>
    Cover,
}

/// <summary>Image; not split across pages.</summary>
internal sealed class ImageElement(Images.Image image, ImageScaling scaling = ImageScaling.FitWidth) : Element
{
    private const double Epsilon = 1e-3;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        var (w, h) = Size(width, height);
        if (w <= width + Epsilon && h <= height + Epsilon)
            return SpacePlan.Full(w, h);
        page.Diagnostics?.Because($"The image is {w:0.##} × {h:0.##} pt at this place; ImageFit.Area makes it as large as fits, and a fixed width or height also limits it.");
        return SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        if (scaling == ImageScaling.Cover && !double.IsInfinity(height))
        {
            var ratio = image.AspectRatio;
            var (cw, ch) = width / ratio >= height ? (width, width / ratio) : (height * ratio, height);
            var resource = context.Document.GetImage(image, cw, ch);
            var c = context.Canvas;
            c.SaveState();
            c.Rectangle(x, y, width, height);
            c.Clip();
            c.DrawImage(resource, x + (width - cw) / 2, y + (height - ch) / 2, cw, ch);
            c.RestoreState();
        }
        else
        {
            var (w, h) = Size(width, height);
            context.Canvas.DrawImage(context.Document.GetImage(image, w, h), x, y, w, h);
        }
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();

    private (double Width, double Height) Size(double width, double height)
    {
        var ratio = image.AspectRatio;
        // Without a height limit (e.g. measuring a table cell) only full width makes sense.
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

/// <summary>Bookmark (outline) at the position where the child is first drawn.</summary>
internal sealed class BookmarkElement(Element child, string title, int level) : ContainerElement(child)
{
    private bool _added;

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        if (!_added && !context.IsDryRun && context.PdfPage is { } page)
        {
            context.Document.AddBookmark(title, level, page, context.PageHeight - context.ToPage(x, y, 0, 0).Y);
            _added = true;
        }
        Child.Draw(context, x, y, width, height);
    }

    public override void Reset()
    {
        _added = false;
        base.Reset();
    }

    // A bookmark is added only by a real drawing (a trial run has no page), so _added needs no snapshot.
}
