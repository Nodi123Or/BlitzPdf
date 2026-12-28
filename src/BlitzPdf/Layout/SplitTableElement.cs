namespace BlitzPdf.Layout;

/// <summary>A cell at its place in the grid of a table (0-based).</summary>
internal readonly record struct CellPosition(int Row, int Column, int ColumnSpan, int RowSpan);

/// <summary>
/// A table that may be wider than its space: the columns that do not fit follow below as further tables, each starting
/// with the first <paramref name="repeat"/> columns. Which columns go together is decided when the width is known.
/// </summary>
/// <param name="build">Builds the table of the first <paramref name="repeat"/> columns and the columns from – to (exclusive).</param>
internal sealed class SplitTableElement(IReadOnlyList<TableColumn> columns, int repeat, double spacing, Func<int, int, Element> build) : Element
{
    /// <summary>What a relative column must get at least, times its weight; otherwise it moves to the next part.</summary>
    private const double MinRelativeWidth = 40;

    private const double Tolerance = 0.5;

    private List<int> _starts = [];
    private Element? _parts;

    /// <summary>Something has been drawn: the parts stay as they are.</summary>
    private bool _started;

    private Element Parts(double width)
    {
        if (_parts is not null && _started)
            return _parts;
        var starts = Split(width);
        if (_parts is not null && starts.SequenceEqual(_starts))
            return _parts;
        _starts = starts;
        if (starts.Count == 1)
            return _parts = build(repeat, columns.Count);
        var tables = new Element[starts.Count];
        for (var i = 0; i < tables.Length; i++)
            tables[i] = build(starts[i], i + 1 < starts.Count ? starts[i + 1] : columns.Count);
        return _parts = new ColumnElement(tables, spacing);
    }

    /// <summary>The first column of every part, not counting the repeated ones.</summary>
    private List<int> Split(double width)
    {
        double Need(int column) => columns[column].IsRelative ? MinRelativeWidth * columns[column].Size : columns[column].Size;

        var repeated = 0.0;
        for (var i = 0; i < repeat; i++)
            repeated += Need(i);
        var starts = new List<int> { repeat };
        var used = repeated;
        for (var i = repeat; i < columns.Count; i++)
        {
            var need = Need(i);
            if (i > starts[^1] && used + need > width + Tolerance)
            {
                starts.Add(i);
                used = repeated;
            }
            used += need;
        }
        return starts;
    }

    public override SpacePlan Measure(PageContext page, double width, double height) => Parts(width).Measure(page, width, height);

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        var parts = Parts(width);
        _started = true;
        parts.Draw(context, x, y, width, height);
    }

    public override bool IsComplete => _parts is { IsComplete: true };

    public override void Reset()
    {
        _started = false;
        _parts?.Reset();
    }

    private sealed record State(bool Started, object? Parts);

    public override object? Snapshot() => new State(_started, _started ? _parts!.Snapshot() : null);

    public override void Rollback(object? state)
    {
        var s = (State)state!;
        if (s.Started)
            _parts!.Rollback(s.Parts);
        else
            _parts?.Reset();
        _started = s.Started;
    }

    public override IEnumerable<Element> Children => _parts is null ? [] : [_parts];

    public override string Describe() => "Table";

    /// <summary>
    /// The cells that a part shows, at their places in it: a cell across the edge of the part is cut to the columns the
    /// part has.
    /// </summary>
    public static (List<int> Cells, List<CellPosition> Places) Select(CellPosition[] all, int repeat, int from, int to)
    {
        var cells = new List<int>();
        var places = new List<CellPosition>();
        for (var i = 0; i < all.Length; i++)
        {
            var place = all[i];
            var end = place.Column + place.ColumnSpan;
            var inRepeated = Math.Max(0, Math.Min(end, repeat) - place.Column);
            var start = Math.Max(place.Column, from);
            var inPart = Math.Max(0, Math.Min(end, to) - start);
            if (inRepeated + inPart == 0)
                continue;
            cells.Add(i);
            places.Add(place with { Column = inRepeated > 0 ? place.Column : repeat + start - from, ColumnSpan = inRepeated + inPart });
        }
        return (cells, places);
    }
}
