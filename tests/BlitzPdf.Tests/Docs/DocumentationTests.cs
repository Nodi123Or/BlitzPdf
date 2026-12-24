using System.Globalization;
using System.Text.RegularExpressions;
using BlitzPdf.Docs;

namespace BlitzPdf.Tests.Docs;

/// <summary>
/// The documentation is tested like code: every example in README.md and docs/*.md is compiled and run (C#) or
/// rendered (XML templates), every pictured example has its picture, and every relative link points to an
/// existing file and heading. Renaming or removing an API used by the documentation fails a test instead of
/// silently leaving the documentation out of date.
/// </summary>
/// <remarks>
/// Snippet markers (<c>&lt;!-- snippet kind=... image=... --&gt;</c>) and the way examples are compiled are shared
/// with tools/BlitzPdf.DocsGen, which renders the pictures.
/// </remarks>
public sealed partial class DocumentationTests
{
    private static readonly Lazy<IReadOnlyList<Microsoft.CodeAnalysis.MetadataReference>> s_references = new(DocSnippets.References);

    /// <summary>Markdown files that make up the user documentation: README.md and docs/**/*.md.</summary>
    private static IEnumerable<string> DocumentationFiles()
    {
        var root = RepoRoot();
        return new[] { Path.Combine(root, "README.md") }
            .Concat(Directory.GetFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories))
            .Order(StringComparer.Ordinal);
    }

    public static TheoryData<string, int> Snippets()
    {
        var data = new TheoryData<string, int>();
        foreach (var file in DocumentationFiles())
        {
            var snippets = DocSnippets.Read(file);
            for (var i = 0; i < snippets.Count; i++)
                if (snippets[i].Kind is "fragment" or "program" or "template")
                    data.Add(Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/'), i);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Snippets))]
    public void Example_runs(string file, int index)
    {
        var snippet = DocSnippets.Read(Path.Combine(RepoRoot(), file))[index];
        var culture = CultureInfo.CurrentCulture;
        var directory = Directory.GetCurrentDirectory();
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        Directory.SetCurrentDirectory(DocAssets.Directory); // programs load "logo.png" like a user would
        try
        {
            PdfDocument document;
            if (snippet.Kind == "template")
            {
                document = DocSnippets.RunTemplate(snippet);
            }
            else
            {
                var (assembly, errors) = DocSnippets.Compile(snippet, s_references.Value);
                Assert.True(assembly is not null, $"{snippet} does not compile:\n{string.Join("\n", errors)}\n---\n{snippet.Code}");
                document = DocSnippets.Run(assembly);
            }
            Assert.True(document.ToArray().Length > 500, $"{snippet}: the document is empty.");
        }
        finally
        {
            Directory.SetCurrentDirectory(directory);
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Every_code_block_has_a_snippet_marker()
    {
        var missing = DocumentationFiles()
            .SelectMany(DocSnippets.Read)
            .Where(s => s.Language is "csharp" or "xml" && !s.Options.ContainsKey("kind"))
            .Select(s => s.ToString())
            .ToList();
        Assert.True(missing.Count == 0,
            "C# and XML blocks need a <!-- snippet kind=fragment|program|template|none --> marker: " + string.Join(", ", missing));
    }

    [Fact]
    public void Pictured_examples_have_their_picture()
    {
        var snippets = DocumentationFiles().SelectMany(DocSnippets.Read).Where(s => s.Image is not null).ToList();
        Assert.NotEmpty(snippets);
        var duplicates = snippets.GroupBy(s => s.Image, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key);
        Assert.Empty(duplicates);
        var missing = snippets.Where(s => !File.Exists(Path.Combine(RepoRoot(), "docs", "images", s.Image!))).Select(s => $"{s} → {s.Image}").ToList();
        Assert.True(missing.Count == 0, "Run `dotnet run --project tools/BlitzPdf.DocsGen` to render: " + string.Join(", ", missing));
    }

    [Fact]
    public void Documentation_links_point_to_existing_files()
    {
        var broken = new List<string>();
        foreach (var file in DocumentationFiles())
        {
            var directory = Path.GetDirectoryName(file)!;
            foreach (Match link in RelativeLink().Matches(File.ReadAllText(file)))
            {
                var target = Path.Combine(directory, Uri.UnescapeDataString(link.Groups[1].Value));
                if (!File.Exists(target) && !Directory.Exists(target))
                    broken.Add($"{Path.GetFileName(file)}: {link.Groups[1].Value}");
            }
        }
        Assert.True(broken.Count == 0, "Broken links: " + string.Join(", ", broken));
    }

    [Fact]
    public void Documentation_anchors_point_to_existing_headings()
    {
        var broken = new List<string>();
        var files = DocumentationFiles().ToList();
        var anchors = files.ToDictionary(f => Path.GetFullPath(f), f => Anchors(File.ReadAllText(f)), StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            foreach (Match link in AnchorLink().Matches(File.ReadAllText(file)))
            {
                var path = link.Groups[1].Value;
                var target = Path.GetFullPath(path.Length == 0 ? file : Path.Combine(Path.GetDirectoryName(file)!, path));
                if (anchors.TryGetValue(target, out var known) && !known.Contains(link.Groups[2].Value))
                    broken.Add($"{Path.GetFileName(file)}: {path}#{link.Groups[2].Value}");
            }
        }
        Assert.True(broken.Count == 0, "Links to missing headings: " + string.Join(", ", broken));
    }

    [Fact]
    public void Api_reference_is_up_to_date()
    {
        var file = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "api.md")).ReplaceLineEndings("\n");
        Assert.True(file == ApiListing.Markdown(), "The public API changed. Run `dotnet run --project tools/BlitzPdf.DocsGen` and review docs/api.md.");
    }

    /// <summary>GitHub heading anchors: lower case, punctuation removed, spaces to hyphens.</summary>
    private static HashSet<string> Anchors(string markdown)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match heading in Heading().Matches(CodeBlock().Replace(markdown, "")))
        {
            var text = heading.Groups[1].Value.Trim().ToLowerInvariant();
            result.Add(new string([.. text.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')]).Replace(' ', '-'));
        }
        return result;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "BlitzPdf.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("Repository root (BlitzPdf.slnx) not found.");
    }

    [GeneratedRegex(@"\]\((?!https?:|#|mailto:)([^)#\s]+)(?:#[^)]*)?\)")]
    private static partial Regex RelativeLink();

    [GeneratedRegex(@"\]\((?!https?:|mailto:)([^)#\s]*\.md)?#([^)\s]+)\)")]
    private static partial Regex AnchorLink();

    [GeneratedRegex(@"^#{1,6}\s+(.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\s*```.*?^\s*```", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex CodeBlock();
}
