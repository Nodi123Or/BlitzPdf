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
/// The description can be rendered multiple times (<see cref="WriteTo(Stream, CancellationToken)"/>); it is laid out anew each time.
/// </summary>
public sealed partial class PdfDocument
{
    private readonly List<Page> _pages = [];
    private bool _usesSectionPages;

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

    /// <summary>
    /// Images drawn smaller than their pixels allow are embedded downscaled to this resolution (pixels per inch), which
    /// can make a document with large photos many times smaller. 0 (default) = images are embedded as they are.
    /// <see cref="Images.Image.WithRasterDpi"/> on an image wins.
    /// </summary>
    public int ImageRasterDpi { get; set => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value)); }

    /// <summary>
    /// How images that are not JPEG files already are compressed: <see cref="Images.ImageCompressionQuality.Best"/>
    /// (default) is lossless, the other levels store them as JPEG.
    /// <see cref="Images.Image.WithCompressionQuality(Images.ImageCompressionQuality)"/> on an image wins.
    /// </summary>
    public Images.ImageCompressionQuality ImageCompressionQuality { get; set; }

    private PdfDocumentWriter CreateWriter(Stream output, PdfWriterOptions options) => new(output, options)
    {
        ImageRasterDpi = ImageRasterDpi,
        ImageCompressionQuality = ImageCompressionQuality switch
        {
            Images.ImageCompressionQuality.VeryHigh => 90,
            Images.ImageCompressionQuality.High => 75,
            Images.ImageCompressionQuality.Medium => 50,
            Images.ImageCompressionQuality.Low => 25,
            Images.ImageCompressionQuality.VeryLow => 10,
            _ => 0,
        },
    };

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
        var outer = RichText.SectionPagesUsed;
        RichText.SectionPagesUsed = false;
        try
        {
            compose(page);
            _usesSectionPages |= RichText.SectionPagesUsed;
        }
        finally
        {
            RichText.SectionPagesUsed = outer;
        }
        _pages.Add(page);
        return this;
    }

    /// <summary>
    /// Where the boxes marked with <see cref="Box.CapturePosition"/> were drawn in the last rendering of this document,
    /// by name (a box split across pages has one entry per page). Empty before the first rendering.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ContentPosition>> CapturedPositions { get; private set; } =
        new Dictionary<string, IReadOnlyList<ContentPosition>>();

    /// <summary>
    /// One document made of the pages of several, in the given order. Every part keeps its own text style, fonts and
    /// section names (a link leads to the section of its own part, or to another part if its own has none with that
    /// name); metadata and settings are those of the first document.
    /// </summary>
    /// <param name="continuousPageNumbers">
    /// true: pages are numbered through the whole result. false (default): every document keeps its own numbering and
    /// page count.
    /// </param>
    public static PdfDocument Merge(IEnumerable<PdfDocument> documents, bool continuousPageNumbers = false)
    {
        ArgumentNullException.ThrowIfNull(documents);
        PdfDocument? merged = null;
        foreach (var document in documents)
        {
            ArgumentNullException.ThrowIfNull(document, nameof(documents));
            if (merged is null)
            {
                merged = new PdfDocument
                {
                    TextStyle = document.TextStyle, Fonts = document.Fonts, Compression = document.Compression, ObjectStreams = document.ObjectStreams,
                    ImageRasterDpi = document.ImageRasterDpi, ImageCompressionQuality = document.ImageCompressionQuality,
                };
                document.Info.CopyTo(merged.Info);
                document.CopyStandardsTo(merged);
            }
            // Sections belong to their document, also in one that was merged before (its parts stay inside this one).
            var whole = new SectionScope(null);
            var parts = new Dictionary<SectionScope, SectionScope>();
            for (var i = 0; i < document._pages.Count; i++)
                merged._pages.Add(document._pages[i].For(document, ScopeOf(document._pages[i].Scope), restart: i == 0 && !continuousPageNumbers));

            SectionScope ScopeOf(SectionScope? scope)
            {
                if (scope is null)
                    return whole;
                if (!parts.TryGetValue(scope, out var part))
                    parts[scope] = part = new SectionScope(ScopeOf(scope.Parent));
                return part;
            }
            merged._usesSectionPages |= document._usesSectionPages;
        }
        return merged ?? throw new ArgumentException("There are no documents to merge.", nameof(documents));
    }

    /// <inheritdoc cref="Merge(IEnumerable{PdfDocument}, bool)"/>
    public static PdfDocument Merge(params PdfDocument[] documents) => Merge(documents, false);

    /// <inheritdoc cref="AddPage(Action{Page})"/>
    public PdfDocument AddPage(PageSize size, Margins margin, Action<Page> compose) => AddPage(p =>
    {
        p.Size = size;
        p.Margin = margin;
        compose(p);
    });

    /// <summary>Writes the PDF to a stream (the stream is left open).</summary>
    /// <param name="cancellationToken">
    /// Stops the work with an <see cref="OperationCanceledException"/>. It is checked between pages; what was already
    /// written stays in the stream.
    /// </param>
    public void WriteTo(Stream output, CancellationToken cancellationToken = default) => WriteTo(output, null, cancellationToken);

    internal void WriteTo(Stream output, List<TextTrace>? trace, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (_pages.Count == 0)
            throw new InvalidOperationException("The document has no pages (call AddPage).");
        CheckStandards();

        var state = new DocumentState();
        if (_usesSectionPages)
        {
            // Text prints the pages of sections, which are known only after the layout: the document is laid out once
            // aside (nothing is compressed or kept), and the real pass prints the numbers found there.
            var first = new DocumentState();
            using (var dry = new PdfDocumentWriter(Stream.Null, new PdfWriterOptions { Compression = CompressionLevel.NoCompression, ObjectStreams = false }))
            {
                DocumentRenderer.Render(dry, BuildSections(inspect: false), null, first, cancellationToken);
                dry.Close();
            }
            state.KnownSections = first.Sections;
        }

        using var writer = CreateWriter(output, new PdfWriterOptions { Compression = Compression, ObjectStreams = ObjectStreams });
        Info.CopyTo(writer.Metadata);
        ApplyStandards(writer);
        DocumentRenderer.Render(writer, BuildSections(), trace, state, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        MissingCharacters = writer.MissingCharacters();
        writer.Close();

        var positions = new Dictionary<string, IReadOnlyList<ContentPosition>>(state.Positions.Count, StringComparer.Ordinal);
        foreach (var (id, list) in state.Positions)
            positions[id] = list;
        CapturedPositions = positions;
    }

    /// <summary>
    /// The characters that no font had when the document was last written or turned into images: they are drawn as empty
    /// boxes. Empty before that, and when nothing is missing. To stop with an error at the first one instead, use
    /// <see cref="FontLibrary.ThrowOnMissingGlyphs"/>.
    /// </summary>
    /// <example><code>
    /// var pdf = document.ToArray();
    /// foreach (var missing in document.MissingCharacters)
    ///     logger.LogWarning("No font for {Character}", missing);
    /// </code></example>
    public IReadOnlyList<MissingCharacter> MissingCharacters { get; private set; } = [];

    /// <summary>Set by the live preview: records where every box is drawn.</summary>
    internal Preview.PreviewInspector? Inspector { get; set; }

    private List<PageTemplate> BuildSections(bool inspect = true)
    {
        var memo = new StyleMemo { Inspector = inspect ? Inspector : null };
        var context = new BuildContext(TextStyle, Fonts, memo);
        var sections = new List<PageTemplate>(_pages.Count);
        foreach (var page in _pages)
            sections.Add(page.Build(page.Source is { } source && !ReferenceEquals(source, this) ? new BuildContext(source.TextStyle, source.Fonts, memo) : context));
        return sections;
    }

    /// <summary>The PDF as a byte array.</summary>
    /// <param name="cancellationToken">Stops the work, between two pages, with an <see cref="OperationCanceledException"/>.</param>
    public byte[] ToArray(CancellationToken cancellationToken = default)
    {
        // Pooled buffer instead of a MemoryStream: only the final array of exact length is allocated.
        using var buffer = new Pdf.ByteBuffer(64 * 1024);
        WriteTo(new Pdf.ByteBufferStream(buffer), cancellationToken);
        return buffer.ToArray();
    }

    /// <summary>
    /// Saves the PDF to a file. An existing file is replaced only after the new one was written completely: after an
    /// error or a cancellation it still has its old content, and no unfinished file stays behind.
    /// </summary>
    /// <param name="cancellationToken">Stops the work, between two pages, with an <see cref="OperationCanceledException"/>.</param>
    public void Save(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AtomicFile.Write(path, file => WriteTo(file, cancellationToken));
    }

    /// <summary>
    /// Saves the PDF and opens it in the default PDF viewer: handy while designing a document.
    /// Without a path the file goes to the temporary folder.
    /// </summary>
    /// <returns>Path of the saved file.</returns>
    public string SaveAndOpen(string? path = null)
    {
        path ??= Path.Combine(Path.GetTempPath(), $"blitzpdf-{Guid.NewGuid():N}.pdf");
        Save(path);
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.GetFullPath(path)) { UseShellExecute = true });
        return path;
    }
}

/// <summary>Document metadata (Document Information dictionary).</summary>
public sealed class DocumentInfo
{
    /// <summary>Document title (null = not written).</summary>
    public string? Title { get; set; }
    /// <summary>Name of the author (null = not written).</summary>
    public string? Author { get; set; }
    /// <summary>Subject of the document (null = not written).</summary>
    public string? Subject { get; set; }
    /// <summary>Keywords, as one string (null = not written).</summary>
    public string? Keywords { get; set; }

    /// <summary>Application that created the content.</summary>
    public string? Creator { get; set; }

    /// <summary>Defaults to "BlitzPdf x.y.z".</summary>
    public string Producer { get; set; } = BlitzPdfInfo.Producer;

    /// <summary>When the document was created; null = no creation date is written (it is not set to the current time).</summary>
    public DateTimeOffset? CreationDate { get; set; }
    /// <summary>When the document was last modified; null = no modification date is written.</summary>
    public DateTimeOffset? ModifiedDate { get; set; }

    /// <summary>Language of the text as a BCP 47 tag (<c>"en-US"</c>, <c>"bs"</c>): used by screen readers and text search.</summary>
    public string? Language { get; set; }

    internal void CopyTo(DocumentInfo other)
    {
        (other.Title, other.Author, other.Subject, other.Keywords, other.Creator, other.Producer, other.CreationDate, other.ModifiedDate, other.Language) =
            (Title, Author, Subject, Keywords, Creator, Producer, CreationDate, ModifiedDate, Language);
    }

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
        m.Language = Language;
    }
}

/// <summary>Page margins in pt. A number converts implicitly to equal margins on all four sides.</summary>
public readonly record struct Margins(double Top, double Right, double Bottom, double Left)
{
    /// <summary>Top margin in pt (finite, not negative).</summary>
    public double Top { get; init; } = Guard.Length(Top);

    /// <summary>Right margin in pt (finite, not negative).</summary>
    public double Right { get; init; } = Guard.Length(Right);

    /// <summary>Bottom margin in pt (finite, not negative).</summary>
    public double Bottom { get; init; } = Guard.Length(Bottom);

    /// <summary>Left margin in pt (finite, not negative).</summary>
    public double Left { get; init; } = Guard.Length(Left);

    /// <summary>Equal margins of <paramref name="all"/> pt on all four sides.</summary>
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

    /// <summary>Page margins in pt; defaults to 28 pt (about 1 cm) on all sides.</summary>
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
    /// Layers over the whole page, painted above everything else (a "DRAFT" stamp, a frame…). Composed for each page,
    /// like <see cref="Backdrop"/>.
    /// </summary>
    public Action<BackdropBuilder, PageInfo>? Foreground { get; set; }

    /// <summary>
    /// The page shrinks to its content, but not below this size (null = pages are exactly <see cref="Size"/>, or
    /// <see cref="MaxSize"/> when that is set).
    /// </summary>
    public PageSize? MinSize { get; set; }

    /// <summary>The page grows with its content up to this size (null = up to <see cref="Size"/>). Used together with <see cref="MinSize"/>.</summary>
    public PageSize? MaxSize { get; set; }

    /// <summary>
    /// A page of the given width that is as long as its content (a receipt, a label roll): up to
    /// <see cref="PageSize.MaxDimension"/>, after which the content continues on another page.
    /// </summary>
    public void ContinuousSize(double width, double minHeight = 1)
    {
        MinSize = new PageSize(width, minHeight);
        MaxSize = new PageSize(width, PageSize.MaxDimension);
    }

    /// <summary>The document this section was merged from (its style and fonts apply), or null.</summary>
    internal PdfDocument? Source { get; private set; }

    /// <summary>The merged document that the names of sections on these pages belong to; null = not merged.</summary>
    internal SectionScope? Scope { get; private set; }

    private bool _restart;

    /// <summary>A copy of this section that belongs to another document (see <see cref="PdfDocument.Merge(PdfDocument[])"/>).</summary>
    internal Page For(PdfDocument source, SectionScope scope, bool restart)
    {
        var copy = (Page)MemberwiseClone();
        copy.Source = Source ?? source;
        copy.Scope = scope;
        copy._restart = restart;
        return copy;
    }

    /// <summary>
    /// Page numbers start at 1 again with this section. The total page count then covers the pages up to the next
    /// section that restarts the numbers.
    /// </summary>
    public bool RestartPageNumbers { get; set; }

    /// <summary>Text style modification for this section (e.g. <c>s => s.WithSize(9)</c>).</summary>
    public Func<TextStyle, TextStyle>? TextStyle { get; set; }

    /// <summary>Content repeated at the top of every page of the section.</summary>
    public Box Header { get; } = new();

    /// <summary>Main content; it flows across as many pages as it needs.</summary>
    public Box Content { get; } = new();

    /// <summary>Content repeated at the bottom of every page of the section.</summary>
    public Box Footer { get; } = new();

    internal PageTemplate Build(BuildContext context)
    {
        if (TextStyle is { } modify)
            context = context with { Style = context.Apply(modify, context.Style) };
        if (MinSize is { } min && (min.Width > (MaxSize ?? Size).Width || min.Height > (MaxSize ?? Size).Height))
            throw new InvalidOperationException("MinSize of a page is larger than its maximum size (MaxSize, or Size).");
        return new PageTemplate
        {
            Size = MaxSize ?? Size,
            MinSize = MinSize ?? (MaxSize is null ? null : Size),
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
            Foreground = Foreground is { } foreground
                ? info =>
                {
                    var layers = new BackdropBuilder();
                    foreground(layers, info);
                    return layers.Build(context);
                }
                : null,
            RestartPageNumbers = RestartPageNumbers || _restart,
            Scope = Scope,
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
    /// <summary>Whether this is the first page of its section.</summary>
    public bool IsFirst => Number == 1;

    /// <summary>Whether this is the last page of its section.</summary>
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
    /// <summary>Set by the live preview (see <see cref="Preview.PreviewInspector"/>); null otherwise.</summary>
    public Preview.PreviewInspector? Inspector { get; init; }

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
