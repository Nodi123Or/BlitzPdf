using System.Diagnostics;
using System.Globalization;

namespace BlitzPdf.Benchmarks;

/// <summary>
/// Measures all cases in turns and prints the tables of docs/performance.md. A slow phase of the computer (another
/// program, a hot processor) then affects every case a little instead of one case a lot, and the median ignores it.
/// Between two measurements the processor rests as long as it worked.
/// </summary>
internal static class InterleavedReport
{
    private const int Rounds = 30;
    private static readonly int[] s_pages = [1, 50, 100, 200, 500, 1000];

    private sealed class Case(int pages, PageContent content)
    {
        private readonly PageCountBenchmarks _benchmark = new() { Pages = pages, Content = content };
        public int Pages => pages;
        public PageContent Content => content;
        public List<double> Milliseconds { get; } = [];
        public long Allocated { get; private set; }
        public long Size { get; private set; }

        public void Setup() => _benchmark.Setup();

        public void Measure(bool record)
        {
            var repeat = Math.Max(1, 100 / pages); // a single page is too short for one measurement
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < repeat; i++)
                Size = _benchmark.GeneratePdf();
            var elapsed = Stopwatch.GetElapsedTime(start);
            if (record)
            {
                Milliseconds.Add(elapsed.TotalMilliseconds / repeat);
                Allocated = (GC.GetTotalAllocatedBytes(precise: true) - before) / repeat;
            }
            Thread.Sleep(elapsed);
        }

        public double Quantile(double q) => Milliseconds.Order().ElementAt((int)(q * (Milliseconds.Count - 1)));
    }

    public static void Run()
    {
        var cases = s_pages.SelectMany(p => Enum.GetValues<PageContent>().Select(c => new Case(p, c))).ToArray();
        foreach (var item in cases)
            item.Setup();

        // Warm-up: until the JIT has compiled everything with full optimization.
        for (var start = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(start).TotalSeconds < 10;)
            foreach (var item in cases.Where(c => c.Pages <= 100))
                item.Measure(record: false);

        var random = new Random(1);
        for (var round = 0; round < Rounds; round++)
        {
            random.Shuffle(cases);
            foreach (var item in cases)
                item.Measure(record: true);
        }

        Table("Time (median)", c => Time(c.Quantile(0.5)));
        Table("Pages per second", c => (c.Pages / c.Quantile(0.5) * 1000).ToString("N0", CultureInfo.InvariantCulture));
        Table("Time (25 % to 75 % of the measurements)", c => $"{Time(c.Quantile(0.25))} to {Time(c.Quantile(0.75))}");
        Table("Allocated memory", c => Bytes(c.Allocated));
        Table("File size", c => Bytes(c.Size));

        void Table(string title, Func<Case, string> value)
        {
            Console.WriteLine($"\n{title}\n\n| Pages | Text and table | + chart | + photo | + chart and photo |\n|---:|---:|---:|---:|---:|");
            foreach (var row in cases.GroupBy(c => c.Pages).OrderBy(g => g.Key))
                Console.WriteLine($"| {row.Key.ToString("N0", CultureInfo.InvariantCulture)} | {string.Join(" | ", row.OrderBy(c => c.Content).Select(value))} |");
        }
    }

    private static string Time(double ms) =>
        ms.ToString(ms < 1 ? "0.00" : ms < 10 ? "0.0" : "N0", CultureInfo.InvariantCulture) + " ms";

    private static string Bytes(long bytes) => bytes < 1 << 20
        ? (bytes / 1024.0).ToString("N0", CultureInfo.InvariantCulture) + " KB"
        : (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
}
