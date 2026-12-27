using System.Buffers;
using System.IO.Compression;

namespace BlitzPdf.Images.Codecs;

/// <summary>
/// Entry point of the managed image codecs. Pixels are always RGBA, 8 bits per channel, rows from top to bottom,
/// with straight (not premultiplied) alpha.
/// </summary>
internal static class ImageCodecs
{
    /// <summary>
    /// Encodes as PNG (lossless). The smallest fitting color type is used: grayscale or RGB, with an alpha channel
    /// only when a pixel is not opaque.
    /// </summary>
    public static byte[] EncodePng(ReadOnlySpan<byte> rgba, int width, int height) => PngEncoder.Encode(rgba, width, height);

    /// <summary>
    /// Encodes as a baseline JPEG. <paramref name="quality"/> is 1–100 (libjpeg scale); chroma is subsampled 4:2:0
    /// below 90. JPEG has no transparency: the image is placed on a white background. Gray images get one component.
    /// </summary>
    public static byte[] EncodeJpeg(ReadOnlySpan<byte> rgba, int width, int height, int quality)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        var length = checked(width * height * 4);
        if (rgba.Length < length)
            throw new ArgumentException("The pixel buffer is smaller than width × height × 4 bytes.", nameof(rgba));
        rgba = rgba[..length];

        ImageOps.Analyze(rgba, out var opaque, out var gray);
        if (opaque && !gray)
            return JpegEncoder.Encode(rgba, width, height, 4, quality);

        var pool = ArrayPool<byte>.Shared;
        var buffer = pool.Rent(length);
        try
        {
            var pixels = buffer.AsSpan(0, length);
            if (opaque)
                rgba.CopyTo(pixels);
            else
                ImageOps.CompositeOverWhite(rgba, pixels);
            if (!gray)
                return JpegEncoder.Encode(pixels, width, height, 4, quality);
            // Gray stays gray over white; pack in place (the target index never passes the source index).
            for (var i = 0; i < width * height; i++)
                pixels[i] = pixels[i * 4];
            return JpegEncoder.Encode(pixels[..(width * height)], width, height, 1, quality);
        }
        finally
        {
            pool.Return(buffer);
        }
    }

    /// <summary>
    /// Encodes as WebP. The encoder is lossless (VP8L, with alpha): <paramref name="quality"/> (1–100) only selects
    /// how hard it searches for repetitions, a higher value giving a slightly smaller file.
    /// </summary>
    public static byte[] EncodeWebp(ReadOnlySpan<byte> rgba, int width, int height, int quality) =>
        Vp8LEncoder.Encode(rgba, width, height, quality);

    /// <summary>
    /// Decodes a PNG, JPEG, BMP or WebP file (detected from its first bytes). The EXIF orientation of a JPEG is
    /// applied, so the pixels are the image as it should be displayed.
    /// </summary>
    /// <exception cref="ImageFormatException">The format is unknown or the data is corrupted.</exception>
    public static (byte[] Rgba, int Width, int Height) DecodeToRgba(ReadOnlySpan<byte> encoded)
    {
        try
        {
            int width, height;
            byte[] rgba;
            if (PngDecoder.IsPng(encoded))
            {
                rgba = PngRgbaDecoder.Decode(encoded, out width, out height);
            }
            else if (JpegReader.IsJpeg(encoded))
            {
                rgba = JpegDecoder.Decode(encoded, out width, out height);
                var orientation = JpegDecoder.ReadOrientation(encoded);
                if (orientation != 1)
                    rgba = ImageOps.ApplyOrientation(rgba, ref width, ref height, orientation);
            }
            else if (WebpDecoder.IsWebp(encoded))
            {
                rgba = WebpDecoder.Decode(encoded, out width, out height);
            }
            else if (BmpDecoder.IsBmp(encoded))
            {
                rgba = BmpDecoder.Decode(encoded, out width, out height);
            }
            else
            {
                throw new ImageFormatException("Unsupported image format (JPEG, PNG, BMP and WebP are supported).");
            }
            return (rgba, width, height);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException or OverflowException)
        {
            // The decoders rely on bounds checks for data that lies about its own size.
            throw new ImageFormatException("The image data is corrupted.", e);
        }
    }
}

/// <summary>Turns decoded pixels into the data of a PDF image XObject (and its soft mask).</summary>
internal static class PdfImageEncoder
{
    /// <summary>Decodes a BMP or WebP file and prepares it losslessly (Flate with the PNG predictors, alpha as a soft mask).</summary>
    public static PdfImageData EncodeFile(byte[] data, ImageFormat format, double dpiX, double dpiY)
    {
        var (rgba, width, height) = ImageCodecs.DecodeToRgba(data);
        return Encode(rgba, width, height, 0, format, dpiX, dpiY, format == ImageFormat.Webp ? WebpDecoder.ColorProfile(data) : null);
    }

    /// <summary>
    /// Prepares pixels for PDF. <paramref name="jpegQuality"/> 0 = lossless (Flate, PNG predictors), 1–100 = the color
    /// as JPEG (DCT). Gray images use one channel; transparency goes into a Flate-compressed soft mask.
    /// </summary>
    public static PdfImageData Encode(ReadOnlySpan<byte> rgba, int width, int height, int jpegQuality, ImageFormat format, double dpiX, double dpiY, byte[]? profile = null)
    {
        var count = checked(width * height);
        rgba = rgba[..(count * 4)];
        ImageOps.Analyze(rgba, out var opaque, out var gray);
        // The profile of an RGB image describes three components; those of gray and CMYK images do not fit RGB pixels.
        profile = IccProfile.Check(profile, 3);
        gray &= profile is null;
        var channels = gray ? 1 : 3;
        var colorSpace = gray ? "/DeviceGray" : "/DeviceRGB";

        byte[] color;
        var entries = new PdfDictionaryBuilder();
        if (jpegQuality > 0)
        {
            if (gray)
            {
                var buffer = ArrayPool<byte>.Shared.Rent(count);
                try
                {
                    ImageOps.Pack(rgba, buffer, 1);
                    color = JpegEncoder.Encode(buffer.AsSpan(0, count), width, height, 1, jpegQuality);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
            else
            {
                color = JpegEncoder.Encode(rgba, width, height, 4, jpegQuality);
            }
            entries.Raw("/Filter/DCTDecode/ColorSpace").Raw(colorSpace).Raw("/BitsPerComponent 8");
        }
        else
        {
            color = DeflateFiltered(rgba, width, height, channels);
            entries.Raw("/Filter/FlateDecode/ColorSpace").Raw(colorSpace).Raw("/BitsPerComponent 8")
                .Raw("/DecodeParms<</Predictor 15/Colors ").Int(channels).Raw("/BitsPerComponent 8/Columns ").Int(width).Raw(">>");
        }

        byte[]? alpha = null;
        if (!opaque)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(count);
            try
            {
                for (var i = 0; i < count; i++)
                    buffer[i] = rgba[i * 4 + 3];
                using var output = new Pdf.ByteBuffer(count / 8 + 64);
                using (var zlib = new ZLibStream(new Pdf.ByteBufferStream(output), CompressionLevel.Fastest))
                    zlib.Write(buffer, 0, count);
                alpha = output.ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        return new PdfImageData
        {
            Format = format,
            Width = width,
            Height = height,
            DpiX = dpiX,
            DpiY = dpiY,
            Data = color,
            Entries = entries.ToArray(),
            Alpha = alpha,
            ColorProfile = profile,
        };
    }

    /// <summary>zlib data of the rows, each filtered with the best PNG filter (what <c>/Predictor 15</c> expects).</summary>
    private static byte[] DeflateFiltered(ReadOnlySpan<byte> rgba, int width, int height, int channels)
    {
        var rowBytes = width * channels;
        var pool = ArrayPool<byte>.Shared;
        var current = pool.Rent(rowBytes);
        var previous = pool.Rent(rowBytes);
        var candidate = pool.Rent(rowBytes + 1);
        var best = pool.Rent(rowBytes + 1);
        using var output = new Pdf.ByteBuffer(rowBytes * height / 4 + 256);
        try
        {
            previous.AsSpan(0, rowBytes).Clear();
            using (var zlib = new ZLibStream(new Pdf.ByteBufferStream(output), CompressionLevel.Fastest))
            {
                for (var y = 0; y < height; y++)
                {
                    var row = current.AsSpan(0, rowBytes);
                    ImageOps.Pack(rgba.Slice(y * width * 4, width * 4), row, channels);
                    PngEncoder.ChooseFilter(row, previous.AsSpan(0, rowBytes), channels, ref candidate, ref best);
                    zlib.Write(best, 0, rowBytes + 1);
                    (current, previous) = (previous, current);
                }
            }
            return output.ToArray();
        }
        finally
        {
            pool.Return(current);
            pool.Return(previous);
            pool.Return(candidate);
            pool.Return(best);
        }
    }
}
