using BlitzPdf.Fonts;

namespace BlitzPdf.Text.Shaping;

/// <summary>
/// An immutable set of OpenType feature settings chosen by the user: tag → value (0 = off, 1 = on, n = the n-th
/// alternate for features such as 'salt'). Features not mentioned keep the default of the script (ligatures,
/// kerning, contextual alternates and everything a script requires are on). Compared by content, so equal sets
/// share one cached <see cref="ShapePlan"/>.
/// </summary>
internal sealed class FontFeatureSet : IEquatable<FontFeatureSet>
{
    private readonly uint[] _tags;
    private readonly int[] _values;
    private readonly int _hash;

    private FontFeatureSet(uint[] tags, int[] values)
    {
        _tags = tags;
        _values = values;
        var hash = new HashCode();
        for (var i = 0; i < tags.Length; i++)
        {
            hash.Add(tags[i]);
            hash.Add(values[i]);
        }
        _hash = hash.ToHashCode();
    }

    /// <summary>No user settings: the defaults of the script.</summary>
    public static readonly FontFeatureSet Default = new([], []);

    /// <summary>A set from (tag, value) pairs, e.g. <c>Create(("liga", 0), ("smcp", 1))</c>. A later pair wins over an earlier one.</summary>
    public static FontFeatureSet Create(params ReadOnlySpan<(string Tag, int Value)> features)
    {
        var set = Default;
        foreach (var (tag, value) in features)
            set = set.With(tag, value);
        return set;
    }

    /// <summary>A copy with one more setting (a feature tag from <see cref="FontFeatures"/>).</summary>
    public FontFeatureSet With(string tag, int value = 1)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (tag.Length != 4)
            throw new ArgumentException($"'{tag}' is not an OpenType feature tag (four characters).", nameof(tag));
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        var key = FontFace.Tag(tag);

        // Kept sorted by tag so that equal content means equal arrays.
        var index = Array.BinarySearch(_tags, key);
        if (index >= 0)
        {
            if (_values[index] == value)
                return this;
            var values = (int[])_values.Clone();
            values[index] = value;
            return new FontFeatureSet(_tags, values);
        }
        index = ~index;
        var newTags = new uint[_tags.Length + 1];
        var newValues = new int[_tags.Length + 1];
        _tags.AsSpan(0, index).CopyTo(newTags);
        _values.AsSpan(0, index).CopyTo(newValues);
        newTags[index] = key;
        newValues[index] = value;
        _tags.AsSpan(index).CopyTo(newTags.AsSpan(index + 1));
        _values.AsSpan(index).CopyTo(newValues.AsSpan(index + 1));
        return new FontFeatureSet(newTags, newValues);
    }

    /// <summary>A copy with the feature switched off.</summary>
    public FontFeatureSet Without(string tag) => With(tag, 0);

    public int Count => _tags.Length;

    internal uint TagAt(int index) => _tags[index];

    internal int ValueAt(int index) => _values[index];

    public bool Equals(FontFeatureSet? other) =>
        other is not null && (ReferenceEquals(this, other)
            || (_hash == other._hash && _tags.AsSpan().SequenceEqual(other._tags) && _values.AsSpan().SequenceEqual(other._values)));

    public override bool Equals(object? obj) => Equals(obj as FontFeatureSet);

    public override int GetHashCode() => _hash;
}
