using BenchmarkDotNet.Attributes;

namespace BlitzPdf.Benchmarks;

/// <summary>
/// The whole path from data to PDF bytes: describe the document, load its photos, lay it out and write it. The PDF is
/// written to a memory stream that is reused, so the numbers do not include growing a buffer for the result.
/// </summary>
[MemoryDiagnoser]
[Config(typeof(ReportColumns))]
public class PageCountBenchmarks
{
    private readonly MemoryStream _output = new();
    private IReadOnlyList<Store> _stores = [];
    private IReadOnlyList<byte[]> _photos = [];

    [Params(1, 50, 100, 200, 500, 1000)]
    public int Pages { get; set; }

    [Params(PageContent.TextAndTable, PageContent.Charts, PageContent.Images, PageContent.ChartsAndImages)]
    public PageContent Content { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _stores = BenchmarkData.Stores(Pages);
        _photos = BenchmarkData.Photos();
    }

    [Benchmark]
    public long GeneratePdf()
    {
        _output.SetLength(0);
        BenchmarkReport.Create(_stores, Content, _photos).WriteTo(_output);
        return _output.Length;
    }
}
