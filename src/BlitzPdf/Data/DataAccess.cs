using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace BlitzPdf.Data;

/// <summary>Value kind: scalar (text, number, date…), object with fields, or list.</summary>
public enum DataKind
{
    /// <summary>No value.</summary>
    Null,
    /// <summary>A single value: text, number, bool, date…</summary>
    Scalar,
    /// <summary>An object with named fields.</summary>
    Object,
    /// <summary>A list of items.</summary>
    List,
}

/// <summary>
/// Describes one kind of data (POCO type, JSON, table row…). The core (templates, expressions) works only
/// through this abstraction, so it does not know where the data comes from. The accessor is cached per type, and a field is
/// resolved by name ONCE (<see cref="GetMember"/>); for each value the ready-made accessor is then simply invoked.
/// </summary>
public interface IDataAccessor
{
    /// <summary>Kind of a concrete value (dynamic sources such as JSON decide per value).</summary>
    DataKind GetKind(object? value);

    /// <summary>Field by name, or null if this kind of data definitely does not have it.</summary>
    IMemberAccessor? GetMember(string name);

    /// <summary>List items (empty for a value that is not a list).</summary>
    IEnumerable<DataItem> GetItems(object? value);

    /// <summary>Scalar as a CLR value (string, long, double, decimal, bool, DateTime…), otherwise null.</summary>
    object? GetScalar(object? value);
}

/// <summary>Resolved field: reads the value from an instance without looking it up by name again.</summary>
public interface IMemberAccessor
{
    /// <summary>Name of the field.</summary>
    string Name { get; }

    /// <summary>Value of the field in <paramref name="instance"/>, together with the accessor for that value.</summary>
    DataItem GetValue(object? instance);
}

/// <summary>
/// A value from any source together with its accessor. Navigation:
/// <c>root["shops"].Items</c>, <c>row["Name"].ToString()</c>.
/// </summary>
public readonly struct DataItem
{
    private readonly IDataAccessor? _accessor;

    /// <summary>Wraps a value with the accessor that knows how to read it.</summary>
    public DataItem(object? value, IDataAccessor accessor)
    {
        Value = value;
        _accessor = accessor ?? throw new ArgumentNullException(nameof(accessor));
    }

    /// <summary>The wrapped value as it came from the source (a POCO, a JSON element, a table row…); null for <see cref="Null"/>.</summary>
    public object? Value { get; }

    /// <summary>The accessor that reads <see cref="Value"/>. Never null: <c>default(DataItem)</c> has an accessor that treats everything as <see cref="DataKind.Null"/>.</summary>
    public IDataAccessor Accessor => _accessor ?? NullAccessor.Instance;

    /// <summary>The item without a value (the same as <c>default(DataItem)</c>): no fields, no items, null scalar.</summary>
    public static DataItem Null => default;

    /// <summary>Kind of the value, as its accessor sees it.</summary>
    public DataKind Kind => Accessor.GetKind(Value);

    /// <summary>Whether the item has no value (<see cref="Kind"/> is <see cref="DataKind.Null"/>).</summary>
    public bool IsNull => Kind == DataKind.Null;

    /// <summary>Object field (Null if it does not exist).</summary>
    public DataItem this[string name] => Accessor.GetMember(name)?.GetValue(Value) ?? Null;

    /// <summary>List items.</summary>
    public IEnumerable<DataItem> Items => Accessor.GetItems(Value);

    /// <summary>Number of list items (without enumeration when the source knows the count).</summary>
    public int Count => Value is ICollection c && Kind == DataKind.List ? c.Count : Items.Count();

    /// <summary>Scalar value as a CLR object.</summary>
    public object? Scalar => Accessor.GetScalar(Value);

    /// <summary>The scalar value as text in the invariant culture; an empty string for null and for values that are not scalars.</summary>
    public override string ToString() => ToString(null, CultureInfo.InvariantCulture);

    /// <summary>Formatted scalar value (<c>N2</c>, <c>dd.MM.yyyy.</c>…); null → empty string.</summary>
    public string ToString(string? format, IFormatProvider? provider) => Scalar switch
    {
        null => "",
        string s => s,
        IFormattable f => f.ToString(format, provider),
        var other => other.ToString() ?? "",
    };

    /// <summary>
    /// A value from a C# object: POCO/record (generated accessor from <c>[PdfModel]</c> or reflection),
    /// dictionary, JSON (<see cref="System.Text.Json.JsonElement"/>), <see cref="TabularData"/>, list or scalar.
    /// </summary>
    public static DataItem From(object? value) => value is DataItem item ? item : new(value, DataAccessors.ForValue(value));
}

/// <summary>Registry of accessors by type (generated accessors register themselves via a module initializer).</summary>
public static class DataAccessors
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, IDataAccessor> s_byType = new();

    /// <summary>Registers an accessor for a type (used by the source generator for <c>[PdfModel]</c> types).</summary>
    public static void Register(Type type, IDataAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(accessor);
        s_byType[type] = accessor;
    }

    /// <inheritdoc cref="Register(Type, IDataAccessor)"/>
    public static void Register<T>(IDataAccessor accessor) => Register(typeof(T), accessor);

    /// <summary>Whether a (generated) accessor is registered for the type.</summary>
    public static bool IsRegistered(Type type) => s_byType.ContainsKey(type);

    /// <summary>
    /// Accessor for values of static type <typeparamref name="T"/>. For <c>object</c> and interfaces
    /// it returns a dynamic accessor that decides by the value's actual type.
    /// </summary>
    public static IDataAccessor For<T>() => ForType(typeof(T));

    /// <summary>Accessor for a concrete value (by its actual type).</summary>
    public static IDataAccessor ForValue(object? value) => value is null ? NullAccessor.Instance : ForType(value.GetType());

    [UnconditionalSuppressMessage("Trimming", "IL2067",
        Justification = "Types without [PdfModel] are read via reflection; in trimmed/AOT apps, mark models with [PdfModel].")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Same as above.")]
    internal static IDataAccessor ForType(Type type)
    {
        if (s_byType.TryGetValue(type, out var known))
            return known;

        IDataAccessor accessor =
            type == typeof(object) || type.IsInterface && !IsDictionaryInterface(type) && !IsEnumerableInterface(type) ? DynamicAccessor.Instance
            : ScalarAccessor.IsScalarType(type) ? ScalarAccessor.Instance
            : type == typeof(System.Text.Json.JsonElement) ? JsonAccessor.Instance
            : type == typeof(System.Text.Json.JsonDocument) ? JsonDocumentAccessor.Instance
            : typeof(System.Text.Json.Nodes.JsonNode).IsAssignableFrom(type) ? JsonNodeAccessor.Instance
            : typeof(TabularData).IsAssignableFrom(type) ? TabularData.ListAccessor.Instance
            : type == typeof(TabularRow) ? TabularData.RowAccessor.Instance
            : typeof(IDictionary<string, object?>).IsAssignableFrom(type)
              || typeof(IReadOnlyDictionary<string, object?>).IsAssignableFrom(type)
              || typeof(IDictionary).IsAssignableFrom(type) ? DictionaryAccessor.Instance
            : typeof(System.Data.DataTable).IsAssignableFrom(type) ? DataTableAccessor.Instance
            : typeof(System.Data.DataRow).IsAssignableFrom(type) ? DataTableAccessor.Row.Instance
            : typeof(IEnumerable).IsAssignableFrom(type) ? EnumerableAccessor.Instance
            : new ReflectionAccessor(type);

        return s_byType.GetOrAdd(type, accessor);
    }

    private static bool IsDictionaryInterface(Type type) =>
        type == typeof(IDictionary) || type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(IDictionary<,>) || type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>));

    private static bool IsEnumerableInterface(Type type) => typeof(IEnumerable).IsAssignableFrom(type);
}

internal sealed class NullAccessor : IDataAccessor
{
    public static readonly NullAccessor Instance = new();
    public DataKind GetKind(object? value) => DataKind.Null;
    public IMemberAccessor? GetMember(string name) => null;
    public IEnumerable<DataItem> GetItems(object? value) => [];
    public object? GetScalar(object? value) => null;
}

/// <summary>Decides by the value's actual type (for fields of type <c>object</c>, dictionary values…).</summary>
internal sealed class DynamicAccessor : IDataAccessor
{
    public static readonly DynamicAccessor Instance = new();
    public DataKind GetKind(object? value) => DataAccessors.ForValue(value).GetKind(value);
    public IMemberAccessor? GetMember(string name) => new Member(name);
    public IEnumerable<DataItem> GetItems(object? value) => DataAccessors.ForValue(value).GetItems(value);
    public object? GetScalar(object? value) => DataAccessors.ForValue(value).GetScalar(value);

    private sealed class Member(string name) : IMemberAccessor
    {
        public string Name => name;

        public DataItem GetValue(object? instance)
        {
            var accessor = DataAccessors.ForValue(instance);
            return accessor.GetMember(name)?.GetValue(instance) ?? DataItem.Null;
        }
    }
}

internal sealed class ScalarAccessor : IDataAccessor
{
    public static readonly ScalarAccessor Instance = new();

    public static bool IsScalarType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(DateTime)
            || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan)
            || type == typeof(Guid) || type == typeof(char) || type == typeof(Uri) || type == typeof(DBNull);
    }

    public DataKind GetKind(object? value) => value is null or DBNull ? DataKind.Null : DataKind.Scalar;
    public IMemberAccessor? GetMember(string name) => null;
    public IEnumerable<DataItem> GetItems(object? value) => [];
    public object? GetScalar(object? value) => value is DBNull ? null : value;
}

internal sealed class EnumerableAccessor : IDataAccessor
{
    public static readonly EnumerableAccessor Instance = new();
    public DataKind GetKind(object? value) => value is null ? DataKind.Null : DataKind.List;
    public IMemberAccessor? GetMember(string name) => null;

    public IEnumerable<DataItem> GetItems(object? value)
    {
        if (value is not IEnumerable e)
            yield break;
        foreach (var item in e)
            yield return DataItem.From(item);
    }

    public object? GetScalar(object? value) => null;
}

/// <summary>
/// Base for generated (and hand-written) accessors of POCO types: fields are ready-made delegates, no reflection.
/// The source generator for <c>[PdfModel]</c> creates a derived class and registers it.
/// </summary>
public abstract class ModelAccessor<T> : IDataAccessor
{
    private readonly Dictionary<string, IMemberAccessor> _members;

    /// <summary>Creates the accessor from the fields of <typeparamref name="T"/>. Field names must be unique (ordinal comparison).</summary>
    protected ModelAccessor(IEnumerable<IMemberAccessor> members) =>
        _members = members.ToDictionary(m => m.Name, StringComparer.Ordinal);

    /// <summary><see cref="DataKind.Object"/>, or <see cref="DataKind.Null"/> for null.</summary>
    public DataKind GetKind(object? value) => value is null ? DataKind.Null : DataKind.Object;

    /// <summary>Field by name: an exact match first, then the first one that differs only in case; null if there is none.</summary>
    public IMemberAccessor? GetMember(string name) =>
        _members.TryGetValue(name, out var m) ? m
        : _members.Values.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Always empty: a model is an object, not a list.</summary>
    public IEnumerable<DataItem> GetItems(object? value) => [];

    /// <summary>Always null: a model is an object, not a scalar.</summary>
    public object? GetScalar(object? value) => null;

    /// <summary>Field whose kind is determined from the static type <typeparamref name="TValue"/>.</summary>
    protected static IMemberAccessor Member<TValue>(string name, Func<T, TValue> getter) => new TypedMember<TValue>(name, getter);

    private sealed class TypedMember<TValue>(string name, Func<T, TValue> getter) : IMemberAccessor
    {
        private IDataAccessor? _accessor;

        public string Name => name;

        public DataItem GetValue(object? instance)
        {
            if (instance is not T typed)
                return DataItem.Null;
            var value = getter(typed);
            // For sealed/value types the static accessor suffices; otherwise decide by the actual type.
            var accessor = _accessor ??= typeof(TValue).IsSealed || typeof(TValue).IsValueType ? DataAccessors.For<TValue>() : DynamicAccessor.Instance;
            return new DataItem(value, accessor);
        }
    }
}

/// <summary>Marks a type for which the source generator creates a reflection-free accessor (AOT/trimming).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class PdfModelAttribute : Attribute;
