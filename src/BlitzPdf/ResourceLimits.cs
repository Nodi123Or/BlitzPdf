using BlitzPdf.Images;

namespace BlitzPdf;

/// <summary>
/// Limits for files that come from somebody else. A small compressed file can describe a huge amount of data; a file
/// that needs more than these limits is refused with an exception before the memory is used. The limits apply to the
/// whole process: set them once, at the start of the program.
/// </summary>
public static class ResourceLimits
{
    private static long s_maxImagePixels = 100_000_000;
    private static long s_maxDecodedPdfBytes = 256L * 1024 * 1024;
    private static long s_maxDecodedXlsxBytes = 256L * 1024 * 1024;
    private static long s_maxSvgElements = 1_000_000;

    /// <summary>
    /// The largest image that is decoded, in pixels (width × height); 100 million by default. A decoded pixel takes
    /// 4 bytes, and while an image is taken apart several copies of it are in memory: with the default, a PNG with
    /// transparency can take up to 2 GB. A larger image is an <see cref="ImageFormatException"/>.
    /// JPEG images, and PNG images without transparency, go into a PDF without being decoded, so the limit applies to
    /// them only when they are resampled or a page is exported as an image.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public static long MaxImagePixels
    {
        get => Volatile.Read(ref s_maxImagePixels);
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            Volatile.Write(ref s_maxImagePixels, value);
        }
    }

    /// <summary>
    /// The most data, in bytes, that one compressed stream of a loaded PDF may unpack to, and also the most that the
    /// structure of one file (its object and cross-reference streams) may take in total; 256 MB by default. More is a
    /// <see cref="PdfOperationException"/>. Images, fonts and page content that are only copied are not unpacked and
    /// do not count.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public static long MaxDecodedPdfBytes
    {
        get => Volatile.Read(ref s_maxDecodedPdfBytes);
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            Volatile.Write(ref s_maxDecodedPdfBytes, value);
        }
    }

    /// <summary>
    /// The most data, in bytes, that the parts of one Excel file (.xlsx) that are read may unpack to in total, and also
    /// the most that the table made from a sheet may take, at the size of a reference (8 bytes) for every cell between the first and the last
    /// column, also an empty one; 256 MB by default. More is a <see cref="FormatException"/>. The memory in use while
    /// a sheet is read can be several times higher.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public static long MaxDecodedXlsxBytes
    {
        get => Volatile.Read(ref s_maxDecodedXlsxBytes);
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            Volatile.Write(ref s_maxDecodedXlsxBytes, value);
        }
    }

    /// <summary>
    /// The most elements one SVG image may have when its references are followed; 1 million by default. An element
    /// counts again for every &lt;use&gt;, marker, pattern and clip path that repeats it, and more than once when it
    /// has a lot of data (about 250 characters of a path count as one element). More is an
    /// <see cref="ImageFormatException"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public static long MaxSvgElements
    {
        get => Volatile.Read(ref s_maxSvgElements);
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            Volatile.Write(ref s_maxSvgElements, value);
        }
    }

    /// <summary>Called by the image decoders before they allocate the pixels.</summary>
    internal static void CheckImage(string format, long width, long height)
    {
        var limit = MaxImagePixels;
        if (width * height > limit)
            throw new ImageFormatException(
                $"{format}: the image has {width} × {height} pixels; more than {limit} are not decoded (ResourceLimits.MaxImagePixels).");
    }

    /// <summary>Deflate packs at most 1032 bytes into one: less compressed data than that cannot hold the pixels.</summary>
    internal static void CheckPngData(long rawSize, long compressedSize)
    {
        if (rawSize / 1032 > compressedSize)
            throw new ImageFormatException("PNG: too little data in IDAT.");
    }
}
