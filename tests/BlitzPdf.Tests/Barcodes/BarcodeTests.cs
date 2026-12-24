using BlitzPdf.Barcodes;
using BlitzPdf.Tests.Infrastructure;
using ZXing;
using ZXing.Common;

namespace BlitzPdf.Tests.Barcodes;

/// <summary>
/// Readability is verified with an independent reader (ZXing.Net, tests only): QR directly from the matrix
/// for all versions and error-correction levels, and all types through the whole path PDF → PDFium raster → reader.
/// </summary>
public sealed class BarcodeTests
{
    // ---- Reader ----------------------------------------------------------------------------------------

    private static string? Decode(byte[] gray, int width, int height, BarcodeFormat format, bool pure)
    {
        var source = new RGBLuminanceSource(gray, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
        var hints = new Dictionary<DecodeHintType, object>
        {
            [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { format },
            [DecodeHintType.TRY_HARDER] = true,
        };
        if (pure)
            hints[DecodeHintType.PURE_BARCODE] = true;
        return new MultiFormatReader().decode(new BinaryBitmap(new HybridBinarizer(source)), hints)?.Text;
    }

    /// <summary>QR matrix → image (2 px per module, quiet zone of 4 modules) → reader.</summary>
    private static string? DecodeMatrix(QrCode code)
    {
        const int scale = 2;
        var side = (code.Size + 8) * scale;
        var gray = new byte[side * side];
        Array.Fill(gray, (byte)255);
        for (var y = 0; y < code.Size; y++)
            for (var x = 0; x < code.Size; x++)
                if (code[x, y])
                    for (var dy = 0; dy < scale; dy++)
                        for (var dx = 0; dx < scale; dx++)
                            gray[((y + 4) * scale + dy) * side + (x + 4) * scale + dx] = 0;
        return Decode(gray, side, side, BarcodeFormat.QR_CODE, pure: true);
    }

    /// <summary>A PDF page in grayscale (white background).</summary>
    private static (byte[] Gray, int Width, int Height) Raster(byte[] pdf, int page, double scale)
    {
        var raster = PdfRasterizer.Render(pdf, page, scale);
        var gray = new byte[raster.Width * raster.Height];
        for (var y = 0; y < raster.Height; y++)
        {
            for (var x = 0; x < raster.Width; x++)
            {
                var (r, g, b) = raster.Pixel(x, y);
                gray[y * raster.Width + x] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
            }
        }
        return (gray, raster.Width, raster.Height);
    }

    // ---- QR ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("0", 1)]
    [InlineData("01234567", 1)]
    [InlineData("HELLO WORLD", 1)]
    [InlineData("https://blitzpdf.example/invoice/2026-118", 3)]
    [InlineData("Payment: 1,234.56 KM · Šđčćž € 漢字", 0)]
    [InlineData("", 1)]
    public void Qr_roundtrip_through_reader(string text, int expectedVersion)
    {
        foreach (var level in Enum.GetValues<QrErrorCorrection>())
        {
            var code = QrCode.Encode(text, level);
            if (expectedVersion > 0 && level == QrErrorCorrection.Medium)
                Assert.Equal(expectedVersion, code.Version);
            Assert.Equal(text, DecodeMatrix(code));
        }
    }

    public static TheoryData<QrErrorCorrection> Levels => [.. Enum.GetValues<QrErrorCorrection>()];

    /// <summary>All versions 1–40 (text length grows up to the capacity of version 40) for every error-correction level.</summary>
    [Theory]
    [MemberData(nameof(Levels))]
    public void Qr_all_versions_are_readable(QrErrorCorrection level)
    {
        var random = new Random(42);
        var versions = new HashSet<int>();
        // Capacity of version 40 in byte mode: L 2953, M 2331, Q 1663, H 1273.
        var max = level switch { QrErrorCorrection.Low => 2953, QrErrorCorrection.Medium => 2331, QrErrorCorrection.Quartile => 1663, _ => 1273 };
        var lengths = new List<int>();
        for (var length = 1; length < max; length = Math.Max(length + 1, (int)(length * 1.06)))
            lengths.Add(length);
        lengths.Add(max); // exactly the capacity of version 40
        foreach (var length in lengths)
        {
            var text = new string([.. Enumerable.Range(0, length).Select(_ => (char)random.Next('a', 'z' + 1))]);
            var code = QrCode.Encode(text, level);
            versions.Add(code.Version);
            Assert.Equal(text, DecodeMatrix(code));
        }
        Assert.Contains(40, versions);
        Assert.True(versions.Count >= 36, $"only {versions.Count} versions covered");

        Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('a', max + 1), level));
    }

    [Fact]
    public void Qr_uses_compact_modes()
    {
        // Same length: numeric < alphanumeric < byte mode.
        var numeric = QrCode.Encode(new string('7', 300), QrErrorCorrection.Medium);
        var alnum = QrCode.Encode(new string('A', 300), QrErrorCorrection.Medium);
        var bytes = QrCode.Encode(new string('a', 300), QrErrorCorrection.Medium);
        Assert.True(numeric.Version < alnum.Version && alnum.Version < bytes.Version,
            $"{numeric.Version} / {alnum.Version} / {bytes.Version}");
        Assert.Equal(new string('7', 300), DecodeMatrix(numeric));
        Assert.Equal(new string('A', 300), DecodeMatrix(alnum));
    }

    // ---- Code 128 / EAN-13 ---------------------------------------------------------------------------

    [Fact]
    public void Code128_patterns_have_standard_widths()
    {
        var table = Code128PatternTable();
        Assert.Equal(107, table.Count);
        Assert.All(table.Take(106), p => Assert.Equal(11, p.Sum(c => c - '0')));
        Assert.Equal(13, table[106].Sum(c => c - '0'));
        Assert.Equal(table.Count, table.Distinct().Count());
    }

    private static IReadOnlyList<string> Code128PatternTable() => Code128.PatternTable;

    [Theory]
    [InlineData(4006381333931L)]
    [InlineData(5901234123457L)]
    public void Ean13_check_digit(long full)
    {
        var s = full.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(s[12] - '0', Ean13.CheckDigit(s.AsSpan(0, 12)));
        Assert.Equal(s, Ean13.Encode(s[..12]).Text);
        Assert.Equal(95, Ean13.Encode(s).Modules.Count);
        Assert.Throws<ArgumentException>(() => Ean13.Encode(s[..12] + (char)('0' + (s[12] - '0' + 1) % 10)));
    }

    [Fact]
    public void Invalid_input_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => Code128.Encode(""));
        Assert.Throws<ArgumentException>(() => Code128.Encode("Škoda"));
        Assert.Throws<ArgumentException>(() => Ean13.Encode("12345"));
        Assert.Throws<ArgumentException>(() => Ean13.Encode("12345678901a"));
    }

    // ---- Whole path: PDF → raster → reader ----------------------------------------------------------

    private static readonly string[] Code128Samples =
    [
        "BlitzPdf-2026", "1234567890", "AB12345678cd", "x1234567", "Invoice no. 2026/118", "lower+UPPER~{}|", "TAB\tA\u0001B", "9",
    ];

    [Fact]
    public void Pdf_barcodes_are_readable_after_rendering()
    {
        var doc = new PdfDocument();
        void Page(Action<Box> content) => doc.AddPage(new PageSize(400, 300), 20, p => content(p.Content));

        var qrTexts = new[] { "https://blitzpdf.example/f/2026-118?amount=1234.56", "Šđčćž: payment 1,234.56 KM" };
        foreach (var text in qrTexts)
            Page(b => b.Width(150).QrCode(text, QrErrorCorrection.Medium, Color.FromHex("#1F4E79")));
        foreach (var text in Code128Samples)
            Page(b => b.Height(60).Code128(text));
        Page(b => b.Width(200).Ean13("590123412345", showText: true));

        var pdf = doc.ToArray();
        var page = 0;
        foreach (var text in qrTexts)
            Assert.Equal(text, DecodePage(page++, BarcodeFormat.QR_CODE));
        foreach (var text in Code128Samples)
            Assert.Equal(text, DecodePage(page++, BarcodeFormat.CODE_128));
        Assert.Equal("5901234123457", DecodePage(page, BarcodeFormat.EAN_13));
        Assert.Contains("5901234123457", PdfRasterizer.PageText(pdf, page));

        string? DecodePage(int index, BarcodeFormat format)
        {
            var (gray, w, h) = Raster(pdf, index, 2.0);
            return Decode(gray, w, h, format, pure: false);
        }
    }

    [Fact]
    public void Qr_is_vector_and_compact()
    {
        var doc = new PdfDocument();
        doc.AddPage(p => p.Content.Width(100).QrCode("https://blitzpdf.example"));
        var pdf = doc.ToArray();
        Assert.DoesNotContain("/Subtype/Image", System.Text.Encoding.Latin1.GetString(pdf));
        Assert.True(pdf.Length < 4000, $"{pdf.Length} B");
    }

    [Fact]
    public void Template_qr_and_barcode_elements()
    {
        var template = PdfTemplate.Parse("""
            <document>
              <page size="400 300" margin="20"><content><qr value="{url}" error-correction="H" width="140" color="#2E5E4E" /></content></page>
              <page size="400 300" margin="20"><content><barcode type="code128" value="{sku}" height="50" show-text="true" size="8" /></content></page>
              <page size="400 300" margin="20"><content><barcode type="ean13" value="{ean}" width="200" /></content></page>
            </document>
            """);
        var pdf = template.CreateDocument(new { url = "https://blitzpdf.example/a?b=1", sku = "SKU-000123", ean = "400638133393" }).ToArray();

        Assert.Equal("https://blitzpdf.example/a?b=1", Decode(0, BarcodeFormat.QR_CODE));
        Assert.Equal("SKU-000123", Decode(1, BarcodeFormat.CODE_128));
        Assert.Contains("SKU-000123", PdfRasterizer.PageText(pdf, 1));
        Assert.Equal("4006381333931", Decode(2, BarcodeFormat.EAN_13));

        var error = Assert.Throws<TemplateException>(() =>
            PdfTemplate.Parse("<document><page><content>\n<barcode type=\"ean13\" value=\"{x}\" /></content></page></document>")
                .CreateDocument(new { x = "123" }));
        Assert.Equal(2, error.Line);
        Assert.Contains("EAN-13", error.Message);

        string? Decode(int page, BarcodeFormat format)
        {
            var (gray, w, h) = Raster(pdf, page, 2.0);
            return BarcodeTests.Decode(gray, w, h, format, pure: false);
        }
    }
}

/// <summary>The samples/label example: template + JSON → all codes on the label are readable.</summary>
public sealed class LabelSampleTests
{
    [Fact]
    public void Label_sample_codes_are_readable()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "samples", "label");
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "label.json")));
        var pdf = PdfTemplate.Load(Path.Combine(dir, "label.blitzpdf.xml")).CreateDocument(json.RootElement).ToArray();
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));

        var raster = PdfRasterizer.Render(pdf, 0, 3.0);
        if (Environment.GetEnvironmentVariable("BLITZPDF_DUMP") is { Length: > 0 } dump)
            raster.SavePng(Path.Combine(dump, "label.png"));

        var gray = new byte[raster.Width * raster.Height];
        for (var y = 0; y < raster.Height; y++)
            for (var x = 0; x < raster.Width; x++)
            {
                var (r, g, b) = raster.Pixel(x, y);
                gray[y * raster.Width + x] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
            }

        var reader = new ZXing.Multi.GenericMultipleBarcodeReader(new MultiFormatReader());
        var hints = new Dictionary<DecodeHintType, object> { [DecodeHintType.TRY_HARDER] = true };
        var source = new RGBLuminanceSource(gray, raster.Width, raster.Height, RGBLuminanceSource.BitmapFormat.Gray8);
        var found = reader.decodeMultiple(new BinaryBitmap(new HybridBinarizer(source)), hints)
            .Select(r => (r.BarcodeFormat, r.Text)).ToHashSet();

        Assert.Contains((BarcodeFormat.CODE_128, "QP2026118000457"), found);
        Assert.Contains((BarcodeFormat.QR_CODE, "https://blitzpdf.example/tracking/QP2026118000457"), found);
        Assert.Contains((BarcodeFormat.EAN_13, "5901234123457"), found);
        Assert.Contains((BarcodeFormat.EAN_13, "4006381333931"), found);
    }
}
