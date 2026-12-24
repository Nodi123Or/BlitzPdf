namespace BlitzPdf.Layout;

/// <summary>
/// Elements stacked vertically with spacing. Splits across pages: an element that does not fit moves
/// to the next page (without spacing at the top), and an element that fits partially continues there.
/// </summary>
internal sealed class ColumnElement(ElementSource items, double spacing) : Element
{
    private const double Epsilon = 1e-3;
    private int _index;

    public ColumnElement(IReadOnlyList<Element> items, double spacing) : this(ElementSource.From(items), spacing) { }

    /// <summary>Children; built lazily for large columns (see <see cref="ElementSource"/>).</summary>
    public ElementSource Items { get; } = items;

    public override bool IsComplete => _index >= Items.Count;

    public override void Reset()
    {
        _index = 0;
        Items.ResetBuilt();
    }

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        if (_index >= Items.Count)
            return SpacePlan.Full(0, 0);

        var used = 0.0;
        var maxWidth = 0.0;
        for (var i = _index; i < Items.Count; i++)
        {
            var gap = i == _index ? 0 : spacing;
            if (used + gap > height + Epsilon)
                return SpacePlan.Partial(maxWidth, used);

            var plan = Items[i].Measure(page, width, height - used - gap);
            if (plan.IsWrap)
                return i == _index ? SpacePlan.Wrap : SpacePlan.Partial(maxWidth, used);

            used += gap + plan.Height;
            maxWidth = Math.Max(maxWidth, plan.Width);
            if (plan.Kind == PlanKind.Partial)
                return SpacePlan.Partial(maxWidth, used);
        }
        return SpacePlan.Full(maxWidth, used);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        var used = 0.0;
        var first = true;
        while (_index < Items.Count)
        {
            var gap = first ? 0 : spacing;
            if (used + gap > height + Epsilon)
                return;

            var item = Items[_index];
            var plan = item.Measure(context.Page, width, height - used - gap);
            if (plan.IsWrap)
                return;

            item.Draw(context, x, y + used + gap, width, plan.Height);
            used += gap + plan.Height;
            first = false;

            if (plan.Kind == PlanKind.Partial)
                return;
            _index++;
            Items.ReleaseBefore(_index);
        }
    }
}

internal enum RowItemKind : byte { Constant, Relative, Auto }

internal readonly record struct RowItem(RowItemKind Kind, double Size, Element Element)
{
    public static RowItem Constant(double width, Element element) => new(RowItemKind.Constant, width, element);
    public static RowItem Relative(double weight, Element element) => new(RowItemKind.Relative, weight, element);
    public static RowItem Auto(Element element) => new(RowItemKind.Auto, 0, element);
}

/// <summary>
/// Elements side by side: constant widths, "auto" (measured width) and relative (share the remainder).
/// Height = tallest child; every child gets the full row height. A row is not split across pages.
/// </summary>
internal sealed class RowElement(IReadOnlyList<RowItem> items, double spacing) : Element
{
    private double[] _widths = [];
    private double _widthsFor = double.NaN;

    public override bool IsComplete => base.IsComplete;

    public override void Reset()
    {
        ResetDrawn();
        foreach (var item in items)
            item.Element.Reset();
    }

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        var widths = Widths(page, width, height);
        if (widths is null)
            return SpacePlan.Wrap;

        var maxHeight = 0.0;
        var total = spacing * Math.Max(0, items.Count - 1);
        for (var i = 0; i < items.Count; i++)
        {
            var plan = items[i].Element.Measure(page, widths[i], height);
            if (plan.Kind != PlanKind.Full)
                return SpacePlan.Wrap;
            maxHeight = Math.Max(maxHeight, plan.Height);
            total += widths[i];
        }
        return SpacePlan.Full(total, maxHeight);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        var widths = Widths(context.Page, width, height) ?? throw new LayoutException("Row does not fit in the allocated width.");
        var cx = x;
        for (var i = 0; i < items.Count; i++)
        {
            items[i].Element.Draw(context, cx, y, widths[i], height);
            cx += widths[i] + spacing;
        }
        MarkDrawn();
    }

    private double[]? Widths(PageContext page, double width, double height)
    {
        if (width == _widthsFor)
            return _widths;

        var widths = new double[items.Count];
        var remaining = width - spacing * Math.Max(0, items.Count - 1);
        var relativeTotal = 0.0;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            switch (item.Kind)
            {
                case RowItemKind.Constant:
                    widths[i] = item.Size;
                    remaining -= item.Size;
                    break;
                case RowItemKind.Relative:
                    relativeTotal += item.Size;
                    break;
            }
        }
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Kind != RowItemKind.Auto)
                continue;
            var plan = items[i].Element.Measure(page, Math.Max(0, remaining), height);
            if (plan.IsWrap)
                return null;
            widths[i] = plan.Width;
            remaining -= plan.Width;
        }
        if (remaining < -1e-3)
            return null;
        for (var i = 0; i < items.Count; i++)
            if (items[i].Kind == RowItemKind.Relative)
                widths[i] = relativeTotal > 0 ? Math.Max(0, remaining) * items[i].Size / relativeTotal : 0;

        _widths = widths;
        _widthsFor = width;
        return widths;
    }
}
