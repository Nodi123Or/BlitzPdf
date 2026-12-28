namespace BlitzPdf;

/// <summary>
/// Writes a file completely or not at all: the content goes to a temporary file in the same folder, which replaces the
/// target only when it is finished. After an error or a cancellation an existing file still has its old content.
/// </summary>
internal static class AtomicFile
{
    public static void Write(string path, Action<Stream> write)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var target = Path.GetFullPath(path);
        if (IsDevice(target))
        {
            using var device = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            write(device);
            return;
        }

        var file = new FileInfo(target);
        if (file.LinkTarget is not null && file.ResolveLinkTarget(returnFinalTarget: true) is { } final)
            target = final.FullName; // the file behind the link is replaced, not the link

        var exists = File.Exists(target);
        if (exists)
        {
            // A file that is read-only, or open in a viewer, is reported before the work and not after it.
            using var probe = new FileStream(target, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        }

        var temporary = Path.Combine(Path.GetDirectoryName(target) ?? "", $".blitzpdf-{Guid.NewGuid():N}.tmp");
        FileStream output;
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 1 << 16 };
            // Nobody may read the unfinished file who may not read the finished one.
            if (exists && !OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            output = new FileStream(temporary, options);
        }
        catch (UnauthorizedAccessException) when (exists)
        {
            // The file may be written but its folder may not: finish the content in memory first.
            using var memory = new MemoryStream();
            write(memory);
            using var existing = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            memory.WriteTo(existing);
            return;
        }

        try
        {
            using (output)
                write(output);
            if (exists && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(target));
            try
            {
                File.Move(temporary, target, overwrite: true);
            }
            catch (IOException) when (exists && !OperatingSystem.IsWindows())
            {
                // A single file that is mounted into a container cannot be replaced, only written.
                File.Copy(temporary, target, overwrite: true);
            }
        }
        finally
        {
            try
            {
                File.Delete(temporary); // no error when it was moved
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The error that is already on its way matters more than a leftover file.
            }
        }
    }

    /// <summary>NUL, /dev/stdout and the like: there is nothing to replace.</summary>
    private static bool IsDevice(string path) => OperatingSystem.IsWindows()
        ? path.StartsWith(@"\\.\", StringComparison.Ordinal)
        : path.StartsWith("/dev/", StringComparison.Ordinal) || path.StartsWith("/proc/", StringComparison.Ordinal);
}
