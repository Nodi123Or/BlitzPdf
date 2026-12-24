using BlitzPdf.Layout;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Layout;

/// <summary>Per-page layer under the content, and page numbers that restart with a section.</summary>
public class BackdropTests
{
    private static readonly Color Red = Color.FromHex("#FF0000"), Green = Color.FromHex("#00FF00"), Blue = Color.FromHex("#0000FF");

    private static void Pages(Page page, int count)
    {
        page.Size = new PageSize(100, 100);
        page.Margin = 10;
        page.Content.Column(c =>
        {
            for (var i = 0; i < count; i++)
            {
                if (i > 0) c.Item().PageBreak();
                c.Item().Height(20).Background(Color.Black).Empty();
            }
        });
    }

    [Fact]
    public void Backdrop_differs_per_page_and_lies_under_the_content()
    {
        var pdf = new PdfDocument().AddPage(p =>
        {
            Pages(p, 3);
            p.Background = Color.White;
            p.Backdrop = (layers, info) => layers.Layer().Background(info.IsFirst ? Red : info.IsLast ? Blue : Green).Empty();
        }).ToArray();

        Assert.Equal(3, PdfRasterizer.PageCount(pdf));
        (int, int, int)[] expected = [(255, 0, 0), (0, 255, 0), (0, 0, 255)];
        for (var i = 0; i < 3; i++)
        {
            var page = PdfRasterizer.Render(pdf, i, 1);
            Assert.Equal(expected[i], page.Pixel(2, 2));   // outside the margins
            Assert.Equal(expected[i], page.Pixel(97, 97));
            Assert.Equal((0, 0, 0), page.Pixel(50, 20));   // content on top
        }
    }

    [Fact]
    public void Later_layers_lie_on_top_of_earlier_ones()
    {
        var pdf = new PdfDocument().AddPage(p =>
        {
            Pages(p, 1);
            p.Backdrop = (layers, _) =>
            {
                layers.Layer().Background(Red).Empty();
                layers.Layer().MarginTop(50).Background(Blue).Empty();
            };
        }).ToArray();
        var page = PdfRasterizer.Render(pdf, 0, 1);
        Assert.Equal((255, 0, 0), page.Pixel(50, 40));
        Assert.Equal((0, 0, 255), page.Pixel(50, 60));
    }

    [Fact]
    public void Empty_backdrop_keeps_the_background_color()
    {
        var pdf = new PdfDocument().AddPage(p => { Pages(p, 1); p.Background = Green; p.Backdrop = (_, _) => { }; }).ToArray();
        Assert.Equal((0, 255, 0), PdfRasterizer.Render(pdf, 0, 1).Pixel(50, 80));
    }

    [Fact]
    public void Page_info_is_counted_within_the_section()
    {
        var seen = new List<PageInfo>();
        var document = new PdfDocument();
        document.AddPage(p => Pages(p, 2));
        document.AddPage(p => { Pages(p, 3); p.Backdrop = (_, info) => seen.Add(info); });
        document.AddPage(p => Pages(p, 1));
        document.ToArray();
        Assert.Equal([new(1, 3), new(2, 3), new(3, 3)], seen);
    }

    [Fact]
    public void Too_large_backdrop_is_reported()
    {
        var document = new PdfDocument().AddPage(p => { Pages(p, 1); p.Backdrop = (layers, _) => layers.Layer().Height(200).Empty(); });
        Assert.Throws<LayoutException>(() => document.ToArray());
    }

    [Fact]
    public void Page_numbers_restart_with_a_section()
    {
        var document = new PdfDocument();
        void Add(int pages, bool restart) => document.AddPage(p =>
        {
            Pages(p, pages);
            p.RestartPageNumbers = restart;
            p.Footer.Text(t => { t.Style(s => s.WithSize(8)); t.PageNumber(); t.Span("/"); t.TotalPages(); });
        });
        Add(1, false);
        Add(1, false);
        Add(2, true);
        Add(1, false);
        Add(1, true);
        var pdf = document.ToArray();
        Assert.Equal(["1/2", "2/2", "1/3", "2/3", "3/3", "1/1"],
            Enumerable.Range(0, 6).Select(i => PdfRasterizer.PageText(pdf, i).Trim()));
    }
}
