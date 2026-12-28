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

    public override bool OnlyPageBreakLeft => _index == Items.Count - 1 && Items[_index].OnlyPageBreakLeft;

    public override void Reset()
    {
        _index = 0;
        Items.ResetBuilt();
    }

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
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
            {
                if (i != _index)
                    return SpacePlan.Partial(maxWidth, used);
                page.Diagnostics?.Wrapped(Items[i], width, height - used - gap);
                return SpacePlan.Wrap;
            }

            used += gap + plan.Height;
            maxWidth = Math.Max(maxWidth, plan.Width);
            if (plan.Kind == PlanKind.Partial)
                return SpacePlan.Partial(maxWidth, used);
        }
        return SpacePlan.Full(maxWidth, used);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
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
            if (!context.IsDryRun)
                Items.ReleaseBefore(_index);
        }
    }

    private sealed record State(int Index, object? Item);

    public override object? Snapshot() => _index == 0 && (Items.Count == 0 || Items[0].Snapshot() is null)
        ? null
        : new State(_index, _index < Items.Count ? Items[_index].Snapshot() : null);

    public override void Rollback(object? state)
    {
        var (index, item) = state is State s ? (s.Index, s.Item) : (0, null);
        // Items drawn after the snapshot go back to their start; the item that was current continues where it was.
        for (var i = Math.Min(_index, Items.Count - 1); i > index; i--)
            Items[i].Reset();
        _index = index;
        if (index < Items.Count)
            Items[index].Rollback(item);
    }

    public override IEnumerable<Element> Children => Enumerable.Range(0, Items.Count).Select(i => Items[i]);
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
/// Height = tallest child; every child gets the full row height. A row that does not fit is split: every child
/// draws what fits and continues on the next page, where finished children are not drawn again.
/// </summary>
internal sealed class RowElement(IReadOnlyList<RowItem> items, double spacing) : Element
{
    private double[] _widths = [];
    private double _widthsFor = double.NaN;

    /// <summary>The page the widths were found on; an auto item may have another width on another page (page numbers, ShowIf, SkipOnce).</summary>
    private int _widthsPage = -1;
    private readonly bool _hasAuto = HasAuto(items);

    private static bool HasAuto(IReadOnlyList<RowItem> items)
    {
        for (var i = 0; i < items.Count; i++)
            if (items[i].Kind == RowItemKind.Auto)
                return true;
        return false;
    }

    /// <summary>Children that are completely drawn; allocated only when the row is split.</summary>
    private bool[]? _done;
    private bool _complete;

    /// <summary>The last measurement found that the row does not fit whole.</summary>
    private bool _partial;

    public override bool IsComplete => _complete;

    public override void Reset()
    {
        _done = null;
        _complete = false;
        _partial = false;
        foreach (var item in items)
            item.Element.Reset();
    }

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        var widths = Widths(page, width, height);
        if (widths is null)
            return SpacePlan.Wrap;

        var done = _done;
        var kind = PlanKind.Full;
        var maxHeight = 0.0;
        var total = spacing * Math.Max(0, items.Count - 1);
        for (var i = 0; i < items.Count; i++)
        {
            total += widths[i];
            if (done is not null && done[i])
                continue;
            var plan = items[i].Element.Measure(page, widths[i], height);
            if (plan.Kind != PlanKind.Full)
            {
                if (plan.IsWrap)
                {
                    page.Diagnostics?.Wrapped(items[i].Element, widths[i], height);
                    return SpacePlan.Wrap;
                }
                kind = PlanKind.Partial;
            }
            if (items[i].Kind == RowItemKind.Relative && plan.TooWideFor(widths[i]))
            {
                page.Diagnostics?.Because(
                    $"Only {widths[i]:0.##} pt of the width are left for item {i + 1} of the row. Make the items next to it narrower, or give them relative widths.");
                return SpacePlan.Wrap;
            }
            maxHeight = Math.Max(maxHeight, plan.Height);
        }
        _partial = kind == PlanKind.Partial;
        return new SpacePlan(kind, total, maxHeight);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var widths = Widths(context.Page, width, height) ?? throw new LayoutException("Row does not fit in the allocated width.");
        var cx = x;
        // Right to left: the first item is on the right.
        var mirror = context.Page.RightToLeft ? 2 * x + width : double.NaN;
        if (!_partial && _done is null)
        {
            for (var i = 0; i < items.Count; i++)
            {
                items[i].Element.Draw(context, double.IsNaN(mirror) ? cx : mirror - cx - widths[i], y, widths[i], height);
                cx += widths[i] + spacing;
            }
            _complete = true;
            return;
        }

        // Split row: unfinished children draw what fits in this part.
        var done = _done ??= new bool[items.Count];
        var complete = true;
        for (var i = 0; i < items.Count; i++)
        {
            var element = items[i].Element;
            if (!done[i])
            {
                var plan = element.Measure(context.Page, widths[i], height);
                if (!plan.IsWrap)
                {
                    element.Draw(context, double.IsNaN(mirror) ? cx : mirror - cx - widths[i], y, widths[i], height);
                    if (plan.Kind == PlanKind.Full && !element.Repeats)
                        done[i] = true;
                }
                complete &= done[i] || element.Repeats;
            }
            cx += widths[i] + spacing;
        }
        _complete = complete;
    }

    private sealed record State(bool Complete, bool Partial, bool[]? Done, object?[] Items)
    {
        // The result of the last measurement (Partial) is not progress.
        public bool Equals(State? other) =>
            other is not null && Complete == other.Complete && Done.AsSpan().SequenceEqual(other.Done) && Items.AsSpan().SequenceEqual(other.Items);

        public override int GetHashCode() => HashCode.Combine(Complete, Items.Length);
    }

    public override object? Snapshot()
    {
        var states = new object?[items.Count];
        for (var i = 0; i < states.Length; i++)
            states[i] = items[i].Element.Snapshot();
        return new State(_complete, _partial, (bool[]?)_done?.Clone(), states);
    }

    public override void Rollback(object? state)
    {
        var s = (State)state!;
        (_complete, _partial, _done) = (s.Complete, s.Partial, (bool[]?)s.Done?.Clone());
        for (var i = 0; i < items.Count; i++)
            items[i].Element.Rollback(s.Items[i]);
    }

    public override IEnumerable<Element> Children => items.Select(i => i.Element);

    private double[]? Widths(PageContext page, double width, double height)
    {
        // A row that continues from the previous page keeps its widths.
        if (width == _widthsFor && (!_hasAuto || _widthsPage == page.PageIndex || _done is not null))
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
            {
                if (page.Diagnostics is { } diagnostics)
                {
                    // Too narrow, or only too high? Then it does not fit with any height either.
                    if (items[i].Element.Measure(page, Math.Max(0, remaining), double.PositiveInfinity).IsWrap)
                        diagnostics.Because($"Only {Math.Max(0, remaining):0.##} pt of the width are left for item {i + 1} of the row.");
                    diagnostics.Wrapped(items[i].Element, Math.Max(0, remaining), height);
                }
                return null;
            }
            widths[i] = plan.Width;
            remaining -= plan.Width;
        }
        if (remaining < -1e-3)
        {
            page.Diagnostics?.Because($"The items of the row need {width - remaining:0.##} pt, but only {width:0.##} pt are available. " +
                "Make them narrower, or use Relative items.");
            return null;
        }
        for (var i = 0; i < items.Count; i++)
            if (items[i].Kind == RowItemKind.Relative)
                widths[i] = relativeTotal > 0 ? Math.Max(0, remaining) * items[i].Size / relativeTotal : 0;

        _widths = widths;
        _widthsFor = width;
        _widthsPage = page.PageIndex;
        return widths;
    }
}

/// <summary>How the elements of a line of <see cref="InlinedElement"/> are spread over the width.</summary>
internal enum InlineDistribution : byte { Left, Center, Right, Justify, SpaceAround }

/// <summary>
/// Elements placed one after another like words: a line is filled, then the next one starts. Lines move to the next
/// page as a whole; a single element is never split.
/// </summary>
internal sealed class InlinedElement(Element[] items, double horizontalSpacing, double verticalSpacing,
    InlineDistribution distribution, VerticalAlignment lineAlignment) : Element
{
    private const double Epsilon = 1e-3;
    private int _index;
    private double _sizesFor = double.NaN;
    private (double Width, double Height)[] _sizes = [];

    public override bool IsComplete => _index >= items.Length;

    public override void Reset()
    {
        _index = 0;
        foreach (var item in items)
            item.Reset();
    }

    public override object? Snapshot() => _index;

    public override void Rollback(object? state)
    {
        var index = state is int i ? i : 0;
        for (var k = index; k < Math.Min(_index, items.Length); k++)
            items[k].Reset();
        _index = index;
    }

    public override IEnumerable<Element> Children => items;

    private (double Width, double Height)[] Sizes(PageContext page, double width)
    {
        if (width == _sizesFor)
            return _sizes;
        var sizes = new (double, double)[items.Length];
        for (var i = _index; i < items.Length; i++)
        {
            var plan = items[i].Measure(page, width, double.PositiveInfinity);
            sizes[i] = plan.Kind == PlanKind.Full ? (Math.Min(plan.Width, width), plan.Height) : (width, 0);
        }
        _sizesFor = width;
        return _sizes = sizes;
    }

    /// <summary>The end (exclusive) of the line that starts at <paramref name="start"/>, with its size.</summary>
    private int Line((double Width, double Height)[] sizes, int start, double width, out double lineWidth, out double lineHeight)
    {
        lineWidth = 0;
        lineHeight = 0;
        var i = start;
        for (; i < items.Length; i++)
        {
            var needed = lineWidth + (i > start ? horizontalSpacing : 0) + sizes[i].Width;
            if (i > start && needed > width + Epsilon)
                break;
            lineWidth = needed;
            lineHeight = Math.Max(lineHeight, sizes[i].Height);
        }
        return i;
    }

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        if (_index >= items.Length)
            return SpacePlan.Full(0, 0);
        var sizes = Sizes(page, width);
        var used = 0.0;
        var maxWidth = 0.0;
        var index = _index;
        while (index < items.Length)
        {
            var end = Line(sizes, index, width, out var lineWidth, out var lineHeight);
            var gap = index == _index ? 0 : verticalSpacing;
            if (used + gap + lineHeight > height + Epsilon)
                return index == _index ? SpacePlan.Wrap : SpacePlan.Partial(maxWidth, used);
            used += gap + lineHeight;
            maxWidth = Math.Max(maxWidth, lineWidth);
            index = end;
        }
        // Spreading elements over the width needs the whole width.
        if (distribution != InlineDistribution.Left && double.IsFinite(width))
            maxWidth = width;
        return SpacePlan.Full(maxWidth, used);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var sizes = Sizes(context.Page, width);
        var used = 0.0;
        var first = true;
        while (_index < items.Length)
        {
            var end = Line(sizes, _index, width, out var lineWidth, out var lineHeight);
            var gap = first ? 0 : verticalSpacing;
            if (used + gap + lineHeight > height + Epsilon)
                return;

            var count = end - _index;
            var free = Math.Max(0, width - lineWidth);
            var between = horizontalSpacing;
            var cx = x;
            switch (distribution)
            {
                case InlineDistribution.Center: cx += free / 2; break;
                case InlineDistribution.Right: cx += free; break;
                case InlineDistribution.Justify when count > 1 && end < items.Length: between += free / (count - 1); break;
                case InlineDistribution.SpaceAround:
                    between += free / count;
                    cx += free / count / 2;
                    break;
            }
            for (var i = _index; i < end; i++)
            {
                var (w, h) = sizes[i];
                var dy = lineAlignment switch
                {
                    VerticalAlignment.Middle => (lineHeight - h) / 2,
                    VerticalAlignment.Bottom => lineHeight - h,
                    _ => 0,
                };
                items[i].Draw(context, cx, y + used + gap + dy, w, h);
                cx += w + between;
            }
            used += gap + lineHeight;
            first = false;
            _index = end;
        }
    }
}

/// <summary>
/// Content that flows through several columns side by side: when a column is full, the content continues at the top of
/// the next one, and after the last column on the next page.
/// </summary>
internal sealed class MultiColumnElement(Element content, Element? spacer, int columns, double spacing, bool balance) : Element
{
    private const double Epsilon = 1e-3;

    public override bool IsComplete => content.IsComplete;

    public override void Reset()
    {
        content.Reset();
        spacer?.Reset();
    }

    public override object? Snapshot() => content.Snapshot();

    public override void Rollback(object? state) => content.Rollback(state);

    public override IEnumerable<Element> Children => spacer is null ? [content] : [content, spacer];

    private double ColumnWidth(double width) => Math.Max(0, (width - spacing * (columns - 1)) / columns);

    /// <summary>
    /// Fills the columns with the given height in a trial run and returns the content to its state.
    /// <paramref name="used"/> = the height of the tallest column; the result says whether the content ended.
    /// </summary>
    private bool? Try(PageContext page, double columnWidth, double columnHeight, out double used)
    {
        used = 0;
        if (page.Document is not { } document)
            throw new InvalidOperationException("A multi-column element can be measured only while a document is rendered.");
        var state = content.Snapshot();
        using var scratch = new Pdf.ContentStream { Resources = document };
        var dry = DrawContext.DryRun(scratch, document, page, page.PageHeight);
        bool? finished = false;
        for (var c = 0; c < columns; c++)
        {
            var plan = content.Measure(page, columnWidth, columnHeight);
            if (plan.IsWrap)
            {
                if (c == 0)
                    finished = null; // nothing fits even in the first column
                break;
            }
            content.Draw(dry, 0, 0, columnWidth, plan.Height);
            scratch.Clear();
            used = Math.Max(used, plan.Height);
            if (plan.Kind == PlanKind.Full)
            {
                finished = true;
                break;
            }
        }
        content.Rollback(state);
        return finished;
    }

    /// <summary>The column height to use: the given one, or for balanced columns the lowest one that holds all the content.</summary>
    private double ColumnHeight(PageContext page, double columnWidth, double height, out bool? finished, out double used)
    {
        finished = Try(page, columnWidth, height, out used);
        if (!balance || finished != true || columns < 2)
            return height;

        // The content ends on this page: the lowest height at which it still ends, to within half a point.
        double low = 0, high = used;
        for (var i = 0; i < 14 && high - low > 0.5; i++)
        {
            var middle = (low + high) / 2;
            if (Try(page, columnWidth, middle, out _) == true) high = middle;
            else low = middle;
        }
        Try(page, columnWidth, high, out used);
        return high;
    }

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        if (content.IsComplete)
            return SpacePlan.Full(0, 0);
        ColumnHeight(page, ColumnWidth(width), height, out var finished, out var used);
        if (finished is null)
            return SpacePlan.Wrap;
        return finished == true ? SpacePlan.Full(width, used) : SpacePlan.Partial(width, used);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        var columnWidth = ColumnWidth(width);
        var columnHeight = context.IsDryRun || !balance ? height : ColumnHeight(context.Page, columnWidth, height, out _, out _);
        for (var c = 0; c < columns; c++)
        {
            var plan = content.Measure(context.Page, columnWidth, columnHeight);
            if (plan.IsWrap)
                break;
            var cx = x + c * (columnWidth + spacing);
            if (c > 0 && spacer is not null)
            {
                spacer.Reset();
                if (spacer.Measure(context.Page, spacing, height).Kind == PlanKind.Full)
                    spacer.Draw(context, cx - spacing, y, spacing, Math.Min(height, columnHeight + Epsilon));
            }
            content.Draw(context, cx, y, columnWidth, plan.Height);
            if (plan.Kind == PlanKind.Full)
                break;
        }
    }
}

/// <summary>
/// Content composed anew for every page by a <see cref="IDynamicComponent{TState}"/>, which sees the page number and
/// the available space and keeps its own state between pages.
/// </summary>
internal sealed class DynamicElement<TState>(IDynamicComponent<TState> component, BuildContext build) : Element
    where TState : struct
{
    private readonly TState _initial = component.State;
    private bool _complete;

    public override bool IsComplete => _complete;

    public override void Reset()
    {
        component.State = _initial;
        _complete = false;
    }

    private sealed record State(TState Component, bool Complete)
    {
        // A component may decide by the page number alone, without changing its state: it counts as progress until it ends.
        public bool Equals(State? other) => other is not null && Complete && other.Complete;

        public override int GetHashCode() => Complete.GetHashCode();
    }

    public override object? Snapshot() => new State(component.State, _complete);

    public override void Rollback(object? state)
    {
        var s = (State)state!;
        component.State = s.Component;
        _complete = s.Complete;
    }

    private DynamicContent Compose(PageContext page, double width, double height) =>
        component.Compose(new DynamicContext(page, build, width, height));

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        if (_complete)
            return SpacePlan.Full(0, 0);
        // Composing may change the component's state; measuring must not.
        var saved = component.State;
        var result = Compose(page, width, height);
        component.State = saved;

        var block = result.Content;
        if (block is null)
            return result.HasMoreContent ? SpacePlan.Partial(0, 0) : SpacePlan.Full(0, 0);
        if (block.Width > width + 1e-3 || block.Height > height + 1e-3)
            return SpacePlan.Wrap;
        return new SpacePlan(result.HasMoreContent ? PlanKind.Partial : PlanKind.Full, block.Width, block.Height);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        StackGuard.Check();
        if (_complete)
            return;
        var result = Compose(context.Page, width, height);
        if (result.Content is { } block)
        {
            block.Element.Reset();
            if (block.Element.Measure(context.Page, width, height).Kind == PlanKind.Full)
                block.Element.Draw(context, x, y, width, height);
        }
        _complete = !result.HasMoreContent;
    }
}
