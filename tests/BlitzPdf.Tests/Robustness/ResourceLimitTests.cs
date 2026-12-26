using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using BlitzPdf.Data;
using BlitzPdf.Images;
using BlitzPdf.Images.Codecs;
using BlitzPdf.Operations;
using BlitzPdf.Tests.Operations;

namespace BlitzPdf.Tests.Robustness;

/// <summary>The limits belong to the process, so these tests do not run next to others.</summary>
[CollectionDefinition(nameof(ResourceLimitTests), DisableParallelization = true)]
public class ResourceLimitCollection;

/// <summary>Small files that describe huge data are refused before the memory is used.</summary>
[Collection(nameof(ResourceLimitTests))]
public sealed class ResourceLimitTests : IDisposable
{
    private readonly long _pixels = ResourceLimits.MaxImagePixels;
    private readonly long _bytes = ResourceLimits.MaxDecodedPdfBytes;
    private readonly long _xlsx = ResourceLimits.MaxDecodedXlsxBytes;

    public void Dispose()
    {
        ResourceLimits.MaxImagePixels = _pixels;
        ResourceLimits.MaxDecodedPdfBytes = _bytes;
        ResourceLimits.MaxDecodedXlsxBytes = _xlsx;
    }

    /// <summary>A workbook with one sheet; <paramref name="sheet"/> writes the rows.</summary>
    private static MemoryStream Workbook(Action<TextWriter> sheet)
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var result = new MemoryStream();
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, Action<TextWriter> content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                content(writer);
            }
            Add("xl/workbook.xml", w => w.Write($"""<workbook xmlns="{main}" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="S" sheetId="1" r:id="r1"/></sheets></workbook>"""));
            Add("xl/_rels/workbook.xml.rels", w => w.Write("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="r1" Type="x" Target="sheet.xml"/></Relationships>"""));
            Add("xl/sheet.xml", w =>
            {
                w.Write($"""<worksheet xmlns="{main}"><sheetData>""");
                sheet(w);
                w.Write("</sheetData></worksheet>");
            });
        }
        result.Position = 0;
        return result;
    }

    [Fact]
    public void Excel_file_that_unpacks_to_too_much_is_refused()
    {
        ResourceLimits.MaxDecodedXlsxBytes = 1_000_000;
        var spaces = new string(' ', 100_000);
        using var bomb = Workbook(w =>
        {
            for (var i = 0; i < 100; i++)
                w.Write(spaces);
        });
        Assert.True(bomb.Length < 50_000);
        var ex = Assert.Throws<FormatException>(() => XlsxReader.Read(bomb));
        Assert.Contains("MaxDecodedXlsxBytes", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Excel_file_with_a_cell_far_to_the_right_in_many_rows_is_refused()
    {
        using var wide = Workbook(w =>
        {
            for (var row = 1; row <= 100_000; row++)
                w.Write($"""<row r="{row}"><c r="XFD{row}"><v>1</v></c></row>""");
        });
        var before = GC.GetAllocatedBytesForCurrentThread();
        var ex = Assert.Throws<FormatException>(() => XlsxReader.Read(wide));
        Assert.Contains("16384 columns", ex.Message, StringComparison.Ordinal);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 200_000_000); // the table would take 13 GB
    }

    [Fact]
    public void Excel_cell_made_of_many_runs_is_read_in_linear_time()
    {
        const int runs = 300_000;
        using var file = Workbook(w =>
        {
            w.Write("""<row r="1"><c r="A1" t="inlineStr"><is>""");
            for (var i = 0; i < runs; i++)
                w.Write("<r><t>ab</t></r>");
            w.Write("</is></c></row>");
        });
        var before = GC.GetAllocatedBytesForCurrentThread();
        var text = (string)XlsxReader.Read(file, new XlsxOptions { HasHeader = false })[0]["A"]!;
        Assert.Equal(runs * 2, text.Length);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 200_000_000); // joining strings copies 180 GB
    }

    private static PdfDict Filter(params string[] names)
    {
        var filters = new PdfArr(names.Length);
        foreach (var name in names)
            filters.Add(PdfName.Of(name));
        var dict = new PdfDict(1);
        dict.Set("Filter", filters);
        return dict;
    }

    [Fact]
    public void Flate_bomb_is_refused_without_unpacking_it()
    {
        var bomb = StreamFilters.Deflate(new byte[64 * 1024 * 1024]);
        Assert.True(bomb.Length < 100_000);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<DecodedSizeException>(() => StreamFilters.Decode(bomb, Filter("FlateDecode"), 1_000_000));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 8_000_000);
    }

    [Fact]
    public void Every_step_of_a_filter_chain_is_limited()
    {
        var twice = StreamFilters.Deflate(StreamFilters.Deflate(new byte[16 * 1024 * 1024]));
        Assert.True(twice.Length < 2000);
        Assert.Throws<DecodedSizeException>(() => StreamFilters.Decode(twice, Filter("FlateDecode", "FlateDecode"), 1_000_000));
        Assert.Equal(16 * 1024 * 1024, StreamFilters.Decode(twice, Filter("FlateDecode", "FlateDecode"), 16 * 1024 * 1024).Length);
    }

    [Fact]
    public void Run_length_and_lzw_are_limited()
    {
        var runs = new byte[20_000];
        for (var i = 0; i < runs.Length; i += 2)
            runs[i] = 129; // 128 times the next byte
        Assert.Throws<DecodedSizeException>(() => StreamFilters.Decode(runs, Filter("RunLengthDecode"), 100_000));

        // Code 0, then always the entry that is just being made: 1, 2, 3, … bytes per code.
        var lzw = new List<byte>();
        uint buffer = 0;
        var bits = 0;
        for (int code = 257, width = 9; code < 4000; code++)
        {
            buffer = buffer << width | (uint)(code == 257 ? 0 : code);
            bits += width;
            while (bits >= 8)
            {
                lzw.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
            if (code + 2 >= 1 << width && width < 12)
                width++;
        }
        Assert.Throws<DecodedSizeException>(() => StreamFilters.Decode(lzw.ToArray(), Filter("LZWDecode"), 1000));
    }

    [Fact]
    public void Structure_of_a_loaded_file_is_limited_and_never_silently_incomplete()
    {
        var pdf = Ops.Document(300).ToArray();
        Assert.Equal(300, PdfOperation.Load(pdf).PageCount);
        ResourceLimits.MaxDecodedPdfBytes = 5000;
        var ex = Assert.ThrowsAny<PdfOperationException>(() => PdfOperation.Load(pdf).ToArray());
        Assert.Contains("MaxDecodedPdfBytes", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("jpg")]
    public void Image_with_too_many_pixels_is_not_decoded(string format)
    {
        var rgba = new byte[64 * 48 * 4];
        Random.Shared.NextBytes(rgba);
        var file = format switch
        {
            "png" => PngEncoderFor(rgba),
            "webp" => ImageCodecs.EncodeWebp(rgba, 64, 48, 90),
            _ => ImageCodecs.EncodeJpeg(rgba, 64, 48, 90),
        };
        Assert.Equal(64, ImageCodecs.DecodeToRgba(file).Width);
        ResourceLimits.MaxImagePixels = 64 * 48 - 1;
        var ex = Assert.Throws<ImageFormatException>(() => ImageCodecs.DecodeToRgba(file));
        Assert.Contains("MaxImagePixels", ex.Message, StringComparison.Ordinal);
        if (format != "jpg") // a JPEG goes into the PDF without being decoded
            Assert.Throws<ImageFormatException>(() => WithImage(file).ToArray());
    }

    [Theory]
    [InlineData(9000, 9000)] // under the pixel limit, but the data cannot be there
    [InlineData(200_000, 200_000)]
    public void Tiny_png_that_claims_to_be_huge_costs_no_memory(int width, int height)
    {
        var png = PngEncoderFor(new byte[64 * 48 * 4]);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc(png.AsSpan(12, 17)));
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<ImageFormatException>(() => ImageCodecs.DecodeToRgba(png));
        Assert.Throws<ImageFormatException>(() => PngDecoder.Read(png, CompressionLevel.Fastest));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2_000_000);
    }

    [Fact]
    public void Limits_must_be_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ResourceLimits.MaxImagePixels = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => ResourceLimits.MaxDecodedPdfBytes = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => ResourceLimits.MaxDecodedXlsxBytes = 0);
    }

    private static PdfDocument WithImage(byte[] file)
    {
        var doc = new PdfDocument();
        doc.AddPage(PageSize.A4, 40, page => page.Content.Image(Image.FromBytes(file)));
        return doc;
    }

    /// <summary>A PNG with an alpha channel (such an image is decoded, not copied into the PDF).</summary>
    private static byte[] PngEncoderFor(byte[] rgba) => ImageCodecs.EncodePng(rgba, 64, 48);

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }
}
