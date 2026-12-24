using System.IO.Compression;
using BlitzPdf.Fonts;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Text;

namespace BlitzPdf;

/// <summary>
/// A PDF document described in code. Data can come from any source (plain C#):
/// <code>
/// var doc = new PdfDocument { Info = { Title = "Invoice" } };
/// doc.TextStyle = doc.TextStyle.WithSize(9);
/// doc.AddPage(PageSize.A4, 28, page =>
/// {
///     page.Header.Text("Invoice no. 2026-118", s => s.WithSize(18).Bold());
///     page.Content.Table(t =>
///     {
///         t.Columns("24", "4*", "*");
///         t.Header("#", "Description", "Amount");
///         t.Row("1", "Service", "100.00");
///     });
///     page.Footer.AlignRight().Text(t => { t.Span("Page "); t.PageNumber(); t.Span(" / "); t.TotalPages(); });
/// });
/// doc.Save("invoice.pdf");
/// </code>
/// The description can be rendered multiple times (<see cref="WriteTo(Stream)"/>); it is laid out anew each time.
/// </summary>
public sealed class PdfDocument
{
    private readonly List<Page> _pages = [];

    /// <summary>Metadata (title, author, dates…).</summary>
    public DocumentInfo Info { get; } = new();

    /// <summary>Default text style for the whole document (Lato 12 pt, black).</summary>
    public TextStyle TextStyle { get; set; } = TextStyle.Default;

    /// <summary>Fonts available to the document (by default the embedded Lato + registered fonts).</summary>
    public FontLibrary Fonts { get; set; } = FontLibrary.Default;

    /// <summary>Flate compression level for content streams and fonts.</summary>
    public CompressionLevel Compression { get; set; } = CompressionLevel.Fastest;

    /// <summary>
    /// Objects without streams (pages, links, fonts, metadata) are packed into compressed object streams,
    /// and the xref table becomes an xref stream (PDF 1.5, supported by every modern reader). The file is smaller,
    /// by up to ~30 % for documents with many links. <c>false</c> = classic xref table, for very old tools.
    /// </summary>
    public bool ObjectStreams { get; set; } = true;

    /// <summary>Page definitions (sections) in the order they were added.</summary>
    public IReadOnlyList<Page> Pages => _pages;

    /// <summary>
    /// Adds a page section: content flows across as many pages as needed, and the header and footer
    /// repeat on each one.
    /// </summary>
    public PdfDocument AddPage(Action<Page> compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var page = new Page();
        compose(page);
        _pages.Add(page);
        return this;
    }

    /// <inheritdoc cref="AddPage(Action{Page})"/>
    public PdfDocument AddPage(PageSize size, Margins margin, Action<Page> compose) => AddPage(p =>
    {
        p.Size = size;
        p.Margin = margin;
        compose(p);
    });

    /// <summary>Writes the PDF to a stream (the stream is left open).</summary>
    public void WriteTo(Stream output) => WriteTo(output, null);

    internal void WriteTo(Stream output, List<TextTrace>? trace)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (_pages.Count == 0)
            throw new InvalidOperationException("The document has no pages (call AddPage).");

        using var writer = new PdfDocumentWriter(output, new PdfWriterOptions { Compression = Compression, ObjectStreams = ObjectStreams });
        Info.CopyTo(writer.Metadata);

        var context = new BuildContext(TextStyle, Fonts, new StyleMemo());
        var sections = new List<PageTemplate>(_pages.Count);
        foreach (var page in _pages)
            sections.Add(page.Build(context));
        DocumentRenderer.Render(writer, sections, trace);
        writer.Close();
    }

    /// <summary>The PDF as a byte array.</summary>
    public byte[] ToArray()
    {
        // Pooled buffer instead of a MemoryStream: only the final array of exact length is allocated.
        using var buffer = new Pdf.ByteBuffer(64 * 1024);
        WriteTo(new Pdf.ByteBufferStream(buffer));
        return buffer.ToArray();
    }

    /// <summary>Saves the PDF to a file (an existing file is overwritten).</summary>
    public void Save(string path)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        WriteTo(file);
    }
}

/// <summary>Document metadata (Document Information dictionary).</summary>
public sealed class DocumentInfo
{
    public string? Title { get; set; }
    public string? Author { get; set; }
    public string? Subject { get; set; }
    public string? Keywords { get; set; }

    /// <summary>Application that created the content.</summary>
    public string? Creator { get; set; }

    /// <summary>Defaults to "BlitzPdf x.y.z".</summary>
    public string Producer { get; set; } = BlitzPdfInfo.Producer;

    public DateTimeOffset? CreationDate { get; set; }
    public DateTimeOffset? ModifiedDate { get; set; }

    internal void CopyTo(PdfMetadata m)
    {
        m.Title = Title;
        m.Author = Author;
        m.Subject = Subject;
        m.Keywords = Keywords;
        m.Creator = Creator;
        m.Producer = Producer;
        m.CreationDate = CreationDate;
        m.ModifiedDate = ModifiedDate;
    }
}

/// <summary>Page margins in pt. A number converts implicitly to equal margins on all four sides.</summary>
public readonly record struct Margins(double Top, double Right, double Bottom, double Left)
{
    public double Top { get; init; } = Guard.Length(Top);

    public double Right { get; init; } = Guard.Length(Right);

    public double Bottom { get; init; } = Guard.Length(Bottom);

    public double Left { get; init; } = Guard.Length(Left);

    public static implicit operator Margins(double all) => new(all, all, all, all);

    /// <summary>Vertical (top/bottom) and horizontal (left/right) margins.</summary>
    public static Margins Symmetric(double vertical, double horizontal) => new(vertical, horizontal, vertical, horizontal);
}

/// <summary>
/// A page section: size, margins, header (top of every page), content (flows across pages)
/// and footer (bottom of every page).
/// </summary>
public sealed class Page
{
    /// <summary>Page size; defaults to A4 portrait.</summary>
    public PageSize Size { get; set; } = PageSize.A4;

    public Margins Margin { get; set; } = 28;

    /// <summary>Background color of the whole page (null = no background).</summary>
    public Color? Background { get; set; }

    /// <summary>
    /// Layers over the whole page (without margins), painted above <see cref="Background"/> and under the header,
    /// content and footer. They are composed for each page, so pages can differ:
    /// <code>
    /// page.Backdrop = (layers, info) => layers.Layer().Image(info.IsLast ? map : paper, ImageFit.Stretch);
    /// </code>
    /// An image used on several pages is stored once, when the same <see cref="Images.Image"/> instance is used.
    /// </summary>
    public Action<BackdropBuilder, PageInfo>? Backdrop { get; set; }

    /// <summary>
    /// Page numbers start at 1 again with this section. The total page count then covers the pages up to the next
    /// section that restarts the numbers.
    /// </summary>
    public bool RestartPageNumbers { get; set; }

    /// <summary>Text style modification for this section (e.g. <c>s => s.WithSize(9)</c>).</summary>
    public Func<TextStyle, TextStyle>? TextStyle { get; set; }

    public Box Header { get; } = new();

    public Box Content { get; } = new();

    public Box Footer { get; } = new();

    internal PageTemplate Build(BuildContext context)
    {
        if (TextStyle is { } modify)
            context = context with { Style = context.Apply(modify, context.Style) };
        return new PageTemplate
        {
            Size = Size,
            MarginTop = Margin.Top,
            MarginRight = Margin.Right,
            MarginBottom = Margin.Bottom,
            MarginLeft = Margin.Left,
            Background = Background,
            Backdrop = Backdrop is { } compose
                ? info =>
                {
                    var layers = new BackdropBuilder();
                    compose(layers, info);
                    return layers.Build(context);
                }
                : null,
            RestartPageNumbers = RestartPageNumbers,
            Header = Header.IsEmpty ? null : Header.Build(context),
            Content = Content.Build(context),
            Footer = Footer.IsEmpty ? null : Footer.Build(context),
        };
    }
}

/// <summary>Collects the layers of <see cref="Page.Backdrop"/>.</summary>
public sealed class BackdropBuilder
{
    private readonly List<Box> _layers = [];

    /// <summary>Adds a layer as large as the page, on top of the layers added before. Place its content with margins.</summary>
    public Box Layer()
    {
        var box = new Box();
        _layers.Add(box);
        return box;
    }

    internal IReadOnlyList<Element> Build(BuildContext context) => [.. _layers.Where(l => !l.IsEmpty).Select(l => l.Build(context))];
}

/// <summary>A page within its section: its number (1-based) and the number of pages of the section.</summary>
public readonly record struct PageInfo(int Number, int Count)
{
    public bool IsFirst => Number == 1;

    public bool IsLast => Number == Count;
}

/// <summary>Inherited state when converting the description to layout: text style and fonts.</summary>
internal readonly record struct BuildContext(TextStyle Style, FontLibrary Fonts, StyleMemo? Memo = null)
{
    /// <summary>The style function applied to a style; the answer is reused within one rendering (see <see cref="StyleMemo"/>).</summary>
    public TextStyle Apply(Func<TextStyle, TextStyle> modify, TextStyle style) =>
        Memo is { } memo ? memo.Apply(modify, style) : modify(style);
}

/// <summary>
/// Answers of style functions during one rendering. A table usually styles thousands of cells with the same few
/// functions (<c>s => s.Bold()</c>) applied to the same inherited style, so the answer is computed once and shared:
/// fewer objects, and equal text styles are then the same object. A style function must therefore be pure; it already
/// had to be, because the cells of a large table are built on several threads in no fixed order.
/// </summary>
internal sealed class StyleMemo
{
    private sealed record Entry(Func<TextStyle, TextStyle> Modify, TextStyle Style, TextStyle Result);

    // Entries are immutable and the slots are only ever replaced, so threads can read and write without a lock.
    private readonly Entry?[] _entries = new Entry?[16];
    private int _next;

    public TextStyle Apply(Func<TextStyle, TextStyle> modify, TextStyle style)
    {
        var entries = _entries;
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry is null)
                break; // slots fill in order
            if (ReferenceEquals(entry.Modify, modify) && ReferenceEquals(entry.Style, style))
                return entry.Result;
        }
        var result = modify(style);
        entries[(uint)(Interlocked.Increment(ref _next) - 1) % (uint)entries.Length] = new Entry(modify, style, result);
        return result;
    }
}
