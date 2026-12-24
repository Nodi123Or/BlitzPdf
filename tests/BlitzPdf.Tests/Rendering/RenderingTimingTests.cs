using System.Diagnostics;
using BlitzPdf.Images;
using BlitzPdf.Rendering;
using BlitzPdf.Samples;

namespace BlitzPdf.Tests.Rendering;

/// <summary>Prints how long image and SVG export take for the sample report (informative; asserts only sanity).</summary>
public sealed class RenderingTimingTests(ITestOutputHelper output)
{
    [Fact]
    public void Report_export_timings()
    {
        var document = ReportDocument.Create(SampleData.Report(), Image.FromBytes(SampleImages.Figure()));
        document.ToImages(new ImageExportOptions { Dpi = 72 }); // warm-up (JIT, glyph outlines, image decode)
        document.ToSvg();

        var pdf = Best(() => document.ToArray());
        PageCapture capture = null!;
        var layout = Best(() => capture = document.Capture());
        var pages = capture.Pages.Count;

        foreach (var dpi in new[] { 144, 288 })
        {
            var width = (int)Math.Round(capture.Pages[0].Width * dpi / 72.0);
            var height = (int)Math.Round(capture.Pages[0].Height * dpi / 72.0);
            var raster = Best(() =>
            {
                foreach (var page in capture.Pages)
                    PdfDocument.Rasterize(capture, page, width, height).Dispose();
            });
            using var canvas = PdfDocument.Rasterize(capture, capture.Pages[0], width, height);
            var encode = Best(() => PngEncoder.Encode(canvas.PixelSpan, width, height, false));
            var options = new ImageExportOptions { Dpi = dpi };
            var sequential = Best(() =>
            {
                foreach (var _ in document.EnumerateImages(options)) { }
            });
            IReadOnlyList<byte[]> images = [];
            var parallel = Best(() => images = document.ToImages(options));
            output.WriteLine(
                $"{dpi} DPI ({width}×{height}, {pages} pages): rasterize {raster / pages:0.0} ms/page, PNG encode {encode:0.0} ms/page, " +
                $"EnumerateImages {sequential:0} ms ({sequential / pages:0.0} ms/page), ToImages (parallel) {parallel:0} ms ({parallel / pages:0.0} ms/page), " +
                $"PNG {images.Sum(i => (long)i.Length) / pages / 1024} KB/page");
            Assert.Equal(pages, images.Count);
        }

        IReadOnlyList<string> svg = [];
        var svgTime = Best(() => svg = document.ToSvg());
        output.WriteLine($"PDF {pdf:0.0} ms, layout+capture {layout:0.0} ms, ToSvg {svgTime:0.0} ms ({svg.Sum(s => (long)s.Length) / pages / 1024} KB/page)");
        Assert.Equal(pages, svg.Count);
    }

    private static double Best(Action action, int runs = 5)
    {
        var best = double.MaxValue;
        for (var i = 0; i < runs; i++)
        {
            var watch = Stopwatch.StartNew();
            action();
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }
        return best;
    }
}
