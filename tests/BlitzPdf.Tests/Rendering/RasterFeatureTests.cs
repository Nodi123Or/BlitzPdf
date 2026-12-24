using BlitzPdf.Images;
using BlitzPdf.Rendering;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Rendering;

/// <summary>
/// What the rasterizer draws, probed pixel by pixel: fill rules, clipping, strokes (joins, caps, dashes), gradients,
/// transparency and images. Drawings are SVG markup on a 200 × 200 pt page rendered at 4 pixels per unit.
/// </summary>
public sealed class RasterFeatureTests
{
    private const int Scale = 4;

    private static RasterPage Draw(string body, int size = 200)
    {
        var document = new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(size, size);
            page.Margin = 0;
            page.Content.Svg($"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {size} {size}" width="{size}" height="{size}">{body}</svg>""", ImageFit.Stretch);
        });
        return RenderingTestSupport.Render(document, 0, size * Scale, size * Scale);
    }

    /// <summary>The color at a point given in drawing units (the pixel whose center is nearest).</summary>
    private static (int R, int G, int B) At(RasterPage page, double x, double y) => page.Pixel((int)(x * Scale), (int)(y * Scale));

    private static void AssertColor(RasterPage page, double x, double y, string hex, int tolerance = 3)
    {
        var expected = Color.FromHex(hex);
        var (r, g, b) = At(page, x, y);
        Assert.True(Math.Abs(r - expected.R) <= tolerance && Math.Abs(g - expected.G) <= tolerance && Math.Abs(b - expected.B) <= tolerance,
            $"At ({x}, {y}): expected {hex}, found #{r:X2}{g:X2}{b:X2}.");
    }

    [Fact]
    public void Fill_rules_nonzero_and_even_odd()
    {
        // Two nested squares drawn in the same direction: nonzero fills the middle, even-odd leaves a hole.
        const string squares = "M{0} 20 h80 v80 h-80 z M{1} 40 h40 v40 h-40 z";
        var page = Draw($"""
            <path d="{string.Format(squares, 10, 30)}" fill="#cc0000"/>
            <path d="{string.Format(squares, 110, 130)}" fill="#0000cc" fill-rule="evenodd"/>
            """);
        AssertColor(page, 15, 60, "#cc0000");
        AssertColor(page, 50, 60, "#cc0000");
        AssertColor(page, 115, 60, "#0000cc");
        AssertColor(page, 150, 60, "#ffffff");
        AssertColor(page, 100, 60, "#ffffff");
    }

    [Fact]
    public void Edges_are_anti_aliased_by_exact_coverage()
    {
        // A square whose sides fall at quarter and half pixels: 100.125 units = pixel 400.5.
        var page = Draw("""<rect x="50.125" y="50.25" width="50" height="50" fill="#000000"/>""");
        Assert.Equal(128, page.Pixel(200, 300).R, 2.0);  // left side covers half of pixel 200 (50.125 × 4 = 200.5)
        Assert.Equal(255, page.Pixel(199, 300).R);
        Assert.Equal(0, page.Pixel(201, 300).R);
        Assert.Equal(0, page.Pixel(300, 201).R);         // top side on a pixel boundary (50.25 × 4 = 201)
        Assert.Equal(255, page.Pixel(300, 200).R);
        // The diagonal of a triangle: coverage rises steadily across the edge, half on it.
        var triangle = Draw("""<path d="M20 20 L120 20 L20 120 Z" fill="#000000"/>""");
        Assert.Equal(128, triangle.Pixel(279, 280).R, 6.0); // the diagonal x + y = 560 cuts this pixel in half
        Assert.Equal(0, triangle.Pixel(270, 270).R);
        Assert.Equal(255, triangle.Pixel(290, 290).R);
    }

    [Fact]
    public void Clip_paths_cut_shapes_rectangular_and_curved_and_nested()
    {
        var page = Draw("""
            <defs>
              <clipPath id="box"><rect x="20" y="20" width="60" height="60"/></clipPath>
              <clipPath id="round"><circle cx="150" cy="50" r="30"/></clipPath>
              <clipPath id="ring" clip-rule="evenodd"><path clip-rule="evenodd" d="M20 120 h80 v60 h-80 z M40 135 h40 v30 h-40 z"/></clipPath>
              <clipPath id="inner" clip-path="url(#round2)"><rect x="150" y="110" width="50" height="90"/></clipPath>
              <clipPath id="round2"><circle cx="150" cy="150" r="30"/></clipPath>
            </defs>
            <rect x="0" y="0" width="100" height="100" fill="#cc0000" clip-path="url(#box)"/>
            <rect x="100" y="0" width="100" height="100" fill="#00aa00" clip-path="url(#round)"/>
            <rect x="0" y="100" width="110" height="100" fill="#0000cc" clip-path="url(#ring)"/>
            <rect x="100" y="100" width="100" height="100" fill="#aa00aa" clip-path="url(#inner)"/>
            """);
        AssertColor(page, 50, 50, "#cc0000");
        AssertColor(page, 10, 50, "#ffffff");
        AssertColor(page, 90, 50, "#ffffff");
        AssertColor(page, 150, 50, "#00aa00");
        AssertColor(page, 150, 22, "#00aa00");
        AssertColor(page, 125, 25, "#ffffff"); // inside the bounding box of the circle, outside the circle
        AssertColor(page, 30, 150, "#0000cc");
        AssertColor(page, 60, 150, "#ffffff"); // the hole of the even-odd clip
        AssertColor(page, 165, 150, "#aa00aa");
        AssertColor(page, 140, 150, "#ffffff"); // in the circle, left of the rectangle
        AssertColor(page, 190, 150, "#ffffff"); // in the rectangle, outside the circle
        // The round clip's edge is smooth: some pixel on the circle is neither white nor fully green.
        var partial = false;
        for (var x = 510; x < 520; x++) // the circle at 45°: (128.8, 28.8) units = pixel (515, 115)
            partial |= page.Pixel(x, 115).R is > 20 and < 235;
        Assert.True(partial);
    }

    [Fact]
    public void Strokes_have_width_caps_and_joins()
    {
        var page = Draw("""
            <g fill="none" stroke="#000000" stroke-width="10">
              <line x1="30" y1="20" x2="100" y2="20"/>
              <line x1="30" y1="40" x2="100" y2="40" stroke-linecap="square"/>
              <line x1="30" y1="60" x2="100" y2="60" stroke-linecap="round"/>
              <polyline points="20,150 60,90 100,150" stroke-linejoin="miter"/>
              <polyline points="110,150 150,90 190,150" stroke-linejoin="bevel"/>
              <path d="M130 30 L170 30 L170 70" stroke-linejoin="round"/>
            </g>
            """);
        AssertColor(page, 65, 16, "#000000");
        AssertColor(page, 65, 24, "#000000");
        AssertColor(page, 65, 26.5, "#ffffff");
        AssertColor(page, 27, 20, "#ffffff");   // butt: ends at the end point
        AssertColor(page, 27, 40, "#000000");   // square: half a width further
        AssertColor(page, 27, 44, "#000000");
        AssertColor(page, 27, 60, "#000000");   // round: further on the axis…
        AssertColor(page, 26.2, 64.2, "#ffffff"); // …but not in the corner of the square
        AssertColor(page, 104, 60, "#000000");
        AssertColor(page, 60, 84, "#000000");   // the miter tip above the corner (60, 90)
        AssertColor(page, 150, 84, "#ffffff");  // bevel: cut off
        AssertColor(page, 150, 92, "#000000");
        AssertColor(page, 173, 27, "#000000");  // round join fills the outer corner near the vertex…
        AssertColor(page, 174.4, 25.6, "#ffffff"); // …but not the square corner
        AssertColor(page, 140, 50, "#ffffff");  // an open path is not filled
    }

    [Fact]
    public void Dashes_follow_the_pattern_and_offset_also_around_curves()
    {
        var page = Draw("""
            <g fill="none" stroke="#000000" stroke-width="6">
              <line x1="20" y1="20" x2="180" y2="20" stroke-dasharray="20 10"/>
              <line x1="20" y1="40" x2="180" y2="40" stroke-dasharray="20 10" stroke-dashoffset="15"/>
              <line x1="20" y1="60" x2="180" y2="60" stroke-dasharray="10"/>
              <line x1="20" y1="80" x2="180" y2="80" stroke-dasharray="0 12" stroke-linecap="round"/>
              <circle cx="100" cy="140" r="40" stroke-dasharray="15.708 15.708"/>
            </g>
            """);
        AssertColor(page, 30, 20, "#000000");
        AssertColor(page, 45, 20, "#ffffff");
        AssertColor(page, 60, 20, "#000000");
        AssertColor(page, 22, 40, "#000000");   // 15 into the pattern: 5 of dash left
        AssertColor(page, 30, 40, "#ffffff");
        AssertColor(page, 40, 40, "#000000");
        AssertColor(page, 25, 60, "#000000");   // an odd list repeats: 10 on, 10 off
        AssertColor(page, 35, 60, "#ffffff");
        AssertColor(page, 20, 80, "#000000");   // zero-length dashes with round caps are dots
        AssertColor(page, 26, 80, "#ffffff");
        AssertColor(page, 32, 80, "#000000");
        // The circle (circumference 251.33) has 8 dashes of 1/16 turn, starting at 3 o'clock, running clockwise.
        AssertColor(page, 100 + 40 * Math.Cos(0.2), 140 + 40 * Math.Sin(0.2), "#000000");
        AssertColor(page, 100 + 40 * Math.Cos(0.6), 140 + 40 * Math.Sin(0.6), "#ffffff");
        AssertColor(page, 100 + 40 * Math.Cos(0.98), 140 + 40 * Math.Sin(0.98), "#000000");
    }

    [Fact]
    public void Gradients_linear_radial_with_stops_and_extension()
    {
        var page = Draw("""
            <defs>
              <linearGradient id="l" gradientUnits="userSpaceOnUse" x1="40" y1="0" x2="160" y2="0">
                <stop offset="0" stop-color="#ff0000"/><stop offset="0.5" stop-color="#00ff00"/><stop offset="1" stop-color="#0000ff"/>
              </linearGradient>
              <radialGradient id="r" gradientUnits="userSpaceOnUse" cx="100" cy="150" r="40">
                <stop offset="0" stop-color="#ffffff"/><stop offset="1" stop-color="#000000"/>
              </radialGradient>
            </defs>
            <rect x="0" y="10" width="200" height="60" fill="url(#l)"/>
            <rect x="20" y="100" width="160" height="100" fill="url(#r)"/>
            """);
        AssertColor(page, 10, 40, "#ff0000");            // before the start: extended
        AssertColor(page, 40.2, 40, "#ff0000", 6);
        AssertColor(page, 70, 40, "#808000", 4);         // halfway to the middle stop
        AssertColor(page, 100, 40, "#00ff00", 6);
        AssertColor(page, 130, 40, "#008080", 4);
        AssertColor(page, 190, 40, "#0000ff");
        AssertColor(page, 100, 5, "#ffffff");            // outside the shape
        AssertColor(page, 100.1, 150.1, "#ffffff", 6);   // center
        AssertColor(page, 120, 150, "#808080", 4);       // half the radius
        AssertColor(page, 100, 130, "#808080", 4);
        AssertColor(page, 150, 150, "#000000");          // beyond the radius: extended
        AssertColor(page, 30, 110, "#000000");
    }

    [Fact]
    public void Transparency_blends_over_what_is_below()
    {
        var page = Draw("""
            <rect x="0" y="0" width="100" height="200" fill="#0000ff"/>
            <rect x="20" y="20" width="160" height="60" fill="#ff0000" fill-opacity="0.5"/>
            <line x1="20" y1="120" x2="180" y2="120" stroke="#000000" stroke-width="20" stroke-opacity="0.25"/>
            <g opacity="0.5"><rect x="20" y="150" width="160" height="30" fill="#00ff00"/></g>
            """);
        AssertColor(page, 50, 50, "#800080", 2);   // half red over blue
        AssertColor(page, 150, 50, "#ff8080", 2);  // half red over white
        AssertColor(page, 50, 120, "#0000bf", 2);  // a quarter black over blue
        AssertColor(page, 150, 120, "#bfbfbf", 2);
        AssertColor(page, 150, 165, "#80ff80", 2);
        AssertColor(page, 50, 100, "#0000ff");
    }

    [Fact]
    public void Images_are_drawn_scaled_rotated_and_with_alpha()
    {
        // 4 quadrants: red, green / blue, transparent (64 × 64, RGBA).
        var png = BlitzPdf.Samples.TestPng.Encode(new BlitzPdf.Samples.TestPng.Spec(6, 8, Size: 64)
        {
            Pixel = q => q switch { 0 => [255, 0, 0, 255], 1 => [0, 255, 0, 255], 2 => [0, 0, 255, 255], _ => [0, 0, 0, 0] },
        });
        var uri = "data:image/png;base64," + Convert.ToBase64String(png);
        var page = Draw($"""
            <rect x="0" y="0" width="200" height="200" fill="#ffff00"/>
            <image x="10" y="10" width="80" height="80" href="{uri}"/>
            <image x="110" y="10" width="80" height="40" preserveAspectRatio="none" href="{uri}" opacity="0.5"/>
            <image x="60" y="110" width="80" height="80" href="{uri}" transform="rotate(90 100 150)"/>
            """);
        AssertColor(page, 30, 30, "#ff0000");
        AssertColor(page, 70, 30, "#00ff00");
        AssertColor(page, 30, 70, "#0000ff");
        AssertColor(page, 70, 70, "#ffff00");      // the transparent quadrant shows the yellow below
        AssertColor(page, 5, 30, "#ffff00");
        AssertColor(page, 130, 20, "#ff8000", 2);  // stretched, half transparent red over yellow
        AssertColor(page, 170, 40, "#ffff00");
        // Rotated a quarter turn clockwise about the center: red moves to the top right, blue to the top left.
        AssertColor(page, 120, 130, "#ff0000");
        AssertColor(page, 80, 130, "#0000ff");
        AssertColor(page, 120, 170, "#00ff00");
        AssertColor(page, 80, 170, "#ffff00");
        // The seam between two quadrants is interpolated, not a hard step (an 64 px image over 320 pixels).
        var (r, g, _) = page.Pixel(50 * Scale, 30 * Scale);
        Assert.True(r is > 40 and < 215 && g is > 40 and < 215, $"The seam is blended: {r}, {g}.");
    }

    [Fact]
    public void Indexed_gray_and_sixteen_bit_png_images_are_decoded()
    {
        (int ColorType, int Bits, byte[]? Palette, byte[]? Transparency, Func<int, int[]> Pixel, string[] Expected)[] cases =
        [
            (0, 8, null, null, q => [q * 80], ["#000000", "#505050", "#a0a0a0", "#f0f0f0"]),
            (0, 1, null, null, q => [q & 1], ["#000000", "#ffffff", "#000000", "#ffffff"]),
            (0, 4, null, null, q => [q * 5], ["#000000", "#555555", "#aaaaaa", "#ffffff"]),
            (2, 16, null, null, q => [q * 0x5500, 0x8000, 0xFF00], ["#0080ff", "#5580ff", "#aa80ff", "#ff80ff"]),
            (3, 2, [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0], null, q => [q], ["#ff0000", "#00ff00", "#0000ff", "#ffff00"]),
            (3, 8, [255, 0, 0, 0, 255, 0, 0, 0, 255, 9, 9, 9], [255, 255, 255, 0], q => [q], ["#ff0000", "#00ff00", "#0000ff", "#808080"]),
            (4, 8, null, null, q => [200, q == 3 ? 0 : 255], ["#c8c8c8", "#c8c8c8", "#c8c8c8", "#808080"]),
            (2, 8, null, [0, 10, 0, 20, 0, 30], q => q == 3 ? [10, 20, 30] : [q * 100, 50, 60], ["#00323c", "#64323c", "#c8323c", "#808080"]),
        ];
        foreach (var interlace in new[] { false, true })
        {
            foreach (var c in cases)
            {
                var png = BlitzPdf.Samples.TestPng.Encode(new BlitzPdf.Samples.TestPng.Spec(c.ColorType, c.Bits, interlace, Size: 16)
                {
                    Palette = c.Palette,
                    Transparency = c.Transparency,
                    Pixel = c.Pixel,
                });
                var image = Image.FromBytes(png);
                var document = new PdfDocument().AddPage(page =>
                {
                    page.Size = new PageSize(64, 64);
                    page.Margin = 0;
                    page.Background = Color.FromHex("#808080");
                    page.Content.Image(image);
                });
                var page = RenderingTestSupport.Render(document, 0, 64, 64);
                var name = $"color type {c.ColorType}, {c.Bits} bits{(interlace ? ", interlaced" : "")}";
                for (var q = 0; q < 4; q++)
                {
                    var (r, g, b) = page.Pixel(q % 2 == 0 ? 12 : 52, q < 2 ? 12 : 52);
                    var expected = Color.FromHex(c.Expected[q]);
                    Assert.True(Math.Abs(r - expected.R) <= 1 && Math.Abs(g - expected.G) <= 1 && Math.Abs(b - expected.B) <= 1,
                        $"{name}, quadrant {q}: expected {c.Expected[q]}, found #{r:X2}{g:X2}{b:X2}.");
                }
                // The decoded pixels agree with what PDFium shows for the same image in a PDF.
                var pdfium = PdfRasterizer.Render(document.ToArray(), 0, 1.0);
                var difference = RenderingTestSupport.Difference(pdfium, RenderingTestSupport.Render(document, 0, pdfium.Width, pdfium.Height));
                // (PDFium enlarges an image without smoothing, BlitzPdf interpolates: the seams between the quadrants differ.)
                Assert.True(difference.WorstBlock <= 24, $"{name}: differs from PDFium ({difference}).");
            }
        }
    }

    [Fact]
    public void A_large_image_drawn_small_is_averaged_not_sampled()
    {
        // A checkerboard of single pixels becomes even gray when shrunk 16 times, whichever pixels the samples hit.
        const int size = 256;
        var pixels = new uint[size * size];
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                pixels[y * size + x] = ((x ^ y) & 1) == 0 ? 0xFF000000u : 0xFFFFFFFFu;
        var image = Image.FromBytes(PngEncoder.Encode(pixels, size, size, alpha: false));
        var document = new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(16, 16);
            page.Margin = 0;
            page.Content.Image(image);
        });
        var page = RenderingTestSupport.Render(document, 0, 16, 16);
        for (var y = 1; y < 15; y++)
            for (var x = 1; x < 15; x++)
                Assert.InRange(page.Pixel(x, y).R, 118, 138);
    }
}
