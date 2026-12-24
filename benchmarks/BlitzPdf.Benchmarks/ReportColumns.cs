using System.Globalization;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace BlitzPdf.Benchmarks;

/// <summary>Adds the pages per second and the size of the PDF to the result table.</summary>
public sealed class ReportColumns : ManualConfig
{
    public ReportColumns()
    {
        AddColumn(new Column("Pages/s", "Pages per second (from the mean)", (summary, benchmark) =>
            summary[benchmark]?.ResultStatistics is { } statistics
                ? (Pages(benchmark) / (statistics.Mean / 1e9)).ToString("N0", CultureInfo.InvariantCulture)
                : "NA"));
        AddColumn(new Column("PDF size", "Size of the generated file", (_, benchmark) =>
        {
            var content = (PageContent)benchmark.Parameters[nameof(PageCountBenchmarks.Content)];
            var pdf = BenchmarkReport.Create(BenchmarkData.Stores(Pages(benchmark)), content, BenchmarkData.Photos()).ToArray();
            return (pdf.Length / 1024.0).ToString("N0", CultureInfo.InvariantCulture) + " KB";
        }));
    }

    private static int Pages(BenchmarkCase benchmark) => (int)benchmark.Parameters[nameof(PageCountBenchmarks.Pages)];

    private sealed class Column(string name, string legend, Func<Summary, BenchmarkCase, string> value) : IColumn
    {
        public string Id => name;
        public string ColumnName => name;
        public string Legend => legend;
        public bool AlwaysShow => true;
        public ColumnCategory Category => ColumnCategory.Custom;
        public int PriorityInCategory => 0;
        public bool IsNumeric => true;
        public UnitType UnitType => UnitType.Dimensionless;
        public string GetValue(Summary summary, BenchmarkCase benchmarkCase) => value(summary, benchmarkCase);
        public string GetValue(Summary summary, BenchmarkCase benchmarkCase, SummaryStyle style) => value(summary, benchmarkCase);
        public bool IsAvailable(Summary summary) => true;
        public bool IsDefault(Summary summary, BenchmarkCase benchmarkCase) => false;
    }
}
