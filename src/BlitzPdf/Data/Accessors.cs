using System.Collections;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;

namespace BlitzPdf.Data;

/// <summary>POCO/record without <c>[PdfModel]</c>: public properties and fields read via reflection (the getter is looked up once).</summary>
internal sealed class ReflectionAccessor : IDataAccessor
{
    private readonly Dictionary<string, IMemberAccessor> _members = new(StringComparer.OrdinalIgnoreCase);

    public ReflectionAccessor([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields)] Type type)
    {
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (p.CanRead && p.GetIndexParameters().Length == 0)
                _members.TryAdd(p.Name, new Member(p.Name, p.GetValue));
        foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            _members.TryAdd(f.Name, new Member(f.Name, f.GetValue));
    }

    public DataKind GetKind(object? value) => value is null ? DataKind.Null : DataKind.Object;
    public IMemberAccessor? GetMember(string name) => _members.GetValueOrDefault(name);
    public IEnumerable<DataItem> GetItems(object? value) => [];
    public object? GetScalar(object? value) => null;

    private sealed class Member(string name, Func<object?, object?> getter) : IMemberAccessor
    {
        public string Name => name;
        public DataItem GetValue(object? instance) => instance is null ? DataItem.Null : DataItem.From(getter(instance));
    }
}

/// <summary><c>IDictionary&lt;string, object?&gt;</c>, <c>IReadOnlyDictionary</c> and <c>IDictionary</c>.</summary>
internal sealed class DictionaryAccessor : IDataAccessor
{
    public static readonly DictionaryAccessor Instance = new();

    public DataKind GetKind(object? value) => value is null ? DataKind.Null : DataKind.Object;
    public IMemberAccessor? GetMember(string name) => new Member(name);
    public IEnumerable<DataItem> GetItems(object? value) => [];
    public object? GetScalar(object? value) => null;

    private sealed class Member(string name) : IMemberAccessor
    {
        public string Name => name;

        public DataItem GetValue(object? instance) => instance switch
        {
            IDictionary<string, object?> d => d.TryGetValue(name, out var v) ? DataItem.From(v) : DataItem.Null,
            IReadOnlyDictionary<string, object?> d => d.TryGetValue(name, out var v) ? DataItem.From(v) : DataItem.Null,
            IDictionary d => d.Contains(name) ? DataItem.From(d[name]) : DataItem.Null,
            _ => DataItem.Null,
        };
    }
}

/// <summary>JSON (<see cref="JsonElement"/>): objects, arrays and scalars; numbers as long/decimal/double.</summary>
internal sealed class JsonAccessor : IDataAccessor
{
    public static readonly JsonAccessor Instance = new();

    public DataKind GetKind(object? value) => value is JsonElement e
        ? e.ValueKind switch
        {
            JsonValueKind.Object => DataKind.Object,
            JsonValueKind.Array => DataKind.List,
            JsonValueKind.Null or JsonValueKind.Undefined => DataKind.Null,
            _ => DataKind.Scalar,
        }
        : DataKind.Null;

    public IMemberAccessor? GetMember(string name) => new Member(name);

    public IEnumerable<DataItem> GetItems(object? value)
    {
        if (value is not JsonElement { ValueKind: JsonValueKind.Array } e)
            yield break;
        foreach (var item in e.EnumerateArray())
            yield return new DataItem(item, Instance);
    }

    public object? GetScalar(object? value) => value is JsonElement e
        ? e.ValueKind switch
        {
            JsonValueKind.String => e.TryGetDateTime(out var d) && LooksLikeIsoDate(e) ? d : e.GetString(),
            JsonValueKind.Number => e.TryGetInt64(out var l) ? l : e.TryGetDecimal(out var m) ? m : e.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        }
        : null;

    /// <summary>Only ISO dates (2026-01-15, 2026-01-15T10:00:00) become DateTime; other strings stay text.</summary>
    private static bool LooksLikeIsoDate(JsonElement e)
    {
        var s = e.GetString();
        return s is { Length: >= 10 } && s[4] == '-' && s[7] == '-' && char.IsAsciiDigit(s[0]);
    }

    private sealed class Member(string name) : IMemberAccessor
    {
        public string Name => name;

        public DataItem GetValue(object? instance)
        {
            if (instance is not JsonElement { ValueKind: JsonValueKind.Object } e)
                return DataItem.Null;
            if (e.TryGetProperty(name, out var v))
                return new DataItem(v, Instance);
            // Field names in the template are case-insensitive (as with POCOs).
            foreach (var p in e.EnumerateObject())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                    return new DataItem(p.Value, Instance);
            return DataItem.Null;
        }
    }
}

/// <summary>JSON DOM (<see cref="System.Text.Json.Nodes.JsonNode"/>): objects, arrays; scalars as with <see cref="JsonElement"/>.</summary>
internal sealed class JsonNodeAccessor : IDataAccessor
{
    public static readonly JsonNodeAccessor Instance = new();

    public DataKind GetKind(object? value) => value switch
    {
        System.Text.Json.Nodes.JsonObject => DataKind.Object,
        System.Text.Json.Nodes.JsonArray => DataKind.List,
        System.Text.Json.Nodes.JsonValue v => v.GetValueKind() == JsonValueKind.Null ? DataKind.Null : DataKind.Scalar,
        _ => DataKind.Null,
    };

    public IMemberAccessor? GetMember(string name) => new Member(name);

    public IEnumerable<DataItem> GetItems(object? value)
    {
        if (value is not System.Text.Json.Nodes.JsonArray array)
            yield break;
        foreach (var item in array)
            yield return new DataItem(item, Instance);
    }

    public object? GetScalar(object? value)
    {
        if (value is not System.Text.Json.Nodes.JsonValue v)
            return null;
        if (v.TryGetValue<JsonElement>(out var element))
            return JsonAccessor.Instance.GetScalar(element);
        // Value created in code (JsonValue.Create(42)): return the CLR value as is.
        return v.TryGetValue<object>(out var clr) ? clr : null;
    }

    private sealed class Member(string name) : IMemberAccessor
    {
        public string Name => name;

        public DataItem GetValue(object? instance)
        {
            if (instance is not System.Text.Json.Nodes.JsonObject o)
                return DataItem.Null;
            if (o.TryGetPropertyValue(name, out var v))
                return new DataItem(v, Instance);
            foreach (var p in o)
                if (string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase))
                    return new DataItem(p.Value, Instance);
            return DataItem.Null;
        }
    }
}

internal sealed class JsonDocumentAccessor : IDataAccessor
{
    public static readonly JsonDocumentAccessor Instance = new();
    private static JsonElement Root(object? value) => value is JsonDocument d ? d.RootElement : default;
    public DataKind GetKind(object? value) => JsonAccessor.Instance.GetKind(Root(value));
    public IMemberAccessor? GetMember(string name) => new Member(JsonAccessor.Instance.GetMember(name)!);
    public IEnumerable<DataItem> GetItems(object? value) => JsonAccessor.Instance.GetItems(Root(value));
    public object? GetScalar(object? value) => JsonAccessor.Instance.GetScalar(Root(value));

    private sealed class Member(IMemberAccessor inner) : IMemberAccessor
    {
        public string Name => inner.Name;
        public DataItem GetValue(object? instance) => inner.GetValue(Root(instance));
    }
}

/// <summary><see cref="DataTable"/> as a list of rows; column name → index is resolved once per table.</summary>
internal sealed class DataTableAccessor : IDataAccessor
{
    public static readonly DataTableAccessor Instance = new();

    public DataKind GetKind(object? value) => value is null ? DataKind.Null : DataKind.List;
    public IMemberAccessor? GetMember(string name) => null;

    public IEnumerable<DataItem> GetItems(object? value)
    {
        if (value is not DataTable table)
            yield break;
        foreach (DataRow row in table.Rows)
            yield return new DataItem(row, Row.Instance);
    }

    public object? GetScalar(object? value) => null;

    internal sealed class Row : IDataAccessor
    {
        public static readonly Row Instance = new();
        public DataKind GetKind(object? value) => value is null ? DataKind.Null : DataKind.Object;
        public IMemberAccessor? GetMember(string name) => new Member(name);
        public IEnumerable<DataItem> GetItems(object? value) => [];
        public object? GetScalar(object? value) => null;

        private sealed class Member(string name) : IMemberAccessor
        {
            private DataTable? _table;
            private int _ordinal = -1;

            public string Name => name;

            public DataItem GetValue(object? instance)
            {
                if (instance is not DataRow row)
                    return DataItem.Null;
                if (!ReferenceEquals(row.Table, _table))
                {
                    _table = row.Table;
                    _ordinal = row.Table.Columns.IndexOf(name);
                }
                return _ordinal < 0 ? DataItem.Null : DataItem.From(row[_ordinal] is DBNull ? null : row[_ordinal]);
            }
        }
    }
}
