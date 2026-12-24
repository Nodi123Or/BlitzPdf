using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using BlitzPdf.Data;
using BlitzPdf.SourceGenerator;

namespace BlitzPdf.Tests.Data;

[PdfModel]
public sealed record GeneratedInvoiceLine(string Description, int Quantity, decimal Price)
{
    public decimal Total => Quantity * Price;

    public string? Comment;

    public List<string> Tags { get; init; } = [];

    public string this[int i] => Description; // the indexer is skipped
}

public class GeneratedBase
{
    public string Id { get; set; } = "";
}

[PdfModel]
internal sealed class GeneratedDerived : GeneratedBase
{
    public string Name { get; set; } = "";

    public GeneratedInvoiceLine? Line { get; set; }

    public object? Anything { get; set; }
}

[PdfModel]
public struct GeneratedPoint
{
    public int X;
    public int Y;
}

public sealed class PdfModelGeneratorTests
{
    [Fact]
    public void Generated_accessors_are_registered_and_read_values()
    {
        Assert.True(DataAccessors.IsRegistered(typeof(GeneratedInvoiceLine)));
        Assert.True(DataAccessors.IsRegistered(typeof(GeneratedDerived)));
        Assert.True(DataAccessors.IsRegistered(typeof(GeneratedPoint)));

        var line = DataItem.From(new GeneratedInvoiceLine("Service", 3, 2.5m) { Comment = "urgent", Tags = ["a", "b"] });
        Assert.IsAssignableFrom<ModelAccessor<GeneratedInvoiceLine>>(line.Accessor);
        Assert.Equal(DataKind.Object, line.Kind);
        Assert.Equal("Service", line["Description"].ToString());
        Assert.Equal(7.5m, line["total"].Scalar);
        Assert.Equal("urgent", line["Comment"].ToString());
        Assert.Equal(["a", "b"], line["Tags"].Items.Select(i => i.ToString()));
        Assert.True(line["Item"].IsNull); // an indexer is not a field

        var derived = DataItem.From(new GeneratedDerived { Id = "7", Name = "N", Line = new("X", 1, 1m), Anything = new GeneratedPoint { X = 2 } });
        Assert.Equal("7", derived["Id"].ToString()); // inherited property
        Assert.Equal("X", derived["Line"]["Description"].ToString());
        Assert.Equal(2, derived["Anything"]["X"].Scalar); // object → decided by the runtime type
        Assert.True(DataItem.From(new GeneratedDerived())["Line"].IsNull);
    }

    private static (GeneratorDriverRunResult Result, Compilation Output) Run(string source)
    {
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location));
        var compilation = CSharpCompilation.Create("Models", [CSharpSyntaxTree.ParseText(source)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new PdfModelGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        return (driver.GetRunResult(), output);
    }

    [Fact]
    public void Generated_code_compiles_without_warnings()
    {
        var (result, output) = Run("""
            using BlitzPdf.Data;
            namespace Shop.Models;
            [PdfModel] public record Customer(string Name, Address? Address, int @class);
            [PdfModel] public record Address(string Street, string City);
            public static class Outer { [PdfModel] internal sealed class Nested { public decimal Amount { get; init; } } }
            """);
        Assert.Empty(result.Diagnostics);
        var generated = Assert.Single(result.GeneratedTrees).ToString();
        Assert.Contains("Register<global::Shop.Models.Customer>", generated);
        Assert.Contains("x.@class", generated);
        Assert.Contains("Register<global::Shop.Models.Outer.Nested>", generated);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Inaccessible_and_generic_models_are_reported()
    {
        var (result, output) = Run("""
            using BlitzPdf.Data;
            public class Outer { [PdfModel] private sealed class Hidden { public int A { get; set; } } }
            [PdfModel] public class Box<T> { public T? Value { get; set; } }
            """);
        Assert.Equal(["BLITZPDF001", "BLITZPDF002"], result.Diagnostics.Select(d => d.Id).Order());
        Assert.Empty(result.GeneratedTrees);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
    }
}
