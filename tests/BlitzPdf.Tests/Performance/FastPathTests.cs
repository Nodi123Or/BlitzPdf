using System.Globalization;
using System.Text;
using BlitzPdf.Images;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Performance;

/// <summary>The fast paths of layout and writing must give the same result as the plain code they replace.</summary>
[Collection(nameof(SoloTests))]
public sealed class FastPathTests
{
    private static readonly TextStyle Style = TextStyle.Default.WithSize(10);

    // ---- Numbers ---------------------------------------------------------------------------------

    /// <summary>At most 3 decimals, half away from zero, no trailing zeros: the definition WriteReal must match.</summary>
    private static string ReferenceReal(double value)
    {
        var scaled = (long)Math.Round(value * 1000.0, MidpointRounding.AwayFromZero);
        if (scaled == 0)
            return "0";
        var text = (Math.Abs(scaled) / 1000).ToString(CultureInfo.InvariantCulture);
        var fraction = (int)(Math.Abs(scaled) % 1000);
        if (fraction != 0)
            text += "." + fraction.ToString("000", CultureInfo.InvariantCulture).TrimEnd('0');
        return scaled < 0 ? "-" + text : text;
    }

    private static string Real(double value)
    {
        using var b = new ByteBuffer(64);
        b.WriteReal(value);
        return Encoding.ASCII.GetString(b.WrittenSpan);
    }

    [Fact]
    public void WriteReal_matches_the_reference_for_edge_values()
    {
        double[] values =
        [
            0, -0.0, 0.0004, 0.0005, -0.0005, 0.00049999999999999994, 0.001, -0.001, 0.0015, 0.0025, 0.1, 0.12, 0.125, 0.5,
            0.9994, 0.9995, 1, 1.5, 9.9995, 10, 12.34, 99.9995, 100, 595.28, 841.89, 999.999, 999.9995, 1000, 1234.5678,
            9999.9995, 12345.678, 99999.9995, 123456.789, 999999.9995, 1234567.891, 1999999.9994, 1999999.9996,
            2000000, 2000000.5, 123456789.0625, 99999999999.5,
        ];
        foreach (var value in values)
        {
            Assert.Equal(ReferenceReal(value), Real(value));
            Assert.Equal(ReferenceReal(-value), Real(-value));
        }
    }

    [Fact]
    public void WriteReal_matches_the_reference_for_random_values()
    {
        var random = new Random(12345);
        for (var i = 0; i < 200_000; i++)
        {
            // Coordinates, small adjustments and values right at a rounding boundary.
            var magnitude = Math.Pow(10, random.Next(-4, 8));
            var value = (random.NextDouble() - 0.5) * magnitude;
            if (i % 3 == 0)
                value = Math.Round(value, 3) + 0.0005;
            Assert.Equal(ReferenceReal(value), Real(value));
        }
    }

    // ---- Content stream --------------------------------------------------------------------------

    private static (ContentStream Stream, PdfDocumentWriter Writer, EmbeddedFont Font) Canvas()
    {
        var writer = new PdfDocumentWriter(Stream.Null);
        return (new ContentStream(), writer, writer.GetFont(BlitzPdf.Fonts.FontLibrary.Default.Get("Lato")));
    }

    [Fact]
    public void Glyph_strings_escape_the_bytes_a_literal_string_cannot_hold()
    {
        using var cs = new ContentStream();
        // Bytes: 00 28 | 29 5C | 0A 0D | 00 41, with an adjustment after the second glyph.
        cs.ShowGlyphsAdjusted([0x0028, 0x295C, 0x0A0D, 0x0041], [0, -12.5, 0, 99]);
        byte[] expected = [.. "[("u8, 0, .. "\\("u8, .. "\\)"u8, .. "\\\\"u8, .. ")-12.5("u8, .. "\\n"u8, .. "\\r"u8, 0, (byte)'A', .. ")]TJ\n"u8];
        Assert.Equal(expected, cs.Bytes.ToArray());
    }

    [Fact]
    public void Glyph_strings_write_two_raw_bytes_per_ordinary_glyph()
    {
        using var cs = new ContentStream();
        cs.ShowGlyphsAdjusted([0x0102, 0xFFFE, 0x8000], [0.0004, 0, 0]);
        byte[] expected = [.. "[("u8, 1, 2, 0xFF, 0xFE, 0x80, 0, .. ")]TJ\n"u8];
        Assert.Equal(expected, cs.Bytes.ToArray());
    }

    [Fact]
    public void The_same_fill_color_and_font_are_written_once_until_the_state_is_restored()
    {
        var (cs, writer, font) = Canvas();
        using (cs)
        using (writer)
        {
            cs.SetFillColor(Color.FromHex("#336699"));
            cs.SetFillColor(Color.FromHex("#336699"));
            cs.SetFont(font, 9);
            cs.SetFont(font, 9);
            Assert.Equal("0.2 0.4 0.6 rg\n/F1 9 Tf\n", Encoding.ASCII.GetString(cs.Bytes));

            cs.SetFont(font, 10); // another size is another font setting
            cs.SetFillColor(Color.Black);
            Assert.EndsWith("/F1 10 Tf\n0 0 0 rg\n", Encoding.ASCII.GetString(cs.Bytes));

            // Q brings back whatever was set before the matching q, so the next setting must be written.
            cs.SaveState();
            cs.RestoreState();
            cs.SetFillColor(Color.Black);
            cs.SetFont(font, 10);
            Assert.EndsWith("q\nQ\n0 0 0 rg\n/F1 10 Tf\n", Encoding.ASCII.GetString(cs.Bytes));

            cs.Clear();
            cs.SetFillColor(Color.Black);
            Assert.Equal("0 0 0 rg\n", Encoding.ASCII.GetString(cs.Bytes));
        }
    }

    // ---- Box element -----------------------------------------------------------------------------

    private static byte[] Draw(Element element, double width, double height, out SpacePlan plan)
    {
        using var writer = new PdfDocumentWriter(Stream.Null);
        using var cs = new ContentStream();
        var page = new PageContext { PageNumber = 1 };
        plan = element.Measure(page, width, height);
        if (!plan.IsWrap)
            element.Draw(new DrawContext(cs, writer, page, 842), 30, 40, width, plan.Height);
        return cs.Bytes.ToArray();
    }

    public static TheoryData<bool, bool, bool, bool> BoxParts()
    {
        var data = new TheoryData<bool, bool, bool, bool>();
        for (var bits = 1; bits < 16; bits++)
            data.Add((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0);
        return data;
    }

    [Theory]
    [MemberData(nameof(BoxParts))]
    public void Box_element_equals_the_nested_elements_it_replaces(bool margin, bool background, bool border, bool padding)
    {
        var edges = new BoxEdges
        {
            MT = 3.3, MR = 1.7, MB = 2.9, ML = 4.1,
            PT = 2.97, PR = 5.2, PB = 1.1, PL = 0.3,
            BT = 0.5, BR = 1.5, BB = 0, BL = 2,
            BorderColor = Color.FromHex("#9C2A5C"),
        };
        Color? fill = background ? Color.FromHex("#F7E6EE") : null;
        const string text = "Margin, background, border and padding around a text that wraps over several lines.";

        // Wide, narrow (wraps), too low for all lines (partial) and too small for anything (wrap).
        foreach (var (width, height) in new[] { (300.0, 200.0), (87.3, 400.0), (120.0, 31.0), (9.0, 5.0), (60.0, 0.5) })
        {
            Element nested = new TextElement(text, Style);
            if (padding) nested = new PaddingElement(nested, edges.PT, edges.PR, edges.PB, edges.PL);
            if (border) nested = new BorderElement(nested, edges.BT, edges.BR, edges.BB, edges.BL, edges.BorderColor);
            if (fill is { } color) nested = new BackgroundElement(nested, color);
            if (margin) nested = new PaddingElement(nested, edges.MT, edges.MR, edges.MB, edges.ML);
            var fused = new BoxElement(new TextElement(text, Style), edges, fill, padding, border, margin);

            var expected = Draw(nested, width, height, out var expectedPlan);
            var actual = Draw(fused, width, height, out var actualPlan);
            Assert.Equal(expectedPlan, actualPlan);
            Assert.Equal(expected, actual);
            Assert.Equal(nested.IsComplete, fused.IsComplete);
        }
    }

    // ---- Style functions -------------------------------------------------------------------------

    [Fact]
    public void A_style_function_is_evaluated_once_per_rendering_and_again_for_the_next_one()
    {
        var calls = 0;
        var color = Color.FromHex("#112233");
        Func<TextStyle, TextStyle> style = s =>
        {
            calls++;
            return s.WithColor(color);
        };
        var document = new PdfDocument { Compression = System.IO.Compression.CompressionLevel.NoCompression };
        document.Info.CreationDate = new DateTimeOffset(SampleData.FixedDate, TimeSpan.Zero);
        document.AddPage(page => page.Content.Column(column =>
        {
            for (var i = 0; i < 50; i++)
                column.Item().Text($"Line {i}", style);
        }));

        var first = Encoding.Latin1.GetString(document.ToArray());
        Assert.Equal(1, calls);
        Assert.Contains("0.067 0.133 0.2 rg", first);

        // The answer is not kept between renderings: a changed capture takes effect.
        color = Color.FromHex("#FF0000");
        var second = Encoding.Latin1.GetString(document.ToArray());
        Assert.Equal(2, calls);
        Assert.Contains("1 0 0 rg", second);
        Assert.DoesNotContain("0.067 0.133 0.2 rg", second);
    }

    // ---- Images ----------------------------------------------------------------------------------

    [Fact]
    public void Equal_png_files_are_decoded_once_and_different_ones_separately()
    {
        // An image that no other test uses: it gets the newest of the few places in the cache, and the next image cannot
        // take that place. (One that is already there could be the oldest entry, which the next image replaces.)
        var bytes = TestPng.Encode(new TestPng.Spec(2, 8, Size: 40) { Pixel = q => [q, 17, 93] });
        var copy = (byte[])bytes.Clone();
        var first = Image.FromBytes(bytes).Prepare();
        var second = Image.FromBytes(copy).Prepare();
        Assert.Same(first, second);

        // The cache keeps its own copy of the file: changing the caller's array later does not change the answer.
        var other = SampleImages.Figure();
        Assert.NotSame(first, Image.FromBytes(other).Prepare());
        Array.Clear(copy);
        Assert.Same(first, Image.FromBytes(bytes).Prepare());
    }

    // ---- Runs ------------------------------------------------------------------------------------

    [Fact]
    public void Runs_of_a_paragraph_are_consecutive_glyph_ranges()
    {
        TextSpan[] spans = [new("Bold ", Style.Bold()), new("regular text ", Style), new("italic", Style.Italicized())];
        var paragraph = TextShaper.Shape(spans, BlitzPdf.Fonts.FontLibrary.Default);
        Assert.Equal(3, paragraph.Runs.Length);

        var expected = new List<int>();
        for (var s = 0; s < spans.Length; s++)
            expected.AddRange(Enumerable.Repeat(s, spans[s].Text.Length));
        Assert.Equal(expected, Enumerable.Range(0, paragraph.Count).Select(paragraph.RunAt).ToList());

        for (var run = 0; run < 3; run++)
        {
            Assert.Equal(expected.IndexOf(run), paragraph.RunStart(run));
            Assert.Equal(expected.LastIndexOf(run) + 1, paragraph.RunEnd(run));
        }

        var single = TextShaper.Shape([new TextSpan("One run", Style)], BlitzPdf.Fonts.FontLibrary.Default);
        Assert.Equal(0, single.RunAt(single.Count - 1));
        Assert.Equal(single.Count, single.RunEnd(0));
    }
}
