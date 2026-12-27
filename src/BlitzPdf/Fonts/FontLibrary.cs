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

    /// <summary>
    /// A character that no font has (neither the style's font nor a fallback) fails with a <see cref="MissingGlyphException"/>
    /// instead of being drawn as an empty box.
    /// </summary>
    public bool ThrowOnMissingGlyphs { get; set; }

    /// <summary>
    /// Sets <see cref="FallbackFamilies"/>. The families may be registered later, but a family that is still not
    /// registered when a document needs a fallback is an error (<see cref="KeyNotFoundException"/>).
    /// </summary>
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
            var face = Get(family, weight, italic);
            if (face.HasGlyph(codePoint))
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
        copy.ThrowOnMissingGlyphs = ThrowOnMissingGlyphs;
        return copy;
    }

    /// <summary>Registers a font under the given family name (instead of the name from the file).</summary>
    public FontFace Register(FontFace face, string family)
    {
        ArgumentNullException.ThrowIfNull(face);
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        Add(Entry.For(face, family));
        return face;
    }

    /// <summary>Registers an already parsed font under its family name, weight and style.</summary>
    public FontFace Register(FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        Add(Entry.For(face, face.FamilyName));
        return face;
    }

    /// <summary>Registers a font from a file (.ttf, .otf; for .ttc specify the index).</summary>
    public FontFace Register(string path, int collectionIndex = 0) => Register(FontFace.Load(path, collectionIndex));

    /// <summary>Registers a font from the bytes of a file (.ttf, .otf; for .ttc specify the index). The array must not be modified after the call.</summary>
    public FontFace Register(byte[] data, int collectionIndex = 0) => Register(FontFace.Load(data, collectionIndex));

    /// <summary>Registers a font from a stream, read to its end and left open (.ttf, .otf; for .ttc specify the index).</summary>
    public FontFace Register(Stream stream, int collectionIndex = 0) => Register(FontFace.Load(stream, collectionIndex));

    /// <summary>
    /// Registers every font file (.ttf, .otf, and all fonts of .ttc collections) of a folder. Files that are not
    /// usable fonts are skipped.
    /// </summary>
    /// <returns>Number of registered fonts.</returns>
    public int RegisterDirectory(string path, bool recursive = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"Font folder '{path}' does not exist.");
        var count = 0;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true });
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return 0;
        }
        foreach (var file in files)
        {
            var extension = Path.GetExtension(file);
            var collection = extension.Equals(".ttc", StringComparison.OrdinalIgnoreCase) || extension.Equals(".otc", StringComparison.OrdinalIgnoreCase);
            if (!collection && !extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".otf", StringComparison.OrdinalIgnoreCase))
                continue;
            byte[] data;
            try
            {
                data = File.ReadAllBytes(file);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                continue;
            }
            var fonts = collection && data.Length >= 12 ? Math.Clamp(System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(8)), 1, 256) : 1;
            for (var index = 0; index < fonts; index++)
            {
                try
                {
                    Register(FontFace.Load(data, index));
                    count++;
                }
                catch (Exception e) when (e is FontFormatException or FormatException or InvalidDataException or NotSupportedException or ArgumentException
                    or IndexOutOfRangeException or OverflowException)
                {
                    // Not a font this library can use (bitmap fonts, damaged files…).
                }
            }
        }
        return count;
    }

    /// <summary>
    /// Registers the fonts installed on this computer (Windows, macOS and Linux font folders). Opt-in: documents that
    /// use system fonts look different on computers that have other fonts, and reading hundreds of files takes a moment,
    /// so call it once at startup.
    /// </summary>
    /// <returns>Number of registered fonts.</returns>
    public int RegisterSystemFonts()
    {
        var count = 0;
        foreach (var folder in SystemFontFolders())
            if (Directory.Exists(folder))
                count += RegisterDirectory(folder);
        return count;
    }

    /// <summary>The folders operating systems keep fonts in (those that exist on this computer).</summary>
    public static IReadOnlyList<string> SystemFontFolders()
    {
        var folders = new List<string>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.Fonts));
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            folders.AddRange(["/System/Library/Fonts", "/Library/Fonts", Path.Combine(home, "Library", "Fonts")]);
        }
        else
        {
            folders.AddRange(["/usr/share/fonts", "/usr/local/share/fonts", Path.Combine(home, ".fonts"), Path.Combine(home, ".local", "share", "fonts")]);
        }
        return [.. folders.Where(f => f.Length > 0 && Directory.Exists(f))];
    }

    /// <summary>
    /// Registers a font embedded in an assembly as a resource. The name may be the full resource name or its end
    /// (<c>"Inter-Regular.ttf"</c> finds <c>"MyApp.Fonts.Inter-Regular.ttf"</c>).
    /// </summary>
    public FontFace RegisterEmbeddedResource(System.Reflection.Assembly assembly, string resourceName, int collectionIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrEmpty(resourceName);
        var names = assembly.GetManifestResourceNames();
        var name = names.FirstOrDefault(n => n.Equals(resourceName, StringComparison.Ordinal))
            ?? names.FirstOrDefault(n => n.EndsWith(resourceName, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException($"Assembly '{assembly.GetName().Name}' has no embedded resource '{resourceName}'. Resources: {string.Join(", ", names)}.");
        using var stream = assembly.GetManifestResourceStream(name)!;
        return Register(stream, collectionIndex);
    }

    /// <summary>
    /// The best font for the requested family, weight and style, or <c>null</c> if the family does not exist.
    /// The weight is chosen by CSS rules (e.g. 500 → 400 if there is no 500; 600 → 700 if there is no 600).
    /// A variable font gives every weight of its weight axis, and italic when it has a slant axis.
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
        var face = best?.Select(weight, italic);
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
        int styleA = a.StyleRank(italic), styleB = b.StyleRank(italic);
        if (styleA != styleB)
            return styleA < styleB;
        // 2. Weight (CSS Fonts Level 4, 5.2 "font-weight" matching); a font made for the weight before a variable one.
        int rankA = WeightRank(a.Nearest(weight), weight), rankB = WeightRank(b.Nearest(weight), weight);
        return rankA != rankB ? rankA < rankB : a.Axis is null && b.Axis is not null;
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

    private sealed record Entry(string Family, int Weight, bool Italic, Lazy<FontFace> Face)
    {
        /// <summary>The weight axis of a variable font.</summary>
        public FontAxis? Axis { get; init; }

        /// <summary>The axis that makes a variable font italic, and its value for that.</summary>
        public (string Tag, double Value)? Slant { get; init; }

        public static Entry For(FontFace face, string family)
        {
            (string, double)? slant = null;
            if (!face.IsItalic && face.Axes.Count > 0)
                slant = face.Axis("ital") is { Maximum: >= 1 } ? ("ital", 1) : face.Axis("slnt") is { Minimum: < 0 } axis ? ("slnt", axis.Minimum) : null;
            return new Entry(family, face.Weight, face.IsItalic, new Lazy<FontFace>(face)) { Axis = face.Axis("wght"), Slant = slant };
        }

        /// <summary>The weight closest to the wanted one that the font can give.</summary>
        public int Nearest(int weight) => Axis is null ? Weight : (int)Math.Clamp(weight, Math.Ceiling(Axis.Minimum), Math.Floor(Axis.Maximum));

        /// <summary>0 = the wanted style, 1 = a slanted form of an upright font, 2 = the other style.</summary>
        public int StyleRank(bool italic) => Italic == italic ? 0 : italic && Slant is not null ? 1 : 2;

        public FontFace Select(int weight, bool italic)
        {
            var face = Face.Value;
            var slanted = italic && !Italic && Slant is not null;
            if (Axis is null && !slanted)
                return face;
            var values = new List<(string, double)>(2);
            if (Axis is not null)
                values.Add(("wght", Nearest(weight)));
            if (slanted)
                values.Add(Slant!.Value);
            return face.WithVariation([.. values]);
        }
    }
}

/// <summary>A character is missing from the font and from all fallback fonts (see <see cref="FontLibrary.ThrowOnMissingGlyphs"/>).</summary>
public sealed class MissingGlyphException(int codePoint, string family)
    : Exception($"No font has a glyph for U+{codePoint:X4} '{char.ConvertFromUtf32(codePoint)}' (font '{family}' and its fallbacks). Register a font that has it and add it with FontLibrary.SetFallbackFamilies or TextStyle.WithFont(family, fallbacks).")
{
    /// <summary>Unicode code point of the character that no font has.</summary>
    public int CodePoint { get; } = codePoint;

    /// <summary>Family of the font the text asked for.</summary>
    public string FontFamily { get; } = family;
}
