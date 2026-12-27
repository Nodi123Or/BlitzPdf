using System.IO.Compression;
using System.Text;
using BlitzPdf.Images;
using BlitzPdf.Operations;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Images;

/// <summary>Colour profiles (ICC) of images are kept in the PDF.</summary>
public class ColorProfileTests
{
    /// <summary>A matrix profile whose red and green are swapped: a reader that uses it shows red as green.</summary>
    private static byte[] Profile(string description = "Swapped", string space = "RGB ")
    {
        byte[] Xyz(double x, double y, double z) => new BigEndian().Raw("XYZ "u8).U32(0).Fixed(x).Fixed(y).Fixed(z).ToArray();
        var text = new BigEndian().Raw("desc"u8).U32(0).U32(description.Length + 1).Raw(Encoding.ASCII.GetBytes(description)).Raw(new byte[1 + 78]);
        while (text.Length % 4 != 0)
            text.U8(0);
        var curve = new BigEndian().Raw("curv"u8).U32(0).U32(1).U16(0x0233).U16(0).ToArray();
        (string Tag, byte[] Data)[] tags =
        [
            ("desc", text.ToArray()), ("wtpt", Xyz(0.9642, 1, 0.8249)),
            ("rXYZ", Xyz(0.3851, 0.7169, 0.0971)), ("gXYZ", Xyz(0.4361, 0.2225, 0.0139)), ("bXYZ", Xyz(0.1431, 0.0606, 0.7141)),
            ("rTRC", curve), ("gTRC", curve), ("bTRC", curve),
        ];
        var size = 132 + 12 * tags.Length + tags.Sum(t => t.Data.Length);
        var w = new BigEndian().U32(size).U32(0).U32(0x02100000).Raw("mntr"u8).Raw(Encoding.ASCII.GetBytes(space)).Raw("XYZ "u8).Raw(new byte[12]).Raw("acsp"u8)
            .Raw(new byte[28]).Fixed(0.9642).Fixed(1).Fixed(0.8249).Raw(new byte[48]).U32(tags.Length);
        var offset = 132 + 12 * tags.Length;
        foreach (var (tag, data) in tags)
        {
            w.Raw(Encoding.ASCII.GetBytes(tag)).U32(offset).U32(data.Length);
            offset += data.Length;
        }
        foreach (var (_, data) in tags)
            w.Raw(data);
        return w.ToArray();
    }

    private static byte[] Zip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return output.ToArray();
    }

    private static byte[] Png(byte[]? profile, int colorType = 2)
    {
        var w = new BigEndian().Raw([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk("IHDR", new BigEndian().U32(8).U32(8).U8(8).U8(colorType).U8(0).U8(0).U8(0).ToArray());
        if (profile is not null)
            Chunk("iCCP", [.. "p\0\0"u8, .. Zip(profile)]);
        if (colorType == 3)
            Chunk("PLTE", [255, 0, 0]);
        byte[] pixel = colorType switch { 0 => [128], 3 => [0], 6 => [255, 0, 0, 200], _ => [255, 0, 0] };
        Chunk("IDAT", Zip([.. Enumerable.Range(0, 8).SelectMany(_ => Enumerable.Range(0, 8).SelectMany(_ => pixel).Prepend((byte)0))]));
        Chunk("IEND", []);
        return w.ToArray();

        void Chunk(string type, byte[] data)
        {
            byte[] body = [.. Encoding.ASCII.GetBytes(type), .. data];
            w.U32(data.Length).Raw(body).U32(Crc(body));
        }
    }

    private static uint Crc(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    private static byte[] Jpeg(byte[]? profile, int partSize = 60000)
    {
        var image = BlitzPdf.Images.Codecs.JpegEncoder.Encode(Enumerable.Repeat(new byte[] { 255, 0, 0, 255 }, 64).SelectMany(p => p).ToArray(), 8, 8, 4, 90);
        if (profile is null)
            return image;
        var w = new BigEndian().Raw(image.AsSpan(0, 2));
        var parts = profile.Chunk(partSize).ToArray();
        for (var i = 0; i < parts.Length; i++)
            w.U16(0xFFE2).U16(16 + parts[i].Length).Raw("ICC_PROFILE\0"u8).U8(i + 1).U8(parts.Length).Raw(parts[i]);
        return w.Raw(image.AsSpan(2)).ToArray();
    }

    private static byte[] Pdf(params byte[][] images)
    {
        var document = new PdfDocument();
        document.AddPage(new PageSize(100, 100), 0, page => page.Content.Column(c =>
        {
            foreach (var image in images)
                c.Item().Width(20).Image(Image.FromBytes(image));
        }));
        return document.ToArray();
    }

    private static List<PdfDict> Images(byte[] pdf)
    {
        var reader = new PdfReader(pdf, null);
        var page = (PdfDict)reader.Pages.First().Resolve();
        var objects = page.GetDict("Resources")!.GetDict("XObject")!;
        return [.. Enumerable.Range(0, objects.Count).Select(i => ((PdfStm)objects.ValueAt(i).Resolve()).Dict)];
    }

    private static PdfArr? Icc(PdfDict image)
    {
        var space = image.Get("ColorSpace") as PdfArr;
        if (space is not null && ((PdfName)space.Items[0]).Value == "Indexed")
            space = space.Items[1] as PdfArr;
        return space is not null && ((PdfName)space.Items[0]).Value == "ICCBased" ? space : null;
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(6)]
    public void Png_profile_is_used(int colorType)
    {
        var pdf = Pdf(Png(Profile(), colorType));
        Assert.Equal(Profile(), ((PdfStm)((PdfIndirect)Icc(Images(pdf)[0])!.Items[1]).Resolve()).Decode());
        // The reader applies it: red is shown as green.
        var pixel = PdfRasterizer.Render(pdf, 0, 1).Pixel(10, 10);
        Assert.True(pixel.G > 200 && pixel.R < 120, $"{pixel}");
    }

    [Theory]
    [InlineData(60000)]
    [InlineData(100)]
    public void Jpeg_profile_in_one_or_more_parts(int partSize)
    {
        var pdf = Pdf(Jpeg(Profile(), partSize));
        Assert.Equal(Profile(), ((PdfStm)((PdfIndirect)Icc(Images(pdf)[0])!.Items[1]).Resolve()).Decode());
    }

    [Fact]
    public void Equal_profiles_are_written_once()
    {
        var pdf = Pdf(Png(Profile()), Jpeg(Profile()), Png(Profile("Other")));
        Assert.Equal(2, Images(pdf).Select(i => ((PdfIndirect)Icc(i)!.Items[1]).Number).Distinct().Count());
    }

    [Fact]
    public void Profiles_that_say_nothing_or_do_not_fit_are_left_out()
    {
        Assert.All(Images(Pdf(Png(Profile("sRGB IEC61966-2.1")), Png(Profile(), 0), Png(Profile(space: "GRAY")), Png([1, 2, 3]), Jpeg(null), Jpeg("damaged"u8.ToArray()))),
            image => Assert.Null(Icc(image)));
    }

    [Fact]
    public void Recompressed_image_keeps_its_profile()
    {
        var document = new PdfDocument();
        document.AddPage(new PageSize(100, 100), 0, page => page.Content.Width(1).Image(Image.FromBytes(Png(Profile())).WithRasterDpi(72)));
        Assert.All(Images(document.ToArray()), image => Assert.NotNull(Icc(image)));
    }
}
