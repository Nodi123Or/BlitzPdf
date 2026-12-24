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
        var innerWidth = width - left - right;
        var innerHeight = height - top - bottom;
        if (innerWidth < 0 || innerHeight < 0)
            return SpacePlan.Wrap;

        var plan = Child.Measure(page, innerWidth, innerHeight);
        return plan.IsWrap ? plan : plan with { Width = plan.Width + left + right, Height = plan.Height + top + bottom };
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height) =>
        Child.Draw(context, x + left, y + top, width - left - right, height - top - bottom);
}

/// <summary>Background over the whole allocated space (not just the child's measured size).</summary>
internal sealed class BackgroundElement(Element child, Color color) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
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
        Child.Draw(context, x, y, width, height);

        var c = context.Canvas;
        if (top > 0) c.FillRectangle(x - left / 2, y - top / 2, width + (left + right) / 2, top, color);
        if (bottom > 0) c.FillRectangle(x - left / 2, y + height - bottom / 2, width + (left + right) / 2, bottom, color);
        if (left > 0) c.FillRectangle(x - left / 2, y - top / 2, left, height + (top + bottom) / 2, color);
        if (right > 0) c.FillRectangle(x + width - right / 2, y - top / 2, right, height + (top + bottom) / 2, color);
    }
}

/// <summary>Margin (M*), padding (P*) and border (B*) of a box: top, right, bottom, left.</summary>
internal sealed class BoxEdges
{
    /// <summary>All zero; never modified.</summary>
    public static readonly BoxEdges None = new();

    public double MT, MR, MB, ML;
    public double PT, PR, PB, PL;
    public double BT, BR, BB, BL;
    public Color BorderColor = Color.Black;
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
        var e = edges;
        if (margin)
        {
            width = width - e.ML - e.MR;
            height = height - e.MT - e.MB;
            if (width < 0 || height < 0)
                return SpacePlan.Wrap;
        }
        if (padding)
        {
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
        var e = edges;
        if (margin)
        {
            x += e.ML;
            y += e.MT;
            width = width - e.ML - e.MR;
            height = height - e.MT - e.MB;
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
}

internal enum HorizontalAlignment : byte { Left, Center, Right }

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
        var plan = Child.Measure(context.Page, width, height);
        if (plan.IsWrap)
            return;

        var childWidth = horizontal is null ? width : plan.Width;
        var childHeight = vertical is null ? height : plan.Height;
        var dx = horizontal switch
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
internal sealed class ConstrainedElement(Element child) : ContainerElement(child)
{
    public double? MinWidth { get; init; }
    public double? MaxWidth { get; init; }
    public double? MinHeight { get; init; }
    public double? MaxHeight { get; init; }

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        if (MinWidth > width || MinHeight > height)
            return SpacePlan.Wrap;

        var plan = Child.Measure(page, Math.Min(width, MaxWidth ?? width), Math.Min(height, MaxHeight ?? height));
        if (plan.IsWrap)
            return plan;

        return plan with
        {
            Width = Math.Clamp(plan.Width, MinWidth ?? 0, MaxWidth ?? double.MaxValue),
            Height = Math.Clamp(plan.Height, MinHeight ?? 0, MaxHeight ?? double.MaxValue),
        };
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height) =>
        Child.Draw(context, x, y, Math.Min(width, MaxWidth ?? width), Math.Min(height, MaxHeight ?? height));
}

/// <summary>Clickable link over the child's area.</summary>
internal sealed class HyperlinkElement(Element child, string uri) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        // The link covers the whole allocated space (in a table: the full row height without padding).
        Child.Draw(context, x, y, width, height);
        context.AddLink(x, y, width, height, uri);
    }
}

/// <summary>The child is not split across pages: it fits whole or moves to the next one.</summary>
internal sealed class ShowEntireElement(Element child) : ContainerElement(child)
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        var plan = Child.Measure(page, width, height);
        return plan.Kind == PlanKind.Full ? plan : SpacePlan.Wrap;
    }
}

/// <summary>Horizontal (or vertical) line of the given thickness.</summary>
internal sealed class LineElement(bool horizontal, double thickness, Color color) : Element
{
    public override SpacePlan Measure(PageContext page, double width, double height) =>
        horizontal
            ? thickness <= height ? SpacePlan.Full(0, thickness) : SpacePlan.Wrap
            : thickness <= width ? SpacePlan.Full(thickness, 0) : SpacePlan.Wrap;

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        if (horizontal)
            context.Canvas.StrokeLine(x, y + thickness / 2, x + width, y + thickness / 2, thickness, color);
        else
            context.Canvas.StrokeLine(x + thickness / 2, y, x + thickness / 2, y + height, thickness, color);
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();
}

/// <summary>Explicit page break: on first draw it takes up the rest of the page.</summary>
internal sealed class PageBreakElement : Element
{
    private bool _broken;

    public override SpacePlan Measure(PageContext page, double width, double height) =>
        _broken ? SpacePlan.Full(0, 0) : SpacePlan.Partial(0, height);

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        if (_broken)
            MarkDrawn();
        _broken = true;
    }

    public override bool IsComplete => _broken && base.IsComplete;

    public override void Reset()
    {
        _broken = false;
        ResetDrawn();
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
}

/// <summary>Image; not split across pages.</summary>
internal sealed class ImageElement(Images.Image image, ImageScaling scaling = ImageScaling.FitWidth) : Element
{
    private const double Epsilon = 1e-3;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        var (w, h) = Size(width, height);
        return w <= width + Epsilon && h <= height + Epsilon ? SpacePlan.Full(w, h) : SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        var (w, h) = Size(width, height);
        var resource = context.Document.GetImage(image);
        context.Canvas.DrawImage(resource, x, y, w, h);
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
        if (!_added && context.PdfPage is { } page)
        {
            context.Document.AddBookmark(title, level, page, context.PageHeight - y);
            _added = true;
        }
        Child.Draw(context, x, y, width, height);
    }

    public override void Reset()
    {
        _added = false;
        base.Reset();
    }
}
