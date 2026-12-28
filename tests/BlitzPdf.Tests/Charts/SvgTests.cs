using System.Text;
using System.Text.RegularExpressions;
using BlitzPdf.Fonts;
using BlitzPdf.Images;
using BlitzPdf.Svg;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Charts;

public sealed partial class SvgTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TestSvg", name);

    /// <summary>A page exactly the size of the SVG (no margin).</summary>
    private static byte[] Page(SvgImage svg, Action<Box>? box = null, FontLibrary? fonts = null) =>
        new PdfDocument { Fonts = fonts ?? FontLibrary.Default }.AddPage(page =>
        {
            page.Size = new PageSize(svg.Width, svg.Height);
            page.Margin = 0;
            box?.Invoke(page.Content);
            page.Content.Svg(svg);
        }).ToArray();

    private static byte[] Page(string markup) => Page(SvgImage.Parse(markup));

    private static string Wrap(string content, int width = 100, int height = 100) =>
        $"""<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}">{content}</svg>""";

    /// <summary>All content of the PDF (pages and forms), decompressed.</summary>
    private static string Content(byte[] pdf)
    {
        var s = PdfStructure.Parse(pdf);
        var text = new StringBuilder();
        foreach (var n in s.FindObjects("/Length"))
        {
            try { text.AppendLine(s.StreamText(n)); }
            catch (Exception) { /* not a text stream */ }
        }
        return text.ToString();
    }

    private static (int R, int G, int B) At(byte[] pdf, double xPt, double yPt, double scale = 2)
    {
        var page = PdfRasterizer.Render(pdf, 0, scale);
        return page.Pixel((int)(xPt * scale), (int)(yPt * scale));
    }

    private static bool Near((int R, int G, int B) pixel, string hex, int tolerance = 40)
    {
        var c = Color.FromHex(hex);
        return Math.Abs(pixel.R - c.R) + Math.Abs(pixel.G - c.G) + Math.Abs(pixel.B - c.B) <= tolerance;
    }

    // ---- Geometry and values ---------------------------------------------------------------------------

    [Theory]
    [InlineData("M10 20 L30 40", "M10,20 L30,40")]
    [InlineData("m10 20 l5 5 h10 v-5 z", "M10,20 L15,25 L25,25 L25,20 Z")]
    [InlineData("M0 0 10 10 20 0", "M0,0 L10,10 L20,0")]                       // implicit line-to after a move
    [InlineData("M1-2-3.5.5", "M1,-2 L-3.5,0.5")]                              // separators omitted
    [InlineData("M0 0L1e1 2E-1", "M0,0 L10,0.2")]
    [InlineData("M0 0 L10 10 X 5 5 L20 20", "M0,0 L10,10")]                    // an error ends the path
    [InlineData("L10 10", "M0,0 L10,10")]
    [InlineData("M0 0 Q10 0 10 10", "M0,0 C6.667,0 10,3.333 10,10")]
    [InlineData("M0 0 Z L5 5", "M0,0 Z M0,0 L5,5")]
    public void Path_data_is_parsed(string data, string expected)
    {
        Assert.Equal(expected, Describe(SvgPath.Parse(data)));
    }

    [Fact]
    public void Arcs_become_curves_that_end_on_the_endpoint()
    {
        var p = SvgPath.Parse("M0 0 a10 10 0 00 20 0 A5 5 0 1 1 30 0");
        Assert.Equal(SvgPath.Cubic, p.Ops[1]);
        Assert.EndsWith("C", string.Concat(p.Ops.Select(o => "MLCZ"[o]))[..^0]);
        var coords = p.Coords;
        Assert.Equal(30, coords[^2], 6);
        Assert.Equal(0, coords[^1], 6);
        // Sweep 0 turns counter-clockwise on screen: the first half circle (radius 10) bulges down to y = 10;
        // the second (radius 5, sweep 1) turns clockwise, over the top to y = -5.
        var bounds = p.Bounds();
        Assert.Equal(-5, bounds.Y, 3);
        Assert.Equal(15, bounds.Height, 3);
        // Zero radii draw a straight line.
        Assert.Equal("M0,0 L10,0", Describe(SvgPath.Parse("M0 0 A0 5 0 0 1 10 0")));
    }

    private static string Describe(SvgPath path)
    {
        var parts = new List<string>();
        var c = 0;
        string N(double v) => Math.Round(v, 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var op in path.Ops)
        {
            switch (op)
            {
                case SvgPath.Move: parts.Add($"M{N(path.Coords[c])},{N(path.Coords[c + 1])}"); c += 2; break;
                case SvgPath.Line: parts.Add($"L{N(path.Coords[c])},{N(path.Coords[c + 1])}"); c += 2; break;
                case SvgPath.Cubic: parts.Add($"C{N(path.Coords[c])},{N(path.Coords[c + 1])} {N(path.Coords[c + 2])},{N(path.Coords[c + 3])} {N(path.Coords[c + 4])},{N(path.Coords[c + 5])}"); c += 6; break;
                default: parts.Add("Z"); break;
            }
        }
        return string.Join(' ', parts);
    }

    [Theory]
    [InlineData("translate(10 20)", 1, 0, 0, 1, 10, 20)]
    [InlineData("translate(10)", 1, 0, 0, 1, 10, 0)]
    [InlineData("scale(2)", 2, 0, 0, 2, 0, 0)]
    [InlineData("matrix(1,2,3,4,5,6)", 1, 2, 3, 4, 5, 6)]
    [InlineData("translate(10,0) scale(2,3)", 2, 0, 0, 3, 10, 0)]
    [InlineData("rotate(90 10 10)", 0, 1, -1, 0, 20, 0)]
    [InlineData("skewX(45)", 1, 0, 1, 1, 0, 0)]
    [InlineData("translate(5 5) bogus(1)", 1, 0, 0, 1, 0, 0)]
    public void Transforms_are_parsed(string text, double a, double b, double c, double d, double e, double f)
    {
        var m = SvgValues.Transform(text);
        double[] actual = [m.A, m.B, m.C, m.D, m.E, m.F];
        double[] expected = [a, b, c, d, e, f];
        for (var i = 0; i < 6; i++)
            Assert.Equal(expected[i], actual[i], 6);
    }

    [Theory]
    [InlineData("#F80", 255, 136, 0, 1)]
    [InlineData("#ff8800", 255, 136, 0, 1)]
    [InlineData("#ff880080", 255, 136, 0, 0.502)]
    [InlineData("rgb(255, 136, 0)", 255, 136, 0, 1)]
    [InlineData("rgba(100%, 0%, 50%, 0.25)", 255, 0, 128, 0.25)]
    [InlineData("rgb(10 20 30 / 50%)", 10, 20, 30, 0.5)]
    [InlineData("hsl(120, 100%, 25%)", 0, 128, 0, 1)]
    [InlineData("RebeccaPurple", 102, 51, 153, 1)]
    [InlineData("transparent", 0, 0, 0, 0)]
    public void Colors_are_parsed(string text, int r, int g, int b, double alpha)
    {
        var parsed = SvgValues.Color(text);
        Assert.NotNull(parsed);
        Assert.Equal(new Color((byte)r, (byte)g, (byte)b), parsed.Value.Color);
        Assert.Equal(alpha, parsed.Value.Alpha, 3);
    }

    [Theory]
    [InlineData("#12")]
    [InlineData("rgb(1,2)")]
    [InlineData("notacolor")]
    [InlineData("#GGGGGG")]
    public void Invalid_colors_are_ignored(string text) => Assert.Null(SvgValues.Color(text));

    [Theory]
    [InlineData("""width="200" height="100" """, 150, 75)]
    [InlineData("""width="2in" height="1in" """, 144, 72)]
    [InlineData("""width="100pt" height="50pt" """, 100, 50)]
    [InlineData("""width="50.8mm" height="25.4mm" """, 144, 72)]
    [InlineData("""viewBox="0 0 400 300" """, 300, 225)]
    [InlineData("""width="100%" viewBox="0 0 40 30" """, 30, 22.5)]
    [InlineData("""width="200" viewBox="0 0 40 30" """, 150, 112.5)]
    [InlineData("", 225, 112.5)]
    public void Size_comes_from_width_height_or_viewbox(string attributes, double width, double height)
    {
        var svg = SvgImage.Parse($"""<svg xmlns="http://www.w3.org/2000/svg" {attributes}><rect width="10" height="10"/></svg>""");
        Assert.Equal(width, svg.Width, 3);
        Assert.Equal(height, svg.Height, 3);
    }

    [Fact]
    public void Invalid_documents_throw_image_format_exceptions()
    {
        Assert.Throws<ImageFormatException>(() => SvgImage.Parse("not xml"));
        Assert.Throws<ImageFormatException>(() => SvgImage.Parse("<html><body/></html>"));
        Assert.Throws<ImageFormatException>(() => SvgImage.FromBytes(Encoding.UTF8.GetBytes("<svg><g></svg>")));
        Assert.Throws<ArgumentNullException>(() => SvgImage.Parse(null!));
        Assert.Throws<ImageFormatException>(() => new Box().Svg("<svg"));
    }

    // ---- Drawing -------------------------------------------------------------------------------------------

    [Fact]
    public void Feature_sample_renders_styles_gradients_clips_and_references()
    {
        var pdf = Page(SvgImage.FromFile(Fixture("features.svg")));
        // The viewBox is 400×300 px, the page 300×225 pt: user unit = 0.75 pt.
        Assert.True(Near(At(pdf, 25 * 0.75, 22 * 0.75), "#1F77B4", 60));            // top of the sky gradient
        Assert.True(At(pdf, 25 * 0.75, 75 * 0.75).B > 200 && At(pdf, 25 * 0.75, 75 * 0.75).R > 150); // lower: light blue to white
        Assert.True(Near(At(pdf, 350 * 0.75, 40 * 0.75), "#4E79A7"));             // inside the round clip
        Assert.True(Near(At(pdf, 300 * 0.75, 25 * 0.75), "#F4F6F8", 20));          // clipped away: the card shows
        Assert.True(Near(At(pdf, 310 * 0.75, 175 * 0.75), "#FFD700", 60));         // the star (#star rule: gold)
        Assert.True(Near(At(pdf, 235 * 0.75, 175 * 0.75), "#4E79A7"));             // symbol with currentColor
        Assert.True(Near(At(pdf, 270 * 0.75, 180 * 0.75), "#E15759"));             // currentColor from the use's style
        Assert.True(Near(At(pdf, 335 * 0.75, 225 * 0.75), "#7F7F7F", 30));         // group opacity 0.5 on black

        var content = Content(pdf);
        var structure = PdfStructure.Parse(pdf);
        var shadings = string.Concat(structure.FindObjects("/ShadingType").Select(structure.DictionaryOf));
        Assert.Contains("/ShadingType 2", shadings);
        Assert.Contains("/ShadingType 3", shadings);
        Assert.Contains("/FunctionType 3", shadings);                               // three stops: a stitching function
        Assert.Contains("sh", content);
        Assert.Contains("[6 3] 0 d", content);
        Assert.Contains("W n", content);

        var text = PdfRasterizer.PageText(pdf, 0);
        Assert.Contains("Gradients, curves", text);
        Assert.Contains("Arcs, clip,", text);
        Assert.Contains("dashes", text);
        Assert.Contains("half opaque", text);
    }

    [Fact]
    public void Same_gradient_is_one_shading_and_bounding_box_units_follow_the_shape()
    {
        var pdf = Page(Wrap("""
            <defs><linearGradient id="g"><stop offset="0" stop-color="red"/><stop offset="1" stop-color="blue"/></linearGradient></defs>
            <rect x="0" y="0" width="50" height="50" fill="url(#g)"/>
            <rect x="50" y="50" width="50" height="50" fill="url(#g)"/>
            """));
        Assert.Single(PdfStructure.Parse(pdf).FindObjects("/ShadingType"));
        // Each rect runs from red (left) to blue (right) on its own.
        Assert.True(At(pdf, 2 * 0.75, 25 * 0.75).R > 200);
        Assert.True(At(pdf, 48 * 0.75, 25 * 0.75).B > 200);
        Assert.True(At(pdf, 52 * 0.75, 75 * 0.75).R > 200);
        Assert.True(At(pdf, 98 * 0.75, 75 * 0.75).B > 200);
    }

    [Fact]
    public void Css_specificity_and_inheritance()
    {
        var pdf = Page(Wrap("""
            <style>rect { fill: red } .blue { fill: blue } #green { fill: green }</style>
            <g fill="yellow">
              <rect width="25" height="25"/>
              <rect class="blue" x="25" width="25" height="25"/>
              <rect class="blue" id="green" x="50" width="25" height="25"/>
              <rect class="blue" x="75" width="25" height="25" style="fill: black"/>
              <circle cx="12" cy="50" r="10"/>
              <circle cx="40" cy="50" r="10" fill="none" stroke="purple" stroke-width="4" display="none"/>
              <circle cx="70" cy="50" r="10" visibility="hidden"/>
            </g>
            """));
        Assert.True(Near(At(pdf, 10 * 0.75, 10 * 0.75), "#FF0000"));
        Assert.True(Near(At(pdf, 35 * 0.75, 10 * 0.75), "#0000FF"));
        Assert.True(Near(At(pdf, 60 * 0.75, 10 * 0.75), "#008000"));
        Assert.True(Near(At(pdf, 85 * 0.75, 10 * 0.75), "#000000"));
        Assert.True(Near(At(pdf, 12 * 0.75, 50 * 0.75), "#FFFF00"));               // inherited from the group
        Assert.True(Near(At(pdf, 40 * 0.75, 40 * 0.75), "#FFFFFF"));               // display: none
        Assert.True(Near(At(pdf, 70 * 0.75, 50 * 0.75), "#FFFFFF"));               // visibility: hidden
    }

    [Fact]
    public void Opacity_uses_graphics_states()
    {
        var pdf = Page(Wrap("""<rect width="100" height="100" fill="black" fill-opacity="0.5" stroke="red" stroke-opacity="0.25"/>"""));
        var s = PdfStructure.Parse(pdf);
        Assert.Contains("/ca 0.5/CA 0.25", string.Concat(s.FindObjects("/ExtGState").Select(s.DictionaryOf)));
        Assert.True(Near(At(pdf, 50 * 0.75, 50 * 0.75), "#808080", 30));
    }

    [Fact]
    public void Reference_cycles_and_deep_nesting_are_harmless()
    {
        var cycle = Wrap("""<g id="a"><use href="#b"/></g><g id="b"><use href="#a"/><rect width="10" height="10"/></g><use href="#c"/><use href="#missing"/>""");
        Assert.True(PdfRasterizer.Render(Page(cycle), 0).InkRatio() > 0);
        var deep = Wrap(string.Concat(Enumerable.Repeat("<g>", 400)) + """<rect width="10" height="10"/>""" + string.Concat(Enumerable.Repeat("</g>", 400)));
        _ = Page(deep); // elements beyond the depth limit are skipped
    }

    [Fact]
    public void Entities_and_external_resources_are_not_loaded()
    {
        var secret = Path.Combine(Path.GetTempPath(), $"blitzpdf-secret-{Guid.NewGuid():N}.txt");
        File.WriteAllText(secret, "SECRET");
        try
        {
            var markup = $"""
                <?xml version="1.0"?>
                <!DOCTYPE svg [<!ENTITY xxe SYSTEM "file:///{secret.Replace('\\', '/')}">]>
                <svg xmlns="http://www.w3.org/2000/svg" width="100" height="50"><text x="5" y="20">a&xxe;b</text>
                <image href="file:///{secret.Replace('\\', '/')}" width="10" height="10"/><image href="https://example.com/x.png" width="10" height="10"/></svg>
                """;
            var pdf = Page(markup);
            Assert.DoesNotContain("SECRET", PdfRasterizer.PageText(pdf, 0));
        }
        catch (ImageFormatException)
        {
            // Refusing the document is fine too.
        }
        finally
        {
            File.Delete(secret);
        }
    }

    [Fact]
    public void Embedded_png_is_drawn()
    {
        var png = Convert.ToBase64String(TestPngSquare());
        var pdf = Page(Wrap($"""<image x="10" y="10" width="80" height="80" href="data:image/png;base64,{png}"/>"""));
        Assert.True(Near(At(pdf, 50 * 0.75, 50 * 0.75), "#FF0000", 10));
        Assert.Contains("/Subtype/Image", Encoding.Latin1.GetString(pdf));
    }

    private static byte[] TestPngSquare() =>
        BlitzPdf.Samples.TestPng.Encode(new BlitzPdf.Samples.TestPng.Spec(2, 8, Size: 4) { Pixel = _ => [255, 0, 0] });

    [Theory]
    [InlineData(ImageFit.Width, "", null, 200 * 100)]               // 200 × 100 px = 150 × 75 pt; full width: 200 × 100 pt
    [InlineData(ImageFit.Height, "", 50.0, 100 * 50)]
    [InlineData(ImageFit.Area, "", 50.0, 100 * 50)]
    [InlineData(ImageFit.Stretch, "", 50.0, 100 * 50)]              // the box is 200 × 50, the drawing keeps its shape (meet)
    [InlineData(ImageFit.Stretch, "none", 50.0, 200 * 50)]          // preserveAspectRatio="none" stretches the drawing too
    public void Fit_modes_size_the_box(ImageFit fit, string preserve, double? boxHeight, double expectedInk)
    {
        var svg = SvgImage.Parse($"""<svg xmlns="http://www.w3.org/2000/svg" width="200" height="100" viewBox="0 0 200 100" preserveAspectRatio="{preserve}"><rect width="200" height="100" fill="black"/></svg>""");
        var pdf = new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(200, 300);
            page.Margin = 0;
            page.Content.Column(col =>
            {
                var item = col.Item();
                if (boxHeight is { } h)
                    item.Height(h);
                item.Svg(svg, fit);
            });
        }).ToArray();
        var raster = PdfRasterizer.Render(pdf, 0, 1);
        Assert.InRange(raster.InkRatio() * 200 * 300, expectedInk * 0.95, expectedInk * 1.05);
    }

    [Fact]
    public void Svg_on_many_pages_is_written_once()
    {
        var svg = SvgImage.FromFile(Fixture("features.svg"));
        byte[] Document(int pages) => new PdfDocument().AddPage(page =>
        {
            page.Content.Column(col =>
            {
                for (var i = 0; i < pages; i++)
                {
                    col.Item().Svg(svg);
                    if (i + 1 < pages)
                        col.Item().PageBreak();
                }
            });
        }).ToArray();
        var one = Document(1);
        var fifty = Document(50);
        Assert.Single(FormCount().Matches(Encoding.Latin1.GetString(fifty)));
        Assert.True(fifty.Length - one.Length < 49 * 600, $"49 more pages added {fifty.Length - one.Length} bytes.");
        Assert.Equal(50, PdfRasterizer.PageCount(fifty));
    }

    [GeneratedRegex("/Subtype/Form")]
    private static partial Regex FormCount();

    [Fact]
    public void Text_uses_registered_families_and_falls_back_to_the_inherited_font()
    {
        var fonts = FontLibrary.Default.Clone();
        fonts.Register(TestFiles.TestFont("NotoSans-Regular.ttf"));
        var svg = SvgImage.Parse(Wrap("""
            <text x="5" y="20" font-family="Arial, 'Noto Sans', sans-serif" font-size="12">Noto</text>
            <text x="5" y="40" font-family="Unknown" font-size="12">Fallback</text>
            """, 200, 50));
        var trace = new List<BlitzPdf.Text.TextTrace>();
        var document = new PdfDocument { Fonts = fonts }.AddPage(page => page.Content.Svg(svg));
        document.WriteTo(new MemoryStream(), trace);
        Assert.Contains(trace, t => t.Text == "Noto" && t.FontName == "NotoSans-Regular");
        Assert.Contains(trace, t => t.Text == "Fallback" && t.FontName == "Lato-Regular");
    }

    [Fact]
    public void Text_anchor_and_baselines()
    {
        var svg = SvgImage.Parse(Wrap("""
            <text x="100" y="20" text-anchor="middle" font-size="10">Mid</text>
            <text x="200" y="40" text-anchor="end" font-size="10">End</text>
            <text x="0" y="60" dominant-baseline="hanging" font-size="10">Top</text>
            """, 200, 80));
        var trace = new List<BlitzPdf.Text.TextTrace>();
        new PdfDocument().AddPage(page => { page.Size = new PageSize(150, 60); page.Margin = 0; page.Content.Svg(svg); }).WriteTo(new MemoryStream(), trace);
        var mid = trace.Single(t => t.Text == "Mid");
        var end = trace.Single(t => t.Text == "End");
        var top = trace.Single(t => t.Text == "Top");
        Assert.True(mid.X < 100 && mid.X > 80, $"Mid at {mid.X}");   // centered on 100 px (in the form's px space)
        Assert.True(end.X < 200 && end.X > 170, $"End at {end.X}");
        Assert.InRange(top.Baseline, 66, 70);                         // hanging: the text hangs below y = 60
    }

    // ---- Robustness --------------------------------------------------------------------------------------

    [Fact]
    public void Mutated_svg_never_throws_while_drawing()
    {
        string[] sources = [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "TestSvg"), "*.svg").Select(File.ReadAllText)];
        var random = new Random(2026);
        string[] junk = ["-", "e", "1e999", "NaN", "#", "url(#", "(", ")", ";", ":", "<g>", "</g>", "\"", "0", ".", "%", "deg", "A", "z", "999999999"];
        for (var round = 0; round < 150; round++)
        {
            var text = sources[round % sources.Length].ToCharArray().ToList();
            for (var m = 0; m < 20; m++)
            {
                var at = random.Next(text.Count);
                switch (random.Next(3))
                {
                    case 0: text.RemoveRange(at, Math.Min(random.Next(1, 8), text.Count - at)); break;
                    case 1: text.InsertRange(at, junk[random.Next(junk.Length)]); break;
                    default: text[at] = (char)random.Next(32, 127); break;
                }
            }
            SvgImage svg;
            try
            {
                svg = SvgImage.Parse(new string([.. text]));
            }
            catch (ImageFormatException)
            {
                continue; // broken XML is reported, which is the expected outcome
            }
            var pdf = new PdfDocument().AddPage(page => page.Content.Svg(svg, ImageFit.Area)).ToArray();
            Assert.True(PdfRasterizer.PageCount(pdf) >= 1, $"Round {round} produced no page.");
        }
    }

    // ---- Templates -------------------------------------------------------------------------------------------

    [Fact]
    public void Template_svg_matches_the_csharp_api_byte_for_byte()
    {
        var markup = Wrap("""<circle cx="50" cy="50" r="40" fill="teal"/>""");
        var file = SvgImage.FromFile(Fixture("features.svg"));
        var template = PdfTemplate.Parse("""
            <document><page size="300 400" margin="10"><content><column spacing="5">
              <svg src="TESTSVG\features.svg" />
              <svg src="{markup}" fit="area" height="60" />
            </column></content></page></document>
            """, AppContext.BaseDirectory).CreateDocument(new { markup }).ToArray();
        var code = new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(300, 400);
            page.Margin = 10;
            page.Content.Column(col =>
            {
                col.Spacing = 5;
                col.Item().Svg(file);
                col.Item().Height(60).Svg(SvgImage.Parse(markup), ImageFit.Area);
            });
        }).ToArray();
        Assert.Equal(code, template);
    }

    [Theory]
    [InlineData("""<svg />""", "requires the 'src' attribute")]
    [InlineData("""<svg src="x.svg" fit="cover" />""", "expected width, height, area or stretch")]
    public void Template_svg_errors_at_load(string xml, string message)
    {
        var e = Assert.Throws<TemplateException>(() => PdfTemplate.Parse($"<document><page><content>\n{xml}</content></page></document>", name: "t.blitzpdf.xml"));
        Assert.Contains(message, e.Message);
        Assert.Contains("t.blitzpdf.xml(2,", e.Message);
    }

    [Theory]
    [InlineData("""<svg src="no-such.svg" />""", "does not exist")]
    [InlineData("""<svg src="{bad}" />""", "not valid XML")]
    [InlineData("""<svg src="{html}" />""", "expected <svg>")]
    [InlineData("""<svg src="{number}" />""", "a value of type Int32 is not an SVG image")]
    public void Template_svg_errors_when_rendering(string xml, string message)
    {
        var data = new { bad = "<svg", html = "<html/>", number = 5 };
        var e = Assert.Throws<TemplateException>(() => PdfTemplate.Parse($"<document><page><content>\n{xml}</content></page></document>", name: "t.blitzpdf.xml").CreateDocument(data).ToArray());
        Assert.Contains(message, e.Message);
    }
}

public sealed class SvgAsImageTests
{
    [Fact]
    public void Loading_svg_as_image_points_to_svg_image()
    {
        var e = Assert.Throws<BlitzPdf.Images.ImageFormatException>(() => BlitzPdf.Images.Image.FromBytes("\uFEFF  <svg/>"u8.ToArray()));
        Assert.Contains("SvgImage", e.Message);
        var other = Assert.Throws<BlitzPdf.Images.ImageFormatException>(() => BlitzPdf.Images.Image.FromBytes([1, 2, 3, 4]));
        Assert.DoesNotContain("SvgImage", other.Message);
    }
}
