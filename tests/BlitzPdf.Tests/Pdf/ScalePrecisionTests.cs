using System.Text;
using BlitzPdf.Pdf;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Pdf;

/// <summary>A small scale multiplies large coordinates: rounded to three decimals, graphics had a wrong size or disappeared.</summary>
public class ScalePrecisionTests
{
    [Theory]
    [InlineData(1.0, "1")]
    [InlineData(-1.0, "-1")]
    [InlineData(0.0, "0")]
    [InlineData(0.5, "0.5")]
    [InlineData(0.0025, "0.0025")]
    [InlineData(0.0004, "0.0004")]
    [InlineData(-0.00004, "-0.00004")]
    [InlineData(1.0 / 3.0, "0.333333")]
    [InlineData(-2.0 / 300.0, "-0.00666667")]
    [InlineData(0.99999999, "1")]
    [InlineData(6.1e-17, "0")] // cos 90°
    [InlineData(-1.2e-16, "0")]
    [InlineData(123.45678, "123.457")] // sizes stay as they are everywhere else
    public void Factors_keep_their_digits(double value, string expected)
    {
        using var b = new ByteBuffer(16);
        b.WriteFactor(value);
        Assert.Equal(expected, Encoding.Latin1.GetString(b.WrittenSpan));
    }

    private static string Circle(int viewBox, string attributes) =>
        $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {viewBox} {viewBox}' {attributes}>" +
        $"<circle cx='{viewBox / 2}' cy='{viewBox / 2}' r='{viewBox * 3 / 10}'/></svg>";

    private static PdfDocument Document(string svg)
    {
        var document = new PdfDocument();
        document.AddPage(new PageSize(100, 100), 0, page => page.Content.Svg(svg));
        return document;
    }

    [Theory]
    [InlineData(100, "")]
    [InlineData(10_000, "width='1em' height='1em'")]
    [InlineData(40_000, "width='1em' height='1em'")]
    [InlineData(40_000, "width='16' height='16'")]
    [InlineData(40_000, "")]
    [InlineData(400_000, "")]
    public void Svg_with_a_large_view_box_has_its_right_size(int viewBox, string attributes)
    {
        // A circle with a radius of 30 % of the page: π·0.3² = 28.3 % of it.
        var document = Document(Circle(viewBox, attributes));
        Assert.InRange(PdfRasterizer.Render(document.ToArray(), 0, 2).InkRatio(), 0.275, 0.295);
    }

    [Fact]
    public void Exported_image_of_an_svg_with_a_large_view_box_is_the_same()
    {
        var small = Document(Circle(100, "")).ToImages();
        var large = Document(Circle(40_000, "width='1em' height='1em'")).ToImages();
        Assert.Equal(small[0].Length, large[0].Length, tolerance: small[0].Length / 10);
    }
}
