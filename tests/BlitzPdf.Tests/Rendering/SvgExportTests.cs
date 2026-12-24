using System.Xml.Linq;
using BlitzPdf.Images;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Rendering;

/// <summary>SVG export: well-formed standalone documents with the expected elements, that draw what the PDF draws.</summary>
public sealed class SvgExportTests(ITestOutputHelper output)
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";

    private static XElement Parse(string svg)
    {
        var root = XDocument.Parse(svg).Root!;
        Assert.Equal(Svg + "svg", root.Name);
        // Every reference resolves inside the file: it is standalone.
        var ids = root.Descendants().Select(e => (string?)e.Attribute("id")).Where(id => id is not null).ToHashSet();
        Assert.Equal(ids.Count, root.Descendants().Count(e => e.Attribute("id") is not null));
        foreach (var use in root.Descendants(Svg + "use"))
            Assert.Contains(((string)use.Attribute(XLink + "href")!)[1..], ids);
        foreach (var element in root.Descendants())
        {
            foreach (var name in new[] { "clip-path", "fill" })
            {
                if ((string?)element.Attribute(name) is { } value && value.StartsWith("url(#", StringComparison.Ordinal))
                    Assert.Contains(value[5..^1], ids);
            }
        }
        return root;
    }

    [Fact]
    public void Text_becomes_glyph_outlines_defined_once_and_used_per_glyph()
    {
        var document = new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(300, 120);
            page.Margin = 20;
            page.Content.Column(col =>
            {
                col.Item().Text("Hello, hello SVG", s => s.WithSize(18));
                col.Item().Text("Bold lot", s => s.Bold().WithColor("#C0392B"));
            });
        });
        var svg = Assert.Single(document.ToSvg());
        var root = Parse(svg);
        Assert.Equal("0 0 300 120", (string)root.Attribute("viewBox")!);
        Assert.Equal("300pt", (string)root.Attribute("width")!);
        Assert.DoesNotContain("<text", svg);
        Assert.DoesNotContain("font-family", svg);

        // One <use> per visible glyph (spaces have no outline), one definition per distinct glyph and font.
        var uses = root.Descendants(Svg + "use").ToList();
        Assert.Equal("Hello,helloSVG".Length + "Boldlot".Length, uses.Count);
        var glyphs = root.Element(Svg + "defs")!.Elements(Svg + "path").ToList();
        Assert.Equal("Helo,hSVG".Length + "Boldt".Length, glyphs.Count);
        Assert.All(glyphs, g => Assert.StartsWith("M", (string)g.Attribute("d")!));

        // Two runs: each a group with the transformation from font units and the fill color.
        var runs = root.Elements(Svg + "g").ToList();
        Assert.Equal(2, runs.Count);
        Assert.StartsWith("matrix(0.009 0 0 -0.009 20 ", (string)runs[0].Attribute("transform")!); // 18 pt / 2000 units, y flipped
        Assert.Null(runs[0].Attribute("fill"));                                                     // black is SVG's default
        Assert.Equal("#c0392b", (string)runs[1].Attribute("fill")!);
        // Glyphs advance along x in font units: strictly increasing within a run.
        var xs = runs[0].Elements(Svg + "use").Select(u => (double?)u.Attribute("x") ?? 0).ToList();
        Assert.Equal(xs.OrderBy(x => x), xs);
        Assert.True(xs[^1] > 10000);
    }

    [Fact]
    public void Shapes_clips_gradients_dashes_and_opacity_are_written_as_svg()
    {
        var svg = Assert.Single(RasterComparisonTests.SvgDocument().ToSvg());
        var root = Parse(svg);
        Assert.Equal(2, root.Descendants(Svg + "radialGradient").Count()); // one in features.svg, one in the second drawing
        Assert.True(root.Descendants(Svg + "linearGradient").Count() >= 2);
        Assert.All(root.Descendants(Svg + "linearGradient").Concat(root.Descendants(Svg + "radialGradient")), g =>
        {
            Assert.Equal("userSpaceOnUse", (string)g.Attribute("gradientUnits")!);
            Assert.True(g.Elements(Svg + "stop").Count() >= 2);
        });
        var clips = root.Descendants(Svg + "clipPath").ToList();
        Assert.True(clips.Count >= 6);
        // Every clip is applied by exactly one group, and groups nest (a clip inside a clip intersects).
        var clipped = root.Descendants(Svg + "g").Where(g => g.Attribute("clip-path") is not null).ToList();
        Assert.Equal(clips.Count, clipped.Count);
        Assert.Contains(clipped, g => g.Ancestors(Svg + "g").Any(a => a.Attribute("clip-path") is not null));

        Assert.Contains(root.Descendants(Svg + "path"), p => (string?)p.Attribute("stroke-dasharray") == "12 7" && (string?)p.Attribute("stroke-linecap") == "round");
        Assert.Contains(root.Descendants(Svg + "path"), p => (string?)p.Attribute("fill-rule") == "evenodd" && (string?)p.Attribute("stroke-linejoin") == "round");
        Assert.Contains(root.Descendants(), e => (string?)e.Attribute("fill-opacity") == "0.35");
        Assert.Contains(root.Descendants(Svg + "path"), p => ((string)p.Attribute("d")!).Contains('C'));
        Assert.DoesNotContain("NaN", svg);
    }

    [Fact]
    public void Images_are_embedded_once_per_page_as_data_uris()
    {
        var logo = Image.FromBytes(SampleImages.Logo());
        var document = new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(200, 200);
            page.Margin = 10;
            page.Content.Column(col =>
            {
                col.Item().Width(60).Image(logo);
                col.Item().Width(30).Image(logo);
                col.Item().Width(40).Image(Image.FromFile(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg")));
            });
        });
        var root = Parse(Assert.Single(document.ToSvg()));
        var images = root.Descendants(Svg + "image").ToList();
        Assert.Equal(2, images.Count);
        Assert.Equal(3, root.Descendants(Svg + "use").Count());
        var png = images.Single(i => ((string)i.Attribute(XLink + "href")!).StartsWith("data:image/png;base64,", StringComparison.Ordinal));
        Assert.Equal(SampleImages.Logo(), Convert.FromBase64String(((string)png.Attribute(XLink + "href")!)["data:image/png;base64,".Length..]));
        Assert.Equal(("64", "64"), ((string)png.Attribute("width")!, (string)png.Attribute("height")!));
        var jpeg = images.Single(i => i != png);
        Assert.StartsWith("data:image/jpeg;base64,", (string)jpeg.Attribute(XLink + "href")!);
        Assert.Equal(("64", "48"), ((string)jpeg.Attribute("width")!, (string)jpeg.Attribute("height")!));
        // 60 pt wide from a 64 px image at (10, 10): pixels → page.
        var first = root.Descendants(Svg + "use").First();
        Assert.Equal("matrix(0.9375 0 0 0.9375 10 10)", (string)first.Attribute("transform")!);
    }

    [Fact]
    public void Every_page_of_the_samples_is_a_standalone_svg()
    {
        var documents = new (string Name, PdfDocument Document)[]
        {
            ("invoice", InvoiceDocument.Create(SampleData.Invoice(), Image.FromBytes(SampleImages.Logo()))),
            ("report", ReportDocument.Create(SampleData.Report(3), Image.FromBytes(SampleImages.Figure()))),
            ("charts", RasterComparisonTests.ChartsDocument()),
            ("codes", RasterComparisonTests.CodesDocument()),
            ("cff", RasterComparisonTests.CffDocument()),
        };
        foreach (var (name, document) in documents)
        {
            var pages = document.ToSvg();
            Assert.Equal(PdfRasterizer.PageCount(document.ToArray()), pages.Count);
            var streamed = document.EnumerateSvg().ToList();
            Assert.Equal(pages, streamed);
            foreach (var svg in pages)
            {
                var root = Parse(svg);
                Assert.True(root.Descendants(Svg + "use").Any());
                Assert.DoesNotContain(root.Descendants(), e => e.Name.LocalName is "text" or "font" or "script" or "foreignObject");
            }
            output.WriteLine($"{name}: {pages.Count} pages, {pages.Sum(p => p.Length) / pages.Count / 1024} KB/page");
        }
    }

    private static PdfDocument MixedDocument()
    {
        var logo = Image.FromBytes(SampleImages.Logo());
        return new PdfDocument().AddPage(page =>
        {
            page.Size = new PageSize(400, 420);
            page.Margin = 20;
            page.Background = Color.FromHex("#FAFAF5");
            page.Header.PaddingBottom(8).Row(row =>
            {
                row.Constant(40).Image(logo);
                row.Constant(10).Empty();
                row.Relative().Text("Round trip", s => s.WithSize(24).Bold().WithColor("#1F4E79"));
            });
            page.Content.Column(col =>
            {
                col.Spacing = 8;
                col.Item().Text("Text as outlines: regular, ", s => s.WithSize(12));
                col.Item().Text("italic, kerned AVATAR To Ty, underlined", s => s.WithSize(16).Italicized().Underlined());
                col.Item().Table(t =>
                {
                    t.Columns("30", "2*", "*");
                    t.Header("#", "Description", "Amount");
                    t.Row("1", "Service", "100.00");
                    t.Row("2", "Support", "42.50");
                });
                col.Item().Row(row =>
                {
                    row.Spacing = 16;
                    row.Constant(90).QrCode("https://example.org/round-trip");
                    row.Relative().Background(Color.FromHex("#E8F0E8")).Border(1, Color.FromHex("#2E5E4E")).Padding(8)
                        .Text("A bordered box with a background.", s => s.WithSize(10));
                });
                col.Item().Svg("""
                    <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 300 60">
                      <defs>
                        <linearGradient id="g"><stop offset="0" stop-color="#e15759"/><stop offset="1" stop-color="#4e79a7"/></linearGradient>
                        <clipPath id="c"><ellipse cx="230" cy="30" rx="60" ry="25"/></clipPath>
                      </defs>
                      <rect x="5" y="5" width="140" height="50" rx="10" fill="url(#g)"/>
                      <rect x="160" y="0" width="140" height="60" fill="#59a14f" fill-opacity="0.6" clip-path="url(#c)"/>
                      <path d="M10 50 C 60 0, 100 60, 140 10" fill="none" stroke="#222" stroke-width="3" stroke-dasharray="8 4" stroke-linecap="round"/>
                    </svg>
                    """);
            });
        });
    }

    /// <summary>
    /// The exported SVG read back by BlitzPdf's own SVG reader and drawn into a PDF looks like the original page in
    /// PDFium: the export is not only well-formed but says the same thing (text outlines, clips, gradients, images).
    /// </summary>
    [Theory]
    [InlineData("mixed")]
    [InlineData("shapes")]
    [InlineData("cff")]
    public void Exported_svg_draws_the_same_page(string name)
    {
        // Font sizes here are multiples of 2 pt (Lato has 2000 units per em) and of 1 pt (Source Sans: 1000): reading
        // an SVG back into a PDF writes transformations with three decimals, and 9.5 pt / 2000 does not survive that.
        var document = name switch
        {
            "mixed" => MixedDocument(),
            "shapes" => RasterComparisonTests.ShapesDocument(),
            _ => RasterComparisonTests.CffDocument(),
        };
        var original = document.ToArray();
        var pages = document.ToSvg();
        for (var i = 0; i < pages.Count; i++)
        {
            var image = SvgImage.Parse(pages[i]);
            var copy = new PdfDocument().AddPage(page =>
            {
                page.Size = new PageSize(image.Width, image.Height);
                page.Margin = 0;
                page.Content.Svg(image, ImageFit.Stretch);
            }).ToArray();
            var expected = PdfRasterizer.Render(original, i, 2.0);
            var actual = PdfRasterizer.Render(copy, 0, 2.0);
            var difference = RenderingTestSupport.Difference(expected, actual);
            output.WriteLine($"{name} page {i + 1}: {difference}");
            if (Environment.GetEnvironmentVariable("BLITZPDF_DUMP") is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
                expected.SavePng(Path.Combine(folder, $"svg-{name}-{i + 1}-original.png"));
                actual.SavePng(Path.Combine(folder, $"svg-{name}-{i + 1}-roundtrip.png"));
                File.WriteAllText(Path.Combine(folder, $"svg-{name}-{i + 1}.svg"), pages[i]);
            }
            Assert.True(difference.WorstBlock <= 18 && difference.MeanAbsolute <= 3, $"{name} page {i + 1}: {difference}");
        }
    }
}
