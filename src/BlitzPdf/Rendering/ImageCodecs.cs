namespace BlitzPdf.Rendering;

/// <summary>Encodes pixels to an image file. Pixels are RGBA, 8 bits per channel, NOT premultiplied, rows from the top.</summary>
internal delegate byte[] RgbaImageEncoder(ReadOnlySpan<byte> rgba, int width, int height, int quality);

/// <summary>Decodes an image file to RGBA pixels (8 bits per channel, not premultiplied, rows from the top).</summary>
internal delegate byte[] RgbaImageDecoder(ReadOnlySpan<byte> file, out int width, out int height);

/// <summary>The image codecs that page export needs besides PNG: connected to the codecs of the image layer (<see cref="Images.Codecs.ImageCodecs"/>).</summary>
internal static class ImageCodecs
{
    /// <summary>JPEG encoder; quality is 1–100. The alpha channel is ignored (pages are opaque for JPEG).</summary>
    public static RgbaImageEncoder? JpegEncoder { get; set; } = Images.Codecs.ImageCodecs.EncodeJpeg;

    /// <summary>WebP encoder; quality is 1–100 (100 may be encoded lossless).</summary>
    public static RgbaImageEncoder? WebpEncoder { get; set; } = Images.Codecs.ImageCodecs.EncodeWebp;

    /// <summary>JPEG decoder (baseline and progressive; gray, YCbCr and CMYK are the decoder's concern).</summary>
    public static RgbaImageDecoder? JpegDecoder { get; set; } = static (ReadOnlySpan<byte> file, out int width, out int height) =>
    {
        (var rgba, width, height) = Images.Codecs.ImageCodecs.DecodeToRgba(file);
        return rgba;
    };

    public static byte[] EncodeJpeg(ReadOnlySpan<byte> rgba, int width, int height, int quality) =>
        (JpegEncoder ?? throw new NotSupportedException("JPEG encoding is not available in this build (ImageCodecs.JpegEncoder is not connected)."))
        (rgba, width, height, quality);

    public static byte[] EncodeWebp(ReadOnlySpan<byte> rgba, int width, int height, int quality) =>
        (WebpEncoder ?? throw new NotSupportedException("WebP encoding is not available in this build (ImageCodecs.WebpEncoder is not connected)."))
        (rgba, width, height, quality);

    public static byte[] DecodeJpegToRgba(ReadOnlySpan<byte> jpeg, out int width, out int height) =>
        (JpegDecoder ?? throw new NotSupportedException("Rasterizing a JPEG image is not available in this build (ImageCodecs.JpegDecoder is not connected)."))
        (jpeg, out width, out height);
}
