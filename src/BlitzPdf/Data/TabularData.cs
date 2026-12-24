using System.Collections;
using System.Data;

namespace BlitzPdf.Data;

/// <summary>
/// Tabular data (CSV, XLSX, <see cref="IDataReader"/>, <see cref="DataTable"/>): column names and rows
/// of values. In a template it is a list of objects: <c>row.Name</c> is resolved to a column index once.
/// </summary>
public sealed class TabularData : IReadOnlyList<TabularRow>
{
    private readonly Dictionary<string, int> _index;

    /// <summary>Creates a table from column names and rows. The names are copied, the rows are used as given (not copied). When a name repeats (ignoring case), lookups by name find the first column.</summary>
    public TabularData(IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        Columns = [.. columns];
        Rows = rows;
        _index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Columns.Count; i++)
            _index.TryAdd(Columns[i], i);
    }

    /// <summary>Column names (from the header row).</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>Values per row (null for empty cells).</summary>
    public IReadOnlyList<object?[]> Rows { get; }

    /// <summary>Number of rows.</summary>
    public int Count => Rows.Count;

    /// <summary>The row at the given zero-based index.</summary>
    public TabularRow this[int index] => (uint)index < (uint)Rows.Count
        ? new(this, index)
        : throw new ArgumentOutOfRangeException(nameof(index), index, $"The table has {Rows.Count} rows.");

    /// <summary>Column index by name (case-insensitive), -1 if it does not exist.</summary>
    public int IndexOf(string column) => _index.TryGetValue(column, out var i) ? i : -1;

    /// <summary>
    /// A new table with renamed columns, e.g. <c>("Shop", "Name"), ("Web page", "Website")</c>.
    /// Columns not listed keep their names.
    /// </summary>
    public TabularData Rename(params (string From, string To)[] map)
    {
        var columns = Columns.ToArray();
        foreach (var (from, to) in map)
        {
            var i = IndexOf(from);
            if (i < 0)
                throw new KeyNotFoundException($"Column '{from}' does not exist. Existing: {string.Join(", ", Columns)}.");
            columns[i] = to;
        }
        return new TabularData(columns, Rows);
    }

    /// <summary>Only rows that satisfy the condition (e.g. without an empty name).</summary>
    public TabularData Where(Func<TabularRow, bool> predicate)
    {
        var rows = new List<object?[]>();
        for (var i = 0; i < Rows.Count; i++)
            if (predicate(this[i]))
                rows.Add(Rows[i]);
        return new TabularData(Columns, rows);
    }

    /// <summary>Loads all rows from an <see cref="IDataReader"/> (SQL query, CSV reader…).</summary>
    public static TabularData FromDataReader(IDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var columns = new string[reader.FieldCount];
        for (var i = 0; i < columns.Length; i++)
            columns[i] = reader.GetName(i);
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            var values = new object?[columns.Length];
            for (var i = 0; i < values.Length; i++)
                values[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(values);
        }
        return new TabularData(columns, rows);
    }

    /// <summary>Reads all rows of a <see cref="DataTable"/>; <see cref="DBNull"/> becomes null.</summary>
    public static TabularData FromDataTable(DataTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        using var reader = table.CreateDataReader();
        return FromDataReader(reader);
    }

    /// <summary>Enumerates the rows in order.</summary>
    public IEnumerator<TabularRow> GetEnumerator()
    {
        for (var i = 0; i < Rows.Count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal sealed class ListAccessor : IDataAccessor
    {
        public static readonly ListAccessor Instance = new();
        public DataKind GetKind(object? value) => value is null ? DataKind.Null : DataKind.List;
        public IMemberAccessor? GetMember(string name) => null;

        public IEnumerable<DataItem> GetItems(object? value)
        {
            if (value is not TabularData table)
                yield break;
            for (var i = 0; i < table.Count; i++)
                yield return new DataItem(table[i], RowAccessor.Instance);
        }

        public object? GetScalar(object? value) => null;
    }

    internal sealed class RowAccessor : IDataAccessor
    {
        public static readonly RowAccessor Instance = new();
        public DataKind GetKind(object? value) => value is TabularRow ? DataKind.Object : DataKind.Null;
        public IMemberAccessor? GetMember(string name) => new Member(name);
        public IEnumerable<DataItem> GetItems(object? value) => [];
        public object? GetScalar(object? value) => null;

        private sealed class Member(string name) : IMemberAccessor
        {
            private TabularData? _table;
            private int _column = -1;

            public string Name => name;

            public DataItem GetValue(object? instance)
            {
                if (instance is not TabularRow row)
                    return DataItem.Null;
                if (!ReferenceEquals(row.Table, _table))
                {
                    _table = row.Table;
                    _column = row.Table.IndexOf(name);
                }
                return _column < 0 ? DataItem.Null : new DataItem(row.Table.Rows[row.Index][_column], ScalarAccessor.Instance);
            }
        }
    }
}

/// <summary>A single row of tabular data.</summary>
public readonly record struct TabularRow(TabularData Table, int Index)
{
    /// <summary>Column value by name (null if the cell is empty or the column does not exist).</summary>
    public object? this[string column] => Table.IndexOf(column) is var i and >= 0 ? Table.Rows[Index][i] : null;

    /// <summary>Column value by zero-based index (null if the cell is empty); throws if the index is out of range.</summary>
    public object? this[int column] => Table.Rows[Index][column];
}
