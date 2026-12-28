namespace BlitzPdf.Layout;

// Elements around a single child that change where or when it is drawn: transformations, layers, and the rules
// of content flow (once, repeat, stop paging, conditions).

/// <summary>What <see cref="TransformElement"/> does; none of them changes the space the child takes.</summary>
internal enum TransformKind : byte { Translate, Rotate, FlipHorizontal, FlipVertical, FlipBoth }

/// <summary>Draws the child moved, rotated (around its top left corner) or mirrored (around the center of the space it is given). The layout is not affected.</summary>
internal sealed class TransformElement(Element child, TransformKind kind, double a = 0, double b = 0) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        Affine matrix;
        if (kind >= TransformKind.FlipHorizontal)
        {
            // Mirrored in the space the box takes: its own size when it has one, otherwise all it is given.
            if (Child is ConstrainedElement sized)
                (width, height) = (Math.Min(width, sized.MaxWidth ?? width), Math.Min(height, sized.MaxHeight ?? height));
            else if (Child is ShrinkElement && Child.Measure(context.Page, width, height) is { IsWrap: false } plan)
                (width, height) = (Math.Min(width, plan.Width), Math.Min(height, plan.Height));
        }
        switch (kind)
        {
            case TransformKind.Translate:
                matrix = new Affine(1, 0, 0, 1, a, b);
                break;
            case TransformKind.Rotate:
            {
                var radians = a * Math.PI / 180;
                var (cos, sin) = (Math.Cos(radians), Math.Sin(radians));
                // Rotation around (x, y): move there, rotate, move back.
                matrix = new Affine(cos, sin, -sin, cos, x - x * cos + y * sin, y - x * sin - y * cos);
                break;
            }
            case TransformKind.FlipHorizontal:
                matrix = new Affine(-1, 0, 0, 1, 2 * x + width, 0);
                break;
            case TransformKind.FlipVertical:
                matrix = new Affine(1, 0, 0, -1, 0, 2 * y + height);
                break;
            default:
                matrix = new Affine(-1, 0, 0, -1, 2 * x + width, 2 * y + height);
                break;
        }
        var saved = context.PushTransform(matrix);
        Child.Draw(context, x, y, width, height);
        context.PopTransform(saved);
    }
}

/// <summary>Scales the child; the child is laid out in the space divided by the scale, so the scaled result fits.</summary>
internal sealed class ScaleElement(Element child, double scaleX, double scaleY) : ContainerElement(child)
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(page, width / scaleX, height / scaleY);
        return plan.IsWrap ? plan : plan with { Width = plan.Width * scaleX, Height = plan.Height * scaleY };
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var saved = context.PushTransform(new Affine(scaleX, 0, 0, scaleY, x - x * scaleX, y - y * scaleY));
        Child.Draw(context, x, y, width / scaleX, height / scaleY);
        context.PopTransform(saved);
    }
}

/// <summary>Scales the child down until all of it fits in the given space (never up).</summary>
internal sealed class ScaleToFitElement(Element child) : ContainerElement(child)
{
    private const double MinScale = 0.02;
    private double _forWidth = double.NaN, _forHeight = double.NaN, _scale;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var scale = FindScale(page, width, height);
        if (scale <= 0)
            return SpacePlan.Wrap;
        var plan = Child.Measure(page, width / scale, height / scale);
        return SpacePlan.Full(plan.Width * scale, plan.Height * scale);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var scale = FindScale(context.Page, width, height);
        if (scale <= 0)
            return;
        var saved = context.PushTransform(new Affine(scale, 0, 0, scale, x - x * scale, y - y * scale));
        Child.Draw(context, x, y, width / scale, height / scale);
        context.PopTransform(saved);
    }

    private double FindScale(PageContext page, double width, double height)
    {
        if (width == _forWidth && height == _forHeight)
            return _scale;
        (_forWidth, _forHeight) = (width, height);
        if (double.IsInfinity(height) || Fits(1))
            return _scale = 1;
        if (!Fits(MinScale))
            return _scale = 0;
        // The largest scale that fits, to about 0.1 %.
        double low = MinScale, high = 1;
        for (var i = 0; i < 12; i++)
        {
            var middle = (low + high) / 2;
            if (Fits(middle)) low = middle;
            else high = middle;
        }
        return _scale = low;

        bool Fits(double scale) => Child.Measure(page, width / scale, height / scale).Kind == PlanKind.Full;
    }

    public override void Reset()
    {
        _forWidth = double.NaN;
        Child.Reset();
    }
}

/// <summary>Turns the child by 90° so that it is laid out in the turned space (width and height swap).</summary>
internal sealed class RotateLayoutElement(Element child, bool clockwise) : ContainerElement(child)
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(page, height, width);
        return plan.IsWrap ? plan : new SpacePlan(plan.Kind, plan.Height, plan.Width);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        // The child's origin is the top right corner (clockwise) or the bottom left one (counterclockwise) of the box.
        // The turned child may be narrower than the space: it stays at the left edge.
        var plan = Child.Measure(context.Page, height, width);
        if (!plan.IsWrap)
            width = Math.Min(width, plan.Height);
        var matrix = clockwise ? new Affine(0, 1, -1, 0, x + width, y) : new Affine(0, -1, 1, 0, x, y + height);
        var saved = context.PushTransform(matrix);
        Child.Draw(context, 0, 0, height, width);
        context.PopTransform(saved);
    }
}

/// <summary>The child gets a box of the given width-to-height ratio.</summary>
internal sealed class AspectRatioElement(Element child, double ratio, ImageScaling mode) : ContainerElement(child)
{
    private const double Epsilon = 1e-3;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var (w, h) = Size(width, height);
        if (w > width + Epsilon || h > height + Epsilon)
            return SpacePlan.Wrap;
        return Child.Measure(page, w, h).Kind == PlanKind.Full ? SpacePlan.Full(w, h) : SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var (w, h) = Size(width, height);
        Child.Draw(context, x, y, w, h);
    }

    private (double Width, double Height) Size(double width, double height)
    {
        var fit = double.IsInfinity(height) ? ImageScaling.FitWidth : double.IsInfinity(width) ? ImageScaling.FitHeight : mode;
        return fit switch
        {
            ImageScaling.FitHeight => (height * ratio, height),
            ImageScaling.FitArea => width / ratio <= height ? (width, width / ratio) : (height * ratio, height),
            _ => (width, width / ratio),
        };
    }
}

/// <summary>The child is laid out without size limits and drawn at its natural size; it takes no space itself.</summary>
internal sealed class UnconstrainedElement(Element child) : ContainerElement(child)
{
    /// <summary>The largest dimension of a PDF page (200 inches).</summary>
    private const double Max = 14400;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(page, Max, Max);
        return plan.IsWrap ? plan : new SpacePlan(plan.Kind, 0, 0);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(context.Page, Max, Max);
        if (!plan.IsWrap)
            Child.Draw(context, x, y, plan.Width, plan.Height);
    }
}

/// <summary>The child takes all the space it is offered, horizontally and/or vertically.</summary>
internal sealed class ExtendElement(Element child, bool horizontal, bool vertical) : ContainerElement(child)
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(page, width, height);
        if (plan.IsWrap)
            return plan;
        return new SpacePlan(plan.Kind,
            horizontal && double.IsFinite(width) ? width : plan.Width,
            vertical && double.IsFinite(height) ? height : plan.Height);
    }
}

/// <summary>The child is drawn at its measured size instead of the whole allocated space (so a background ends with the content).</summary>
internal sealed class ShrinkElement(Element child, bool horizontal, bool vertical) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var plan = Child.Measure(context.Page, width, height);
        if (plan.IsWrap)
            return;
        Child.Draw(context, x, y, horizontal ? Math.Min(width, plan.Width) : width, vertical ? Math.Min(height, plan.Height) : height);
    }
}

/// <summary>
/// Layers drawn over each other in the same space. The primary layer decides the size and the paging; the others are
/// drawn anew on every page the primary layer spans, when they fit.
/// </summary>
internal sealed class LayersElement(Element[] layers, int primary) : Element
{
    private Element Primary => layers[primary];

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        return Primary.Measure(page, width, height);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        for (var i = 0; i < layers.Length; i++)
        {
            var layer = layers[i];
            if (i == primary)
            {
                layer.Draw(context, x, y, width, height);
                continue;
            }
            layer.Reset();
            if (layer.Measure(context.Page, width, height).Kind == PlanKind.Full)
                layer.Draw(context, x, y, width, height);
        }
    }

    public override void Reset()
    {
        foreach (var layer in layers)
            layer.Reset();
    }

    public override bool IsComplete => Primary.IsComplete;

    public override object? Snapshot() => Primary.Snapshot();

    public override void Rollback(object? state) => Primary.Rollback(state);

    public override IEnumerable<Element> Children => layers;
}

/// <summary>Draws the child under (z &lt; 0) or over (z &gt; 0) everything else on the page, whatever the order in the document.</summary>
internal sealed class ZIndexElement(Element child, int z) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        if (context.IsDryRun || context.Layers is not { } layers || z == context.ZIndex)
        {
            Child.Draw(context, x, y, width, height);
            return;
        }
        var stream = layers.Get(z, context.Document);
        var layer = context.ForLayer(z, stream);
        if (context.HasTransform)
        {
            var m = context.Matrix;
            stream.SaveState();
            stream.Transform(m.A, m.B, m.C, m.D, m.E, m.F);
        }
        Child.Draw(layer, x, y, width, height);
        if (context.HasTransform)
            stream.RestoreState();
    }
}

/// <summary>
/// Content with a part before and a part after it that are repeated on every page the content spans
/// (a heading that says "continued", a subtotal line...).
/// </summary>
internal sealed class DecorationElement(Element? before, Element content, Element? after) : Element
{
    private const double Epsilon = 1e-3;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        if (!Fixed(before, page, width, height, out var top) || !Fixed(after, page, width, height, out var bottom))
            return SpacePlan.Wrap;
        if (top.Height + bottom.Height > height + Epsilon)
            return SpacePlan.Wrap;
        var plan = content.Measure(page, width, height - top.Height - bottom.Height);
        if (plan.IsWrap)
            return plan;
        return new SpacePlan(plan.Kind, Math.Max(plan.Width, Math.Max(top.Width, bottom.Width)), plan.Height + top.Height + bottom.Height);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        Fixed(before, context.Page, width, height, out var top);
        Fixed(after, context.Page, width, height, out var bottom);
        var tags = context.IsDryRun ? null : context.Document.Tags;
        if (tags is not null && _tagged)
            tags.Suppress++; // tagged PDF: the repetitions after the first drawing are artifacts
        before?.Draw(context, x, y, width, top.Height);
        if (tags is not null && _tagged)
            tags.Suppress--;
        content.Draw(context, x, y + top.Height, width, height - top.Height - bottom.Height);
        if (tags is not null && _tagged)
            tags.Suppress++;
        after?.Draw(context, x, y + height - bottom.Height, width, bottom.Height);
        if (tags is not null)
        {
            if (_tagged)
                tags.Suppress--;
            _tagged = true;
        }
    }

    private bool _tagged;

    /// <summary>A repeated part is drawn from its start every time and must fit whole.</summary>
    private static bool Fixed(Element? element, PageContext page, double width, double height, out SpacePlan plan)
    {
        plan = SpacePlan.Full(0, 0);
        if (element is null)
            return true;
        element.Reset();
        plan = element.Measure(page, width, height);
        return plan.Kind == PlanKind.Full;
    }

    public override void Reset()
    {
        _tagged = false;
        before?.Reset();
        content.Reset();
        after?.Reset();
    }

    public override bool IsComplete => content.IsComplete;

    public override object? Snapshot() => content.Snapshot();

    public override void Rollback(object? state) => content.Rollback(state);

    public override IEnumerable<Element> Children => new[] { before, content, after }.OfType<Element>();
}

/// <summary>
/// Shows the child only on the first page it appears on (<paramref name="skipFirst"/> = false) or on every page but
/// that one (true). It matters for content that is repeated: a page header, a table header, a repeated part.
/// </summary>
internal sealed class OccurrenceElement(Element child, bool skipFirst) : ContainerElement(child)
{
    // The first page: the first one the child was measured on. While nothing was drawn and the element was not
    // rewound (Reset), a later measurement means the content merely moved to the next page.
    private int _first = -1;
    private bool _final;
    private bool _started;

    private bool Visible(PageContext page)
    {
        if (_first < 0 || !_final && !_started)
            _first = page.PageIndex;
        var isFirst = page.PageIndex == _first;
        return skipFirst ? !isFirst : isFirst || _started && !Child.IsComplete;
    }

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        return Visible(page) ? Child.Measure(page, width, height) : SpacePlan.Full(0, 0);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        if (!Visible(context.Page))
            return;
        _started = true;
        Child.Draw(context, x, y, width, height);
    }

    public override void Reset()
    {
        if (_first >= 0)
            _final = true;
        _started = false;
        Child.Reset();
    }

    public override bool IsComplete => _first >= 0 && (Child.IsComplete || !_started);

    private sealed record State(int First, bool Final, bool Started, object? Child)
    {
        // First follows the current page until the content is drawn: that is not progress.
        public bool Equals(State? other) =>
            other is not null && Final == other.Final && Started == other.Started && Equals(Child, other.Child);

        public override int GetHashCode() => HashCode.Combine(Final, Started, Child);
    }

    public override object? Snapshot() => new State(_first, _final, _started, Child.Snapshot());

    public override void Rollback(object? state)
    {
        var s = (State)state!;
        (_first, _final, _started) = (s.First, s.Final, s.Started);
        Child.Rollback(s.Child);
    }
}

/// <summary>The child is drawn from its start on every page its container spans (a side bar next to long content).</summary>
internal sealed class RepeatElement(Element child) : ContainerElement(child)
{
    public override bool Repeats => true;

    public override bool IsComplete => true;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        Child.Reset();
        var plan = Child.Measure(page, width, height);
        return plan.Kind == PlanKind.Full ? plan : SpacePlan.Wrap;
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        Child.Reset();
        if (Child.Measure(context.Page, width, height).Kind != PlanKind.Full)
            return;
        if (context.Document.Tags is { } tags && !context.IsDryRun)
        {
            // Tagged PDF: the repetitions after the first drawing are artifacts.
            if (_tagged)
                tags.Suppress++;
            Child.Draw(context, x, y, width, height);
            if (_tagged)
                tags.Suppress--;
            _tagged = true;
            return;
        }
        Child.Draw(context, x, y, width, height);
    }

    private bool _tagged;

    public override object? Snapshot() => null;

    public override void Rollback(object? state) { }
}

/// <summary>Sets the reading direction of the content: rows, tables and start/end alignment follow it.</summary>
internal sealed class DirectionElement(Element child, bool rightToLeft) : ContainerElement(child)
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var outer = page.RightToLeft;
        page.RightToLeft = rightToLeft;
        try
        {
            return Child.Measure(page, width, height);
        }
        finally
        {
            page.RightToLeft = outer;
        }
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var page = context.Page;
        var outer = page.RightToLeft;
        page.RightToLeft = rightToLeft;
        try
        {
            Child.Draw(context, x, y, width, height);
        }
        finally
        {
            page.RightToLeft = outer;
        }
    }
}

/// <summary>Only what fits on the current page is drawn; the rest of the child is dropped.</summary>
internal sealed class StopPagingElement(Element child) : ContainerElement(child)
{
    private bool _done;

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        if (_done)
            return SpacePlan.Full(0, 0);
        var plan = Child.Measure(page, width, height);
        return plan.IsWrap ? SpacePlan.Full(0, 0) : SpacePlan.Full(plan.Width, plan.Height);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        if (_done)
            return;
        if (!Child.Measure(context.Page, width, height).IsWrap)
            Child.Draw(context, x, y, width, height);
        _done = true;
    }

    public override bool IsComplete => _done;

    public override void Reset()
    {
        _done = false;
        Child.Reset();
    }

    private sealed record State(bool Done, object? Child);

    public override object? Snapshot() => new State(_done, Child.Snapshot());

    public override void Rollback(object? state)
    {
        var s = (State)state!;
        _done = s.Done;
        Child.Rollback(s.Child);
    }
}

/// <summary>The child is shown only on pages for which the condition holds.</summary>
internal sealed class ShowIfElement(Element child, Func<PagePosition, bool> condition) : ContainerElement(child)
{
    private bool _hidden;

    private bool Visible(PageContext page) => condition(new PagePosition(page.PageNumber, page.TotalPages, page.PageIndex + 1));

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        return Visible(page) ? Child.Measure(page, width, height) : SpacePlan.Full(0, 0);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        _hidden = !Visible(context.Page);
        if (!_hidden)
            Child.Draw(context, x, y, width, height);
    }

    public override bool IsComplete => _hidden || Child.IsComplete;

    public override void Reset()
    {
        _hidden = false;
        Child.Reset();
    }

    private sealed record State(bool Hidden, object? Child);

    public override object? Snapshot() => new State(_hidden, Child.Snapshot());

    public override void Rollback(object? state)
    {
        var s = (State)state!;
        _hidden = s.Hidden;
        Child.Rollback(s.Child);
    }
}

/// <summary>A named part of the document: the target of internal links, with the pages it covers.</summary>
internal sealed class SectionElement(Element child, string name) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        if (!context.IsDryRun)
        {
            context.Page.State.MarkSection(context.Page.Scope, name, context.Page.PageIndex, context.Page.PageNumber);
            if (context.PdfPage is { } page)
                context.Document.AddDestination(name, page, context.PageHeight - context.ToPage(x, y, 0, 0).Y, context.Page.Scope);
        }
        Child.Draw(context, x, y, width, height);
    }
}

/// <summary>Records where the child was drawn, under a name (<see cref="PdfDocument.CapturedPositions"/>).</summary>
internal sealed class CapturePositionElement(Element child, string id) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        if (!context.IsDryRun)
        {
            var (px, py, pw, ph) = context.ToPage(x, y, width, height);
            var positions = context.Page.State.Positions;
            if (!positions.TryGetValue(id, out var list))
                positions[id] = list = [];
            list.Add(new ContentPosition(context.Page.PageIndex + 1, px, py, pw, ph));
        }
        Child.Draw(context, x, y, width, height);
    }
}

/// <summary>Content that is built only when the layout reaches it, and (unless cached) released when it has been drawn.</summary>
internal sealed class LazyElement(Func<Element> build, bool cache) : Element
{
    private Element? _child;
    private bool _complete;

    private Element Child => _child ??= build();

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        return _complete && _child is null ? SpacePlan.Full(0, 0) : Child.Measure(page, width, height);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        if (_complete && _child is null)
            return;
        var child = Child;
        child.Draw(context, x, y, width, height);
        if (child.IsComplete && !context.IsDryRun)
        {
            _complete = true;
            if (!cache)
                _child = null; // built again (in its initial state) only if the element is rewound
        }
    }

    public override bool IsComplete => _complete || _child is { IsComplete: true };

    public override void Reset()
    {
        _complete = false;
        _child?.Reset();
    }

    private sealed record State(bool Complete, object? Child);

    public override object? Snapshot() => new State(_complete, _child?.Snapshot());

    public override void Rollback(object? state)
    {
        var s = (State)state!;
        _complete = s.Complete;
        if (s.Child is not null || _child is not null)
            Child.Rollback(s.Child);
    }

    public override IEnumerable<Element> Children => _child is null ? [] : [_child];
}

/// <summary>A colored outline with a label around the child, to see what space an element takes while designing.</summary>
internal sealed class DebugAreaElement(Element child, string? label, Color color, Text.TextStyle labelStyle, Fonts.FontLibrary fonts) : ContainerElement(child)
{
    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        Child.Draw(context, x, y, width, height);

        var c = context.Canvas;
        c.FillRectangle(x, y, width, height, color.WithAlpha(0.12));
        c.SaveState();
        c.SetStrokeColor(color);
        c.SetLineWidth(0.75);
        c.Rectangle(x, y, width, height);
        c.Stroke();
        c.RestoreState();
        if (string.IsNullOrEmpty(label))
            return;
        var text = new Text.TextBlock(label, labelStyle with { Color = Color.White }, Text.TextAlignment.Left, fonts);
        var layout = text.Layout(double.PositiveInfinity);
        c.FillRectangle(x, y, layout.Width + 6, layout.Height + 2, color);
        Text.TextRenderer.Draw(c, context.Document, layout, 0, layout.Lines.Length, x + 3, y + 1, layout.Width,
            Text.TextAlignment.Left, context.Trace, context.Page.PageNumber);
    }

    public override string Describe() => string.IsNullOrEmpty(label) ? "DebugArea" : $"DebugArea \"{label}\"";
}

/// <summary>Gives the child a name that appears in layout error messages.</summary>
internal sealed class NamedElement(Element child, string name) : ContainerElement(child)
{
    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        try
        {
            return base.Measure(page, width, height);
        }
        catch (LayoutException e) when (!e.Named)
        {
            throw Name(e);
        }
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        try
        {
            Child.Draw(context, x, y, width, height);
        }
        catch (LayoutException e) when (!e.Named)
        {
            throw Name(e);
        }
    }

    /// <summary>The innermost named box is the one closest to the error, so it is the one the message gets.</summary>
    private LayoutException Name(LayoutException e) => new($"{e.Message} Box: \"{name}\".") { Named = true };

    public override string Describe() => $"\"{name}\"";
}

/// <summary>A gray area that stands for content that is not there yet; it fills the space it is given.</summary>
internal sealed class PlaceholderElement(string? label, Text.TextStyle style, Fonts.FontLibrary fonts) : Element
{
    private static readonly Color Fill = new(224, 224, 224);
    private static readonly Color Ink = new(117, 117, 117);

    public override SpacePlan Measure(PageContext page, double width, double height) => SpacePlan.Full(0, 0);

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        var c = context.Canvas;
        c.FillRectangle(x, y, width, height, Fill);
        if (width > 0 && height > 0)
        {
            if (string.IsNullOrEmpty(label))
            {
                // A crossed box: the usual sign for "a picture goes here".
                var size = Math.Min(Math.Min(width, height) * 0.5, 24);
                double left = x + (width - size) / 2, top = y + (height - size) / 2;
                c.SaveState();
                c.SetStrokeColor(Ink);
                c.SetLineWidth(Math.Max(0.5, size / 16));
                c.Rectangle(left, top, size, size);
                c.MoveTo(left, top);
                c.LineTo(left + size, top + size);
                c.MoveTo(left + size, top);
                c.LineTo(left, top + size);
                c.Stroke();
                c.RestoreState();
            }
            else
            {
                var text = new Text.TextBlock(label, style with { Color = Ink }, Text.TextAlignment.Center, fonts);
                var layout = text.Layout(Math.Max(0, width - 4));
                if (layout.Height <= height)
                    Text.TextRenderer.Draw(c, context.Document, layout, 0, layout.Lines.Length, x + 2, y + (height - layout.Height) / 2,
                        width - 4, Text.TextAlignment.Center, context.Trace, context.Page.PageNumber);
            }
        }
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();
}

/// <summary>An image chosen (or made) for the size of the space it gets; it fills that space.</summary>
internal sealed class DynamicImageElement(Func<ImageSize, Images.Image?> source) : Element
{
    public override SpacePlan Measure(PageContext page, double width, double height) =>
        SpacePlan.Full(double.IsFinite(width) ? width : 0, double.IsFinite(height) ? height : 0);

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        if (width > 0 && height > 0 && source(new ImageSize(width, height)) is { } image)
            context.Canvas.DrawImage(context.Document.GetImage(image, width, height), x, y, width, height);
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();
}

/// <summary>An SVG made for the size of the space it gets; it fills that space.</summary>
internal sealed class DynamicSvgElement(Func<ImageSize, string?> source, Fonts.FontLibrary fonts, string family) : Element
{
    public override SpacePlan Measure(PageContext page, double width, double height) =>
        SpacePlan.Full(double.IsFinite(width) ? width : 0, double.IsFinite(height) ? height : 0);

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        if (width > 0 && height > 0 && source(new ImageSize(width, height)) is { Length: > 0 } markup)
            new Svg.SvgElement(Images.SvgImage.Parse(markup), ImageScaling.Resize, fonts, family).Draw(context, x, y, width, height);
        MarkDrawn();
    }

    public override void Reset() => ResetDrawn();
}
