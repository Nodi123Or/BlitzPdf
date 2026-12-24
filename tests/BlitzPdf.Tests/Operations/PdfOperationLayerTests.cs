using System.Text;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Operations;

/// <summary>Pages of another file under and over pages.</summary>
public sealed class PdfOperationLayerTests
{
    private static readonly OverlayOptions OnEveryPage = new() { SourcePages = "", RepeatSourcePages = "1" };

    private static byte[] Colored(string hex, PageSize? size = null, string? text = null)
    {
        var doc = new PdfDocument();
        doc.AddPage(size ?? PageSize.A4, 40, page =>
        {
            page.Background = Color.FromHex(hex);
            if (text is not null)
                page.Content.Text(text, s => s.WithSize(30));
        });
        return doc.ToArray();
    }

    private static bool IsBlue((int R, int G, int B) c) => c is { R: < 40, G: < 40, B: > 200 };

    private static bool IsRed((int R, int G, int B) c) => c is { R: > 200, G: < 40, B: < 40 };

    private static bool IsWhite((int R, int G, int B) c) => c is { R: > 240, G: > 240, B: > 240 };

    [Fact]
    public void Overlay_draws_page_n_on_page_n_by_default()
    {
        var result = PdfOperation.Load(Ops.Pdf(3)).OverlayFile(Ops.Pdf(2, "Stamp")).ToArray();
        var texts = Ops.Texts(result);
        Assert.Contains("Page 1", texts[0]);
        Assert.Contains("Stamp 1", texts[0]);
        Assert.Contains("Page 2", texts[1]);
        Assert.Contains("Stamp 2", texts[1]);
        Assert.Equal("Page 3", texts[2]);
        Assert.Equal(3, PdfOperation.Load(result).PageCount);
    }

    [Fact]
    public void Repeat_puts_a_page_on_every_target_page()
    {
        var stamp = Ops.Pdf(3, "Stamp");
        var all = Ops.Texts(PdfOperation.Load(Ops.Pdf(4)).UnderlayFile(stamp, OnEveryPage).ToArray());
        Assert.All(all, t => Assert.Contains("Stamp 1", t));

        // First page gets page 3, the others alternate pages 1 and 2.
        var mixed = Ops.Texts(PdfOperation.Load(Ops.Pdf(4))
            .OverlayFile(stamp, new OverlayOptions { SourcePages = "3", RepeatSourcePages = "1-2" }).ToArray());
        Assert.Contains("Stamp 3", mixed[0]);
        Assert.Contains("Stamp 1", mixed[1]);
        Assert.Contains("Stamp 2", mixed[2]);
        Assert.Contains("Stamp 1", mixed[3]);
    }

    [Fact]
    public void Target_pages_limit_where_the_layer_goes()
    {
        var texts = Ops.Texts(PdfOperation.Load(Ops.Pdf(4))
            .OverlayFile(Ops.Pdf(1, "Stamp"), new OverlayOptions { TargetPages = "2,4", SourcePages = "", RepeatSourcePages = "1" })
            .ToArray());
        Assert.Equal("Page 1", texts[0]);
        Assert.Contains("Stamp 1", texts[1]);
        Assert.Equal("Page 3", texts[2]);
        Assert.Contains("Stamp 1", texts[3]);
    }

    [Fact]
    public void Overlay_is_above_and_underlay_below_the_content()
    {
        var red = Colored("#FF0000", text: "Content");
        var blue = Colored("#0000FF");
        var over = PdfRasterizer.Render(PdfOperation.Load(red).OverlayFile(blue).ToArray(), 0, 0.25);
        var under = PdfRasterizer.Render(PdfOperation.Load(red).UnderlayFile(blue).ToArray(), 0, 0.25);
        Assert.True(IsBlue(over.Pixel(over.Width / 2, over.Height / 2)));
        Assert.True(IsRed(under.Pixel(under.Width / 2, under.Height / 2)));

        // A page without a background shows the underlay through.
        var plain = PdfRasterizer.Render(PdfOperation.Load(Ops.Pdf(1)).UnderlayFile(blue).ToArray(), 0, 0.25);
        Assert.True(IsBlue(plain.Pixel(plain.Width - 5, plain.Height - 5)));
        Assert.Equal(["Page 1"], Ops.Texts(PdfOperation.Load(Ops.Pdf(1)).UnderlayFile(blue).ToArray()));
    }

    [Fact]
    public void Layers_stack_in_call_order()
    {
        var result = PdfOperation.Load(Ops.Pdf(1))
            .OverlayFile(Colored("#0000FF"))
            .OverlayFile(Colored("#FF0000"))
            .ToArray();
        var image = PdfRasterizer.Render(result, 0, 0.25);
        Assert.True(IsRed(image.Pixel(image.Width / 2, image.Height / 2)));
    }

    [Fact]
    public void A_page_of_another_shape_is_scaled_to_fit_and_centered()
    {
        // Portrait A4 on landscape A4: scaled by 1/√2, so it covers the middle 50 % of the width.
        var target = Ops.Pdf(1, size: PageSize.A4.Landscape());
        var result = PdfOperation.Load(target).UnderlayFile(Colored("#0000FF")).ToArray();
        var image = PdfRasterizer.Render(result, 0, 0.25);
        Assert.True(image.Width > image.Height);
        Assert.True(IsBlue(image.Pixel(image.Width / 2, image.Height - 4)));
        Assert.True(IsBlue(image.Pixel(image.Width / 2, 4)));
        Assert.True(IsBlue(image.Pixel(image.Width * 30 / 100, image.Height / 2 + 20)));
        Assert.True(IsWhite(image.Pixel(image.Width * 20 / 100, image.Height / 2 + 20)));
        Assert.True(IsWhite(image.Pixel(image.Width * 80 / 100, image.Height / 2 + 20)));
        Assert.True(IsBlue(image.Pixel(image.Width * 70 / 100, image.Height / 2 + 20)));
    }

    /// <summary>A page of 200 × 100 (before rotation) whose left half is blue.</summary>
    private static byte[] HalfBlue(int rotate, string box = "0 0 200 100", string fill = "0 0 100 100")
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[{box}]/Rotate {rotate}>>");
        pdf.Object(3, "<</Type/Page/Parent 2 0 R/Contents 4 0 R/Resources<<>>>>");
        pdf.Stream(4, "", $"0 0 1 rg {fill} re f");
        return pdf.Finish();
    }

    private static byte[] Blank(double width, double height, int rotate = 0)
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 {width} {height}]/Rotate {rotate}>>");
        pdf.Object(3, "<</Type/Page/Parent 2 0 R/Resources<<>>>>");
        return pdf.Finish();
    }

    [Theory]
    // The source as a viewer shows it (rotation applied clockwise): which quarter-points are blue.
    [InlineData(0, 200, 100, 50, 50, 150, 50)]     // left half
    [InlineData(90, 100, 200, 50, 50, 50, 150)]    // top half
    [InlineData(180, 200, 100, 150, 50, 50, 50)]   // right half
    [InlineData(270, 100, 200, 50, 150, 50, 50)]   // bottom half
    public void Rotated_source_pages_appear_as_in_a_viewer(int rotate, int width, int height, int blueX, int blueY, int whiteX, int whiteY)
    {
        var source = HalfBlue(rotate);
        // What PDFium shows for the source itself…
        var view = PdfRasterizer.Render(source, 0, 1);
        Assert.Equal((width, height), (view.Width, view.Height));
        Assert.True(IsBlue(view.Pixel(blueX, blueY)));
        Assert.True(IsWhite(view.Pixel(whiteX, whiteY)));
        // …is what the layer shows on an upright page of the same shape.
        var result = PdfRasterizer.Render(PdfOperation.Load(Blank(width, height)).OverlayFile(source).ToArray(), 0, 1);
        Assert.Equal((width, height), (result.Width, result.Height));
        Assert.True(IsBlue(result.Pixel(blueX, blueY)));
        Assert.True(IsWhite(result.Pixel(whiteX, whiteY)));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Rotated_target_pages_show_the_layer_upright(int rotate)
    {
        // Source: upright 100 × 200, top half blue. Target: a page that a viewer shows as 100 × 200 after rotation.
        var source = HalfBlue(0, "0 0 100 200", "0 100 100 100");
        var target = rotate == 180 ? Blank(100, 200, rotate) : Blank(200, 100, rotate);
        var result = PdfRasterizer.Render(PdfOperation.Load(target).OverlayFile(source).ToArray(), 0, 1);
        Assert.Equal((100, 200), (result.Width, result.Height));
        Assert.True(IsBlue(result.Pixel(50, 50)));
        Assert.True(IsWhite(result.Pixel(50, 150)));
    }

    [Fact]
    public void Boxes_that_do_not_start_at_the_origin()
    {
        // Source box at (100, 300); target box at (-50, -50).
        var source = HalfBlue(0, "100 300 300 400", "100 300 100 100");
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R>>");
        pdf.Object(2, "<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[-50 -50 150 50]>>");
        pdf.Object(3, "<</Type/Page/Parent 2 0 R/Resources<<>>>>");
        var result = PdfRasterizer.Render(PdfOperation.Load(pdf.Finish()).OverlayFile(source).ToArray(), 0, 1);
        Assert.Equal((200, 100), (result.Width, result.Height));
        Assert.True(IsBlue(result.Pixel(50, 50)));
        Assert.True(IsBlue(result.Pixel(5, 95)));
        Assert.True(IsWhite(result.Pixel(150, 50)));
    }

    [Fact]
    public void Source_pages_with_several_content_streams_and_filters()
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R]/Count 1{RawPdf.PageTreeAttributes}>>");
        pdf.Object(3, "<</Type/Page/Parent 2 0 R/Contents[4 0 R 5 0 R 6 0 R]>>");
        pdf.Stream(4, "/Filter/ASCIIHexDecode", Convert.ToHexString(Encoding.ASCII.GetBytes("BT /F1 24 Tf 72 700 Td (First) Tj")) + ">");
        pdf.Stream(5, "", " ET BT /F1 24 Tf 72 600 Td");
        pdf.Stream(6, "/Filter[/ASCII85Decode/FlateDecode]", Ascii85(Zlib(Encoding.ASCII.GetBytes("(Second) Tj ET"))));
        var source = pdf.Finish();
        Assert.Equal(["First\nSecond"], Ops.Texts(source));

        var result = PdfOperation.Load(Ops.Pdf(2)).OverlayFile(source, OnEveryPage).ToArray();
        var texts = Ops.Texts(result);
        Assert.All(texts, t => Assert.Contains("First", t));
        Assert.All(texts, t => Assert.Contains("Second", t));
        Assert.Contains("Page 2", texts[1]);
    }

    [Fact]
    public void The_source_content_is_stored_once()
    {
        var doc = new PdfDocument();
        doc.AddPage(p => p.Content.Text(string.Join(" ", Enumerable.Range(0, 3000).Select(i => $"word{i * 7919 % 10007}"))));
        var big = doc.ToArray();
        var target = Ops.Pdf(20);
        var result = PdfOperation.Load(target).UnderlayFile(big, OnEveryPage).ToArray();
        Assert.True(result.Length < target.Length + big.Length + 6000, $"{result.Length} vs {target.Length} + {big.Length}");
        Assert.All(Ops.Texts(result), t => Assert.Contains("word7919", t));
    }

    [Fact]
    public void Layered_pages_can_be_selected_and_merged_afterwards()
    {
        var result = PdfOperation.Load(Ops.Pdf(3))
            .OverlayFile(Ops.Pdf(1, "Stamp"), OnEveryPage)
            .TakePages("3,1,3")
            .MergeFile(Ops.Pdf(1, "Tail"))
            .ToArray();
        var texts = Ops.Texts(result);
        Assert.Equal(4, texts.Length);
        Assert.Contains("Page 3", texts[0]);
        Assert.Contains("Stamp 1", texts[0]);
        Assert.Contains("Page 1", texts[1]);
        Assert.Contains("Page 3", texts[2]);
        Assert.Contains("Stamp 1", texts[2]);
        Assert.Equal("Tail 1", texts[3]);
    }

    [Fact]
    public void Invalid_page_selections_are_reported()
    {
        var operation = PdfOperation.Load(Ops.Pdf(2));
        var stamp = Ops.Pdf(1, "Stamp");
        Assert.Throws<PdfOperationException>(() => operation.OverlayFile(stamp, new OverlayOptions { SourcePages = "2" }));
        Assert.Throws<PdfOperationException>(() => operation.OverlayFile(stamp, new OverlayOptions { TargetPages = "5" }));
        Assert.Throws<PdfOperationException>(() => operation.UnderlayFile(stamp, new OverlayOptions { RepeatSourcePages = "x" }));
        Assert.Equal(Ops.Labels("Page", 1, 2), Ops.Texts(operation.ToArray()));
    }

    internal static byte[] Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.Optimal, true))
            z.Write(data);
        return output.ToArray();
    }

    internal static string Ascii85(byte[] data)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < data.Length; i += 4)
        {
            var n = Math.Min(4, data.Length - i);
            uint tuple = 0;
            for (var k = 0; k < 4; k++)
                tuple = tuple << 8 | (k < n ? data[i + k] : (byte)0);
            if (tuple == 0 && n == 4)
            {
                sb.Append('z');
                continue;
            }
            var chars = new char[5];
            for (var k = 4; k >= 0; k--)
            {
                chars[k] = (char)('!' + tuple % 85);
                tuple /= 85;
            }
            sb.Append(chars, 0, n + 1);
        }
        return sb.Append("~>").ToString();
    }
}
