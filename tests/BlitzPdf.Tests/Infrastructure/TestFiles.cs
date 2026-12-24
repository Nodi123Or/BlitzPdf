namespace BlitzPdf.Tests.Infrastructure;

/// <summary>Paths to test resources copied to the output folder (see BlitzPdf.Tests.csproj).</summary>
public static class TestFiles
{
    public static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    public static string Font(string name) => Path.Combine(AppContext.BaseDirectory, "fonts", name);

    /// <summary>A file in the source folder of the test project (to update a baseline).</summary>
    public static string Source(params string[] path) =>
        Path.Combine([RepositoryRoot, "tests", "BlitzPdf.Tests", .. path]);

    /// <summary>The folder with BlitzPdf.slnx.</summary>
    public static string RepositoryRoot { get; } = FindRoot();

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "BlitzPdf.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("Repository root (BlitzPdf.slnx) not found.");
    }

    /// <summary>A font from TestFonts (bundled with the tests, so every operating system uses the same file).</summary>
    public static string TestFont(string name) => Path.Combine(AppContext.BaseDirectory, "TestFonts", name);

    /// <summary>
    /// Packs single fonts into a TrueType collection (.ttc): a 'ttcf' header with one offset per font, then each font
    /// with its table offsets moved to be relative to the start of the collection.
    /// </summary>
    public static byte[] FontCollection(params byte[][] fonts)
    {
        var headerLength = 12 + 4 * fonts.Length;
        var offsets = new int[fonts.Length];
        var length = Align(headerLength);
        for (var i = 0; i < fonts.Length; i++)
        {
            offsets[i] = length;
            length = Align(length + fonts[i].Length);
        }

        var result = new byte[length];
        "ttcf"u8.CopyTo(result);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), 0x00010000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(8), (uint)fonts.Length);
        for (var i = 0; i < fonts.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(12 + 4 * i), (uint)offsets[i]);
            var font = result.AsSpan(offsets[i], fonts[i].Length);
            fonts[i].CopyTo(font);
            var tables = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(font[4..]);
            for (var t = 0; t < tables; t++)
            {
                var record = font.Slice(12 + 16 * t + 8, 4);
                var offset = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(record);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(record, offset + (uint)offsets[i]);
            }
        }
        return result;

        static int Align(int value) => (value + 3) & ~3;
    }
}
