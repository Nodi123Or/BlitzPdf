using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace BlitzPdf.Docs;

/// <summary>
/// docs/api.md: every public type and member of the library as C# signatures with the summary of its XML comment.
/// A test compares the file with the compiled library, so a change of the public API is always visible in a review.
/// </summary>
public static partial class ApiListing
{
    private static readonly SymbolDisplayFormat s_member = new(
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeModifiers | SymbolDisplayMemberOptions.IncludeRef,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeDefaultValue | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static string Markdown()
    {
        var library = typeof(PdfDocument).Assembly.Location;
        var reference = MetadataReference.CreateFromFile(library, documentation: new XmlComments(Path.ChangeExtension(library, ".xml")));
        var compilation = CSharpCompilation.Create("Api", references: [reference, .. DocSnippets.References().Where(r => !string.Equals(r.Display, library, StringComparison.OrdinalIgnoreCase))]);
        var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(reference)!;

        var output = new StringBuilder("""
            # API reference

            Every public type and member of BlitzPdf, generated from the library by `tools/BlitzPdf.DocsGen`. Do not edit
            this file by hand. For explanations and examples see the [documentation](../README.md#documentation).

            """.ReplaceLineEndings("\n"));
        foreach (var group in Types(assembly.GlobalNamespace).GroupBy(t => t.ContainingNamespace.ToDisplayString()).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            output.Append($"\n## {group.Key}\n");
            foreach (var type in group.OrderBy(t => t.Name, StringComparer.Ordinal))
                Write(output, type);
        }
        return output.ToString();
    }

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol ns) =>
        ns.GetTypeMembers().Where(t => t.DeclaredAccessibility == Accessibility.Public).Concat(ns.GetNamespaceMembers().SelectMany(Types));

    private static void Write(StringBuilder output, INamedTypeSymbol type)
    {
        var name = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        output.Append($"\n### {name.Replace("<", "\\<", StringComparison.Ordinal)}\n\n");
        if (Summary(type) is { Length: > 0 } summary)
            output.Append(summary).Append("\n\n");
        output.Append("<!-- snippet kind=none -->\n```csharp\n").Append(Kind(type)).Append(' ').Append(name);
        if (type.BaseType?.Name == "Exception")
            output.Append(" : Exception");
        if (type.TypeKind == TypeKind.Enum)
        {
            output.Append("\n{\n");
            foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue))
                Line(output, field.Name + ",", Summary(field));
        }
        else
        {
            output.Append("\n{\n");
            foreach (var member in type.GetMembers().Where(Listed))
                Line(output, Signature(member), Summary(member) is var text && text == Summary(type) ? "" : text);
        }
        output.Append("}\n```\n");
    }

    private static bool Listed(ISymbol member) =>
        member is { DeclaredAccessibility: Accessibility.Public or Accessibility.Protected, IsImplicitlyDeclared: false } and not INamedTypeSymbol
        && !IsCompilerGenerated(member)
        && member switch
        {
            IMethodSymbol m => m.MethodKind is MethodKind.Ordinary or MethodKind.Constructor or MethodKind.Conversion && !m.IsOverride
                               && !(m.MethodKind == MethodKind.Constructor && m.Parameters.Length == 0 && Summary(m).Length == 0 && m.ContainingType.TypeKind == TypeKind.Struct),
            _ => true,
        };

    private static bool IsCompilerGenerated(ISymbol member) =>
        member.Name.Contains('<') || member.Name is "Deconstruct" or "EqualityContract" ||
        member.GetAttributes().Any(a => a.AttributeClass?.Name == "CompilerGeneratedAttribute");

    private static string Signature(ISymbol member)
    {
        var text = member.ToDisplayString(s_member);
        return member is IPropertySymbol ? text : text + ";";
    }

    private static string Kind(INamedTypeSymbol type) => type switch
    {
        { TypeKind: TypeKind.Interface } => "interface",
        { TypeKind: TypeKind.Enum } => "enum",
        { TypeKind: TypeKind.Struct } => type.IsReadOnly ? "readonly struct" : "struct",
        { IsStatic: true } => "static class",
        { IsRecord: true } => "sealed record",
        { IsSealed: true } => "sealed class",
        { IsAbstract: true } => "abstract class",
        _ => "class",
    };

    private static void Line(StringBuilder output, string code, string summary)
    {
        output.Append("    ").Append(code);
        if (summary.Length > 0)
            output.Append("  // ").Append(summary.Replace("`", "", StringComparison.Ordinal));
        output.Append('\n');
    }

    /// <summary>The summary of an XML comment as one line of text; references become names, code gets backticks.</summary>
    private static string Summary(ISymbol symbol)
    {
        var xml = symbol.GetDocumentationCommentXml();
        if (string.IsNullOrWhiteSpace(xml))
            return "";
        var summary = XElement.Parse(xml.TrimStart().StartsWith("<member", StringComparison.Ordinal) ? xml : $"<member>{xml}</member>").Element("summary");
        if (summary is null)
            return "";
        var text = new StringBuilder();
        foreach (var node in summary.Nodes())
            Append(text, node);
        return Spaces().Replace(text.ToString(), " ").Trim();

        static void Append(StringBuilder text, XNode node)
        {
            switch (node)
            {
                case XText t:
                    text.Append(t.Value);
                    break;
                case XElement { Name.LocalName: "see" or "seealso" } e:
                    var cref = (string?)e.Attribute("cref") ?? (string?)e.Attribute("langword") ?? e.Value;
                    var name = cref.Contains(':') ? cref[(cref.IndexOf(':') + 1)..].Split('(')[0].Split('.')[^1] : cref;
                    text.Append('`').Append(name.Split('`')[0]).Append('`');
                    break;
                case XElement { Name.LocalName: "paramref" or "typeparamref" } e:
                    text.Append('`').Append((string?)e.Attribute("name")).Append('`');
                    break;
                case XElement { Name.LocalName: "c" } e:
                    text.Append('`').Append(e.Value).Append('`');
                    break;
                case XElement { Name.LocalName: "code" }:
                    break; // examples are in the documentation
                case XElement e:
                    foreach (var child in e.Nodes())
                        Append(text, child);
                    text.Append(' ');
                    break;
            }
        }
    }

    /// <summary>The XML documentation file next to the library.</summary>
    private sealed class XmlComments(string path) : DocumentationProvider
    {
        private readonly Dictionary<string, string> _members = XDocument.Load(path).Descendants("member")
            .ToDictionary(m => (string)m.Attribute("name")!, m => m.ToString());

        protected override string? GetDocumentationForSymbol(string documentationMemberID, System.Globalization.CultureInfo preferredCulture, CancellationToken cancellationToken) =>
            _members.GetValueOrDefault(documentationMemberID);

        public override bool Equals(object? obj) => ReferenceEquals(this, obj);

        public override int GetHashCode() => path.GetHashCode(StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
