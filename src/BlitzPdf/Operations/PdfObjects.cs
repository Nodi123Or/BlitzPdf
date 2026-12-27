using System.Runtime.CompilerServices;

namespace BlitzPdf.Operations;

/// <summary>
/// Object model of an existing PDF file. Direct objects are plain values; an indirect object is a
/// <see cref="PdfIndirect"/> slot that is shared by every reference to it and parsed on first use, so documents from
/// several files form one graph without renumbering: the writer numbers the slots it reaches.
/// </summary>
internal abstract class PdfObj
{
    /// <summary>The object itself, or the value of the indirect object for a reference. Never a reference; a missing object is <see cref="PdfNull"/>.</summary>
    public virtual PdfObj Resolve() => this;
}

internal sealed class PdfNull : PdfObj
{
    public static readonly PdfNull Instance = new();

    private PdfNull() { }
}

internal sealed class PdfBool : PdfObj
{
    public static readonly PdfBool True = new(true);
    public static readonly PdfBool False = new(false);

    public readonly bool Value;

    private PdfBool(bool value) => Value = value;

    public static PdfBool Of(bool value) => value ? True : False;
}

internal sealed class PdfInt : PdfObj
{
    private static readonly PdfInt[] Small = CreateSmall();

    public readonly long Value;

    private PdfInt(long value) => Value = value;

    public static PdfInt Of(long value) => (ulong)(value + 1) < (ulong)Small.Length ? Small[value + 1] : new PdfInt(value);

    private static PdfInt[] CreateSmall()
    {
        var a = new PdfInt[258];
        for (var i = 0; i < a.Length; i++)
            a[i] = new PdfInt(i - 1);
        return a;
    }
}

internal sealed class PdfReal(double value, byte[]? raw = null) : PdfObj
{
    public readonly double Value = value;

    /// <summary>The number as written in the source file, so it is written back with all its digits.</summary>
    public readonly byte[]? Raw = raw;
}

/// <summary>A name without the leading slash, with <c>#xx</c> escapes decoded (one char per byte).</summary>
internal sealed class PdfName : PdfObj
{
    public readonly string Value;

    internal PdfName(string value) => Value = value;

    public static PdfName Of(string value) => NameCache.Get(value);
}

/// <summary>A string as bytes (already decrypted). <see cref="Hex"/> only records how it was written in the source.</summary>
internal sealed class PdfStr(byte[] value, bool hex = false) : PdfObj
{
    public readonly byte[] Value = value;
    public readonly bool Hex = hex;
}

internal sealed class PdfArr : PdfObj
{
    public readonly List<PdfObj> Items;

    public PdfArr() => Items = [];

    public PdfArr(int capacity) => Items = new List<PdfObj>(capacity);

    public PdfArr(IEnumerable<PdfObj> items) => Items = [.. items];

    public int Count => Items.Count;

    /// <summary>The resolved item.</summary>
    public PdfObj this[int index] => Items[index].Resolve();

    public void Add(PdfObj item) => Items.Add(item);

    public double Number(int index, double fallback = 0) => PdfDict.AsNumber(Items[index].Resolve(), fallback);
}

/// <summary>
/// A dictionary as parallel arrays in file order: PDF dictionaries are small, so a linear search is faster than hashing
/// and the order of the source file is kept.
/// </summary>
internal sealed class PdfDict : PdfObj
{
    private string[] _keys;
    private PdfObj[] _values;
    private int _count;

    public PdfDict(int capacity = 4)
    {
        _keys = capacity == 0 ? [] : new string[capacity];
        _values = capacity == 0 ? [] : new PdfObj[capacity];
    }

    public int Count => _count;

    public string KeyAt(int index) => _keys[index];

    public PdfObj ValueAt(int index) => _values[index];

    public void SetValueAt(int index, PdfObj value) => _values[index] = value;

    private int IndexOf(string key)
    {
        var keys = _keys;
        for (var i = 0; i < _count; i++)
        {
            var k = keys[i];
            if (ReferenceEquals(k, key) || (k.Length == key.Length && string.Equals(k, key)))
                return i;
        }
        return -1;
    }

    public bool Contains(string key) => IndexOf(key) >= 0;

    /// <summary>The entry as written (possibly a reference), or null.</summary>
    public PdfObj? GetRaw(string key)
    {
        var i = IndexOf(key);
        return i < 0 ? null : _values[i];
    }

    /// <summary>The resolved entry; null when absent or the null object.</summary>
    public PdfObj? Get(string key)
    {
        var i = IndexOf(key);
        if (i < 0)
            return null;
        var v = _values[i].Resolve();
        return v is PdfNull ? null : v;
    }

    public PdfDict? GetDict(string key) => Get(key) switch
    {
        PdfDict d => d,
        PdfStm s => s.Dict,
        _ => null,
    };

    public PdfArr? GetArr(string key) => Get(key) as PdfArr;

    public PdfStm? GetStm(string key) => Get(key) as PdfStm;

    public string? GetName(string key) => (Get(key) as PdfName)?.Value;

    public byte[]? GetBytes(string key) => (Get(key) as PdfStr)?.Value;

    public long GetInt(string key, long fallback = 0) => Get(key) switch
    {
        PdfInt i => i.Value,
        PdfReal r when double.IsFinite(r.Value) => (long)r.Value,
        _ => fallback,
    };

    public bool GetBool(string key, bool fallback) => Get(key) is PdfBool b ? b.Value : fallback;

    public static double AsNumber(PdfObj? value, double fallback = 0) => value switch
    {
        PdfInt i => i.Value,
        PdfReal r => r.Value,
        _ => fallback,
    };

    /// <summary>Appends without looking for an existing key (the parser: a duplicate key keeps its first value).</summary>
    public void Append(string key, PdfObj value)
    {
        if (_count == _keys.Length)
        {
            var size = _count == 0 ? 4 : _count * 2;
            Array.Resize(ref _keys, size);
            Array.Resize(ref _values, size);
        }
        _keys[_count] = key;
        _values[_count++] = value;
    }

    public void Set(string key, PdfObj value)
    {
        var i = IndexOf(key);
        if (i >= 0)
            _values[i] = value;
        else
            Append(key, value);
    }

    public bool Remove(string key)
    {
        var i = IndexOf(key);
        if (i < 0)
            return false;
        _count--;
        Array.Copy(_keys, i + 1, _keys, i, _count - i);
        Array.Copy(_values, i + 1, _values, i, _count - i);
        _keys[_count] = null!;
        _values[_count] = null!;
        return true;
    }

    /// <summary>A copy of the dictionary itself; the values are shared.</summary>
    public PdfDict ShallowCopy()
    {
        var copy = new PdfDict(_count + 2);
        Array.Copy(_keys, copy._keys, _count);
        Array.Copy(_values, copy._values, _count);
        copy._count = _count;
        return copy;
    }
}

/// <summary>
/// A stream: the dictionary and the data exactly as stored in the file (still filtered). Data of an encrypted file is
/// decrypted on first use, so a file is opened without touching its streams.
/// </summary>
internal sealed class PdfStm : PdfObj
{
    public readonly PdfDict Dict;
    private byte[] _buffer;
    private int _offset;
    private int _length;
    private PdfCrypt? _crypt;
    private readonly int _number;
    private readonly int _generation;

    /// <summary>The crypt filter named by a <c>/Crypt</c> filter of the stream, when it had one (it is removed from the dictionary).</summary>
    public string? CryptFilter;

    public PdfStm(PdfDict dict, byte[] buffer, int offset, int length, PdfCrypt? crypt = null, int number = 0, int generation = 0)
    {
        Dict = dict;
        _buffer = buffer;
        _offset = offset;
        _length = length;
        _crypt = crypt;
        _number = number;
        _generation = generation;
    }

    public PdfStm(PdfDict dict, byte[] data) : this(dict, data, 0, data.Length) { }

    /// <summary>A stream with the same data (shared, not copied) and another dictionary.</summary>
    public PdfStm WithDict(PdfDict dict) => new(dict, _buffer, _offset, _length, _crypt, _number, _generation) { CryptFilter = CryptFilter };

    /// <summary>The stored data, decrypted, with the filters of <c>/Filter</c> still applied.</summary>
    public ReadOnlySpan<byte> Encoded
    {
        get
        {
            if (_crypt is not null)
                DecryptNow();
            return _buffer.AsSpan(_offset, _length);
        }
    }

    private void DecryptNow()
    {
        var crypt = _crypt!;
        _crypt = null;
        var plain = crypt.DecryptStream(this, _number, _generation, _buffer.AsSpan(_offset, _length));
        if (plain is not null)
        {
            _buffer = plain;
            _offset = 0;
            _length = plain.Length;
        }
    }

    /// <summary>The data with every filter removed. Throws <see cref="PdfOperationException"/> for filters that cannot be decoded (images).</summary>
    public byte[] Decode() => Decode(ResourceLimits.MaxDecodedPdfBytes);

    /// <summary>Like <see cref="Decode()"/>, with at most the given number of bytes.</summary>
    public byte[] Decode(long limit) => StreamFilters.Decode(Encoded, Dict, limit);
}

/// <summary>
/// An indirect object: the target of every reference to it. Objects of a loaded file are parsed on first access;
/// objects created by an operation carry their value from the start.
/// </summary>
internal sealed class PdfIndirect : PdfObj
{
    private PdfObj? _value;

    /// <summary>The file the object comes from; null for new objects.</summary>
    public readonly PdfReader? Source;
    public readonly int Number;

    /// <summary>The object number in the file being written; 0 = not numbered.</summary>
    public int OutNumber;

    /// <summary>Traversal stamp of the writer.</summary>
    public int Mark;

    /// <summary>The object is a node of a page tree (a page or a /Pages node) of its file.</summary>
    public bool IsPageNode;

    /// <summary>The page is part of the document being written.</summary>
    public bool Kept;

    /// <summary>Linearization: who uses the object (bits of <c>LinUse</c>).</summary>
    public byte LinUse;

    /// <summary>Linearization: the only later page that uses the object, 0 = none, -1 = several.</summary>
    public int LinPage;

    public PdfIndirect(PdfReader source, int number)
    {
        Source = source;
        Number = number;
    }

    public PdfIndirect(PdfObj value) => _value = value;

    public PdfObj Value
    {
        get => _value ?? Load();
        set => _value = value;
    }

    public bool IsLoaded => _value is not null;

    /// <summary>Forgets a value that was read as null (after the cross-reference data of the file was rebuilt).</summary>
    public void ForgetNull()
    {
        if (_value is PdfNull && Source is not null)
            _value = null;
    }

    /// <summary>A page-tree node that is not part of the output: references to it are written as null.</summary>
    public bool IsDead => IsPageNode && !Kept;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private PdfObj Load()
    {
        var value = Source!.LoadObject(this);
        // A reference stored as the value of an object is not valid, but harmless to follow.
        for (var depth = 0; value is PdfIndirect other && depth < 32; depth++)
            value = ReferenceEquals(other, this) ? PdfNull.Instance : other.Value;
        if (value is PdfIndirect)
            value = PdfNull.Instance;
        return _value = value;
    }

    public override PdfObj Resolve() => _value ?? Load();
}

/// <summary>Shares the strings of names: a file repeats the same few hundred names (/Type, /Font…) thousands of times.</summary>
internal static class NameCache
{
    private const int Size = 2048;
    private static readonly PdfName?[] Table = new PdfName?[Size];

    public static PdfName Get(string value)
    {
        var hash = 2166136261u;
        foreach (var c in value)
            hash = (hash ^ c) * 16777619u;
        var slot = (int)(hash & (Size - 1));
        var hit = Table[slot];
        if (hit is not null && hit.Value == value)
            return hit;
        hit = new PdfName(value);
        Table[slot] = hit;
        return hit;
    }

    /// <summary>The name for raw bytes without escapes (each byte one char).</summary>
    public static PdfName Get(ReadOnlySpan<byte> bytes)
    {
        var hash = 2166136261u;
        foreach (var b in bytes)
            hash = (hash ^ b) * 16777619u;
        var slot = (int)(hash & (Size - 1));
        var hit = Table[slot];
        if (hit is not null && Matches(hit.Value, bytes))
            return hit;
        hit = new PdfName(System.Text.Encoding.Latin1.GetString(bytes));
        Table[slot] = hit;
        return hit;
    }

    private static bool Matches(string value, ReadOnlySpan<byte> bytes)
    {
        if (value.Length != bytes.Length)
            return false;
        for (var i = 0; i < bytes.Length; i++)
            if (value[i] != bytes[i])
                return false;
        return true;
    }
}
