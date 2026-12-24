namespace BlitzPdf.Fonts;

/// <summary>
/// Font registry by family, weight and style. <see cref="Default"/> already contains Lato
/// (Regular, Italic, Semibold, Semibold Italic, Bold, Bold Italic), embedded in the library under the OFL license.
/// Fonts are parsed lazily (on first use) and cached for the whole process.
/// </summary>
/// <example>
/// <code>
/// FontLibrary.Default.Register("fonts/Roboto-Regular.ttf");
/// var bold = FontLibrary.Default.Get("Roboto", weight: 700);
/// </code>
/// </example>
public sealed class FontLibrary
{
    /// <summary>The family used when a style does not specify a font.</summary>
    public const string DefaultFamily = "Lato";

    private readonly Lock _sync = new();
    /// <summary>Copy-on-write snapshot: lookups (one per text span, on many threads) take no lock.</summary>
    private volatile Entry[] _entries = [];
    private string[] _fallbackFamilies = [];

    /// <summary>Global library with the built-in Lato fonts.</summary>
    public static FontLibrary Default { get; } = CreateDefault();

    /// <summary>Empty library (without built-in fonts).</summary>
    public FontLibrary() { }

    /// <summary>Names of the registered families.</summary>
    public IReadOnlyList<string> Families
    {
        get
        {
            return _entries.Select(e => e.Family).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
        }
    }

    /// <summary>
    /// Families that are tried, in order, for a character missing from the style's font (e.g. emoji, CJK, Cyrillic
    /// in a font without Cyrillic). Empty = the character is rendered as .notdef.
    /// </summary>
    public IReadOnlyList<string> FallbackFamilies => Volatile.Read(ref _fallbackFamilies);

    /// <summary>Sets <see cref="FallbackFamilies"/> (the families must be registered).</summary>
    public void SetFallbackFamilies(params string[] families)
    {
        ArgumentNullException.ThrowIfNull(families);
        Volatile.Write(ref _fallbackFamilies, [.. families]);
    }

    /// <summary>The first fallback font that has the given character, or <c>null</c>.</summary>
    internal FontFace? FindFallback(int codePoint, int weight, bool italic)
    {
        foreach (var family in Volatile.Read(ref _fallbackFamilies))
        {
            var face = Find(family, weight, italic);
            if (face is not null && face.HasGlyph(codePoint))
                return face;
        }
        return null;
    }

    /// <summary>
    /// A copy of the library (shares already loaded fonts): adding fonts to the copy does not change the original,
    /// e.g. <c>FontLibrary.Default.Clone()</c> + your own fonts.
    /// </summary>
    public FontLibrary Clone()
    {
        var copy = new FontLibrary();
        copy._entries = _entries; // the snapshot is never modified
        copy._fallbackFamilies = Volatile.Read(ref _fallbackFamilies);
        return copy;
    }

    /// <summary>Registers a font under the given family name (instead of the name from the file).</summary>
    public FontFace Register(FontFace face, string family)
    {
        ArgumentNullException.ThrowIfNull(face);
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        Add(new Entry(family, face.Weight, face.IsItalic, new Lazy<FontFace>(face)));
        return face;
    }

    /// <summary>Registers an already parsed font under its family name, weight and style.</summary>
    public FontFace Register(FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        Add(new Entry(face.FamilyName, face.Weight, face.IsItalic, new Lazy<FontFace>(face)));
        return face;
    }

    /// <summary>Registers a font from a file (.ttf, .otf; for .ttc specify the index).</summary>
    public FontFace Register(string path, int collectionIndex = 0) => Register(FontFace.Load(path, collectionIndex));

    public FontFace Register(byte[] data, int collectionIndex = 0) => Register(FontFace.Load(data, collectionIndex));

    public FontFace Register(Stream stream, int collectionIndex = 0) => Register(FontFace.Load(stream, collectionIndex));

    /// <summary>
    /// The best font for the requested family, weight and style, or <c>null</c> if the family does not exist.
    /// The weight is chosen by CSS rules (e.g. 500 → 400 if there is no 500; 600 → 700 if there is no 600).
    /// </summary>
    public FontFace? Find(string family, int weight = 400, bool italic = false)
    {
        ArgumentNullException.ThrowIfNull(family);
        var entries = _entries;
        var recent = _recent;
        foreach (var r in recent)
        {
            if (r is not null && r.Weight == weight && r.Italic == italic && ReferenceEquals(r.Entries, entries) &&
                (ReferenceEquals(r.Family, family) || string.Equals(r.Family, family, StringComparison.OrdinalIgnoreCase)))
                return r.Face;
        }

        Entry? best = null;
        foreach (var e in entries)
        {
            if (!string.Equals(e.Family, family, StringComparison.OrdinalIgnoreCase))
                continue;
            if (best is null || Better(e, best, weight, italic))
                best = e;
        }
        var face = best?.Face.Value;
        recent[(uint)Interlocked.Increment(ref _recentNext) % (uint)recent.Length] = new Lookup(entries, family, weight, italic, face);
        return face;
    }

    /// <summary>
    /// The last few lookups: text shaping asks for the same few fonts for every paragraph. An answer belongs to one
    /// snapshot of the registered fonts, so registering a font makes the earlier answers unused.
    /// </summary>
    private sealed record Lookup(Entry[] Entries, string Family, int Weight, bool Italic, FontFace? Face);

    private readonly Lookup?[] _recent = new Lookup?[8];
    private int _recentNext;

    /// <summary>Like <see cref="Find"/>, but throws an exception listing the available families.</summary>
    public FontFace Get(string family, int weight = 400, bool italic = false) =>
        Find(family, weight, italic)
        ?? throw new KeyNotFoundException($"Font family '{family}' is not registered. Available: {string.Join(", ", Families)}.");

    private void Add(Entry entry)
    {
        lock (_sync)
        {
            // Same family/weight/style: the last registration replaces the previous one.
            _entries = [.. _entries.Where(e => !(e.Weight == entry.Weight && e.Italic == entry.Italic &&
                                    string.Equals(e.Family, entry.Family, StringComparison.OrdinalIgnoreCase))), entry];
        }
    }

    /// <summary>Whether <paramref name="a"/> is a better candidate than <paramref name="b"/>.</summary>
    private static bool Better(Entry a, Entry b, int weight, bool italic)
    {
        // 1. Style takes precedence over weight.
        if ((a.Italic == italic) != (b.Italic == italic))
            return a.Italic == italic;
        // 2. Weight (CSS Fonts Level 4, 5.2 "font-weight" matching).
        return WeightRank(a.Weight, weight) < WeightRank(b.Weight, weight);
    }

    /// <summary>Lower rank = better. Encodes the CSS search order as a number.</summary>
    internal static int WeightRank(int candidate, int desired)
    {
        if (candidate == desired)
            return 0;

        if (desired is >= 400 and <= 500)
        {
            if (candidate > desired && candidate <= 500) return 1000 + (candidate - desired);     // first upwards up to 500
            if (candidate < desired) return 2000 + (desired - candidate);                        // then downwards
            return 3000 + (candidate - desired);                                                 // then above 500
        }

        if (desired < 400)
            return candidate < desired ? 1000 + (desired - candidate) : 2000 + (candidate - desired);

        return candidate > desired ? 1000 + (candidate - desired) : 2000 + (desired - candidate);
    }

    private static FontLibrary CreateDefault()
    {
        var library = new FontLibrary();
        (string File, int Weight, bool Italic)[] builtIn =
        [
            ("Lato-Regular.ttf", 400, false),
            ("Lato-Italic.ttf", 400, true),
            ("Lato-Semibold.ttf", 600, false),
            ("Lato-SemiboldItalic.ttf", 600, true),
            ("Lato-Bold.ttf", 700, false),
            ("Lato-BoldItalic.ttf", 700, true),
        ];
        foreach (var (file, weight, italic) in builtIn)
            library.Add(new Entry(DefaultFamily, weight, italic, new Lazy<FontFace>(() => LoadEmbedded(file))));
        return library;
    }

    private static FontFace LoadEmbedded(string file)
    {
        var name = "BlitzPdf.Fonts." + file;
        using var stream = typeof(FontLibrary).Assembly.GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"Embedded font '{name}' was not found in the assembly.");

        // Resources are mapped together with the assembly (and live as long as it does): the font is read directly
        // from there, without a ~0.7 MB copy per face in the managed heap.
        if (stream is UnmanagedMemoryStream unmanaged)
            return FontFace.Load(ResourceMemory.Create(unmanaged));

        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return FontFace.Load(data);
    }

    /// <summary>Memory of an embedded resource (a pointer into the mapped assembly image).</summary>
    private sealed unsafe class ResourceMemory(byte* pointer, int length) : System.Buffers.MemoryManager<byte>
    {
        public static ReadOnlyMemory<byte> Create(UnmanagedMemoryStream stream) =>
            new ResourceMemory(stream.PositionPointer, checked((int)stream.Length)).Memory;

        public override Span<byte> GetSpan() => new(pointer, length);

        public override System.Buffers.MemoryHandle Pin(int elementIndex = 0) => new(pointer + elementIndex);

        public override void Unpin() { }

        protected override void Dispose(bool disposing) { }
    }

    private sealed record Entry(string Family, int Weight, bool Italic, Lazy<FontFace> Face);
}
