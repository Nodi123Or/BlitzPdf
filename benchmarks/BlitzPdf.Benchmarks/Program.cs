// Speed, memory and file size of PDFs with 1, 50, 100, 200, 500 and 1,000 pages, with and without charts and images.
// Run from the root of the repository, in Release:
//
//   dotnet run -c Release --project benchmarks/BlitzPdf.Benchmarks                               all 24 cases
//   dotnet run -c Release --project benchmarks/BlitzPdf.Benchmarks -- --job short                faster, less precise
//   dotnet run -c Release --project benchmarks/BlitzPdf.Benchmarks -- --filter "*Pages: 100*"    some of the cases
//   dotnet run -c Release --project benchmarks/BlitzPdf.Benchmarks -- --samples artifacts/pdf    save the PDFs instead
//   dotnet run -c Release --project benchmarks/BlitzPdf.Benchmarks -- --report                   all cases in turns: the tables of docs/performance.md
using BenchmarkDotNet.Running;
using BlitzPdf.Benchmarks;

if (args is ["--report"])
{
    InterleavedReport.Run();
    return;
}
if (args is ["--samples", var folder])
{
    Directory.CreateDirectory(folder);
    var photos = BenchmarkData.Photos();
    foreach (var pages in new[] { 1, 50, 100, 200, 500, 1000 })
    {
        foreach (var content in Enum.GetValues<PageContent>())
        {
            var path = Path.Combine(folder, $"{pages}-{content}.pdf");
            BenchmarkReport.Create(BenchmarkData.Stores(pages), content, photos).Save(path);
            Console.WriteLine($"{path}  {new FileInfo(path).Length / 1024.0:N0} KB");
        }
    }
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(PageCountBenchmarks).Assembly).Run(args.Length == 0 ? ["--filter", "*"] : args);
