using BlitzPdf.Templates;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Layout;

/// <summary>A color for every side of a border.</summary>
public class BorderColorTests
{
    private static readonly Color Red = Color.FromHex("#FF0000"), Blue = Color.FromHex("#0000FF"), Black = Color.Black;

    private static RasterPage Render(Action<Box> style)
    {
        var document = new PdfDocument();
        document.AddPage(new PageSize(100, 100), 20, page => style(page.Content.Height(60)));
        return PdfRasterizer.Render(document.ToArray(), 0, 1);
    }

    private static (Color Top, Color Right, Color Bottom, Color Left) Sides(RasterPage page)
    {
        return (At(50, 20), At(79, 50), At(50, 79), At(20, 50));

        Color At(int x, int y)
        {
            var (r, g, b) = page.Pixel(x, y);
            return Color.FromRgb((byte)r, (byte)g, (byte)b);
        }
    }

    [Fact]
    public void Every_side_has_its_color()
    {
        foreach (var fancy in new Func<Box, Box>[] { b => b, b => b.CornerRadius(8), b => b.BorderAlign(BorderAlignment.Inside), b => b.Background("#FFFFFF") })
        {
            var page = Render(box => fancy(box).BorderTop(4, Red).BorderRight(4, Blue).BorderBottom(4, Color.FromHex("#00FF00")).BorderLeft(4, Black).Text("x"));
            Assert.Equal((Red, Blue, Color.FromHex("#00FF00"), Black), Sides(page));
        }
    }

    [Fact]
    public void Last_color_is_for_the_sides_without_one()
    {
        // As before: one color given, all sides have it.
        Assert.Equal((Red, Red, Red, Red), Sides(Render(b => b.Border(4).BorderTop(4, Red).Text("x"))));
        Assert.Equal((Red, Red, Red, Red), Sides(Render(b => b.BorderTop(4, Red).BorderRight(4).BorderBottom(4).BorderLeft(4).Text("x"))));
        Assert.Equal((Red, Blue, Blue, Blue), Sides(Render(b => b.Border(4).BorderTop(4, Red).BorderRight(4, Blue).Text("x"))));
        // A color for all sides replaces the others.
        Assert.Equal((Blue, Blue, Blue, Blue), Sides(Render(b => b.BorderTop(4, Red).BorderRight(4, Black).Border(4, Blue).Text("x"))));
        Assert.Equal((Blue, Blue, Blue, Blue), Sides(Render(b => b.Border(4).BorderTop(4, Red).BorderRight(4, Black).BorderColor(Blue).Text("x"))));
    }

    [Fact]
    public void Sides_meet_in_the_corner()
    {
        var page = Render(b => b.BorderAlign(BorderAlignment.Inside).BorderTop(20, Red).BorderLeft(20, Blue).Text(""));
        Assert.Equal((255, 0, 0), page.Pixel(35, 23));
        Assert.Equal((0, 0, 255), page.Pixel(23, 35));
        // Borders wider than the box.
        page = Render(b => b.BorderAlign(BorderAlignment.Inside).Border(40).BorderTop(40, Red).BorderLeft(40, Blue).Text(""));
        Assert.Equal((255, 0, 0), page.Pixel(50, 24));
        Assert.Equal((0, 0, 255), page.Pixel(24, 50));
    }

    [Theory]
    [InlineData("border-top=\"4 #FF0000\" border-right=\"4 #0000FF\" border-bottom=\"4 #00FF00\" border-left=\"4 black\"", "FF0000 0000FF 00FF00 000000")]
    [InlineData("border=\"4 #FF0000\" border-left=\"4 #0000FF\"", "FF0000 FF0000 FF0000 0000FF")]
    [InlineData("border-left=\"4 #0000FF\" border=\"4 #FF0000\"", "FF0000 FF0000 FF0000 FF0000")]
    [InlineData("border-top=\"4 #FF0000\" border-left=\"4\" border-bottom=\"4\" border-right=\"4\"", "FF0000 FF0000 FF0000 FF0000")]
    public void Templates(string attributes, string expected)
    {
        var pdf = PdfTemplate.Parse($"<document><page size=\"100 100\" margin=\"20\"><content><box height=\"60\" {attributes} /></content></page></document>").CreateDocument().ToArray();
        var (top, right, bottom, left) = Sides(PdfRasterizer.Render(pdf, 0, 1));
        Assert.Equal(expected, string.Join(' ', new[] { top, right, bottom, left }.Select(c => $"{c.R:X2}{c.G:X2}{c.B:X2}")));
    }
}
