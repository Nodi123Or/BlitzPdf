using BlitzPdf.Operations;

namespace BlitzPdf.Tests.Robustness;

/// <summary>Saving replaces a file completely or leaves it as it was.</summary>
public sealed class SafeSaveTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("blitzpdf-save-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Existing(string name = "report.pdf")
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "existing");
        return path;
    }

    private static PdfDocument Document(Action? onSecondPage = null)
    {
        var doc = new PdfDocument();
        doc.AddPage(PageSize.A4, 40, p => p.Content.Column(column =>
        {
            column.Item().Text("first");
            column.Item().PageBreak();
            column.Item().ShowIf(_ =>
            {
                onSecondPage?.Invoke();
                return true;
            }).Text("second");
        }));
        return doc;
    }

    private void AssertUntouched(string path)
    {
        Assert.Equal("existing", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(_folder)); // and no temporary file
    }

    [Fact]
    public void An_error_keeps_the_existing_file()
    {
        var path = Existing();
        Assert.ThrowsAny<Exception>(() => Document(() => throw new InvalidOperationException("broken data")).Save(path));
        AssertUntouched(path);
    }

    [Fact]
    public void A_cancellation_keeps_the_existing_file()
    {
        var path = Existing();
        using var source = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => Document(source.Cancel).Save(path, source.Token));
        AssertUntouched(path);
    }

    [Fact]
    public void An_error_leaves_no_new_file()
    {
        var path = Path.Combine(_folder, "new.pdf");
        Assert.ThrowsAny<Exception>(() => Document(() => throw new InvalidOperationException()).Save(path));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_finished_file_replaces_the_existing_one()
    {
        var doc = Document();
        var path = Existing();
        doc.Save(path);
        Assert.Equal(doc.ToArray(), File.ReadAllBytes(path));
        PdfOperation.LoadFile(path).Save(path); // also the file that was loaded
        Assert.True(File.ReadAllBytes(path).AsSpan().StartsWith("%PDF-"u8));

        var image = Existing("page.png");
        doc.SaveImages(i => i == 0 ? image : Path.Combine(_folder, "page2.png"), new ImageExportOptions { Dpi = 36 });
        Assert.Equal(0x89, File.ReadAllBytes(image)[0]);
        var svg = Existing("page.svg");
        doc.SaveSvg(i => i == 0 ? svg : Path.Combine(_folder, "page2.svg"));
        Assert.StartsWith("<", File.ReadAllText(svg), StringComparison.Ordinal);
        Assert.Equal((byte)'<', File.ReadAllBytes(svg)[0]); // no byte order mark
        Assert.Equal(5, Directory.GetFiles(_folder).Length);
    }

    [Fact]
    public void A_file_that_is_open_is_reported_before_the_work()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows locks open files.");
        var path = Existing();
        var laidOut = false;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => Document(() => laidOut = true).Save(path));
        Assert.False(laidOut);
        AssertUntouched(path);
    }

    [Fact]
    public void Links_and_permissions_are_kept()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Links need extra rights on Windows.");
            return;
        }
        var path = Existing();
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(path, mode);
        var link = Path.Combine(_folder, "link.pdf");
        File.CreateSymbolicLink(link, path);

        Document().Save(link);

        Assert.Equal(path, new FileInfo(link).LinkTarget);
        Assert.True(File.ReadAllBytes(path).AsSpan().StartsWith("%PDF-"u8));
        Assert.Equal(mode, File.GetUnixFileMode(path));
        Document().Save("/dev/null");
    }
}
