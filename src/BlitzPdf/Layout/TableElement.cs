namespace BlitzPdf.Layout;

internal readonly record struct TableColumn(bool IsRelative, double Size)
{
    public static TableColumn Constant(double width) => new(false, width);
    public static TableColumn Relative(double weight = 1) => new(true, weight);
}

/// <summary>Table cell; its position is assigned automatically (row by row, left to right).</summary>
internal readonly record struct TableCell(Element Element, int ColumnSpan = 1);

/// <summary>
/// Table: columns of constant or relative width, a header repeated on every
/// page, every cell gets the full row height (backgrounds and borders extend to the bottom of the row).
/// A row that does not fit entirely is SPLIT: cells draw as much as fits, and on the next page only
/// unfinished cells are drawn (finished ones are not repeated). The whole row moves to the next page only if
/// one of its cells cannot draw anything.
/// </summary>
internal sealed class TableElement : Element
{
    private const double Epsilon = 1e-3;

    private readonly TableColumn[] _columns;
    private readonly Grid _headerRows;
    private readonly Grid _rows;
    private int _nextRow;

    // Cache for the last table width: columns, header row heights and (full) row heights.
    private double _cachedWidth = double.NaN;
    private double[] _columnX = [];
    private double[] _columnWidths = [];
    private double[] _headerHeights = [];
    private double[] _rowHeights = [];
    private double _headerHeight;

    private readonly ElementSource _header;
    private readonly ElementSource _body;

    /// <summary>
    /// Cells placed into rows, as parallel arrays indexed by cell (no object per cell: a large table has tens of
    /// thousands). Row <c>r</c> holds the cells <c>RowStart[r]</c> up to <c>RowStart[r + 1]</c>.
    /// </summary>
    private sealed class Grid(ElementSource source, int[] rowStart, ushort[] column, ushort[] span)
    {
        public readonly int[] RowStart = rowStart;
        public readonly ushort[] Column = column;
        public readonly ushort[] Span = span;

        /// <summary>The cell has been drawn completely (for a row split across pages).</summary>
        public readonly bool[] Rendered = new bool[column.Length];

        public int Length => RowStart.Length - 1;

        /// <summary>Cell element; for large tables it is built only when the layout requests it.</summary>
        public Element Element(int cell) => source[cell];
    }

    public TableElement(IReadOnlyList<TableColumn> columns, IReadOnlyList<TableCell> header, IReadOnlyList<TableCell> cells)
        : this(columns, header, cells.Select(c => c.ColumnSpan).ToArray(), ElementSource.From(cells.Select(c => c.Element).ToArray()))
    {
    }

    /// <param name="spans">colspan of each body cell (the row layout is known without building cells).</param>
    /// <param name="body">Body cell elements, in the same order.</param>
    public TableElement(IReadOnlyList<TableColumn> columns, IReadOnlyList<TableCell> header, IReadOnlyList<int> spans, ElementSource body)
    {
        if (columns.Count == 0)
            throw new ArgumentException("The table must have at least one column.", nameof(columns));
        if (columns.Count > ushort.MaxValue)
            throw new ArgumentException($"A table can have at most {ushort.MaxValue} columns.", nameof(columns));
        _columns = [.. columns];
        _header = ElementSource.From(header.Select(c => c.Element).ToArray());
        _body = body;
        _headerRows = Place(header.Select(c => c.ColumnSpan).ToArray(), _header);
        _rows = Place(spans, _body);
    }

    public int RowCount => _rows.Length;

    public override bool IsComplete => _nextRow >= _rows.Length;

    public override void Reset()
    {
        _nextRow = 0;
        _cachedWidth = double.NaN; // row heights depend on cell state
        Array.Clear(_headerRows.Rendered);
        Array.Clear(_rows.Rendered);
        _header.ResetBuilt();
        _body.ResetBuilt(); // unbuilt cells are in their initial state anyway
    }

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        if (_nextRow >= _rows.Length)
            return SpacePlan.Full(0, 0);

        Prepare(page, width);
        var used = _headerHeight;
        if (used > height + Epsilon)
            return SpacePlan.Wrap;

        for (var r = _nextRow; r < _rows.Length; r++)
        {
            var rowHeight = RowHeightAt(page, r);
            if (used + rowHeight <= height + Epsilon)
            {
                used += rowHeight;
                continue;
            }

            // The row does not fit entirely: how much can be split?
            var partial = PartialRowHeight(page, r, height - used);
            if (partial is { } h)
                return SpacePlan.Partial(width, used + h);
            return r == _nextRow ? SpacePlan.Wrap : SpacePlan.Partial(width, used);
        }
        return SpacePlan.Full(width, used);
    }

    public override void Draw(DrawContext context, double x, double y, double width, double height)
    {
        Prepare(context.Page, width);

        var cy = y;
        for (var h = 0; h < _headerRows.Length; h++)
        {
            for (var cell = _headerRows.RowStart[h]; cell < _headerRows.RowStart[h + 1]; cell++)
                _headerRows.Element(cell).Reset(); // the header is redrawn from scratch on every page
            DrawRow(context, _headerRows, h, x, cy, _headerHeights[h], header: true);
            cy += _headerHeights[h];
        }

        while (_nextRow < _rows.Length)
        {
            var row = _nextRow;
            var remaining = height - (cy - y);
            var rowHeight = RowHeightAt(context.Page, _nextRow);
            if (rowHeight <= remaining + Epsilon)
            {
                // The row gets its full height, so every cell completes: there is no need to measure them again.
                DrawRow(context, _rows, row, x, cy, rowHeight, complete: true);
                cy += rowHeight;
                NextRow();
                continue;
            }

            if (PartialRowHeight(context.Page, row, remaining) is { } partial)
            {
                DrawRow(context, _rows, row, x, cy, partial);
                // The rest of the row (only unfinished cells) goes to the next page.
                var rendered = _rows.Rendered.AsSpan(_rows.RowStart[row].._rows.RowStart[row + 1]);
                if (!rendered.Contains(false))
                    NextRow();
                else
                    _rowHeights[_nextRow] = RowHeight(context.Page, _rows, row);
            }
            return;
        }
    }

    /// <summary>
    /// Height of the part of the row that fits in <paramref name="available"/>, or null if some unfinished
    /// cell cannot draw anything (then the whole row moves to the next page).
    /// </summary>
    private double? PartialRowHeight(PageContext page, int row, double available)
    {
        var grid = _rows;
        var height = 0.0;
        for (var cell = grid.RowStart[row]; cell < grid.RowStart[row + 1]; cell++)
        {
            if (grid.Rendered[cell])
                continue;
            var plan = grid.Element(cell).Measure(page, SpanWidth(grid, cell), available);
            if (plan.IsWrap)
                return null;
            height = Math.Max(height, plan.Height);
        }
        return height;
    }

    private void DrawRow(DrawContext context, Grid grid, int row, double x, double y, double height, bool header = false, bool complete = false)
    {
        for (var cell = grid.RowStart[row]; cell < grid.RowStart[row + 1]; cell++)
        {
            if (grid.Rendered[cell])
                continue;
            var width = SpanWidth(grid, cell);
            var element = grid.Element(cell);
            var full = header || complete || element.Measure(context.Page, width, height).Kind == PlanKind.Full;
            element.Draw(context, x + _columnX[grid.Column[cell]], y, width, height);
            if (!header)
                grid.Rendered[cell] = full;
        }
    }

    private void Prepare(PageContext page, double width)
    {
        if (width == _cachedWidth)
            return;

        var widths = new double[_columns.Length];
        var remaining = width;
        var relative = 0.0;
        foreach (var c in _columns)
        {
            if (c.IsRelative) relative += c.Size;
            else remaining -= c.Size;
        }
        var x = new double[_columns.Length];
        var position = 0.0;
        for (var i = 0; i < _columns.Length; i++)
        {
            widths[i] = _columns[i].IsRelative ? Math.Max(0, remaining) * _columns[i].Size / relative : _columns[i].Size;
            x[i] = position;
            position += widths[i];
        }
        _columnWidths = widths;
        _columnX = x;

        _headerHeights = new double[_headerRows.Length];
        _headerHeight = 0;
        for (var h = 0; h < _headerHeights.Length; h++)
        {
            _headerHeights[h] = RowHeight(page, _headerRows, h);
            _headerHeight += _headerHeights[h];
        }
        // Row heights are computed only when needed (a large table is built lazily, chunk by chunk).
        if (_rowHeights.Length != _rows.Length)
            _rowHeights = new double[_rows.Length];
        Array.Fill(_rowHeights, double.NaN);
        _cachedWidth = width;
    }

    private double RowHeightAt(PageContext page, int row)
    {
        var height = _rowHeights[row];
        if (double.IsNaN(height))
            _rowHeights[row] = height = RowHeight(page, _rows, row);
        return height;
    }

    private void NextRow()
    {
        _nextRow++;
        if (_nextRow < _rows.Length)
            _body.ReleaseBefore(_rows.RowStart[_nextRow]);
    }

    /// <summary>Full height of the (remaining part of the) row: the tallest unfinished cell.</summary>
    private double RowHeight(PageContext page, Grid grid, int row)
    {
        var height = 0.0;
        for (var cell = grid.RowStart[row]; cell < grid.RowStart[row + 1]; cell++)
        {
            if (grid.Rendered[cell])
                continue;
            var plan = grid.Element(cell).Measure(page, SpanWidth(grid, cell), double.PositiveInfinity);
            if (plan.Kind != PlanKind.Full)
                throw new LayoutException("A table cell cannot be measured.");
            height = Math.Max(height, plan.Height);
        }
        return height;
    }

    private double SpanWidth(Grid grid, int cell)
    {
        int column = grid.Column[cell];
        var end = column + grid.Span[cell];
        var width = 0.0;
        for (var c = column; c < end; c++)
            width += _columnWidths[c];
        return width;
    }

    /// <summary>Automatic placement of cells into rows (a colspan that does not fit moves to a new row).</summary>
    private Grid Place(IReadOnlyList<int> spans, ElementSource source)
    {
        var columns = _columns.Length;
        var placedColumn = new ushort[spans.Count];
        var placedSpan = new ushort[spans.Count];
        var rows = 0;
        var column = columns; // forces a new row for the first cell
        for (var i = 0; i < placedSpan.Length; i++)
        {
            var span = Math.Clamp(spans[i], 1, columns);
            if (column + span > columns)
            {
                rows++;
                column = 0;
            }
            placedColumn[i] = (ushort)column;
            placedSpan[i] = (ushort)span;
            column += span;
        }

        var rowStart = new int[rows + 1];
        var row = 0;
        for (var i = 0; i < placedColumn.Length; i++)
            if (placedColumn[i] == 0)
                rowStart[row++] = i;
        rowStart[rows] = placedColumn.Length;
        return new Grid(source, rowStart, placedColumn, placedSpan);
    }
}
