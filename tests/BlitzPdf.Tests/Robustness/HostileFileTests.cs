using System.Diagnostics;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using BlitzPdf.Fonts;
using BlitzPdf.Images;
using BlitzPdf.Images.Codecs;
using BlitzPdf.Layout;
using BlitzPdf.Operations;
using BlitzPdf.Rendering;
using BlitzPdf.Templates;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Samples;

namespace BlitzPdf.Tests.Robustness;

/// <summary>
/// Small files made to occupy a server: every one of them once took minutes, gigabytes or the whole process (a stack
/// overflow cannot be caught). Now each is refused, or drawn, within seconds.
/// </summary>
[Collection(nameof(ResourceLimitTests))]
public sealed class HostileFileTests : IDisposable
{
    private readonly long _elements = ResourceLimits.MaxSvgElements;

    public void Dispose() => ResourceLimits.MaxSvgElements = _elements;

    private static string Many(string text, int count) => new StringBuilder(text.Length * count).Insert(0, text, count).ToString();

    /// <summary>
    /// Runs on a thread with the default stack of Windows (1.5 MB; a test of its own may have more), and gives up
    /// after a minute (every case takes some seconds at most, but the computer may be busy).
    /// </summary>
    private static T Run<T>(Func<T> work, long megabytes = 1000, int stack = 1536 * 1024)
    {
        T result = default!;
        ExceptionDispatchInfo? error = null;
        long allocated = 0;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                error = ExceptionDispatchInfo.Capture(e);
            }
            allocated = GC.GetAllocatedBytesForCurrentThread();
        }, stack) { IsBackground = true };
        var watch = Stopwatch.StartNew();
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "Still busy after a minute.");
        Assert.True(allocated < megabytes << 20, $"{allocated >> 20} MB allocated in {watch.ElapsedMilliseconds} ms.");
        error?.Throw();
        return result;
    }

    // ---- SVG -----------------------------------------------------------------------------------------------

    private static string Svg(string content) => $"""<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100">{content}</svg>""";

    private static PdfDocument Document(string svg) => new PdfDocument().AddPage(p => p.Content.Svg(SvgImage.Parse(Svg(svg))));

    /// <summary>Groups that use the group before them several times.</summary>
    private static string Doubling(string first, int levels, int times)
    {
        var svg = new StringBuilder($"<defs><g id=\"l0\">{first}</g>");
        for (var i = 1; i <= levels; i++)
            svg.Append($"<g id=\"l{i}\">{Many($"<use href=\"#l{i - 1}\"/>", times)}</g>");
        return svg.Append($"</defs><use href=\"#l{levels}\"/>").ToString();
    }

    [Theory]
    [InlineData("<rect width=\"1\" height=\"1\"/>", 8, 10)]
    [InlineData("<rect width=\"1\" height=\"1\"/>", 26, 2)]
    [InlineData("", 8, 10)]
    public void Svg_that_uses_its_parts_without_end_is_refused(string first, int levels, int times)
    {
        var ex = Assert.Throws<ImageFormatException>(() => Run(() => SvgImage.Parse(Svg(Doubling(first, levels, times))), 8000));
        Assert.Contains("ResourceLimits.MaxSvgElements", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_limit_for_svg_elements_can_be_changed()
    {
        var svg = Svg(Doubling("<rect width=\"1\" height=\"1\"/>", 3, 10)); // 3,331 elements
        Assert.NotNull(SvgImage.Parse(svg));
        ResourceLimits.MaxSvgElements = 3000;
        Assert.Throws<ImageFormatException>(() => SvgImage.Parse(svg));
        ResourceLimits.MaxSvgElements = long.MaxValue;
        Assert.NotNull(SvgImage.Parse(svg));
        Assert.Throws<ArgumentOutOfRangeException>(() => ResourceLimits.MaxSvgElements = 0);
    }

    [Fact]
    public void Svg_markers_clip_paths_and_patterns_that_multiply_are_refused()
    {
        var points = Many("1,1 2,2 ", 20_000);
        Assert.Throws<ImageFormatException>(() => Run(() => Document(
            $"""
            <defs><marker id="a"><polyline points="{Many("1,1 2,2 ", 2000)}" marker-mid="url(#b)"/></marker>
            <marker id="b"><rect width="1" height="1"/></marker></defs><polyline points="{points}" marker-mid="url(#a)"/>
            """).ToArray()));

        Assert.Throws<ImageFormatException>(() => Run(() => Document(
            $"""<defs><clipPath id="c">{Many($"<path d=\"{Many("M0 0L9 9L0 9z", 1000)}\"/>", 50)}</clipPath></defs>""" +
            Many("""<g clip-path="url(#c)"><rect width="9" height="9"/></g>""", 1000)).ToArray(), 4000));
    }

    [Fact]
    public void Svg_patterns_in_patterns_are_made_once()
    {
        const int uses = 300;
        var svg = new StringBuilder("""<defs><pattern id="p0" width="1" height="1" patternUnits="userSpaceOnUse"><rect width="1" height="1"/></pattern>""");
        for (var i = 1; i < 4; i++)
            svg.Append($"""<pattern id="p{i}" width="9" height="9" patternUnits="userSpaceOnUse">{Many($"<rect width=\"9\" height=\"9\" fill=\"url(#p{i - 1})\"/>", uses)}</pattern>""");
        svg.Append("""</defs><rect width="99" height="99" fill="url(#p3)"/>""");
        Assert.NotEmpty(Run(() => Document(svg.ToString()).ToArray()));
    }

    [Fact]
    public void Svg_with_thousands_of_css_classes_or_gradient_stops_is_drawn_quickly()
    {
        var css = new StringBuilder("<style>");
        for (var i = 0; i < 8000; i++)
            css.Append($".c{i}{{fill:red}}");
        css.Append("</style>");
        for (var i = 0; i < 8000; i++)
            css.Append($"""<rect class="c{i}" width="1" height="1"/>""");
        Assert.NotEmpty(Run(() => Document(css.ToString()).ToArray(), 400));

        var stops = Many("""<stop offset="0.5" stop-color="red"/>""", 50_000);
        Assert.NotEmpty(Run(() => Document($"""<defs><linearGradient id="g">{stops}</linearGradient></defs>{Many("<rect width=\"9\" height=\"9\" fill=\"url(#g)\"/>", 100)}""").ToArray()));
    }

    [Theory]
    [InlineData("""<path d="M-1e9 5H1e9" stroke="red" stroke-dasharray="1 1"/>""", 20)]
    [InlineData("""<path d="M0 0H99" stroke="red" stroke-dasharray="0.000001 0.000001"/>""", 20)]
    [InlineData("""<defs><pattern id="p" width="0.0001" height="0.0001" patternUnits="userSpaceOnUse"><rect width="1" height="1"/></pattern></defs><rect width="99" height="99" fill="url(#p)"/>""", 1)]
    [InlineData("""<circle cx="1e8" cy="1e8" r="1.4e8" stroke="red" stroke-width="1e7"/>""", 50)]
    public void Svg_with_extreme_sizes_is_drawn_as_an_image(string content, int count) =>
        Assert.Single(Run(() => Document(Many(content, count)).ToImages(new ImageExportOptions { Dpi = 72 })));

    [Fact]
    public void Svg_reads_images_only_in_its_own_folder()
    {
        var folder = Directory.CreateTempSubdirectory("blitzpdf-svg-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "a", "b"));
            Directory.CreateDirectory(Path.Combine(folder, "ab"));
            foreach (var place in new[] { "secret.png", "a/own.png", "a/b/below.png", "ab/similar.png" })
                File.WriteAllBytes(Path.Combine(folder, place), SampleImages.Logo());
            foreach (var (href, found) in new[] { ("own.png", true), ("b/below.png", true), ("b/../own.png", true), ("../secret.png", false), ("..\\secret.png", false), ("../ab/similar.png", false) })
            {
                var file = Path.Combine(folder, "a", "x.svg");
                File.WriteAllText(file, Svg($"""<image href="{href}" width="9" height="9"/>"""));
                var pdf = Encoding.Latin1.GetString(new PdfDocument().AddPage(p => p.Content.Svg(SvgImage.FromFile(file))).ToArray());
                Assert.Equal(found, pdf.Contains("/Subtype/Image", StringComparison.Ordinal) || pdf.Contains("/Subtype /Image", StringComparison.Ordinal));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // ---- PDF -----------------------------------------------------------------------------------------------

    /// <summary>A file with one page and <paramref name="count"/> objects that the catalog refers to; without cross-reference data.</summary>
    private static byte[] Pdf(int count, Func<int, string> body, string end = "")
    {
        var pdf = new StringBuilder("%PDF-1.7\n1 0 obj<</Type/Catalog/Pages 2 0 R/X[");
        for (var i = 0; i < count; i++)
            pdf.Append($"{i + 10} 0 R ");
        pdf.Append("]>>endobj\n2 0 obj<</Type/Pages/Count 1/Kids[3 0 R]>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 9 9]>>endobj\n");
        for (var i = 0; i < count; i++)
            pdf.Append($"{i + 10} 0 obj{body(i)}\n");
        return Encoding.Latin1.GetBytes(pdf.Append(end).Append("\ntrailer<</Root 1 0 R>>\n").ToString());
    }

    [Theory]
    [InlineData("<<>>stream\nx", "")] // to the end of the file
    [InlineData("<<>>stream\nx", "endobj")]
    [InlineData("<<>>stream\nx", "endstream endobj")]
    [InlineData("(", "")]
    [InlineData("<<>>stream\nx (", "endstream")]
    public void Pdf_whose_objects_all_reach_to_the_end_is_refused(string body, string end)
    {
        var data = Pdf(100_000, _ => body, end);
        var ex = Record.Exception(() => Run(() => PdfOperation.Load(data).ToArray()));
        if (ex is not null)
            Assert.IsAssignableFrom<PdfOperationException>(ex);
    }

    [Fact]
    public void Pdf_with_right_lengths_that_overlap_is_refused()
    {
        const int count = 5000;
        // Every length is right: an "endstream" follows there. All streams end at the end of the file.
        var filler = new string('x', 500_000);
        var sample = Pdf(count, _ => "<</Length 0000000>>stream\nx", filler + "\nendstream endobj");
        var text = Encoding.Latin1.GetString(sample);
        var last = text.LastIndexOf("\nendstream", StringComparison.Ordinal);
        var result = new StringBuilder();
        var from = 0;
        for (var i = text.IndexOf("/Length 0000000", StringComparison.Ordinal); i >= 0; i = text.IndexOf("/Length 0000000", from, StringComparison.Ordinal))
        {
            var data = text.IndexOf("stream\n", i, StringComparison.Ordinal) + 7;
            result.Append(text, from, i - from).Append($"/Length {last - data:0000000}");
            from = i + 15;
        }
        var pdf = Encoding.Latin1.GetBytes(result.Append(text, from, text.Length - from).ToString());
        Assert.Throws<DecodedSizeException>(() => Run(() => PdfOperation.Load(pdf).ToArray()));
    }

    [Fact]
    public void Pdf_with_many_objects_at_one_place_of_an_object_stream_is_refused()
    {
        const int count = 20_000;
        var header = new StringBuilder();
        for (var i = 0; i < count; i++)
            header.Append($"{i + 10} 0 ");
        var objects = StreamFilters.Deflate(Encoding.Latin1.GetBytes(header + "[" + Many("1 ", 1_000_000) + "]"));
        var stream = $"<</Type/ObjStm/N {count}/First {header.Length}/Filter/FlateDecode/Length {objects.Length}>>stream\n{Encoding.Latin1.GetString(objects)}\nendstream endobj";
        var pdf = Encoding.Latin1.GetString(Pdf(count, _ => "", "")).Replace(" 0 obj\n", " 0 x\n", StringComparison.Ordinal);
        pdf = pdf.Replace("\ntrailer", $"\n9 0 obj{stream}\ntrailer", StringComparison.Ordinal);
        Assert.Throws<DecodedSizeException>(() => Run(() => PdfOperation.Load(Encoding.Latin1.GetBytes(pdf)).ToArray(), 3000));
    }

    [Fact]
    public void Pdf_with_a_few_streams_without_end_is_still_read()
    {
        var pdf = PdfOperation.Load(Pdf(5, i => i == 2 ? "<<>>stream\nabc endobj" : "<<>>stream\nabc\nendstream endobj"));
        Assert.Equal(1, pdf.PageCount);
        Assert.Equal(1, PdfOperation.Load(pdf.ToArray()).PageCount);
    }

    // ---- Images and fonts ----------------------------------------------------------------------------------

    private static byte[] Jpeg(int size, int scans, bool progressive)
    {
        var m = new MemoryStream();
        void Segment(byte marker, params byte[] data)
        {
            m.Write([0xFF, marker, (byte)((data.Length + 2) >> 8), (byte)(data.Length + 2)]);
            m.Write(data);
        }
        m.Write([0xFF, 0xD8]);
        Segment(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)]);
        Segment(progressive ? (byte)0xC2 : (byte)0xC0, 8, (byte)(size >> 8), (byte)size, (byte)(size >> 8), (byte)size, 1, 1, 0x11, 0);
        foreach (byte table in new byte[] { 0x00, 0x10 })
            Segment(0xC4, [table, 1, .. new byte[15], 0]); // the code "0" is the value 0: no difference, end of block
        for (var i = 0; i < scans; i++)
        {
            if (progressive && i > 0)
                Segment(0xDA, 1, 1, 0, 1, 63, 0);
            else
                Segment(0xDA, 1, 1, 0, 0, progressive ? (byte)0 : (byte)63, 0);
            m.Write(new byte[8]);
        }
        m.Write([0xFF, 0xD9]);
        return m.ToArray();
    }

    [Fact]
    public void Jpeg_with_endless_scans_is_refused()
    {
        foreach (var progressive in new[] { true, false })
        {
            Assert.Equal(64 * 64 * 4, JpegDecoder.Decode(Jpeg(64, progressive ? 60 : 1, progressive), out _, out _).Length);
            var bomb = Jpeg(6000, 2000, progressive);
            Assert.True(bomb.Length < 50_000);
            var ex = Assert.Throws<ImageFormatException>(() => Run(() => JpegDecoder.Decode(bomb, out _, out _)));
            Assert.Contains("too many scans", ex.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("NestedGlyphs.ttf")] // 'A' has 20 parts with 20 parts…, 7 levels deep
    [InlineData("NestedSubroutines.otf")]
    public void Font_whose_glyphs_multiply_draws_them_blank(string file)
    {
        var face = FontFace.Load(TestFiles.TestFont(file));
        var cache = GlyphOutlineCache.For(face);
        Assert.Empty(Run(() => cache.Get(face.GetGlyphId('A')), 100).Verbs);
        Assert.NotEmpty(cache.Get(face.GetGlyphId('B')).Verbs);
    }

    // ---- Nesting -------------------------------------------------------------------------------------------

    /// <summary>The callbacks of the caller nest as well, on a large stack here: only the layout is tested.</summary>
    private static PdfDocument Nested(int levels, Action<Box, Action<Box>> wrap) => Run(() => new PdfDocument().AddPage(p =>
    {
        void Level(Box box, int left)
        {
            if (left == 0)
                box.Text("x");
            else
                wrap(box, inner => Level(inner, left - 1));
        }
        Level(p.Content, levels);
    }), stack: 256 << 20);

    [Theory]
    [InlineData("column")]
    [InlineData("row")]
    [InlineData("layers")]
    [InlineData("decoration")]
    [InlineData("table")]
    [InlineData("inlined")]
    [InlineData("lazy")]
    [InlineData("rotated")]
    [InlineData("text")]
    [InlineData("columns")]
    public void Content_nested_without_end_is_an_exception_and_not_a_crash(string kind)
    {
        Action<Box, Action<Box>> wrap = kind switch
        {
            "column" => (box, next) => box.Column(c => next(c.Item().Padding(0))),
            "row" => (box, next) => box.Row(r => next(r.Relative())),
            "layers" => (box, next) => box.Layers(l => next(l.PrimaryLayer())),
            "decoration" => (box, next) => box.Decoration(d => next(d.Content)),
            "table" => (box, next) => box.Table(t => { t.RelativeColumn(); next(t.Cell()); }),
            "inlined" => (box, next) => box.Inlined(i => next(i.Item())),
            "rotated" => (box, next) => next(box.Rotate(1).AlignCenter().Nested()),
            "text" => (box, next) => box.Text(t => t.Element(next)),
            "lazy" => (box, next) => box.Lazy(next),
            _ => (box, next) => box.MultiColumn(m => next(m.Content)),
        };
        var some = Nested(5, wrap);
        Assert.NotEmpty(Run(() => some.ToArray()));
        var many = Nested(20_000, wrap);
        Assert.Throws<LayoutException>(() => Run(() => many.ToArray()));
    }

    private static byte[] Template(string content) =>
        PdfTemplate.Parse($"<document><page><content>{content}</content></page></document>").CreateDocument().ToArray();

    [Theory]
    [InlineData("({0})")]
    [InlineData("!{0}")]
    [InlineData("-{0}")]
    [InlineData("not {0}")]
    [InlineData("if(1,{0},1)")]
    [InlineData("{0}+1")]
    [InlineData("{0} and 1")]
    [InlineData("{0}.x")]
    [InlineData("{0}[0]")]
    public void Template_expression_nested_without_end_is_an_exception_and_not_a_crash(string pattern)
    {
        var parts = pattern.Split("{0}");
        string Expression(int levels) => $"<text>{{{Many(parts[0], levels)}1{Many(parts[1], levels)}}}</text>";
        Assert.NotEmpty(Run(() => Template(Expression(100))));
        Assert.Throws<TemplateException>(() => Run(() => Template(Expression(100_000))));
    }

    [Fact]
    public void Template_with_elements_nested_without_end_is_an_exception_and_not_a_crash()
    {
        string Columns(int levels) => Many("<column>", levels) + "<text>x</text>" + Many("</column>", levels);
        Assert.NotEmpty(Run(() => Template(Columns(100))));
        // How many levels fit depends on the size of the calls, which depends on the runtime and its optimizations.
        foreach (var levels in new[] { 500, 1000, 1900 })
            if (Record.Exception(() => Run(() => Template(Columns(levels)))) is { } ex)
                Assert.IsType<TemplateException>(ex);
        Assert.Throws<TemplateException>(() => Run(() => Template(Columns(100_000))));
        Assert.Throws<ImageFormatException>(() => Run(() => SvgImage.Parse(Svg(Many("<g>", 100_000) + Many("</g>", 100_000)))));
    }

    // ---- Other ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("192.168.1.20", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData(null, false)]
    public void Preview_answers_only_this_computer(string? address, bool local) =>
        Assert.Equal(local, PdfPreviewSession.IsLocal(address is null ? null : IPAddress.Parse(address)));

    [Fact]
    public void Control_characters_in_the_title_keep_the_metadata_valid()
    {
        var document = new PdfDocument { PdfA = PdfAConformance.PdfA3B };
        document.Info.Title = "a\u0001\u0000\uD800]]>&<b>\U0001F600";
        document.Info.Author = "c\u000Bd";
        document.AddPage(p => p.Content.Text("x"));
        var xmp = PdfOperation.Load(document.ToArray()).XmpMetadata!;
        var values = System.Xml.Linq.XDocument.Parse(xmp).Descendants().Where(e => e.Name.LocalName == "li").Select(e => e.Value).ToList();
        Assert.Contains("a]]>&<b>\U0001F600", values);
        Assert.Contains("cd", values);
    }
}
