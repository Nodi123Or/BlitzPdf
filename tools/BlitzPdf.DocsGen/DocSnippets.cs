using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace BlitzPdf.Docs;

/// <summary>
/// A code example in a Markdown file, announced by an invisible marker comment on the line above its fence:
/// <code>&lt;!-- snippet kind=fragment image=text-basics.png --&gt;</code>
/// <list type="bullet">
/// <item><c>kind=fragment</c>: statements that describe a <c>container</c> (a <see cref="Box"/> in a column, as high as its content);
/// <c>page</c> and <c>logo</c> are also in scope.</item>
/// <item><c>kind=program</c>: a complete program (top-level statements) that creates a variable named <c>document</c>.</item>
/// <item><c>kind=template</c>: an XML template (<c>```xml</c> block) rendered with the sample data set named by <c>data=</c>.</item>
/// <item><c>kind=none</c>: shown only (signatures, shell commands written as C#, partial code); never compiled.</item>
/// </list>
/// Rendering options: <c>image=</c> (file in docs/images), <c>width=</c>/<c>height=</c> (fragment page size in pt),
/// <c>pages=</c> (how many pages to show side by side), <c>scale=</c> (pixels per point), <c>crop=content|page</c>.
/// </summary>
public sealed record DocSnippet(string File, int Line, string Language, string Code, IReadOnlyDictionary<string, string> Options)
{
    public string Kind => Options.GetValueOrDefault("kind", "none");

    public string? Image => Options.GetValueOrDefault("image");

    public double Option(string name, double fallback) =>
        Options.TryGetValue(name, out var v) ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : fallback;

    public override string ToString() => $"{Path.GetFileName(File)}:{Line}";
}

public static partial class DocSnippets
{
    /// <summary>
    /// Namespaces a program can use without <c>using</c> directives: the implicit usings of a new .NET console
    /// project. Programs must write their BlitzPdf usings, so they compile as they are when copied.
    /// </summary>
    public const string ProgramUsings =
        "global using System; global using System.IO; global using System.Linq; global using System.Collections.Generic; " +
        "global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;";

    /// <summary>Namespaces a fragment can use without <c>using</c> directives (fragments cannot declare them).</summary>
    public const string ImplicitUsings =
        "global using System; global using System.IO; global using System.Linq; global using System.Collections.Generic; " +
        "global using BlitzPdf; global using BlitzPdf.Text; global using BlitzPdf.Images; global using BlitzPdf.Barcodes; " +
        "global using BlitzPdf.Fonts; global using BlitzPdf.Data; global using BlitzPdf.Layout; global using BlitzPdf.Charts; global using BlitzPdf.Docs;";

    /// <summary>Every fenced code block in the file; blocks without a marker get <c>kind=none</c>.</summary>
    public static IReadOnlyList<DocSnippet> Read(string markdownPath)
    {
        var lines = System.IO.File.ReadAllLines(markdownPath);
        var result = new List<DocSnippet>();
        for (var i = 0; i < lines.Length; i++)
        {
            var fence = Fence().Match(lines[i]);
            if (!fence.Success)
                continue;
            var language = fence.Groups[1].Value;
            var start = i + 1;
            var end = start;
            while (end < lines.Length && !lines[end].TrimStart().StartsWith("```", StringComparison.Ordinal))
                end++;
            var options = new Dictionary<string, string>();
            if (i > 0 && Marker().Match(lines[i - 1]) is { Success: true } marker)
                foreach (Match option in OptionRegex().Matches(marker.Groups[1].Value))
                    options[option.Groups[1].Value] = option.Groups[2].Value;
            result.Add(new DocSnippet(markdownPath, start + 1, language, string.Join('\n', lines[start..end]), options));
            i = end;
        }
        return result;
    }

    /// <summary>C# source of a fragment or program, with the capture of <c>document</c> added.</summary>
    public static string ToProgram(DocSnippet snippet)
    {
        var file = snippet.File.Replace('\\', '/');
        if (snippet.Kind == "fragment")
        {
            var width = snippet.Option("width", 420).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var height = snippet.Option("height", 842).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return $$"""
                var document = new PdfDocument();
                document.AddPage(page =>
                {
                    page.Size = new PageSize({{width}}, {{height}});
                    page.Margin = 20;
                    page.Content.Column(content => {
                    var container = content.Item();
                    var logo = DocAssets.Logo;
                    var photo = DocAssets.Photo;
                #line {{snippet.Line}} "{{file}}"
                {{snippet.Code}}
                #line default
                    });
                });
                DocCapture.Document = document;
                """;
        }

        // Program: the capture goes after the top-level statements (before the first type declaration).
        var lines = snippet.Code.Split('\n').ToList();
        var typeStart = lines.FindIndex(l => TypeDeclaration().IsMatch(l));
        var capture = "global::BlitzPdf.Docs.DocCapture.Document = document;";
        if (typeStart < 0)
            lines.Add(capture);
        else
            lines.Insert(typeStart, capture);
        return $"#line {snippet.Line} \"{file}\"\n" + string.Join('\n', lines);
    }

    /// <summary>Compiles a fragment or program; returns the assembly image or the compiler errors.</summary>
    public static (byte[]? Assembly, IReadOnlyList<string> Errors) Compile(DocSnippet snippet, IEnumerable<MetadataReference> references)
    {
        var compilation = CSharpCompilation.Create(
            "Snippet_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(snippet.Kind == "fragment" ? ImplicitUsings : ProgramUsings), CSharpSyntaxTree.ParseText(ToProgram(snippet), path: snippet.File)],
            references,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, nullableContextOptions: NullableContextOptions.Enable));
        using var output = new MemoryStream();
        var emit = compilation.Emit(output);
        var errors = emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()).ToList();
        return (emit.Success ? output.ToArray() : null, errors);
    }

    /// <summary>
    /// References for snippet compilation: the framework and every assembly of the host application
    /// (BlitzPdf and this runtime included), whether or not it is loaded yet.
    /// </summary>
    public static IReadOnlyList<MetadataReference> References()
    {
        var paths = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location)).Select(a => a.Location))
            .Append(typeof(PdfDocument).Assembly.Location)
            .Append(typeof(DocCapture).Assembly.Location)
            .Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return [.. paths.Select(p => MetadataReference.CreateFromFile(p))];
    }

    /// <summary>Runs a compiled snippet and returns the document it created.</summary>
    public static PdfDocument Run(byte[] assembly)
    {
        var loaded = AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(assembly));
        DocCapture.Document = null;
        try
        {
            var entry = loaded.EntryPoint ?? throw new InvalidOperationException("The snippet has no entry point.");
            entry.Invoke(null, entry.GetParameters().Length == 0 ? null : [Array.Empty<string>()]);
        }
        catch (TargetInvocationException e) when (e.InnerException is { } inner)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(inner);
        }
        return DocCapture.Document ?? throw new InvalidOperationException("The snippet did not create a variable named 'document'.");
    }

    /// <summary>Renders a template snippet with its sample data set.</summary>
    public static PdfDocument RunTemplate(DocSnippet snippet) =>
        PdfTemplate.Parse(snippet.Code, DocAssets.Directory, Path.GetFileName(snippet.File))
            .CreateDocument(DocAssets.TemplateData(snippet.Options.GetValueOrDefault("data", "order")), DocAssets.TemplateVariables);

    [GeneratedRegex(@"^\s*```(\w+)\s*$")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^\s*<!--\s*snippet\s+(.*?)\s*-->\s*$")]
    private static partial Regex Marker();

    [GeneratedRegex(@"([\w-]+)=(\S+)")]
    private static partial Regex OptionRegex();

    [GeneratedRegex(@"^(public |internal |file |sealed |static |abstract |partial |readonly )*(class|record|struct|interface|enum) ")]
    private static partial Regex TypeDeclaration();
}
