namespace BlitzPdf.Templates;

/// <summary>
/// Resolves file paths written in templates the same way on every operating system: both '/' and '\' separate
/// folders, and names match regardless of letter case (a template written on Windows keeps working on Linux and macOS).
/// </summary>
internal static class TemplatePaths
{
    private static readonly EnumerationOptions MatchOptions = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Simple,
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
    };

    /// <summary>Full path of <paramref name="path"/> (relative to <paramref name="baseDirectory"/>) with separators of this system.</summary>
    public static string Combine(string baseDirectory, string path) =>
        Path.GetFullPath(Path.Combine(baseDirectory, path.Trim().Replace('\\', '/')));

    /// <summary>The full path <paramref name="path"/> is in <paramref name="folder"/> (also a full path) or below it.</summary>
    public static bool IsInside(string folder, string path)
    {
        var prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>
    /// The file at <paramref name="path"/>; when it does not exist with exactly this letter case, the file whose
    /// folders and name differ only in case (on case-insensitive file systems that is the same file anyway).
    /// </summary>
    public static string ResolveFile(string baseDirectory, string path)
    {
        var full = Combine(baseDirectory, path);
        if (File.Exists(full))
            return full;
        var directory = ResolveDirectory(Path.GetDirectoryName(full));
        var name = Path.GetFileName(full);
        if (directory is null || HasWildcards(name))
            return full;
        return Directory.EnumerateFiles(directory, name, MatchOptions)
            .Order(StringComparer.Ordinal).FirstOrDefault() ?? full;
    }

    /// <summary>
    /// Files matching <paramref name="pattern"/>: '*' and '?' are allowed in the file name only. Sorted by name
    /// (ordinal), so the order and the result do not depend on the system.
    /// </summary>
    public static string[] FindFiles(string baseDirectory, string pattern, out string searched)
    {
        searched = Combine(baseDirectory, pattern);
        var directory = ResolveDirectory(Path.GetDirectoryName(searched));
        if (directory is null)
            return [];
        return Directory.GetFiles(directory, Path.GetFileName(searched), MatchOptions).Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>The existing folder whose path differs from <paramref name="directory"/> at most in letter case.</summary>
    private static string? ResolveDirectory(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
            return null;
        if (Directory.Exists(directory))
            return directory;

        var parent = ResolveDirectory(Path.GetDirectoryName(directory));
        var name = Path.GetFileName(directory);
        if (parent is null || HasWildcards(name))
            return null;
        return Directory.EnumerateDirectories(parent, name, MatchOptions)
            .Order(StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>A name with '*' or '?' cannot be matched literally by the enumeration; such names are not resolved.</summary>
    private static bool HasWildcards(string name) => name.AsSpan().IndexOfAny('*', '?') >= 0;
}
