using BlitzPdf.Pdf;

namespace BlitzPdf.Layout;

internal readonly record struct TableColumn(bool IsRelative, double Size)
{
    public static TableColumn Constant(double width) => new(false, width);
    public static TableColumn Relative(double weight = 1) => new(true, weight);
}

/// <summary>
/// Table cell. Without <see cref="Row"/>/<see cref="Column"/> (1-based) its position is assigned automatically:
/// row by row, left to right, in the first free place.
/// </summary>
internal readonly record struct TableCell(Element Element, int ColumnSpan = 1, int RowSpan = 1, int Row = 0, int Column = 0);

/// <summary>Where a cell goes (see <see cref="TableCell"/>), without its element.</summary>
internal readonly struct TableCellPlace
{
    // Four 16-bit numbers: with its box a cell is then 16 bytes in the list of a table (a big table has many cells).
    private readonly ushort _columnSpan, _rowSpan, _row, _column;

    public TableCellPlace(int columnSpan, int rowSpan = 1, int row = 0, int column = 0)
    {
        _columnSpan = Checked(columnSpan, nameof(columnSpan));
        _rowSpan = Checked(rowSpan, nameof(rowSpan));
        _row = Checked(row, nameof(row));
        _column = Checked(column, nameof(column));
    }

    private static ushort Checked(int value, string name) =>
        (uint)value <= ushort.MaxValue ? (ushort)value : throw new ArgumentOutOfRangeException(name, value, $"Expected at most {ushort.MaxValue}.");

    public int ColumnSpan => _columnSpan;
    public int RowSpan => _rowSpan;

    /// <summary>Explicit row (1-based); 0 = placed automatically.</summary>
    public int Row => _row;

    /// <summary>Explicit column (1-based); 0 = placed automatically.</summary>
    public int Column => _column;

    public bool IsSimple => _rowSpan <= 1 && _row == 0 && _column == 0;
}

/// <summary>
/// Table: columns of constant or relative width, a header repeated on every
/// page, every cell gets the full row height (backgrounds and borders extend to the bottom of the row).
/// A row that does not fit entirely is SPLIT: cells draw as much as fits, and on the next page only
/// unfinished cells are drawn (finished ones are not repeated). The whole row moves to the next page only if
/// one of its cells cannot draw anything.
/// </summary>
/// <remarks>
/// A body without row spans (almost every table) is laid out row by row with cached row heights. Rows connected by
/// cells that span rows form a group that is measured together (<see cref="RowGroup"/>); a group that does not fit
/// breaks between its rows, and a spanning cell that crosses the break continues on the next page.
/// </remarks>
internal sealed class TableElement : Element
{
    private const double Epsilon = 1e-3;

    /// <summary>Columns may be wider than the space by this much: the widths were rounded, and nobody can see it.</summary>
    private const double WidthTolerance = 0.5;

    private readonly TableColumn[] _columns;

    /// <summary>Sum of the constant columns.</summary>
    private readonly double _constantWidth;
    private readonly Grid _headerRows;
    private readonly Grid _footerRows;
    private readonly Grid _rows;
    private int _nextRow;

    // Cache for the last table width: columns, header row heights and (full) row heights.
    private double _cachedWidth = double.NaN;
    private double[] _columnX = [];

    /// <summary>Width of the table while it is drawn right to left (the first column is on the right); NaN otherwise.</summary>
    private double _mirror = double.NaN;

    /// <summary>Left edge of a cell.</summary>
    private double CellX(double x, Grid grid, int cell) => double.IsNaN(_mirror)
        ? x + _columnX[grid.Column[cell]]
        : x + _mirror - _columnX[grid.Column[cell]] - SpanWidth(grid, cell);
    private double[] _columnWidths = [];
    private double[] _headerHeights = [];
    private double[] _footerHeights = [];
    private double[] _rowHeights = [];
    private double _headerHeight;
    private double _footerHeight;

    private readonly ElementSource _header;
    private readonly ElementSource _footer;
    private readonly ElementSource _body;

    /// <summary>The body has cells that span rows (or are placed by hand): rows are laid out in groups.</summary>
    private readonly bool _general;

    /// <summary>Unfinished cells that started in a row above <see cref="_nextRow"/> and continue from it (slot, end row).</summary>
    private List<(int Slot, int End)> _carried = [];
    private RowGroup? _group;

    /// <summary>When the table ends above the bottom of its space, the cells of the last row are extended down to it.</summary>
    public bool ExtendLastCells { get; init; }

    /// <summary>
    /// Cells placed into rows, as parallel arrays indexed by slot (no object per cell: a large table has tens of
    /// thousands). Row <c>r</c> holds the slots <c>RowStart[r]</c> up to <c>RowStart[r + 1]</c>: the cells that START in it.
    /// </summary>
    private sealed class Grid(ElementSource source, int[] rowStart, ushort[] column, ushort[] span, ushort[]? rowSpan = null, int[]? order = null)
    {
        public readonly int[] RowStart = rowStart;
        public readonly ushort[] Column = column;
        public readonly ushort[] Span = span;

        /// <summary>Rows each cell covers; null = every cell covers one row.</summary>
        public readonly ushort[]? RowSpan = rowSpan;

        /// <summary>Index of the cell of each slot in the source; null = the same order.</summary>
        public readonly int[]? Order = order;

        /// <summary>The cell has been drawn completely (for a row split across pages).</summary>
        public readonly bool[] Rendered = new bool[column.Length];

        public int Length => RowStart.Length - 1;

        /// <summary>Cell element; for large tables it is built only when the layout requests it.</summary>
        public Element Element(int slot) => source[Order is null ? slot : Order[slot]];

        public int RowSpanOf(int slot) => RowSpan is null ? 1 : RowSpan[slot];
    }

    public TableElement(IReadOnlyList<TableColumn> columns, IReadOnlyList<TableCell> header, IReadOnlyList<TableCell> cells, IReadOnlyList<TableCell>? footer = null)
        : this(columns, header, cells.Select(c => c.ColumnSpan).ToArray(), ElementSource.From(cells.Select(c => c.Element).ToArray()),
            cells.Any(c => !Place(c).IsSimple) ? cells.Select(Place).ToArray() : null, footer)
    {
    }

    private static TableCellPlace Place(TableCell cell) => new(cell.ColumnSpan, cell.RowSpan, cell.Row, cell.Column);

    /// <param name="spans">colspan of each body cell (the row layout is known without building cells).</param>
    /// <param name="body">Body cell elements, in the same order.</param>
    /// <param name="places">Row spans and explicit positions of the body cells; null = none (the usual table).</param>
    public TableElement(IReadOnlyList<TableColumn> columns, IReadOnlyList<TableCell> header, IReadOnlyList<int> spans, ElementSource body,
        IReadOnlyList<TableCellPlace>? places = null, IReadOnlyList<TableCell>? footer = null)
    {
        if (columns.Count == 0)
            throw new ArgumentException("The table must have at least one column.", nameof(columns));
        if (columns.Count > ushort.MaxValue)
            throw new ArgumentException($"A table can have at most {ushort.MaxValue} columns.", nameof(columns));
        _columns = [.. columns];
        foreach (var column in _columns)
            if (!column.IsRelative)
                _constantWidth += column.Size;
        _header = ElementSource.From(header.Select(c => c.Element).ToArray());
        _footer = ElementSource.From((footer ?? []).Select(c => c.Element).ToArray());
        _body = body;
        _headerRows = PlaceFixed(header, _header);
        _footerRows = PlaceFixed(footer ?? [], _footer);
        _rows = places is null ? PlaceSimple(spans, _body) : PlaceGeneral(places, _body);
        _general = _rows.RowSpan is not null || _rows.Order is not null;
    }

    /// <summary>A part of a table whose cells have their places already (see <see cref="SplitTableElement"/>).</summary>
    public TableElement(IReadOnlyList<TableColumn> columns, IReadOnlyList<(Element Element, CellPosition Place)> header, IReadOnlyList<CellPosition> places,
        ElementSource body, IReadOnlyList<(Element Element, CellPosition Place)> footer)
    {
        _columns = [.. columns];
        foreach (var column in _columns)
            if (!column.IsRelative)
                _constantWidth += column.Size;
        _header = ElementSource.From(header.Select(c => c.Element).ToArray());
        _footer = ElementSource.From(footer.Select(c => c.Element).ToArray());
        _body = body;
        _headerRows = Order([.. header.Select(c => c.Place)], _header);
        _footerRows = Order([.. footer.Select(c => c.Place)], _footer);
        _rows = IsPlain(places) ? PlaceSimple([.. places.Select(p => p.ColumnSpan)], _body) : Order([.. places], _body);
        _general = _rows.RowSpan is not null || _rows.Order is not null;
    }

    /// <summary>Automatic placement gives the same places: no row spans, and every row is full.</summary>
    private bool IsPlain(IReadOnlyList<CellPosition> places)
    {
        int row = 0, column = 0;
        foreach (var place in places)
        {
            if (column == _columns.Length)
                (row, column) = (row + 1, 0);
            if (place.RowSpan != 1 || place.Row != row || place.Column != column)
                return false;
            column += place.ColumnSpan;
        }
        return true;
    }

    private Grid PlaceFixed(IReadOnlyList<TableCell> cells, ElementSource source) =>
        cells.Any(c => !Place(c).IsSimple)
            ? PlaceGeneral(cells.Select(Place).ToArray(), source)
            : PlaceSimple(cells.Select(c => c.ColumnSpan).ToArray(), source);

    public int RowCount => _rows.Length;

    public override bool IsComplete => _nextRow >= _rows.Length;

    public override void Reset()
    {
        _tags = null;
        _nextRow = 0;
        _cachedWidth = double.NaN; // row heights depend on cell state
        Array.Clear(_headerRows.Rendered);
        Array.Clear(_footerRows.Rendered);
        Array.Clear(_rows.Rendered);
        _carried.Clear();
        _group = null;
        _header.ResetBuilt();
        _footer.ResetBuilt();
        _body.ResetBuilt(); // unbuilt cells are in their initial state anyway
    }

    public override string Describe() => "Table";

    public override SpacePlan Measure(PageContext page, double width, double height)
    {
        StackGuard.Check();
        if (_nextRow >= _rows.Length)
            return SpacePlan.Full(0, 0);

        if (_constantWidth > width + WidthTolerance)
        {
            page.Diagnostics?.Because($"The columns of the table need {_constantWidth:0.##} pt, but only {width:0.##} pt are available. " +
                "Make them narrower, use relative columns, or put the table in ScaleToFit().");
            return SpacePlan.Wrap;
        }
        Prepare(page, width);
        var used = _headerHeight + _footerHeight;
        if (used > height + Epsilon)
            return SpacePlan.Wrap;
        if (_general)
            return MeasureGroups(page, width, height, used);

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
        StackGuard.Check();
        Prepare(context.Page, width);
        _mirror = context.Page.RightToLeft ? width : double.NaN;
        if (context.Document.Tags is { } tags)
            BeginTags(tags, context);

        var cy = y;
        if (_headerRows.Length > 0)
            cy = DrawFixed(context, _headerRows, _headerHeights, x, cy);

        // The footer follows the last row drawn on this page.
        var bottom = y + height - _footerHeight;
        cy = _general ? DrawGroups(context, x, cy, bottom) : DrawRows(context, x, cy, bottom);
        if (_footerRows.Length > 0)
            DrawFixed(context, _footerRows, _footerHeights, x, cy);
        if (_tagging is not null)
            EndTags();
    }

    // ---- Tagged PDF (only for a document with PdfDocumentWriter.Tags) --------------------------------------

    /// <summary>The structure elements of this table; null until its first tagged drawing.</summary>
    private TableTags? _tags;

    /// <summary>Set while the table is drawn tagged: every cell is then drawn by <see cref="DrawTaggedCell"/>.</summary>
    private StructureBuilder? _tagging;

    private void BeginTags(StructureBuilder tags, DrawContext context)
    {
        if (!tags.CanTag(context.IsDryRun, context.PdfPage))
            return;
        var state = _tags ??= TableTags.Create(tags, _headerRows.Length > 0, _footerRows.Length > 0);
        state.Previous = tags.Current;
        tags.Current = state.Table;
        _tagging = tags;
    }

    private void EndTags()
    {
        var state = _tags!;
        _tagging!.Current = state.Previous;
        _tagging = null;
        if (state.Rows.Count > 0)
        {
            // Rows above the next one get no new cells.
            List<int>? done = null;
            foreach (var row in state.Rows.Keys)
                if (row < _nextRow)
                    (done ??= []).Add(row);
            if (done is not null)
                foreach (var row in done)
                    state.Rows.Remove(row);
        }
    }

    /// <summary>
    /// Draws a cell inside its structure element: <c>TH</c> (scope: column) in the header, <c>TD</c> elsewhere, in a
    /// <c>TR</c> per row. A body cell that continues on the next page keeps its element.
    /// </summary>
    private void DrawTaggedCell(DrawContext context, Grid grid, int slot, int row, Element element, double x, double y, double width, double height)
    {
        var tags = _tagging!;
        var state = _tags!;
        StructNode? cell;
        if (ReferenceEquals(grid, _rows))
        {
            if (!state.Cells.TryGetValue(slot, out cell))
            {
                if (!state.Rows.TryGetValue(row, out var tr))
                    state.Rows[row] = tr = tags.NewNode("TR", state.Body);
                state.Cells[slot] = cell = NewCell(tags, tr, "TD", grid, slot);
            }
        }
        else
        {
            var header = ReferenceEquals(grid, _headerRows);
            if (state.FixedRowIndex != row || state.FixedRow is null)
            {
                state.FixedRow = tags.NewNode("TR", header ? state.Head : state.Foot);
                state.FixedRowIndex = row;
            }
            cell = NewCell(tags, state.FixedRow, header ? "TH" : "TD", grid, slot);
            if (header)
                cell.Scope = 1;
        }
        tags.Current = cell;
        element.Draw(context, x, y, width, height);
        tags.Current = state.Table;
        if (ReferenceEquals(grid, _rows) && element.IsComplete)
            state.Cells.Remove(slot);
    }

    private static StructNode NewCell(StructureBuilder tags, StructNode row, string type, Grid grid, int slot)
    {
        var cell = tags.NewNode(type, row);
        cell.AutoCell = true;
        cell.ColSpan = grid.Span[slot];
        cell.RowSpan = (ushort)grid.RowSpanOf(slot);
        return cell;
    }

    /// <summary>Draws the body rows that fit above <paramref name="bottom"/>; returns the y after the last one.</summary>
    private double DrawRows(DrawContext context, double x, double cy, double bottom)
    {
        while (_nextRow < _rows.Length)
        {
            var row = _nextRow;
            var remaining = bottom - cy;
            var rowHeight = RowHeightAt(context.Page, _nextRow);
            if (rowHeight <= remaining + Epsilon)
            {
                if (ExtendLastCells && row == _rows.Length - 1 && remaining > rowHeight)
                    rowHeight = remaining;
                // The row gets its full height, so every cell completes: there is no need to measure them again.
                DrawRow(context, _rows, row, x, cy, rowHeight, complete: true);
                cy += rowHeight;
                NextRow(context);
                continue;
            }

            if (PartialRowHeight(context.Page, row, remaining) is { } partial)
            {
                DrawRow(context, _rows, row, x, cy, partial);
                cy += partial;
                // The rest of the row (only unfinished cells) goes to the next page.
                if (RowFinished(row))
                    NextRow(context);
                else
                    _rowHeights[_nextRow] = RowHeight(context.Page, _rows, row);
            }
            break;
        }
        return cy;
    }

    /// <summary>All cells of the row are drawn, not counting cells that are drawn again on every page.</summary>
    private bool RowFinished(int row)
    {
        var grid = _rows;
        for (var cell = grid.RowStart[row]; cell < grid.RowStart[row + 1]; cell++)
            if (!grid.Rendered[cell] && !grid.Element(cell).Repeats)
                return false;
        return true;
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
            {
                page.Diagnostics?.Wrapped(grid.Element(cell), SpanWidth(grid, cell), available);
                return null;
            }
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
            if (_tagging is null)
                element.Draw(context, CellX(x, grid, cell), y, width, height);
            else
                DrawTaggedCell(context, grid, cell, row, element, CellX(x, grid, cell), y, width, height);
            if (!header)
                grid.Rendered[cell] = full && !element.Repeats;
        }
    }

    /// <summary>Draws all rows of the header or footer from their start; returns the y after them.</summary>
    private double DrawFixed(DrawContext context, Grid grid, double[] heights, double x, double y)
    {
        var cy = y;
        // Tagged PDF: the header and footer are tagged where they are drawn first; their repetitions are artifacts.
        var tagging = _tagging;
        var repeated = false;
        if (tagging is not null)
        {
            var state = _tags!;
            state.FixedRow = null;
            repeated = ReferenceEquals(grid, _headerRows) ? state.HeadDone : state.FootDone;
            if (repeated)
                tagging.Suppress++;
            else if (ReferenceEquals(grid, _headerRows))
                state.HeadDone = true;
            else
                state.FootDone = true;
        }
        for (var row = 0; row < grid.Length; row++)
        {
            for (var cell = grid.RowStart[row]; cell < grid.RowStart[row + 1]; cell++)
            {
                var element = grid.Element(cell);
                element.Reset(); // redrawn from scratch on every page
                var height = heights[row];
                if (grid.RowSpan is { } rowSpans)
                    for (var r = row + 1; r < Math.Min(grid.Length, row + rowSpans[cell]); r++)
                        height += heights[r];
                if (tagging is null || repeated)
                    element.Draw(context, CellX(x, grid, cell), cy, SpanWidth(grid, cell), height);
                else
                    DrawTaggedCell(context, grid, cell, row, element, CellX(x, grid, cell), cy, SpanWidth(grid, cell), height);
            }
            cy += heights[row];
        }
        if (repeated)
            tagging!.Suppress--;
        return cy;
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

        _headerHeights = FixedHeights(page, _headerRows, out _headerHeight);
        _footerHeights = FixedHeights(page, _footerRows, out _footerHeight);
        // Row heights are computed only when needed (a large table is built lazily, chunk by chunk).
        if (!_general)
        {
            if (_rowHeights.Length != _rows.Length)
                _rowHeights = new double[_rows.Length];
            Array.Fill(_rowHeights, double.NaN);
        }
        _group = null;
        _cachedWidth = width;
    }

    /// <summary>Row heights of the header or footer (cells are measured from their start).</summary>
    private double[] FixedHeights(PageContext page, Grid grid, out double total)
    {
        total = 0;
        if (grid.Length == 0)
            return [];
        var heights = new double[grid.Length];
        if (grid.RowSpan is null)
        {
            for (var row = 0; row < heights.Length; row++)
                heights[row] = RowHeight(page, grid, row);
        }
        else
        {
            var cells = new List<(int Slot, int Start, int End)>();
            for (var row = 0; row < grid.Length; row++)
                for (var cell = grid.RowStart[row]; cell < grid.RowStart[row + 1]; cell++)
                    cells.Add((cell, row, Math.Min(grid.Length, row + grid.RowSpan[cell])));
            SpanHeights(page, grid, cells, 0, heights);
        }
        foreach (var h in heights)
            total += h;
        return heights;
    }

    private double RowHeightAt(PageContext page, int row)
    {
        var height = _rowHeights[row];
        if (double.IsNaN(height))
            _rowHeights[row] = height = RowHeight(page, _rows, row);
        return height;
    }

    private void NextRow(DrawContext context)
    {
        _nextRow++;
        if (_nextRow < _rows.Length && !context.IsDryRun)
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
            height = Math.Max(height, CellHeight(page, grid, cell));
        }
        return height;
    }

    private double CellHeight(PageContext page, Grid grid, int cell)
    {
        var plan = grid.Element(cell).Measure(page, SpanWidth(grid, cell), double.PositiveInfinity);
        if (plan.Kind != PlanKind.Full || plan.TooWideFor(SpanWidth(grid, cell)))
        {
            // Measured once more to learn why.
            var outer = page.Diagnostics;
            var diagnostics = page.Diagnostics = new LayoutDiagnostics();
            grid.Element(cell).Measure(page, SpanWidth(grid, cell), double.PositiveInfinity);
            page.Diagnostics = outer;
            throw new LayoutException(
                $"The content of a table cell does not fit in the width of its column(s): column {grid.Column[cell] + 1}" +
                (grid.Span[cell] > 1 ? $" to {grid.Column[cell] + grid.Span[cell]}" : "") +
                $", {SpanWidth(grid, cell):0.##} pt wide, page {page.PageNumber}. Content: {grid.Element(cell).Describe()}. " +
                (diagnostics.Reason is { } reason ? reason + " " : "") + "Make the column wider or the content narrower.");
        }
        return plan.Height;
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

    // ---- Rows connected by row spans ------------------------------------------------------------------------

    /// <summary>
    /// Consecutive rows held together by cells that span rows, starting at the next row to draw: its unfinished
    /// cells (with the rows each one covers) and the row heights.
    /// </summary>
    private sealed class RowGroup(int start, int end, List<(int Slot, int Start, int End)> cells, double[] heights)
    {
        public readonly int Start = start;
        public readonly int End = end;
        public readonly List<(int Slot, int Start, int End)> Cells = cells;

        /// <summary>Height of row <c>Start + i</c>.</summary>
        public readonly double[] Heights = heights;

        public double Total
        {
            get
            {
                var sum = 0.0;
                foreach (var h in Heights)
                    sum += h;
                return sum;
            }
        }

        public double Sum(int from, int to)
        {
            var sum = 0.0;
            for (var r = from; r < to; r++)
                sum += Heights[r - Start];
            return sum;
        }
    }

    /// <summary>
    /// Heights of the rows from <paramref name="first"/>: a row is as high as its tallest one-row cell, and a cell that
    /// spans rows adds what it still lacks to the last row it covers.
    /// </summary>
    private void SpanHeights(PageContext page, Grid grid, List<(int Slot, int Start, int End)> cells, int first, double[] heights)
    {
        var spanning = false;
        foreach (var (slot, start, end) in cells)
        {
            if (end - start > 1)
                spanning = true;
            else
                heights[start - first] = Math.Max(heights[start - first], CellHeight(page, grid, slot));
        }
        if (!spanning)
            return;
        // Shorter spans first, so that a longer one sees the rows already stretched by them.
        foreach (var (slot, start, end) in cells.Where(c => c.End - c.Start > 1).OrderBy(c => c.End).ThenByDescending(c => c.Start))
        {
            var have = 0.0;
            for (var r = start; r < end; r++)
                have += heights[r - first];
            var need = CellHeight(page, grid, slot);
            if (need > have)
                heights[end - 1 - first] += need - have;
        }
    }

    /// <summary>The group that starts at <paramref name="row"/>; the one at <see cref="_nextRow"/> includes the carried cells.</summary>
    private RowGroup GroupAt(PageContext page, int row)
    {
        if (_group is { } cached && cached.Start == row)
            return cached;

        var grid = _rows;
        var cells = new List<(int Slot, int Start, int End)>();
        var end = row + 1;
        if (row == _nextRow)
        {
            foreach (var (slot, cellEnd) in _carried)
            {
                cells.Add((slot, row, cellEnd));
                end = Math.Max(end, cellEnd);
            }
        }
        for (var r = row; r < end; r++)
        {
            for (var slot = grid.RowStart[r]; slot < grid.RowStart[r + 1]; slot++)
            {
                if (grid.Rendered[slot])
                    continue;
                var cellEnd = Math.Min(grid.Length, r + grid.RowSpanOf(slot));
                cells.Add((slot, r, cellEnd));
                end = Math.Max(end, cellEnd);
            }
        }
        var heights = new double[end - row];
        SpanHeights(page, grid, cells, row, heights);
        var group = new RowGroup(row, end, cells, heights);
        if (row == _nextRow)
            _group = group; // only the current group is asked for again (measure, then draw)
        return group;
    }

    /// <summary>
    /// Where a group that does not fit in <paramref name="available"/> breaks. <c>Rows</c> &gt; 0: after that many rows,
    /// which take <c>Height</c>. <c>Rows</c> = 0: the first row itself is split and its cells draw <c>Height</c>, or
    /// nothing fits (<c>Height</c> = null).
    /// </summary>
    private (int Rows, double? Height) Break(PageContext page, RowGroup group, double available)
    {
        var grid = _rows;
        var rows = 0;
        var sum = 0.0;
        while (rows < group.Heights.Length && sum + group.Heights[rows] <= available + Epsilon)
            sum += group.Heights[rows++];

        // A cell that crosses the break must be able to draw something in its part above it.
        for (; rows > 0; sum -= group.Heights[--rows])
        {
            var breakRow = group.Start + rows;
            var fits = true;
            foreach (var (slot, start, end) in group.Cells)
            {
                if (start >= breakRow || end <= breakRow)
                    continue;
                if (grid.Element(slot).Measure(page, SpanWidth(grid, slot), group.Sum(start, breakRow)).IsWrap)
                {
                    fits = false;
                    break;
                }
            }
            if (fits)
                return (rows, sum);
        }

        var partial = 0.0;
        foreach (var (slot, start, _) in group.Cells)
        {
            if (start != group.Start)
                continue;
            var plan = grid.Element(slot).Measure(page, SpanWidth(grid, slot), available);
            if (plan.IsWrap)
            {
                page.Diagnostics?.Wrapped(grid.Element(slot), SpanWidth(grid, slot), available);
                return (0, null);
            }
            partial = Math.Max(partial, plan.Height);
        }
        return (0, partial);
    }

    private SpacePlan MeasureGroups(PageContext page, double width, double height, double used)
    {
        var row = _nextRow;
        while (row < _rows.Length)
        {
            var group = GroupAt(page, row);
            var total = group.Total;
            if (used + total <= height + Epsilon)
            {
                used += total;
                row = group.End;
                continue;
            }
            var (_, partial) = Break(page, group, height - used);
            if (partial is { } h)
                return SpacePlan.Partial(width, used + h);
            return row == _nextRow ? SpacePlan.Wrap : SpacePlan.Partial(width, used);
        }
        return SpacePlan.Full(width, used);
    }

    private double DrawGroups(DrawContext context, double x, double cy, double bottom)
    {
        var grid = _rows;
        while (_nextRow < grid.Length)
        {
            var group = GroupAt(context.Page, _nextRow);
            var remaining = bottom - cy;
            var total = group.Total;
            if (total <= remaining + Epsilon)
            {
                if (ExtendLastCells && group.End == grid.Length && remaining > total)
                {
                    group.Heights[^1] += remaining - total;
                    total = remaining;
                }
                foreach (var (slot, start, end) in group.Cells)
                {
                    if (_tagging is null)
                        grid.Element(slot).Draw(context, CellX(x, grid, slot), cy + group.Sum(group.Start, start),
                            SpanWidth(grid, slot), group.Sum(start, end));
                    else
                        DrawTaggedCell(context, grid, slot, start, grid.Element(slot), CellX(x, grid, slot), cy + group.Sum(group.Start, start),
                            SpanWidth(grid, slot), group.Sum(start, end));
                    grid.Rendered[slot] = true;
                }
                cy += total;
                _nextRow = group.End;
                _carried.Clear();
                _group = null;
                continue;
            }

            var (rows, height) = Break(context.Page, group, remaining);
            if (height is not { } part)
                break;
            // The first row is split (rows = 0), or the group breaks after some of its rows.
            var breakRow = group.Start + Math.Max(rows, 1);
            var carried = new List<(int Slot, int End)>();
            var firstRowDone = true;
            foreach (var (slot, start, end) in group.Cells)
            {
                if (start >= breakRow)
                    continue;
                var element = grid.Element(slot);
                var width = SpanWidth(grid, slot);
                var cellHeight = rows == 0 ? part : group.Sum(start, Math.Min(end, breakRow));
                if (rows == 0 && start != group.Start)
                    continue;
                var plan = element.Measure(context.Page, width, cellHeight);
                if (!plan.IsWrap && _tagging is not null)
                    DrawTaggedCell(context, grid, slot, start, element, CellX(x, grid, slot), cy + (rows == 0 ? 0 : group.Sum(group.Start, start)), width, cellHeight);
                else if (!plan.IsWrap)
                    element.Draw(context, CellX(x, grid, slot), cy + (rows == 0 ? 0 : group.Sum(group.Start, start)), width, cellHeight);
                var complete = (rows > 0 && end <= breakRow || plan.Kind == PlanKind.Full) && !plan.IsWrap;
                if (complete && !element.Repeats)
                    grid.Rendered[slot] = true;
                else if (end > breakRow)
                    carried.Add((slot, end));
                else if (!element.Repeats)
                    firstRowDone = false; // a one-row cell of a split first row has more to draw
            }
            cy += part;
            if (rows > 0 || firstRowDone)
            {
                _nextRow = breakRow;
                _carried = carried;
            }
            else
            {
                // The first row continues on the next page: cells that were carried into it stay carried.
                _carried = [.. _carried.Where(c => !grid.Rendered[c.Slot])];
            }
            _group = null;
            break;
        }
        return cy;
    }

    // ---- Returning to an earlier state ----------------------------------------------------------------------

    private sealed record State(int NextRow, List<(int Slot, int End)> Carried, bool[]? Rendered, int From, int To, object?[] Cells)
    {
        public bool Equals(State? other) =>
            other is not null && NextRow == other.NextRow && From == other.From && To == other.To && Carried.SequenceEqual(other.Carried) &&
            Rendered.AsSpan().SequenceEqual(other.Rendered) && Cells.AsSpan().SequenceEqual(other.Cells);

        public override int GetHashCode() => HashCode.Combine(NextRow, From, To);
    }

    /// <summary>The slots whose state can change while rows from <see cref="_nextRow"/> on are drawn: one row, or one group.</summary>
    private (int From, int To) ActiveSlots()
    {
        if (_nextRow >= _rows.Length)
            return (0, 0);
        var end = _nextRow + 1;
        if (_general)
        {
            foreach (var (_, cellEnd) in _carried)
                end = Math.Max(end, cellEnd);
            for (var r = _nextRow; r < end; r++)
                for (var slot = _rows.RowStart[r]; slot < _rows.RowStart[r + 1]; slot++)
                    end = Math.Max(end, Math.Min(_rows.Length, r + _rows.RowSpanOf(slot)));
        }
        return (_rows.RowStart[_nextRow], _rows.RowStart[end]);
    }

    public override object? Snapshot()
    {
        var (from, to) = ActiveSlots();
        var cells = new object?[to - from + _carried.Count];
        for (var slot = from; slot < to; slot++)
            cells[slot - from] = _rows.Element(slot).Snapshot();
        for (var i = 0; i < _carried.Count; i++)
            cells[to - from + i] = _rows.Element(_carried[i].Slot).Snapshot();
        return new State(_nextRow, [.. _carried], _rows.Rendered.AsSpan(from, to - from).ToArray(), from, to, cells);
    }

    public override void Rollback(object? state)
    {
        var s = (State)state!;
        var grid = _rows;
        // Everything drawn after the snapshot returns to its start; what was unfinished then gets its state back.
        var (_, touchedTo) = ActiveSlots();
        var end = Math.Max(Math.Max(touchedTo, s.To), _nextRow < grid.Length ? grid.RowStart[_nextRow] : grid.Column.Length);
        for (var slot = s.To; slot < end; slot++)
        {
            grid.Element(slot).Reset();
            grid.Rendered[slot] = false;
        }
        for (var slot = s.From; slot < s.To; slot++)
        {
            grid.Rendered[slot] = s.Rendered![slot - s.From];
            grid.Element(slot).Rollback(s.Cells[slot - s.From]);
        }
        for (var i = 0; i < s.Carried.Count; i++)
        {
            grid.Rendered[s.Carried[i].Slot] = false;
            grid.Element(s.Carried[i].Slot).Rollback(s.Cells[s.To - s.From + i]);
        }
        _nextRow = s.NextRow;
        _carried = [.. s.Carried];
        _group = null;
        if (!_general && _rowHeights.Length > 0)
            Array.Fill(_rowHeights, double.NaN, s.NextRow, _rowHeights.Length - s.NextRow);
    }

    public override IEnumerable<Element> Children
    {
        get
        {
            for (var i = 0; i < _header.Count; i++)
                yield return _header[i];
            for (var slot = _nextRow < _rows.Length ? _rows.RowStart[_nextRow] : _rows.Column.Length; slot < _rows.Column.Length; slot++)
                yield return _rows.Element(slot);
        }
    }

    // ---- Placing cells ---------------------------------------------------------------------------------------

    /// <summary>Automatic placement of cells into rows (a colspan that does not fit moves to a new row).</summary>
    private Grid PlaceSimple(IReadOnlyList<int> spans, ElementSource source)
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

    /// <summary>
    /// Placement with row spans and explicit positions: an automatic cell takes the first place (row by row) where it
    /// does not overlap an earlier cell; a cell with a position goes exactly there and may overlap others.
    /// </summary>
    private Grid PlaceGeneral(IReadOnlyList<TableCellPlace> places, ElementSource source) => Order(Locate(places, _columns.Length), source);

    /// <summary>The place of every cell in a grid with this many columns.</summary>
    public static CellPosition[] Locate(IReadOnlyList<TableCellPlace> places, int columns)
    {
        var count = places.Count;
        var located = new CellPosition[count];
        var occupied = new List<bool[]>();
        int cursorRow = 0, cursorColumn = 0;

        bool Free(int row, int column, int span, int rowSpan)
        {
            for (var r = row; r < row + rowSpan && r < occupied.Count; r++)
                for (var c = column; c < column + span; c++)
                    if (occupied[r][c])
                        return false;
            return true;
        }

        for (var i = 0; i < count; i++)
        {
            var place = places[i];
            var span = Math.Clamp(place.ColumnSpan, 1, columns);
            var rowSpan = Math.Clamp(place.RowSpan, 1, ushort.MaxValue);
            int row, column;
            if (place.Row > 0 || place.Column > 0)
            {
                row = Math.Max(place.Row, 1) - 1;
                column = Math.Min(Math.Max(place.Column, 1) - 1, columns - 1);
                span = Math.Min(span, columns - column);
            }
            else
            {
                (row, column) = (cursorRow, cursorColumn);
                while (column + span > columns || !Free(row, column, span, rowSpan))
                {
                    column++;
                    if (column + span > columns)
                    {
                        row++;
                        column = 0;
                    }
                }
                (cursorRow, cursorColumn) = (row, column + span);
            }
            while (occupied.Count < row + rowSpan)
                occupied.Add(new bool[columns]);
            for (var r = row; r < row + rowSpan; r++)
                occupied[r].AsSpan(column, span).Fill(true);
            located[i] = new CellPosition(row, column, span, rowSpan);
        }
        return located;
    }

    /// <summary>Slots = cells ordered by their first row (cells of one row stay in their order).</summary>
    private static Grid Order(CellPosition[] places, ElementSource source)
    {
        var count = places.Length;
        var rows = 0;
        foreach (var place in places)
            rows = Math.Max(rows, place.Row + place.RowSpan);
        var rowStart = new int[rows + 1];
        for (var i = 0; i < count; i++)
            rowStart[places[i].Row + 1]++;
        for (var r = 0; r < rows; r++)
            rowStart[r + 1] += rowStart[r];
        var next = rowStart.AsSpan(0, rows).ToArray();
        var order = new int[count];
        var column2 = new ushort[count];
        var span2 = new ushort[count];
        var rowSpan2 = new ushort[count];
        for (var i = 0; i < count; i++)
        {
            var slot = next[places[i].Row]++;
            order[slot] = i;
            column2[slot] = (ushort)places[i].Column;
            span2[slot] = (ushort)places[i].ColumnSpan;
            rowSpan2[slot] = (ushort)places[i].RowSpan;
        }
        return new Grid(source, rowStart, column2, span2, rowSpan2, order);
    }
}
