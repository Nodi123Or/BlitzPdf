using System.Security.Cryptography;
using BlitzPdf.Images;
using BlitzPdf.Images.Codecs;

namespace BlitzPdf.Tests.Images.Codecs;

public class ImageCodecTests
{
    // ---- Test images ---------------------------------------------------------------------------

    /// <summary>Smooth color gradients with a little texture: behaves like a photograph.</summary>
    internal static byte[] Photo(int width, int height, bool alpha = false)
    {
        var rgba = new byte[width * height * 4];
        var random = new Random(42);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                rgba[i] = (byte)(127 + 120 * Math.Sin(x / 9.0) * Math.Cos(y / 13.0));
                rgba[i + 1] = (byte)Math.Clamp(x * 255 / Math.Max(1, width - 1) + random.Next(-6, 7), 0, 255);
                rgba[i + 2] = (byte)(y * 255 / Math.Max(1, height - 1));
                rgba[i + 3] = alpha ? (byte)Math.Clamp(400 - 8 * Math.Abs(x - width / 2) - 6 * Math.Abs(y - height / 2), 0, 255) : (byte)255;
            }
        }
        return rgba;
    }

    /// <summary>Flat areas of a few colors: behaves like a drawing or a screenshot.</summary>
    internal static byte[] Graphic(int width, int height, int colors, bool alpha = false)
    {
        var random = new Random(7);
        var palette = new (byte R, byte G, byte B, byte A)[colors];
        for (var i = 0; i < colors; i++)
            palette[i] = ((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), alpha && i % 3 == 0 ? (byte)(i % 2 * 128) : (byte)255);
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var c = palette[(x / 5 * 7 + y / 3 * 3 + x * y / 97) % colors];
                var i = (y * width + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (c.R, c.G, c.B, c.A);
            }
        }
        return rgba;
    }

    internal static double Psnr(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        Assert.Equal(a.Length, b.Length);
        double sum = 0;
        var n = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (i % 4 == 3)
                continue; // alpha
            double d = a[i] - b[i];
            sum += d * d;
            n++;
        }
        return sum == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / (sum / n));
    }

    public static TheoryData<string, int, int> LosslessCases => new()
    {
        { "photo", 61, 47 }, { "photo-alpha", 61, 47 }, { "photo", 1, 1 }, { "photo", 3, 200 }, { "photo", 200, 3 }, { "photo", 256, 130 },
        { "graphic-1", 9, 7 }, { "graphic-2", 33, 20 }, { "graphic-4", 33, 20 }, { "graphic-5", 50, 41 }, { "graphic-16", 50, 41 },
        { "graphic-17", 50, 41 }, { "graphic-200", 90, 60 }, { "graphic-9-alpha", 45, 31 }, { "graphic-300", 120, 80 },
        { "gray", 40, 30 }, { "gray-alpha", 40, 30 },
    };

    private static byte[] Make(string kind, int width, int height)
    {
        var parts = kind.Split('-');
        var alpha = parts[^1] == "alpha";
        switch (parts[0])
        {
            case "photo":
                return Photo(width, height, alpha);
            case "gray":
            {
                var rgba = Photo(width, height, alpha);
                for (var i = 0; i < rgba.Length; i += 4)
                    rgba[i] = rgba[i + 2] = rgba[i + 1];
                return rgba;
            }
            default:
                return Graphic(width, height, int.Parse(parts[1]), alpha);
        }
    }

    // ---- Round trips ---------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(LosslessCases))]
    public void Png_round_trip_is_exact(string kind, int width, int height)
    {
        var rgba = Make(kind, width, height);
        var png = ImageCodecs.EncodePng(rgba, width, height);
        var (decoded, w, h) = ImageCodecs.DecodeToRgba(png);
        Assert.Equal((width, height), (w, h));
        Assert.True(rgba.AsSpan().SequenceEqual(decoded));

        // The smallest color type is chosen (IHDR color type at byte 25): no alpha channel for opaque images, one channel for gray.
        var expectedType = (kind.StartsWith("gray"), kind.EndsWith("alpha")) switch { (true, false) => 0, (true, true) => 4, (false, false) => 2, _ => 6 };
        Assert.Equal(expectedType, png[25]);
        // The existing PNG path of Image accepts the file too.
        Assert.Equal((width, height), (Image.FromBytes(png).Width, Image.FromBytes(png).Height));
        Image.FromBytes(png).Prepare();
    }

    [Theory]
    [MemberData(nameof(LosslessCases))]
    public void Webp_round_trip_is_exact(string kind, int width, int height)
    {
        var rgba = Make(kind, width, height);
        foreach (var quality in new[] { 1, 75, 100 })
        {
            var webp = ImageCodecs.EncodeWebp(rgba, width, height, quality);
            Assert.True(webp.AsSpan(0, 4).SequenceEqual("RIFF"u8) && webp.AsSpan(8, 8).SequenceEqual("WEBPVP8L"u8));
            Assert.Equal(webp.Length - 8, BitConverter.ToInt32(webp, 4));
            Assert.Equal(0, webp.Length % 2);
            var (decoded, w, h) = ImageCodecs.DecodeToRgba(webp);
            Assert.Equal((width, height), (w, h));
            Assert.True(rgba.AsSpan().SequenceEqual(decoded), $"{kind} {width}x{height} quality {quality}");
        }
    }

    [Fact]
    public void Webp_keeps_the_color_of_fully_transparent_pixels()
    {
        byte[] rgba = [10, 20, 30, 0, 200, 100, 50, 0, 1, 2, 3, 255, 9, 8, 7, 1];
        var (decoded, _, _) = ImageCodecs.DecodeToRgba(ImageCodecs.EncodeWebp(rgba, 2, 2, 75));
        Assert.Equal(rgba, decoded);
    }

    [Fact]
    public void Webp_and_png_compress_flat_graphics_well()
    {
        var rgba = Graphic(300, 200, 12);
        var webp = ImageCodecs.EncodeWebp(rgba, 300, 200, 75);
        var png = ImageCodecs.EncodePng(rgba, 300, 200);
        Assert.True(webp.Length < rgba.Length / 25 && webp.Length < png.Length, $"WebP: {webp.Length} bytes, PNG: {png.Length} bytes");
        Assert.True(png.Length < rgba.Length / 6, $"PNG: {png.Length} bytes");

        // A photograph: the predictors must bring it clearly below the raw size (3 bytes per pixel).
        var photo = Photo(256, 192);
        var photoWebp = ImageCodecs.EncodeWebp(photo, 256, 192, 75);
        Assert.True(photoWebp.Length < 256 * 192 * 3 / 2, $"WebP photo: {photoWebp.Length} bytes");
    }

    [Theory]
    [InlineData(10, 24, 2.5)]
    [InlineData(50, 30, 6)]
    [InlineData(75, 32, 9)]
    [InlineData(90, 36, 25)]
    [InlineData(100, 44, 100)]
    public void Jpeg_round_trip_quality(int quality, double minPsnr, double maxPercentOfRaw)
    {
        const int width = 203, height = 149; // not a multiple of the MCU size
        var rgba = Photo(width, height);
        var jpeg = ImageCodecs.EncodeJpeg(rgba, width, height, quality);
        var (decoded, w, h) = ImageCodecs.DecodeToRgba(jpeg);
        Assert.Equal((width, height), (w, h));
        var psnr = Psnr(rgba, decoded);
        Assert.True(psnr >= minPsnr, $"quality {quality}: PSNR {psnr:F2} dB");
        Assert.True(jpeg.Length <= width * height * 3 * maxPercentOfRaw / 100, $"quality {quality}: {jpeg.Length} bytes");

        // Chroma subsampling 4:2:0 below quality 90 (SOF0: sampling factors of the first component), 4:4:4 from there on.
        var sof = jpeg.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xC0]);
        Assert.Equal(3, jpeg[sof + 9]);
        Assert.Equal(quality < 90 ? 0x22 : 0x11, jpeg[sof + 11]);
        // Image reads it as a JPEG and embeds it unchanged.
        var image = Image.FromBytes(jpeg);
        Assert.Equal((ImageFormat.Jpeg, width, height), (image.Format, image.Width, image.Height));
    }

    [Fact]
    public void Jpeg_quality_orders_size_and_error()
    {
        var rgba = Photo(160, 120);
        var sizes = new List<int>();
        var errors = new List<double>();
        foreach (var quality in new[] { 5, 25, 50, 75, 95 })
        {
            var jpeg = ImageCodecs.EncodeJpeg(rgba, 160, 120, quality);
            sizes.Add(jpeg.Length);
            errors.Add(Psnr(rgba, ImageCodecs.DecodeToRgba(jpeg).Rgba));
        }
        Assert.Equal(sizes.Order(), sizes);
        Assert.Equal(errors.Order(), errors);
    }

    [Fact]
    public void Jpeg_of_a_gray_image_has_one_component()
    {
        var rgba = Make("gray", 70, 50);
        var jpeg = ImageCodecs.EncodeJpeg(rgba, 70, 50, 85);
        var sof = jpeg.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xC0]);
        Assert.Equal(1, jpeg[sof + 9]);
        var (decoded, _, _) = ImageCodecs.DecodeToRgba(jpeg);
        Assert.True(Psnr(rgba, decoded) > 36);
        for (var i = 0; i < decoded.Length; i += 4)
            Assert.True(decoded[i] == decoded[i + 1] && decoded[i] == decoded[i + 2]);
    }

    [Fact]
    public void Jpeg_places_transparent_pixels_on_white()
    {
        var rgba = new byte[16 * 16 * 4]; // black, fully transparent
        var (decoded, _, _) = ImageCodecs.DecodeToRgba(ImageCodecs.EncodeJpeg(rgba, 16, 16, 90));
        Assert.All(decoded, v => Assert.True(v >= 250));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(7, 3)]
    [InlineData(8, 8)]
    [InlineData(17, 16)]
    [InlineData(16, 33)]
    public void Jpeg_handles_sizes_around_the_block_size(int width, int height)
    {
        var rgba = Photo(width, height);
        foreach (var quality in new[] { 60, 95 })
        {
            var (decoded, w, h) = ImageCodecs.DecodeToRgba(ImageCodecs.EncodeJpeg(rgba, width, height, quality));
            Assert.Equal((width, height), (w, h));
            Assert.True(Psnr(rgba, decoded) > (quality < 90 ? 18 : 22), $"{width}x{height} q{quality}: {Psnr(rgba, decoded):F1} dB");
        }
    }

    [Fact]
    public void Jpeg_flat_color_is_reproduced_exactly_enough()
    {
        var rgba = new byte[40 * 24 * 4];
        for (var i = 0; i < rgba.Length; i += 4)
            (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (200, 60, 120, 255);
        var (decoded, _, _) = ImageCodecs.DecodeToRgba(ImageCodecs.EncodeJpeg(rgba, 40, 24, 75));
        for (var i = 0; i < rgba.Length; i++)
            Assert.InRange(decoded[i] - rgba[i], -2, 2);
    }

    // ---- Real files ----------------------------------------------------------------------------

    public static TheoryData<string> RealFiles => new(CodecTestFiles.All.Select(e => e.Name));

    [Theory]
    [MemberData(nameof(RealFiles))]
    public void Real_file_decodes_to_the_pixels_of_the_reference_decoder(string name)
    {
        var entry = CodecTestFiles.Get(name);
        var (rgba, width, height) = ImageCodecs.DecodeToRgba(entry.Bytes);
        Assert.Equal((entry.Width, entry.Height), (width, height));
        Assert.True(entry.Sha256 == Convert.ToHexString(SHA256.HashData(rgba)), $"{entry.Description}: the pixels differ from the reference decoder");

        var image = Image.FromBytes(entry.Bytes);
        Assert.Equal((entry.Width, entry.Height), (image.Width, image.Height));
        var expectedFormat = name.StartsWith("Jpeg") ? ImageFormat.Jpeg : name.StartsWith("Png") ? ImageFormat.Png : ImageFormat.Webp;
        Assert.Equal(expectedFormat, image.Format);
    }

    [Fact]
    public void Lossy_webp_is_close_to_its_source()
    {
        // Independent of the hashes: the decoded pictures show the generator's gradient (red channel is a product of sines).
        foreach (var name in new[] { "Vp8Quality50", "Vp8Quality100", "JpegBaseline420", "JpegProgressive420", "Vp8LPhoto" })
        {
            var entry = CodecTestFiles.Get(name);
            var (rgba, w, h) = ImageCodecs.DecodeToRgba(entry.Bytes);
            double error = 0;
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var expectedBlue = (y * 255 / (h - 1)) ^ ((x / 8 + y / 8) % 2 != 0 ? 16 : 0);
                    error += Math.Abs(rgba[(y * w + x) * 4 + 2] - expectedBlue);
                }
            }
            Assert.True(error / (w * h) < 12, $"{name}: mean blue error {error / (w * h):F1}");
        }
    }

    [Fact]
    public void Truncated_and_damaged_files_throw_ImageFormatException()
    {
        foreach (var entry in CodecTestFiles.All)
        {
            var bytes = entry.Bytes;
            foreach (var keep in new[] { 0.2, 0.5, 0.8 })
            {
                var cut = bytes.AsSpan(0, (int)(bytes.Length * keep)).ToArray();
                Try(cut, $"{entry.Name} cut at {keep}");
            }
            var random = new Random(entry.Name.Length);
            for (var round = 0; round < 20; round++)
            {
                var damaged = (byte[])bytes.Clone();
                for (var k = 0; k < 3; k++)
                    damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
                Try(damaged, $"{entry.Name} damaged, round {round}");
            }
        }

        static void Try(byte[] data, string what)
        {
            try
            {
                ImageCodecs.DecodeToRgba(data);
            }
            catch (ImageFormatException)
            {
            }
            catch (Exception e)
            {
                Assert.Fail($"{what}: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    [Fact]
    public void Unknown_data_is_rejected()
    {
        Assert.Throws<ImageFormatException>(() => ImageCodecs.DecodeToRgba([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16]));
        Assert.Throws<ImageFormatException>(() => ImageCodecs.DecodeToRgba("RIFF\0\0\0\0WEBPVP8 \0\0\0\0"u8));
        Assert.Throws<ImageFormatException>(() => ImageCodecs.DecodeToRgba([]));
    }

    // ---- Alpha filters -------------------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Alpha_unfilter_inverts_the_prediction(int filter)
    {
        const int width = 13, height = 9;
        var plane = new byte[width * height];
        new Random(3).NextBytes(plane);
        for (var i = 0; i < plane.Length; i++)
            plane[i] = (byte)(plane[i] / 8 + i); // smooth with wrap-around

        // Forward filter as the format defines it.
        var filtered = new byte[plane.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                int left = x > 0 ? plane[y * width + x - 1] : y > 0 ? plane[(y - 1) * width] : 0;
                int top = y > 0 ? plane[(y - 1) * width + x] : left;
                int topLeft = y > 0 && x > 0 ? plane[(y - 1) * width + x - 1] : top;
                var prediction = y == 0 ? left : filter switch
                {
                    1 => left,
                    2 => top,
                    _ => x == 0 ? top : Math.Clamp(left + top - topLeft, 0, 255),
                };
                filtered[y * width + x] = (byte)(plane[y * width + x] - prediction);
            }
        }
        WebpDecoder.Unfilter(filtered, width, height, filter);
        Assert.Equal(plane, filtered);
    }

    // ---- Resampling ----------------------------------------------------------------------------

    [Fact]
    public void Downscaling_averages_the_covered_area()
    {
        // 4 x 4 → 2 x 2: every output pixel is the mean of a 2 x 2 block.
        var rgba = new byte[4 * 4 * 4];
        for (var i = 0; i < 16; i++)
            (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = ((byte)(i * 16), (byte)(255 - i * 16), (byte)(i % 4 * 80), 255);
        var half = ImageResampler.Resize(rgba, 4, 4, 2, 2);
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 2; x++)
            {
                for (var c = 0; c < 4; c++)
                {
                    var sum = 0;
                    foreach (var (dx, dy) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
                        sum += rgba[((y * 2 + dy) * 4 + x * 2 + dx) * 4 + c];
                    Assert.InRange(half[(y * 2 + x) * 4 + c] - sum / 4.0, -1, 1);
                }
            }
        }

        // 3 x 1 → 2 x 1: weights 2/3 and 1/3.
        byte[] row = [0, 0, 0, 255, 90, 90, 90, 255, 240, 240, 240, 255];
        var two = ImageResampler.Resize(row, 3, 1, 2, 1);
        Assert.InRange(two[0], 29, 31);
        Assert.InRange(two[4], 189, 191);
    }

    [Fact]
    public void Resampling_keeps_flat_colors_and_the_mean()
    {
        var flat = new byte[50 * 30 * 4];
        for (var i = 0; i < flat.Length; i += 4)
            (flat[i], flat[i + 1], flat[i + 2], flat[i + 3]) = (13, 200, 77, 255);
        foreach (var (w, h) in new[] { (7, 5), (49, 29), (17, 30), (120, 71), (50, 90), (1, 1) })
        {
            var resized = ImageResampler.Resize(flat, 50, 30, w, h);
            Assert.Equal(w * h * 4, resized.Length);
            for (var i = 0; i < resized.Length; i += 4)
                Assert.True((13, 200, 77, 255) == (resized[i], resized[i + 1], resized[i + 2], resized[i + 3]), $"{w}x{h} at {i / 4}");
        }

        var photo = Photo(200, 120);
        var small = ImageResampler.Resize(photo, 200, 120, 37, 23);
        for (var c = 0; c < 3; c++)
        {
            double meanBig = 0, meanSmall = 0;
            for (var i = c; i < photo.Length; i += 4)
                meanBig += photo[i];
            for (var i = c; i < small.Length; i += 4)
                meanSmall += small[i];
            Assert.InRange(meanBig / (200 * 120) - meanSmall / (37 * 23), -1.5, 1.5);
        }
    }

    [Fact]
    public void Resampling_is_premultiplied()
    {
        // A red opaque pixel beside a fully transparent green one: the green must not leak into the result.
        byte[] rgba = [255, 0, 0, 255, 0, 255, 0, 0];
        var one = ImageResampler.Resize(rgba, 2, 1, 1, 1);
        Assert.InRange(one[3], 127, 128);
        Assert.InRange(one[0], 253, 255);
        Assert.InRange(one[1], 0, 2);
    }

    [Fact]
    public void Upscaling_is_smooth_and_keeps_the_range()
    {
        // A horizontal ramp stays monotonic and inside the original range; pixel centers stay in place.
        var rgba = new byte[8 * 2 * 4];
        for (var y = 0; y < 2; y++)
            for (var x = 0; x < 8; x++)
                (rgba[(y * 8 + x) * 4], rgba[(y * 8 + x) * 4 + 3]) = ((byte)(20 + x * 30), 255);
        var big = ImageResampler.Resize(rgba, 8, 2, 32, 8);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 1; x < 32; x++)
                Assert.True(big[(y * 32 + x) * 4] >= big[(y * 32 + x - 1) * 4], $"not monotonic at {x}");
            Assert.InRange(big[y * 32 * 4], 18, 24);
            Assert.InRange(big[(y * 32 + 31) * 4], 226, 232);
        }
    }

    [Fact]
    public void Orientation_turns_pixels_like_exif_says()
    {
        // 2 x 1 image "A B": orientation 6 (to be rotated 90° clockwise) gives A above B; 8 gives B above A; 2 mirrors.
        byte[] rgba = [1, 1, 1, 255, 2, 2, 2, 255];
        int w = 2, h = 1;
        var turned = ImageOps.ApplyOrientation(rgba, ref w, ref h, 6);
        Assert.Equal((1, 2), (w, h));
        Assert.Equal((1, 2), (turned[0], turned[4]));

        (w, h) = (2, 1);
        turned = ImageOps.ApplyOrientation(rgba, ref w, ref h, 8);
        Assert.Equal((1, 2), (w, h));
        Assert.Equal((2, 1), (turned[0], turned[4]));

        (w, h) = (2, 1);
        turned = ImageOps.ApplyOrientation(rgba, ref w, ref h, 2);
        Assert.Equal((2, 1, 2, 1), (w, h, turned[0], turned[4]));
    }
}
