using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BlitzPdf.Fonts;

namespace BlitzPdf.Pdf;

/// <summary>Document metadata (the <c>/Info</c> dictionary).</summary>
internal sealed class PdfMetadata
{
    public string? Title { get; set; }
    public string? Author { get; set; }
    public string? Subject { get; set; }
    public string? Keywords { get; set; }
    public string? Creator { get; set; }
    public string Producer { get; set; } = BlitzPdfInfo.Producer;
    public DateTimeOffset? CreationDate { get; set; }
    public DateTimeOffset? ModifiedDate { get; set; }
}

/// <summary>A clickable page area that opens a URI. Coordinates are in the PDF system (bottom left).</summary>
internal readonly record struct PdfLink(double X, double Y, double Width, double Height, string Uri);

/// <summary>Fonts built into every PDF viewer (they are not embedded in the file).</summary>
internal enum StandardFont
{
    Helvetica, HelveticaBold, HelveticaOblique, HelveticaBoldOblique,
    TimesRoman, TimesBold, TimesItalic, TimesBoldItalic,
    Courier, CourierBold, CourierOblique, CourierBoldOblique,
    Symbol, ZapfDingbats,
}

internal sealed class PdfWriterOptions
{
    /// <summary>
    /// Flate compression level. <see cref="CompressionLevel.Fastest"/> is the default because
    /// speed is the primary goal; the final choice is confirmed by measurement.
    /// </summary>
    public CompressionLevel Compression { get; init; } = CompressionLevel.Fastest;

    public string Version { get; init; } = "1.7";

    /// <summary>Object streams + xref stream (PDF 1.5): smaller file, especially with many links.</summary>
    public bool ObjectStreams { get; init; }
}

/// <summary>
/// Assembles a PDF document: pages, the shared resource dictionary, links and metadata.
/// Pages are written immediately as they are added (streaming); /Pages, resources, fonts, /Info and
/// the catalog are written at the end in <see cref="Close"/>.
/// </summary>
/// <remarks>
/// All pages share ONE <c>/Resources</c> object with all of the document's fonts and images.
/// Viewers do not care, and it avoids writing a dictionary per page.
/// </remarks>
internal sealed class PdfDocumentWriter : IDisposable
{
    private readonly PdfWriter _w;
    private readonly PdfRef _pagesRef;
    private readonly PdfRef _resourcesRef;
    private readonly List<int> _pages = [];
    private readonly List<PdfFontResource> _fonts = [];
    private readonly List<(PdfFontResource Resource, StandardFont Font)> _standardFonts = [];
    private readonly List<PdfRef> _annotationRefs = [];
    private readonly Dictionary<int, EmbeddedFont> _embeddedFonts = [];
    private readonly Dictionary<int, PdfImageResource> _images = [];
    private readonly List<PdfImageResource> _imageList = [];
    private readonly List<OutlineEntry> _outline = [];
    private readonly Dictionary<(double Fill, double Stroke), byte[]> _alphaStates = [];
    private readonly Dictionary<object, PdfImageResource> _forms = [];
    private readonly List<PdfImageResource> _formList = [];
    private readonly Dictionary<string, (byte[] Name, PdfRef Reference)> _shadings = new(StringComparer.Ordinal);

    private readonly record struct OutlineEntry(string Title, int Level, PdfRef Page, double Top);

    /// <summary>
    /// Bookmark (outline item) that leads to <paramref name="page"/>, at height <paramref name="top"/>
    /// in PDF coordinates. <paramref name="level"/> 0 = top level; a higher level is nested under the preceding
    /// item of a lower level.
    /// </summary>
    public void AddBookmark(string title, int level, PendingPage page, double top)
    {
        ArgumentNullException.ThrowIfNull(title);
        ThrowIfClosed();
        _outline.Add(new OutlineEntry(title, Math.Max(0, level), page.Reference, top));
    }
    private bool _closed;
    private int _openPages;

    public PdfDocumentWriter(Stream output, PdfWriterOptions? options = null)
    {
        options ??= new PdfWriterOptions();
        _w = new PdfWriter(output, options.Compression, options.ObjectStreams);
        _w.WriteHeader(options.Version);
        _pagesRef = _w.Allocate();
        _resourcesRef = _w.Allocate();
    }

    public PdfMetadata Metadata { get; } = new();

    public int PageCount => _pages.Count;

    /// <summary>Position in the output (size of the part of the file written so far).</summary>
    public long Position => _w.Position;

    internal PdfWriter LowLevel => _w;

    /// <summary>Registers a font in the document resources and returns its name (<c>/F1</c>, <c>/F2</c>…).</summary>
    public PdfFontResource GetStandardFont(StandardFont font)
    {
        foreach (var (resource, f) in _standardFonts)
            if (f == font)
                return resource;

        var created = RegisterFont();
        _standardFonts.Add((created, font));
        return created;
    }

    /// <summary>
    /// Embedded TrueType/OpenType font. The same <see cref="FontFace"/> in a document = one resource;
    /// only the subset of glyphs used via <see cref="EmbeddedFont.Encode"/> goes into the PDF.
    /// </summary>
    public EmbeddedFont GetFont(FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (_embeddedFonts.TryGetValue(face.Id, out var existing))
            return existing;

        var font = new EmbeddedFont(face, NextFontName(), _w.Allocate());
        _fonts.Add(font);
        _embeddedFonts.Add(face.Id, font);
        return font;
    }

    /// <summary>
    /// Image as an XObject. The same <see cref="Images.Image"/> instance is written to the document only once
    /// (immediately, so memory does not grow with the page count), and every use is just <c>/ImN Do</c>.
    /// </summary>
    /// <summary>
    /// Name of a graphics state (ExtGState) resource with the given fill and stroke opacity (0–1);
    /// select it with <see cref="ContentStream.SetGraphicsState"/>. Equal opacities share one resource.
    /// </summary>
    public byte[] GetAlphaState(double fillAlpha, double strokeAlpha)
    {
        ThrowIfClosed();
        fillAlpha = Math.Round(Math.Clamp(fillAlpha, 0, 1), 3);
        strokeAlpha = Math.Round(Math.Clamp(strokeAlpha, 0, 1), 3);
        if (!_alphaStates.TryGetValue((fillAlpha, strokeAlpha), out var name))
        {
            name = System.Text.Encoding.ASCII.GetBytes("GS" + (_alphaStates.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            _alphaStates.Add((fillAlpha, strokeAlpha), name);
        }
        return name;
    }

    public PdfImageResource GetImage(Images.Image image)
    {
        ArgumentNullException.ThrowIfNull(image);
        ThrowIfClosed();
        if (_images.TryGetValue(image.Id, out var existing))
            return existing;

        var data = image.Prepare();
        PdfRef? maskRef = null;
        if (data.Alpha is { } alpha)
        {
            maskRef = _w.Allocate();
            var maskEntries = new Images.PdfDictionaryBuilder()
                .Raw("/Type/XObject/Subtype/Image/Width ").Int(data.Width).Raw("/Height ").Int(data.Height)
                .Raw("/ColorSpace/DeviceGray/BitsPerComponent 8/Filter/FlateDecode").ToArray();
            _w.WriteEncodedStream(maskRef.Value, alpha, maskEntries);
        }

        var reference = _w.Allocate();
        var entries = new Images.PdfDictionaryBuilder()
            .Raw("/Type/XObject/Subtype/Image/Width ").Int(data.Width).Raw("/Height ").Int(data.Height);
        if (maskRef is { } m)
            entries.Raw("/SMask ").Int(m.Number).Raw(" 0 R");
        var head = entries.ToArray();
        var all = new byte[head.Length + data.Entries.Length];
        head.CopyTo(all, 0);
        data.Entries.CopyTo(all, head.Length);
        _w.WriteEncodedStream(reference, data.Data, all);

        var resource = new PdfImageResource(Encoding.ASCII.GetBytes($"Im{_imageList.Count + 1}"), reference, data.Width, data.Height);
        _images.Add(image.Id, resource);
        _imageList.Add(resource);
        return resource;
    }

    /// <summary>
    /// A form XObject (reusable content, ISO 32000-1, 8.10) drawn once by <paramref name="draw"/> and then shared:
    /// the same <paramref name="key"/> returns the same form, so content used on many pages is written only once.
    /// The form uses the document's shared resources; its bounding box is (0, 0, width, height).
    /// </summary>
    public PdfImageResource GetForm(object key, double width, double height, Action<ContentStream> draw)
    {
        ArgumentNullException.ThrowIfNull(key);
        ThrowIfClosed();
        if (_forms.TryGetValue(key, out var existing))
            return existing;

        using var content = new ContentStream();
        draw(content);
        var reference = _w.Allocate();
        var entries = new ByteBuffer(96);
        try
        {
            entries.Write("/Type/XObject/Subtype/Form/BBox[0 0 "u8);
            entries.WriteReal(width);
            entries.Write((byte)' ');
            entries.WriteReal(height);
            entries.Write("]/Resources "u8);
            entries.WriteRef(_resourcesRef);
            _w.WriteStream(reference, content.Bytes, entries.WrittenSpan);
        }
        finally
        {
            entries.Dispose();
        }
        var resource = new PdfImageResource(Encoding.ASCII.GetBytes($"Fm{_formList.Count + 1}"), reference, 0, 0);
        _forms.Add(key, resource);
        _formList.Add(resource);
        return resource;
    }

    /// <summary>
    /// A shading (gradient) resource from its dictionary, e.g. <c>&lt;&lt;/ShadingType 2/ColorSpace/DeviceRGB…&gt;&gt;</c>;
    /// paint it with <see cref="ContentStream.PaintShading"/>. Equal dictionaries share one resource.
    /// </summary>
    public byte[] GetShading(string dictionary)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        ThrowIfClosed();
        if (_shadings.TryGetValue(dictionary, out var existing))
            return existing.Name;
        var reference = _w.Allocate();
        _w.BeginObject(reference);
        _w.Out.Write(Encoding.ASCII.GetBytes(dictionary));
        _w.EndObject();
        var name = Encoding.ASCII.GetBytes($"Sh{_shadings.Count + 1}");
        _shadings.Add(dictionary, (name, reference));
        return name;
    }

    private PdfFontResource RegisterFont()
    {
        var resource = new PdfFontResource(NextFontName(), _w.Allocate());
        _fonts.Add(resource);
        return resource;
    }

    private byte[] NextFontName() => Encoding.ASCII.GetBytes($"F{_fonts.Count + 1}");

    /// <summary>A page with a single content stream, completed immediately.</summary>
    /// <param name="width">Page width in pt (A4 = 595.28).</param>
    /// <param name="height">Page height in pt (A4 = 841.89).</param>
    /// <param name="content">Page content; copied immediately, so it can be reused.</param>
    /// <param name="links">Clickable areas (URI links) in PDF coordinates (bottom left).</param>
    public void AddPage(double width, double height, ContentStream content, ReadOnlySpan<PdfLink> links = default)
    {
        var page = BeginPage(width, height);
        AddContent(page, content);
        foreach (var link in links)
            page.Links.Add(link);
        CompletePage(page);
    }

    /// <summary>
    /// Starts a page whose content is written in several parts (e.g. the body immediately, and the header/footer
    /// only once the total page count is known). Page order = call order.
    /// </summary>
    public PendingPage BeginPage(double width, double height)
    {
        ThrowIfClosed();
        var page = new PendingPage(width, height, _w.Allocate());
        _pages.Add(page.Reference.Number);
        _openPages++;
        return page;
    }

    /// <summary>
    /// Writes (compresses) the page content stream immediately; the stream can be reused. With <paramref name="first"/>
    /// it is painted before the streams added so far, i.e. under them.
    /// </summary>
    public void AddContent(PendingPage page, ContentStream content, bool first = false)
    {
        if (page.Completed)
            throw new InvalidOperationException("The page is already completed.");
        var contentRef = _w.Allocate();
        _w.WriteStream(contentRef, content.Bytes);
        page.Contents.Insert(first ? 0 : page.Contents.Count, contentRef);
    }

    /// <summary>Writes the page dictionary (with all content streams and links).</summary>
    public void CompletePage(PendingPage page)
    {
        if (page.Completed)
            throw new InvalidOperationException("The page is already completed.");

        _annotationRefs.Clear();
        foreach (var _ in page.Links)
            _annotationRefs.Add(_w.Allocate());

        var b = _w.Out;
        _w.BeginObject(page.Reference);
        b.Write("<</Type/Page/Parent "u8);
        b.WriteRef(_pagesRef);
        b.Write("/MediaBox[0 0 "u8);
        b.WriteReal(page.Width);
        b.Write((byte)' ');
        b.WriteReal(page.Height);
        b.Write("]/Resources "u8);
        b.WriteRef(_resourcesRef);
        b.Write("/Contents"u8);
        if (page.Contents.Count == 1)
        {
            b.Write((byte)' ');
            b.WriteRef(page.Contents[0]);
        }
        else
        {
            b.Write((byte)'[');
            for (var i = 0; i < page.Contents.Count; i++)
            {
                if (i > 0)
                    b.Write((byte)' ');
                b.WriteRef(page.Contents[i]);
            }
            b.Write((byte)']');
        }
        if (_annotationRefs.Count > 0)
        {
            b.Write("/Annots["u8);
            for (var i = 0; i < _annotationRefs.Count; i++)
            {
                if (i > 0)
                    b.Write((byte)' ');
                b.WriteRef(_annotationRefs[i]);
            }
            b.Write((byte)']');
        }
        b.Write(">>"u8);
        _w.EndObject();

        for (var i = 0; i < page.Links.Count; i++)
            WriteLinkAnnotation(_annotationRefs[i], page.Links[i]);

        page.Completed = true;
        _openPages--;
    }

    private void WriteLinkAnnotation(PdfRef reference, in PdfLink link)
    {
        var b = _w.Out;
        _w.BeginObject(reference);
        b.Write("<</Type/Annot/Subtype/Link/Rect["u8);
        b.WriteReal(link.X);
        b.Write((byte)' ');
        b.WriteReal(link.Y);
        b.Write((byte)' ');
        b.WriteReal(link.X + link.Width);
        b.Write((byte)' ');
        b.WriteReal(link.Y + link.Height);
        b.Write("]/Border[0 0 0]/A<</Type/Action/S/URI/URI"u8);
        b.WriteUriString(link.Uri);
        b.Write(">>>>"u8);
        _w.EndObject();
    }

    /// <summary>Finishes the document: fonts, resources, page tree, metadata, catalog, xref.</summary>
    public void Close()
    {
        ThrowIfClosed();
        if (_pages.Count == 0)
            throw new InvalidOperationException("A PDF must have at least one page.");
        if (_openPages != 0)
            throw new InvalidOperationException($"{_openPages} page(s) not completed (CompletePage).");

        var b = _w.Out;

        foreach (var font in _embeddedFonts.Values)
            font.Write(_w);

        foreach (var (resource, font) in _standardFonts)
        {
            _w.BeginObject(resource.Reference);
            b.Write("<</Type/Font/Subtype/Type1/BaseFont"u8);
            b.WriteName(BaseFontName(font));
            if (font is not (StandardFont.Symbol or StandardFont.ZapfDingbats))
                b.Write("/Encoding/WinAnsiEncoding"u8);
            b.Write(">>"u8);
            _w.EndObject();
        }

        _w.BeginObject(_resourcesRef);
        b.Write("<<"u8);
        if (_fonts.Count > 0)
        {
            b.Write("/Font<<"u8);
            foreach (var font in _fonts)
            {
                b.Write((byte)'/');
                b.Write(font.ResourceName);
                b.Write((byte)' ');
                b.WriteRef(font.Reference);
            }
            b.Write(">>"u8);
        }
        if (_imageList.Count > 0 || _formList.Count > 0)
        {
            b.Write("/XObject<<"u8);
            foreach (var image in _imageList.Concat(_formList))
            {
                b.Write((byte)'/');
                b.Write(image.Name);
                b.Write((byte)' ');
                b.WriteRef(image.Reference);
            }
            b.Write(">>"u8);
        }
        if (_shadings.Count > 0)
        {
            b.Write("/Shading<<"u8);
            foreach (var (name, reference) in _shadings.Values)
            {
                b.Write((byte)'/');
                b.Write(name);
                b.Write((byte)' ');
                b.WriteRef(reference);
            }
            b.Write(">>"u8);
        }
        if (_alphaStates.Count > 0)
        {
            b.Write("/ExtGState<<"u8);
            foreach (var ((fill, stroke), name) in _alphaStates)
            {
                b.Write((byte)'/');
                b.Write(name);
                b.Write("<</ca "u8);
                b.WriteReal(fill);
                b.Write("/CA "u8);
                b.WriteReal(stroke);
                b.Write(">>"u8);
            }
            b.Write(">>"u8);
        }
        b.Write(">>"u8);
        _w.EndObject();

        _w.BeginObject(_pagesRef);
        b.Write("<</Type/Pages/Count "u8);
        b.WriteInt(_pages.Count);
        b.Write("/Kids["u8);
        for (var i = 0; i < _pages.Count; i++)
        {
            if (i > 0)
                b.Write((byte)' ');
            b.WriteRef(new PdfRef(_pages[i]));
        }
        b.Write("]>>"u8);
        _w.EndObject();

        var infoRef = _w.Allocate();
        _w.BeginObject(infoRef);
        WriteInfo(b);
        _w.EndObject();

        var outlinesRef = _outline.Count > 0 ? WriteOutline(b) : (PdfRef?)null;

        var catalogRef = _w.Allocate();
        _w.BeginObject(catalogRef);
        b.Write("<</Type/Catalog/Pages "u8);
        b.WriteRef(_pagesRef);
        if (outlinesRef is { } outlines)
        {
            b.Write("/Outlines "u8);
            b.WriteRef(outlines);
            b.Write("/PageMode/UseOutlines"u8);
        }
        b.Write(">>"u8);
        _w.EndObject();

        _w.Finish(catalogRef, infoRef, ComputeDocumentId());
        _closed = true;
    }

    /// <summary>Outline tree from a flat list (levels) — ISO 32000-1, 12.3.3.</summary>
    private PdfRef WriteOutline(ByteBuffer b)
    {
        var count = _outline.Count;
        var refs = new PdfRef[count];
        for (var i = 0; i < count; i++)
            refs[i] = _w.Allocate();
        var root = _w.Allocate();

        // Parent = nearest preceding item of a lower level (levels are "collapsed" when skipped).
        var parent = new int[count];
        var depth = new int[count];
        var stack = new List<int>();
        for (var i = 0; i < count; i++)
        {
            while (stack.Count > 0 && _outline[stack[^1]].Level >= _outline[i].Level)
                stack.RemoveAt(stack.Count - 1);
            parent[i] = stack.Count > 0 ? stack[^1] : -1;
            depth[i] = stack.Count;
            stack.Add(i);
        }

        int Next(int i)
        {
            for (var j = i + 1; j < count; j++)
            {
                if (parent[j] == parent[i]) return j;
                if (depth[j] < depth[i]) return -1;
            }
            return -1;
        }

        int Prev(int i)
        {
            for (var j = i - 1; j >= 0; j--)
            {
                if (parent[j] == parent[i]) return j;
                if (depth[j] < depth[i]) return -1;
            }
            return -1;
        }

        int Descendants(int i)
        {
            var n = 0;
            for (var j = i + 1; j < count && depth[j] > depth[i]; j++)
                n++;
            return n;
        }

        for (var i = 0; i < count; i++)
        {
            var e = _outline[i];
            _w.BeginObject(refs[i]);
            b.Write("<</Title"u8);
            b.WriteTextString(e.Title);
            b.Write("/Parent "u8);
            b.WriteRef(parent[i] >= 0 ? refs[parent[i]] : root);
            if (Prev(i) is var p and >= 0) { b.Write("/Prev "u8); b.WriteRef(refs[p]); }
            if (Next(i) is var n and >= 0) { b.Write("/Next "u8); b.WriteRef(refs[n]); }
            if (i + 1 < count && parent[i + 1] == i)
            {
                var last = i + 1;
                for (var j = i + 1; j < count && depth[j] > depth[i]; j++)
                    if (parent[j] == i) last = j;
                b.Write("/First "u8); b.WriteRef(refs[i + 1]);
                b.Write("/Last "u8); b.WriteRef(refs[last]);
                // Positive = open (child items are shown).
                b.Write("/Count "u8); b.WriteInt(Descendants(i));
            }
            b.Write("/Dest["u8);
            b.WriteRef(e.Page);
            b.Write("/XYZ 0 "u8);
            b.WriteReal(e.Top);
            b.Write(" null]>>"u8);
            _w.EndObject();
        }

        var topLevel = Enumerable.Range(0, count).Where(i => parent[i] < 0).ToList();
        _w.BeginObject(root);
        b.Write("<</Type/Outlines/First "u8);
        b.WriteRef(refs[topLevel[0]]);
        b.Write("/Last "u8);
        b.WriteRef(refs[topLevel[^1]]);
        b.Write("/Count "u8);
        b.WriteInt(count);
        b.Write(">>"u8);
        _w.EndObject();
        return root;
    }

    private void WriteInfo(ByteBuffer b)
    {
        var m = Metadata;
        b.Write("<<"u8);
        WriteText("/Title"u8, m.Title);
        WriteText("/Author"u8, m.Author);
        WriteText("/Subject"u8, m.Subject);
        WriteText("/Keywords"u8, m.Keywords);
        WriteText("/Creator"u8, m.Creator);
        WriteText("/Producer"u8, m.Producer);
        if (m.CreationDate is { } created)
        {
            b.Write("/CreationDate"u8);
            b.WriteDate(created);
        }
        if (m.ModifiedDate is { } modified)
        {
            b.Write("/ModDate"u8);
            b.WriteDate(modified);
        }
        b.Write(">>"u8);

        void WriteText(ReadOnlySpan<byte> key, string? value)
        {
            if (string.IsNullOrEmpty(value))
                return;
            b.Write(key);
            b.WriteTextString(value);
        }
    }

    /// <summary>
    /// Deterministic /ID: MD5 over the metadata and structure (same input = same file).
    /// ISO 32000 requires a unique identifier, not a random one.
    /// </summary>
    private byte[] ComputeDocumentId()
    {
        var m = Metadata;
        var seed = $"{m.Title}|{m.Author}|{m.Subject}|{m.CreationDate:O}|{m.ModifiedDate:O}|{_pages.Count}|{_w.ObjectCount}|{_w.Position}";
        return MD5.HashData(Encoding.UTF8.GetBytes(seed));
    }

    private static string BaseFontName(StandardFont font) => font switch
    {
        StandardFont.Helvetica => "Helvetica",
        StandardFont.HelveticaBold => "Helvetica-Bold",
        StandardFont.HelveticaOblique => "Helvetica-Oblique",
        StandardFont.HelveticaBoldOblique => "Helvetica-BoldOblique",
        StandardFont.TimesRoman => "Times-Roman",
        StandardFont.TimesBold => "Times-Bold",
        StandardFont.TimesItalic => "Times-Italic",
        StandardFont.TimesBoldItalic => "Times-BoldItalic",
        StandardFont.Courier => "Courier",
        StandardFont.CourierBold => "Courier-Bold",
        StandardFont.CourierOblique => "Courier-Oblique",
        StandardFont.CourierBoldOblique => "Courier-BoldOblique",
        StandardFont.Symbol => "Symbol",
        StandardFont.ZapfDingbats => "ZapfDingbats",
        _ => throw new ArgumentOutOfRangeException(nameof(font)),
    };

    private void ThrowIfClosed()
    {
        if (_closed)
            throw new InvalidOperationException("The document is already closed.");
    }

    public void Dispose() => _w.Dispose();
}

/// <summary>A page under construction: the content streams are already written, the page dictionary is not yet.</summary>
internal sealed class PendingPage(double width, double height, PdfRef reference)
{
    public double Width { get; } = width;
    public double Height { get; } = height;
    public PdfRef Reference { get; } = reference;
    public List<PdfRef> Contents { get; } = [];

    /// <summary>Links in PDF coordinates (origin bottom left).</summary>
    public List<PdfLink> Links { get; } = [];

    public bool Completed { get; set; }
}

/// <summary>An image written to the document: its resource name (<c>/Im1</c>…) and reference.</summary>
internal sealed class PdfImageResource(byte[] name, PdfRef reference, int width, int height)
{
    public byte[] Name { get; } = name;
    public PdfRef Reference { get; } = reference;
    public int Width { get; } = width;
    public int Height { get; } = height;
}
