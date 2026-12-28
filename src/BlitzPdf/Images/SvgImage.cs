using System.Text;
using BlitzPdf.Svg;

namespace BlitzPdf.Images;

/// <summary>
/// A vector image in SVG format, drawn as PDF vector graphics (sharp at any zoom, text stays text). Parse it once and
/// reuse the instance: in a document it is written once, and every further use costs a few bytes.
/// <code>
/// var chart = SvgImage.FromFile("chart.svg");
/// container.Svg(chart);
/// </code>
/// Supported are shapes, paths, transforms, styles (attributes, the style attribute and simple &lt;style&gt; rules),
/// opacity, linear and radial gradients, clip paths, &lt;use&gt;/&lt;symbol&gt;, text (in registered fonts) and embedded
/// PNG/JPEG images. Filters, masks, patterns and markers are skipped. See the documentation for details.
/// </summary>
public sealed class SvgImage
{
    private static int s_nextId;

    private SvgImage(SvgDrawing drawing)
    {
        Drawing = drawing;
        Id = Interlocked.Increment(ref s_nextId);
    }

    internal int Id { get; }

    internal SvgDrawing Drawing { get; }

    /// <summary>Width in pt (from the SVG's width, or its viewBox; 1 px = 0.75 pt).</summary>
    public double Width => Drawing.Width * 0.75;

    /// <summary>Height in pt.</summary>
    public double Height => Drawing.Height * 0.75;

    /// <summary>Width divided by height.</summary>
    public double AspectRatio => Drawing.Width / Drawing.Height;

    /// <summary>Parses SVG markup (the text of an .svg file).</summary>
    /// <exception cref="ImageFormatException">The text is not an SVG document.</exception>
    public static SvgImage Parse(string svg)
    {
        ArgumentNullException.ThrowIfNull(svg);
        return new SvgImage(SvgParser.Parse(new StringReader(svg), null));
    }

    /// <summary>
    /// Loads an .svg file. Images referenced by a relative path (&lt;image href="logo.png"&gt;) are read from the
    /// file's folder and the ones below it; remote URLs are never fetched.
    /// </summary>
    public static SvgImage FromFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var full = Path.GetFullPath(path);
        using var stream = File.OpenRead(full);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return new SvgImage(SvgParser.Parse(reader, Path.GetDirectoryName(full)));
    }

    /// <summary>Loads an SVG document from the bytes of an .svg file. Images referenced by a relative path are not loaded (there is no folder to look in).</summary>
    public static SvgImage FromBytes(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return FromStream(new MemoryStream(data, writable: false));
    }

    /// <summary>Loads an SVG document from a stream, which is left open (UTF-8 unless it starts with a byte order mark). Images referenced by a relative path are not loaded.</summary>
    public static SvgImage FromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return new SvgImage(SvgParser.Parse(reader, null));
    }
}
