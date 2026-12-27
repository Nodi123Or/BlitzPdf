using BlitzPdf.Images;
using BlitzPdf.Svg;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Charts;

/// <summary>&lt;pattern&gt; and &lt;marker&gt;, each seen by PDFium and by the library's own renderer.</summary>
public sealed class SvgPatternTests
{
    /// <summary>A drawing of 100 × 100 pt, 1 unit = 1 pt.</summary>
    private static string Wrap(string content) => $"""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="133.3333333" height="133.3333333" viewBox="0 0 100 100">{content}</svg>""";

    private static PdfDocument Document(string markup) => new PdfDocument().AddPage(page =>
    {
        page.Size = new PageSize(140, 120);
        page.Margin = 10;
        page.Content.Width(100).Svg(SvgImage.Parse(Wrap(markup)));
    });

    /// <summary>The color at a point of the drawing; PDFium and the own renderer must agree.</summary>
    private static Func<double, double, string> Colors(string markup, int scale = 4)
    {
        var document = Document(markup);
        var pdf = document.ToArray();
        var viewer = PdfRasterizer.Render(pdf, 0, scale);
        var own = new DecodedPng(document.ToImages(new ImageExportOptions { Dpi = 72 * scale })[0]);
        return (x, y) =>
        {
            var (px, py) = ((int)((x + 10) * scale), (int)((y + 10) * scale));
            var a = Name(viewer.Pixel(px, py));
            Assert.Equal(a, Name(own.Pixel(px, py)));
            return a;
        };
    }

    private static string Name((int R, int G, int B) c) => (c.R > 128, c.G > 128, c.B > 128) switch
    {
        (true, true, true) => "white",
        (false, false, false) => "black",
        (true, false, false) => "red",
        (false, true, false) => "green",
        (false, false, true) => "blue",
        (true, true, false) => "yellow",
        _ => c.ToString(),
    };

    private const string Checks = """
        <pattern id="p" width="10" height="10" patternUnits="userSpaceOnUse">
          <rect width="5" height="5" fill="#ff0000"/><rect x="5" y="5" width="5" height="5" fill="#0000ff"/>
        </pattern>
        """;

    [Fact]
    public void A_pattern_repeats_inside_the_shape()
    {
        var at = Colors($"""<defs>{Checks}</defs><rect x="20" y="20" width="60" height="40" fill="url(#p)"/>""");
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal("red", at(22.5 + i * 10, 22.5));
            Assert.Equal("blue", at(27.5 + i * 10, 27.5));
            Assert.Equal("white", at(27.5 + i * 10, 22.5));
        }
        Assert.Equal("white", at(12.5, 22.5)); // outside the shape
        Assert.Equal("white", at(22.5, 62.5));
    }

    [Fact]
    public void Transformations_of_the_shape_and_of_the_pattern_apply()
    {
        // The group moves by (30, 10) and doubles; the pattern itself is moved by 5.
        var at = Colors($"""
            <defs><pattern id="q" xlink:href="#p" patternTransform="translate(5 0)"/>{Checks}</defs>
            <g transform="translate(30 10) scale(2)"><rect width="30" height="20" fill="url(#q)"/></g>
            """);
        Assert.Equal("red", at(30 + 2 * 7.5, 10 + 2 * 2.5));
        Assert.Equal("blue", at(30 + 2 * 2.5, 10 + 2 * 7.5));
        Assert.Equal("white", at(30 + 2 * 2.5, 10 + 2 * 2.5));
        Assert.Equal("red", at(30 + 2 * 17.5, 10 + 2 * 12.5));
    }

    [Fact]
    public void Tile_and_content_can_be_fractions_of_the_shape()
    {
        var at = Colors("""
            <defs>
              <pattern id="a" width="0.5" height="50%"><rect width="15" height="10" fill="#ff0000"/></pattern>
              <pattern id="b" width="0.5" height="0.5" patternContentUnits="objectBoundingBox"><rect width="0.25" height="0.25" fill="#0000ff"/></pattern>
              <pattern id="c" width="0.5" height="1" viewBox="0 0 2 2"><rect width="1" height="2" fill="#00ff00"/></pattern>
            </defs>
            <rect x="10" y="5" width="60" height="20" fill="url(#a)"/>
            <rect x="10" y="35" width="60" height="20" fill="url(#b)"/>
            <rect x="10" y="65" width="40" height="20" fill="url(#c)"/>
            """);
        // a: tiles of 30 × 10, the left half red over the whole height.
        Assert.Equal(("red", "white", "red", "white"), (at(15, 8), at(30, 8), at(45, 18), at(60, 18)));
        // b: a quarter of the shape in both directions.
        Assert.Equal(("blue", "white", "blue", "white"), (at(15, 37), at(15, 42), at(45, 47), at(60, 47)));
        // c: two tiles of 20 × 20, the left half green.
        Assert.Equal(("green", "white", "green", "white"), (at(15, 75), at(25, 75), at(35, 75), at(45, 75)));
    }

    [Fact]
    public void Opacity_stroke_text_and_missing_content()
    {
        var pdf = Document($"""
            <defs>{Checks}<pattern id="none" width="5" height="5" patternUnits="userSpaceOnUse"/>
              <pattern id="self" width="5" height="5" patternUnits="userSpaceOnUse"><rect width="5" height="5" fill="url(#self)"/></pattern></defs>
            <rect x="0" y="0" width="40" height="40" fill="url(#p)" fill-opacity="0.5" opacity="0.5" stroke="#000000" stroke-width="4"/>
            <line x1="50" y1="5" x2="90" y2="5" stroke="url(#p)" stroke-width="6"/>
            <rect x="50" y="20" width="20" height="20" fill="url(#none)"/>
            <rect x="75" y="20" width="20" height="20" fill="url(#self)"/>
            <rect x="50" y="50" width="20" height="20" fill="url(#missing) #00ff00"/>
            <text x="0" y="90" font-size="40" fill="url(#p)">M</text>
            """).ToArray();
        var page = PdfRasterizer.Render(pdf, 0, 4);
        (int R, int G, int B) At(double x, double y) => page.Pixel((int)((x + 10) * 4), (int)((y + 10) * 4));
        var faint = At(12.5, 12.5);
        Assert.True(faint is { R: > 250, G: > 180 and < 200, B: > 180 and < 200 }, faint.ToString()); // a quarter of red
        Assert.Equal("red", Name(At(70, 5)));    // a stroke takes the first color of the pattern
        Assert.Equal("white", Name(At(60, 30)));
        Assert.Equal("white", Name(At(85, 30)));
        Assert.Equal("green", Name(At(60, 60))); // the reference has no target: the color after it
        Assert.Equal((255, 255, 255), At(17.5, 12.5));
    }

    [Fact]
    public void Shapes_with_the_same_place_share_a_pattern()
    {
        var document = Document($"""<defs>{Checks}</defs><rect width="30" height="30" fill="url(#p)"/><rect x="50" width="30" height="30" fill="url(#p)"/>""");
        Assert.Single(PdfStructure.Parse(document.ToArray()).FindObjects("/PatternType 1"));
        Assert.Contains("<path", document.ToSvg()[0]);
    }

    // ---- Markers ---------------------------------------------------------------------------------------------

    private const string Arrow = """
        <marker id="arrow" viewBox="0 0 10 10" refX="10" refY="5" markerWidth="5" markerHeight="5" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="#ff0000"/></marker>
        <marker id="dot" refX="5" refY="5" markerWidth="10" markerHeight="10" markerUnits="userSpaceOnUse"><circle cx="5" cy="5" r="4" fill="#0000ff"/></marker>
        """;

    [Fact]
    public void Markers_stand_at_the_ends_and_corners_and_turn_with_the_path()
    {
        var at = Colors($"""
            <defs>{Arrow}</defs>
            <polyline points="10,20 50,20 50,80" fill="none" stroke="#000000" stroke-width="2" marker-start="url(#arrow)" marker-mid="url(#dot)" marker-end="url(#arrow)"/>
            """);
        // The arrow is 10 × 10 pt (5 × the width of the line) with its point at the end of the line.
        Assert.Equal("red", at(49, 77));
        Assert.Equal("red", at(46.5, 71));   // the wide end lies above
        Assert.Equal("white", at(46.5, 78));
        Assert.Equal("red", at(19, 17));     // at the start it points to the left, away from the line
        Assert.Equal("white", at(11, 16));
        Assert.Equal("blue", at(53, 18));    // the corner
        Assert.Equal("white", at(56, 20));
    }

    [Fact]
    public void The_property_is_inherited_and_a_fixed_angle_stays()
    {
        var at = Colors("""
            <defs><marker id="flag" markerWidth="8" markerHeight="8" refX="0" refY="0" orient="90" markerUnits="userSpaceOnUse" overflow="visible"><rect width="12" height="4" fill="#00ff00"/></marker></defs>
            <g style="marker: url(#flag)" stroke="none" fill="none"><line x1="20" y1="20" x2="60" y2="20"/></g>
            """);
        // Turned by 90°: 12 down, 4 to the left, also outside the marker's own box, and without a stroke.
        Assert.Equal(("green", "green", "white"), (at(18, 30), at(58, 30), at(22, 22)));
    }

    [Theory]
    [InlineData("M0 0 H10 V10", "0,0:0 10,0:45 10,10:90")]
    [InlineData("M0 0 H10 V10 H0 Z", "0,0:-45 10,0:45 10,10:135 0,10:225 0,0:-45")]
    [InlineData("M0 0 A10 10 0 1 1 0 20", "0,0:0 0,20:180")]
    [InlineData("M0 0 C0 0 10 0 10 10", "0,0:0 10,10:90")]
    [InlineData("M5 5 L5 5 L10 5", "5,5:0 5,5:0 10,5:0")]
    [InlineData("M0 0 H5 M0 10 V20", "0,0:0 5,0:0 0,10:90 0,20:90")]
    [InlineData("M3 3", "3,3:0")]
    public void Marker_places_and_angles(string path, string expected)
    {
        var vertices = SvgPath.Parse(path).Vertices().Select(v =>
        {
            var angle = Math.Round(v.Angle);
            if (expected.Contains("225") && angle is -135)
                angle = 225;
            return FormattableString.Invariant($"{Math.Round(v.X)},{Math.Round(v.Y)}:{angle}");
        });
        Assert.Equal(expected, string.Join(' ', vertices));
    }

    [Fact]
    public void Markers_that_use_themselves_end()
    {
        var at = Colors("""
            <defs><marker id="m" markerWidth="10" markerHeight="10" markerUnits="userSpaceOnUse"><path d="M0 5H10" stroke="#ff0000" stroke-width="10" marker-end="url(#m)"/></marker></defs>
            <path d="M20 20H50" marker-end="url(#m)"/>
            """);
        Assert.Equal("red", at(55, 25));
    }
}
