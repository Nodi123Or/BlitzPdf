// Regenerates the generated parts of the documentation: the pictures (from the examples themselves) and docs/api.md
// (from the compiled library and its XML comments).
//
//   dotnet run --project tools/BlitzPdf.DocsGen            everything (README.md, docs/**/*.md)
//   dotnet run --project tools/BlitzPdf.DocsGen -- text    only snippets whose image name contains "text"
//
// Every ```csharp / ```xml block with a "<!-- snippet ... image=name.png -->" marker is compiled, run and
// rendered; the picture is cropped to the content and written to docs/images/name.png.
using Docnet.Core;
using Docnet.Core.Models;
using BlitzPdf.Docs;

// Examples format numbers and dates with the current culture: make the pictures independent of the machine.
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture =
    System.Globalization.CultureInfo.GetCultureInfo("en-US");

var root = FindRoot();
var filter = args.FirstOrDefault();
var imagesDirectory = Path.Combine(root, "docs", "images");
Directory.CreateDirectory(imagesDirectory);
if (filter is null)
    File.WriteAllText(Path.Combine(root, "docs", "api.md"), ApiListing.Markdown());
File.WriteAllBytes(Path.Combine(imagesDirectory, "logo.png"), DocAssets.LogoPng); // the logo used by the tutorial

var files = new[] { Path.Combine(root, "README.md") }
    .Concat(Directory.GetFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories))
    .Where(File.Exists)
    .Order(StringComparer.Ordinal)
    .ToList();

var references = DocSnippets.References();
Directory.SetCurrentDirectory(DocAssets.Directory); // programs load "logo.png" like a user would
var failures = 0;
var written = 0;
var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

foreach (var file in files)
{
    foreach (var snippet in DocSnippets.Read(file))
    {
        if (snippet.Image is null || filter is not null && !snippet.Image.Contains(filter, StringComparison.OrdinalIgnoreCase))
            continue;
        if (!names.Add(snippet.Image))
        {
            Console.Error.WriteLine($"{snippet}: image name '{snippet.Image}' is used twice.");
            failures++;
            continue;
        }
        try
        {
            var document = snippet.Kind switch
            {
                "template" => DocSnippets.RunTemplate(snippet),
                "fragment" or "program" => DocSnippets.Compile(snippet, references) switch
                {
                    ({ } assembly, _) => DocSnippets.Run(assembly),
                    (null, var errors) => throw new InvalidOperationException(string.Join(Environment.NewLine, errors)),
                },
                _ => throw new InvalidOperationException($"kind={snippet.Kind} cannot have an image."),
            };
            var png = Picture.Render(document.ToArray(), snippet);
            File.WriteAllBytes(Path.Combine(imagesDirectory, snippet.Image), png);
            written++;
            Console.WriteLine($"{snippet.Image,-40} {png.Length / 1024.0,6:F1} KB   {Path.GetRelativePath(root, snippet.File)}:{snippet.Line}");
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"{Path.GetRelativePath(root, snippet.File)}:{snippet.Line} ({snippet.Image}): {e.GetType().Name}: {e.Message}");
            failures++;
        }
    }
}

// Pictures of samples that the documentation shows without their code.
if (filter is null || "chart-dashboard.png".Contains(filter, StringComparison.OrdinalIgnoreCase))
{
    try
    {
        var png = SamplePictures.Dashboard(root);
        File.WriteAllBytes(Path.Combine(imagesDirectory, "chart-dashboard.png"), png);
        written++;
        Console.WriteLine($"{"chart-dashboard.png",-40} {png.Length / 1024.0,6:F1} KB   samples/dashboard");
    }
    catch (Exception e)
    {
        Console.Error.WriteLine($"samples/dashboard (chart-dashboard.png): {e.GetType().Name}: {e.Message}");
        failures++;
    }
}

Console.WriteLine($"{written} images written to {Path.GetRelativePath(root, imagesDirectory)}, {failures} failed.");
return failures == 0 ? 0 : 1;

static string FindRoot()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "BlitzPdf.slnx")))
            return dir.FullName;
    throw new InvalidOperationException("Repository root (BlitzPdf.slnx) not found.");
}

/// <summary>The samples that the documentation shows as pictures.</summary>
internal static class SamplePictures
{
    /// <summary>First page of the dashboard sample, rendered from an Excel file.</summary>
    public static byte[] Dashboard(string root)
    {
        const string excel = "shops.xlsx";
        var data = Path.Combine(root, "tests", "BlitzPdf.Tests", "TestData", excel);
        var shops = BlitzPdf.Data.XlsxReader.Read(data, new BlitzPdf.Data.XlsxOptions { Trim = true })
            .Rename(("Shop", "Name"), ("Web page", "Website"), ("What they sell", "Products"), ("Remark", "Note"))
            .Where(r => r["Name"] is not null);
        var template = BlitzPdf.PdfTemplate.Load(Path.Combine(root, "samples", "dashboard", "dashboard.blitzpdf.xml"));
        var variables = new Dictionary<string, object?> { ["source"] = excel, ["now"] = DocAssets.FixedDate };
        var pdf = template.CreateDocument(new Dictionary<string, object?> { ["shops"] = shops }, variables).ToArray();
        var options = new Dictionary<string, string> { ["kind"] = "template", ["crop"] = "page", ["scale"] = "1.4" };
        return Picture.Render(pdf, new DocSnippet("dashboard", 0, "xml", "", options));
    }
}

/// <summary>PDF → cropped PNG for the documentation.</summary>
internal static class Picture
{
    private const int Gap = 24;
    private const int Padding = 14;

    public static byte[] Render(byte[] pdf, DocSnippet snippet)
    {
        var crop = snippet.Options.GetValueOrDefault("crop", snippet.Kind == "fragment" ? "content" : "page");
        var scale = snippet.Option("scale", crop == "content" ? 2.0 : 1.0);
        var pageCount = (int)snippet.Option("pages", 1);
        var firstPage = (int)snippet.Option("page", 1) - 1;

        var bitmaps = new List<Bitmap>();
        using (var reader = DocLib.Instance.GetDocReader(pdf, new PageDimensions(scale)))
        {
            var last = Math.Min(reader.GetPageCount(), firstPage + pageCount);
            for (var i = firstPage; i < last; i++)
            {
                using var page = reader.GetPageReader(i);
                var bitmap = Bitmap.FromBgra(page.GetPageWidth(), page.GetPageHeight(), page.GetImage());
                bitmaps.Add(crop == "content" ? bitmap.CropToContent(Padding) : bitmap);
            }
        }

        // Pages side by side, each with a thin frame.
        var framed = bitmaps.Select(b => b.WithFrame()).ToList();
        var width = framed.Sum(b => b.Width) + Gap * (framed.Count - 1);
        var height = framed.Max(b => b.Height);
        var canvas = Bitmap.Blank(width, height);
        var x = 0;
        foreach (var bitmap in framed)
        {
            canvas.Draw(bitmap, x, 0);
            x += bitmap.Width + Gap;
        }
        return PngWriter.Encode(canvas.Width, canvas.Height, canvas.Rgba, alpha: false);
    }
}

/// <summary>RGBA picture on a white background.</summary>
internal sealed class Bitmap(int width, int height, byte[] rgba)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Rgba { get; } = rgba;

    public static Bitmap Blank(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        Array.Fill(rgba, (byte)255);
        return new Bitmap(width, height, rgba);
    }

    /// <summary>Renderer output (BGRA, transparent background) composed onto white.</summary>
    public static Bitmap FromBgra(int width, int height, byte[] bgra)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            var a = bgra[i + 3];
            rgba[i] = OverWhite(bgra[i + 2], a);
            rgba[i + 1] = OverWhite(bgra[i + 1], a);
            rgba[i + 2] = OverWhite(bgra[i], a);
            rgba[i + 3] = 255;
        }
        return new Bitmap(width, height, rgba);

        static byte OverWhite(int value, int alpha) => (byte)((value * alpha + 255 * (255 - alpha) + 127) / 255);
    }

    public Bitmap CropToContent(int padding)
    {
        int left = Width, top = Height, right = -1, bottom = -1;
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var i = (y * Width + x) * 4;
                if (Rgba[i] > 250 && Rgba[i + 1] > 250 && Rgba[i + 2] > 250)
                    continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }
        if (right < 0)
            return this;
        left = Math.Max(0, left - padding);
        top = Math.Max(0, top - padding);
        right = Math.Min(Width - 1, right + padding);
        bottom = Math.Min(Height - 1, bottom + padding);
        var result = Blank(right - left + 1, bottom - top + 1);
        for (var y = 0; y < result.Height; y++)
            Array.Copy(Rgba, ((top + y) * Width + left) * 4, result.Rgba, y * result.Width * 4, result.Width * 4);
        return result;
    }

    public Bitmap WithFrame()
    {
        var result = Blank(Width + 2, Height + 2);
        result.Draw(this, 1, 1);
        for (var x = 0; x < result.Width; x++)
        {
            result.Gray(x, 0);
            result.Gray(x, result.Height - 1);
        }
        for (var y = 0; y < result.Height; y++)
        {
            result.Gray(0, y);
            result.Gray(result.Width - 1, y);
        }
        return result;
    }

    public void Draw(Bitmap source, int left, int top)
    {
        for (var y = 0; y < source.Height; y++)
            Array.Copy(source.Rgba, y * source.Width * 4, Rgba, ((top + y) * Width + left) * 4, source.Width * 4);
    }

    private void Gray(int x, int y)
    {
        var i = (y * Width + x) * 4;
        Rgba[i] = 208;
        Rgba[i + 1] = 215;
        Rgba[i + 2] = 222;
    }
}
