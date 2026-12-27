using System.Security.Cryptography;
using BlitzPdf.Operations;

namespace BlitzPdf;

/// <summary>
/// Operations on existing PDF files: select, reorder and merge pages, place pages of another file under or over
/// pages, encrypt and decrypt, attach files, extend the XMP metadata and linearize. Fully managed.
/// <code>
/// PdfOperation.LoadFile("report.pdf")
///     .TakePages("1-3,z")
///     .MergeFile("appendix.pdf")
///     .OverlayFile("watermark.pdf", new OverlayOptions { SourcePages = "", RepeatSourcePages = "1" })
///     .Encrypt(new EncryptionOptions { UserPassword = "secret" })
///     .Save("result.pdf");
/// </code>
/// Every step returns the same object. Nothing is written until <see cref="Save"/>, <see cref="ToArray"/> or
/// <see cref="WriteTo"/>; those can be called more than once. An encrypted file keeps its encryption unless
/// <see cref="Encrypt"/> or <see cref="Decrypt"/> is called. An instance is not thread-safe.
/// </summary>
public sealed partial class PdfOperation
{
    private readonly PdfReader _primary;
    private readonly List<PdfReader> _sources = [];
    private List<PdfIndirect> _pages;
    private PageStamper? _stamper;
    private EncryptionOptions? _encrypt;
    private bool _decrypt;
    private bool _linearize;
    private bool _objectStreams = true;

    /// <summary>The file as it was loaded, and its password.</summary>
    private readonly byte[] _original;
    private readonly string? _password;

    private PdfOperation(byte[] file, string? password = null)
    {
        _original = file;
        _password = password;
        var primary = new PdfReader(file, password);
        _primary = primary;
        _sources.Add(primary);
        _pages = [.. primary.Pages];
    }

    // ---------------------------------------------------------------- loading

    /// <summary>Loads a PDF file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="password">The user or owner password of an encrypted file.</param>
    /// <exception cref="PdfPasswordException">The file is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="PdfOperationException">The file is not a PDF or is damaged beyond recovery.</exception>
    public static PdfOperation LoadFile(string path, string? password = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Guarded(() => new PdfOperation(File.ReadAllBytes(path), password));
    }

    /// <summary>Loads a PDF from memory. The array must not be changed while the operation is in use.</summary>
    /// <inheritdoc cref="LoadFile" path="/param[@name='password']"/>
    /// <inheritdoc cref="LoadFile" path="/exception"/>
    public static PdfOperation Load(byte[] pdf, string? password = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        return Guarded(() => new PdfOperation(pdf, password));
    }

    /// <summary>Loads a PDF from a stream (read to its end; the stream is left open).</summary>
    /// <inheritdoc cref="LoadFile" path="/param[@name='password']"/>
    /// <inheritdoc cref="LoadFile" path="/exception"/>
    public static PdfOperation Load(Stream pdf, string? password = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        return Guarded(() => new PdfOperation(ReadAll(pdf), password));
    }

    /// <summary>Renders a document and loads the result, so every operation also works on a new document.</summary>
    public static PdfOperation Load(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new PdfOperation(document.ToArray());
    }

    /// <summary>
    /// Objects are parsed when they are first used, so damage in a file can show up in any step: errors of the
    /// parsing code (an index outside the data, an unexpected object type) are reported as <see cref="PdfOperationException"/>.
    /// </summary>
    internal static T Guarded<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or InvalidCastException or NullReferenceException
            or OverflowException or FormatException or InvalidDataException or KeyNotFoundException or InvalidOperationException
            or CryptographicException && e is not ObjectDisposedException)
        {
            throw new PdfOperationException("The PDF is damaged and cannot be processed: " + e.Message, e);
        }
    }

    private static byte[] ReadAll(Stream stream)
    {
        if (stream is MemoryStream memory && memory.Position == 0)
            return memory.ToArray();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>The number of pages the result has at this point.</summary>
    public int PageCount => _pages.Count;

    /// <summary>The loaded file is encrypted.</summary>
    public bool IsEncrypted => _primary.Crypt is not null;

    // ---------------------------------------------------------------- pages

    /// <summary>
    /// Keeps the selected pages, in the order of the selection: selects, removes, reorders and repeats pages.
    /// The selection uses the notation of qpdf: pages and ranges separated by commas (<c>"1-3,5"</c>), <c>z</c> for
    /// the last page, <c>r2</c> for the second page from the end, descending ranges (<c>"z-1"</c> reverses the
    /// document) and a final <c>:even</c> or <c>:odd</c> that keeps every second page of the selection
    /// (<c>"1-z:odd"</c>). Page numbers refer to the pages at this point, starting at 1.
    /// Outline items, named destinations and links that lead to removed pages are removed.
    /// </summary>
    /// <exception cref="PdfOperationException">The selection is not valid or names a page that does not exist.</exception>
    public PdfOperation TakePages(string selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var indexes = PageSelector.Parse(selector, _pages.Count);
        var pages = new List<PdfIndirect>(indexes.Count);
        var used = new HashSet<PdfIndirect>();
        foreach (var index in indexes)
        {
            var page = _pages[index];
            pages.Add(used.Add(page) ? page : ClonePage(page));
        }
        _pages = pages;
        return Changed();
    }

    /// <summary>A page that occurs a second time needs its own page object.</summary>
    private static PdfIndirect ClonePage(PdfIndirect page)
    {
        var dict = (page.Resolve() as PdfDict)?.ShallowCopy() ?? new PdfDict();
        dict.Remove("B"); // article beads belong to the original
        return new PdfIndirect(dict) { IsPageNode = true };
    }

    /// <summary>
    /// Appends pages of another PDF file. Its links keep working, its form fields join the form of the result, and the
    /// bookmarks that lead to the appended pages are added after the ones that are there.
    /// </summary>
    /// <param name="path">The file to append.</param>
    /// <param name="pageSelector">The pages to append, in the notation of <see cref="TakePages"/>; null = all.</param>
    /// <param name="password">The password of the file, when it is encrypted.</param>
    public PdfOperation MergeFile(string path, string? pageSelector = null, string? password = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Merge(File.ReadAllBytes(path), password, pageSelector);
    }

    /// <summary>Appends pages of another PDF held in memory.</summary>
    /// <param name="pdf">The PDF to append; the array must not be changed while the operation is in use.</param>
    /// <inheritdoc cref="MergeFile(string, string?, string?)" path="/param[@name='pageSelector']"/>
    /// <inheritdoc cref="MergeFile(string, string?, string?)" path="/param[@name='password']"/>
    public PdfOperation MergeFile(byte[] pdf, string? pageSelector = null, string? password = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        return Merge(pdf, password, pageSelector);
    }

    /// <summary>Renders a document and appends its pages.</summary>
    /// <inheritdoc cref="MergeFile(string, string?, string?)" path="/param[@name='pageSelector']"/>
    public PdfOperation Merge(PdfDocument document, string? pageSelector = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Merge(document.ToArray(), null, pageSelector);
    }

    private PdfOperation Merge(byte[] pdf, string? password, string? pageSelector) => Guarded(() =>
    {
        var source = new PdfReader(pdf, password);
        var sourcePages = source.Pages;
        var indexes = pageSelector is null
            ? [.. Enumerable.Range(0, sourcePages.Count)]
            : PageSelector.Parse(pageSelector, sourcePages.Count);
        var used = new HashSet<PdfIndirect>(_pages);
        var added = new List<PdfIndirect>(indexes.Count);
        foreach (var index in indexes)
        {
            var page = sourcePages[index];
            added.Add(used.Add(page) ? page : ClonePage(page));
        }
        _sources.Add(source);
        ImportPageContext(source, added);
        _pages.AddRange(added);
        OutlineMerger.Append(_primary.Catalog, source.Catalog, sourcePages, indexes, added);
        return Changed();
    });

    /// <summary>
    /// What pages of another file need from its catalog: named destinations of their links become explicit ones,
    /// and the form fields of their widgets are added to the form of this document.
    /// </summary>
    private void ImportPageContext(PdfReader source, List<PdfIndirect> pages)
    {
        DestinationTable? destinations = null;
        List<PdfIndirect>? fields = null;
        HashSet<PdfIndirect>? fieldSet = null;
        foreach (var page in pages)
        {
            if (page.Resolve() is not PdfDict dict || dict.GetArr("Annots") is not { } annots)
                continue;
            foreach (var raw in annots.Items)
            {
                if (raw.Resolve() is not PdfDict annot)
                    continue;
                switch (annot.GetName("Subtype"))
                {
                    case "Link":
                        if (annot.Get("Dest") is PdfName or PdfStr)
                        {
                            destinations ??= new DestinationTable(source.Catalog);
                            if (destinations.Explicit(annot.GetRaw("Dest")) is { } target)
                                annot.Set("Dest", target);
                            else
                                KeepOpen(annot, annot.Get("Dest"));
                        }
                        else if (annot.GetDict("A") is { } action && action.GetName("S") == "GoTo" && action.Get("D") is PdfName or PdfStr)
                        {
                            destinations ??= new DestinationTable(source.Catalog);
                            annot.Remove("A");
                            if (destinations.Explicit(action.GetRaw("D")) is { } target)
                                annot.Set("Dest", target);
                            else
                                KeepOpen(annot, action.Get("D"));
                        }
                        break;
                    case "Widget" when raw is PdfIndirect widget:
                        // The top of the field hierarchy the widget belongs to.
                        var top = widget;
                        for (var depth = 0; depth < 32 && top.Resolve() is PdfDict field && field.GetRaw("Parent") is PdfIndirect parent && parent.Resolve() is PdfDict; depth++)
                            top = parent;
                        if ((fieldSet ??= []).Add(top))
                            (fields ??= []).Add(top);
                        break;
                }
            }
        }
        if (fields is null || source.Catalog.GetDict("AcroForm") is not { } sourceForm)
            return;

        var catalog = _primary.Catalog;
        if (catalog.GetDict("AcroForm") is not { } form)
        {
            form = sourceForm.ShallowCopy();
            form.Remove("CO");
            form.Remove("XFA");
            form.Set("Fields", new PdfArr(fields));
            catalog.Set("AcroForm", form);
            return;
        }
        var all = new PdfArr(form.GetArr("Fields")?.Items ?? []);
        var present = new HashSet<PdfObj>(all.Items);
        foreach (var field in fields)
            if (present.Add(field))
                all.Add(field);
        form.Set("Fields", all);
        if (!form.Contains("DR") && sourceForm.GetRaw("DR") is { } resources)
            form.Set("DR", resources);
        if (!form.Contains("DA") && sourceForm.GetRaw("DA") is { } appearance)
            form.Set("DA", appearance);
    }

    // ---------------------------------------------------------------- layers

    /// <summary>
    /// Draws pages of another PDF file over the content of the pages (a stamp, a letterhead with transparency).
    /// The source page is scaled to fit the target page and centered.
    /// </summary>
    /// <param name="path">The file whose pages are drawn.</param>
    /// <param name="options">Which pages are drawn on which pages; null = page N of the file on page N.</param>
    public PdfOperation OverlayFile(string path, OverlayOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Layer(File.ReadAllBytes(path), options, under: false);
    }

    /// <summary>Draws pages of another PDF held in memory over the content of the pages.</summary>
    /// <param name="pdf">The PDF whose pages are drawn.</param>
    /// <inheritdoc cref="OverlayFile(string, OverlayOptions?)" path="/param[@name='options']"/>
    public PdfOperation OverlayFile(byte[] pdf, OverlayOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        return Layer(pdf, options, under: false);
    }

    /// <summary>
    /// Draws pages of another PDF file under the content of the pages (a background, stationery).
    /// The source page is scaled to fit the target page and centered.
    /// </summary>
    /// <inheritdoc cref="OverlayFile(string, OverlayOptions?)" path="/param"/>
    public PdfOperation UnderlayFile(string path, OverlayOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Layer(File.ReadAllBytes(path), options, under: true);
    }

    /// <summary>Draws pages of another PDF held in memory under the content of the pages.</summary>
    /// <inheritdoc cref="OverlayFile(byte[], OverlayOptions?)" path="/param"/>
    public PdfOperation UnderlayFile(byte[] pdf, OverlayOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        return Layer(pdf, options, under: true);
    }

    private PdfOperation Layer(byte[] pdf, OverlayOptions? options, bool under) => Guarded(() =>
    {
        options ??= new OverlayOptions();
        var source = new PdfReader(pdf, options.Password);
        var sourcePages = source.Pages;
        var targets = options.TargetPages is null
            ? [.. Enumerable.Range(0, _pages.Count)]
            : PageSelector.Parse(options.TargetPages, _pages.Count);
        var from = options.SourcePages is null
            ? [.. Enumerable.Range(0, sourcePages.Count)]
            : options.SourcePages.AsSpan().Trim().IsEmpty ? [] : PageSelector.Parse(options.SourcePages, sourcePages.Count);
        var repeat = string.IsNullOrWhiteSpace(options.RepeatSourcePages)
            ? []
            : PageSelector.Parse(options.RepeatSourcePages, sourcePages.Count);

        _stamper ??= new PageStamper();
        for (var i = 0; i < targets.Count; i++)
        {
            int sourceIndex;
            if (i < from.Count)
                sourceIndex = from[i];
            else if (repeat.Count > 0)
                sourceIndex = repeat[(i - from.Count) % repeat.Count];
            else
                break;
            _stamper.Apply(_pages[targets[i]], sourcePages[sourceIndex], under);
        }
        return Changed();
    });

    // ---------------------------------------------------------------- security

    /// <summary>
    /// Encrypts the result with the standard security handler. With an empty user password everyone can open the
    /// file, and the permissions say what viewers allow without the owner password.
    /// </summary>
    public PdfOperation Encrypt(EncryptionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.Algorithm))
            throw new ArgumentOutOfRangeException(nameof(options), options.Algorithm, "Unknown encryption algorithm.");
        _encrypt = options;
        _decrypt = false;
        return Changed();
    }

    /// <summary>
    /// Writes the result without encryption. The password of an encrypted file is given when it is loaded;
    /// for a file that is not encrypted this changes nothing.
    /// </summary>
    public PdfOperation Decrypt()
    {
        _encrypt = null;
        _decrypt = true;
        return Changed();
    }

    /// <summary>
    /// Removes the restrictions (printing, copying, editing…) of an encrypted file by writing it without encryption.
    /// A file with a user password must still be loaded with its password.
    /// </summary>
    public PdfOperation RemoveRestrictions() => Decrypt();

    // ---------------------------------------------------------------- content of the catalog

    /// <summary>Embeds a file in the document (an attachment), also listed as an associated file (/AF) of the document.</summary>
    /// <exception cref="PdfOperationException">An attachment with the same key exists and <see cref="AttachmentOptions.Replace"/> is false.</exception>
    public PdfOperation AddAttachment(AttachmentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Data is null && string.IsNullOrEmpty(options.FilePath))
            throw new ArgumentException("An attachment needs Data or FilePath.", nameof(options));
        if (string.IsNullOrEmpty(options.Key ?? options.FileName ?? options.FilePath))
            throw new ArgumentException("An attachment needs a Key or a FileName.", nameof(options));
        var data = options.Data ?? File.ReadAllBytes(options.FilePath!);
        Guarded(() =>
        {
            Attachments.Add(_primary.Catalog, options, data);
            return 0;
        });
        return Changed();
    }

    /// <summary>
    /// Extends the XMP metadata of the document: the given <c>rdf:Description</c> element(s) are inserted before
    /// <c>&lt;/rdf:RDF&gt;</c>. A document without XMP metadata first gets a packet built from its information
    /// dictionary (title, author, dates…). The metadata stream is written uncompressed, as archiving standards and
    /// e-invoice formats (ZUGFeRD / Factur-X) require.
    /// </summary>
    /// <param name="xmpRdfFragment">One or more complete <c>&lt;rdf:Description …&gt;</c> elements with their namespace declarations.</param>
    public PdfOperation ExtendMetadata(string xmpRdfFragment)
    {
        ArgumentNullException.ThrowIfNull(xmpRdfFragment);
        Operations.XmpMetadata.Validate(xmpRdfFragment);
        Guarded(() =>
        {
            Operations.XmpMetadata.Extend(_primary.Catalog, _primary.Trailer.GetDict("Info"), xmpRdfFragment);
            return 0;
        });
        return Changed();
    }

    // ---------------------------------------------------------------- output

    /// <summary>
    /// Writes a linearized file ("fast web view"): a viewer that loads the file over a network can show the first
    /// page before the rest has arrived. A linearized file uses classic cross-reference tables, so it is somewhat
    /// larger than the default output.
    /// </summary>
    public PdfOperation Linearize(bool linearize = true)
    {
        _linearize = linearize;
        return Changed();
    }

    /// <summary>
    /// <c>true</c> (default): objects without stream data are packed into compressed object streams and the
    /// cross-reference data is a stream (PDF 1.5), which gives the smallest file. <c>false</c>: a classic
    /// cross-reference table, for very old tools.
    /// </summary>
    public PdfOperation UseObjectStreams(bool objectStreams)
    {
        _objectStreams = objectStreams;
        return Changed();
    }

    /// <summary>
    /// Saves the result to a file (an existing file is overwritten, also the file that was loaded). The file is
    /// replaced only after the result was written completely.
    /// </summary>
    /// <param name="cancellationToken">Stops the work with an <see cref="OperationCanceledException"/>.</param>
    public void Save(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        AtomicFile.Write(path, file => Write(file, cancellationToken));
    }

    /// <summary>The result as a byte array.</summary>
    /// <param name="cancellationToken">Stops the work with an <see cref="OperationCanceledException"/>.</param>
    public byte[] ToArray(CancellationToken cancellationToken = default)
    {
        using var memory = new MemoryStream();
        Write(memory, cancellationToken);
        return memory.ToArray();
    }

    /// <summary>Writes the result to a stream (the stream is left open).</summary>
    /// <param name="cancellationToken">Stops the work with an <see cref="OperationCanceledException"/>.</param>
    public void WriteTo(Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
            throw new ArgumentException("The stream is not writable.", nameof(output));
        Write(output, cancellationToken);
    }

    private void Write(Stream output, CancellationToken cancellationToken)
    {
        if (_signatures.Count == 0)
            WriteFile(output, cancellationToken);
        else
            WriteSigned(output, cancellationToken);
    }

    private void WriteFile(Stream output, CancellationToken cancellationToken) => Guarded(() =>
    {
        if (_pages.Count == 0)
            throw new PdfOperationException("The result has no pages; a PDF needs at least one.");
        var catalog = _primary.Catalog;
        _appearances.Draw();

        // The pages of the result, in a new flat page tree.
        var removed = false;
        foreach (var source in _sources)
            foreach (var page in source.Pages)
                page.Kept = false;
        var kids = new PdfArr(_pages.Count);
        var tree = new PdfDict(3);
        var treeRef = new PdfIndirect(tree);
        foreach (var page in _pages)
        {
            page.Kept = true;
            kids.Add(page);
            if (page.Resolve() is PdfDict dict)
                dict.Set("Parent", treeRef);
        }
        foreach (var source in _sources)
        {
            foreach (var page in source.Pages)
            {
                if (!page.Kept)
                {
                    removed = true;
                    break;
                }
            }
        }
        tree.Set("Type", PdfName.Of("Pages"));
        tree.Set("Kids", kids);
        tree.Set("Count", PdfInt.Of(_pages.Count));
        catalog.Set("Pages", treeRef);
        if (removed)
            DocumentPruner.Run(catalog, _pages, _sources);

        var id0 = (_primary.Trailer.GetArr("ID") is { Count: > 0 } id ? id[0] as PdfStr : null)?.Value;
        if (id0 is null || id0.Length == 0)
            id0 = RandomNumberGenerator.GetBytes(16);
        var crypt = _encrypt is not null ? PdfCrypt.Create(_encrypt, id0) : _decrypt ? null : _primary.Crypt;

        var version = 14;
        foreach (var source in _sources)
            version = Math.Max(version, source.Version);
        if (_objectStreams && !_linearize)
            version = Math.Max(version, 15);
        if (crypt is not null)
        {
            version = Math.Max(version, crypt.StreamMethod switch
            {
                CryptMethod.AesV3 => 17,
                CryptMethod.AesV2 => 16,
                _ => 14,
            });
            if (crypt.StreamMethod == CryptMethod.AesV3 && version < 20 && !catalog.Contains("Extensions"))
            {
                // AES-256 is an extension of PDF 1.7 (and part of PDF 2.0).
                var adobe = new PdfDict(2);
                adobe.Set("BaseVersion", PdfName.Of("1.7"));
                adobe.Set("ExtensionLevel", PdfInt.Of(8));
                var extensions = new PdfDict(1);
                extensions.Set("ADBE", adobe);
                catalog.Set("Extensions", extensions);
            }
        }
        catalog.Remove("Version"); // the header says it

        var writer = new PdfFileWriter
        {
            ObjectStreams = _objectStreams,
            Linearize = _linearize,
            Version = version,
            Crypt = crypt,
            Id0 = id0,
            Id1 = RandomNumberGenerator.GetBytes(16),
            Cancellation = cancellationToken,
        };
        writer.Write(output, _primary.CatalogRef, _primary.Trailer.GetRaw("Info") as PdfIndirect, _pages);
        return 0;
    });
}

/// <summary>Which pages <see cref="PdfOperation.OverlayFile(string, OverlayOptions?)"/> and <see cref="PdfOperation.UnderlayFile(string, OverlayOptions?)"/> draw on which pages.</summary>
public sealed class OverlayOptions
{
    /// <summary>
    /// The pages of the document that get a layer, in the notation of <see cref="PdfOperation.TakePages"/>;
    /// null = all pages.
    /// </summary>
    public string? TargetPages { get; set; }

    /// <summary>
    /// The pages of the other file that are drawn, one per target page in order; null = all its pages, an empty
    /// string = none (use only <see cref="RepeatSourcePages"/>). Target pages beyond the last source page get
    /// nothing unless <see cref="RepeatSourcePages"/> is set.
    /// </summary>
    public string? SourcePages { get; set; }

    /// <summary>
    /// The pages of the other file that are repeated on the target pages left after <see cref="SourcePages"/> are
    /// used up. A one-page watermark on every page: <c>SourcePages = ""</c>, <c>RepeatSourcePages = "1"</c>.
    /// </summary>
    public string? RepeatSourcePages { get; set; }

    /// <summary>The password of the other file, when it is encrypted.</summary>
    public string? Password { get; set; }
}

/// <summary>The encryption written by <see cref="PdfOperation.Encrypt"/>.</summary>
public enum EncryptionAlgorithm
{
    /// <summary>RC4 with a 40-bit key (PDF 1.1). Broken; only for tools that know nothing else.</summary>
    Rc4_40,

    /// <summary>RC4 with a 128-bit key (PDF 1.4). Weak by today's standards.</summary>
    Rc4_128,

    /// <summary>AES with a 128-bit key (PDF 1.6).</summary>
    Aes128,

    /// <summary>AES with a 256-bit key (PDF 2.0, also read by viewers for PDF 1.7). The default.</summary>
    Aes256,
}

/// <summary>Passwords, algorithm and permissions for <see cref="PdfOperation.Encrypt"/>.</summary>
public sealed class EncryptionOptions
{
    /// <summary>The password needed to open the file; null or empty = the file opens without a password.</summary>
    public string? UserPassword { get; set; }

    /// <summary>
    /// The password that gives full access (and may change the permissions); null or empty = the user password.
    /// Set it when permissions are restricted, otherwise everyone who can open the file is its owner.
    /// </summary>
    public string? OwnerPassword { get; set; }

    /// <summary>The algorithm; AES-256 by default.</summary>
    public EncryptionAlgorithm Algorithm { get; set; } = EncryptionAlgorithm.Aes256;

    /// <summary>
    /// Also encrypt the XMP metadata stream (default). <c>false</c> leaves it readable for search tools; this needs
    /// <see cref="EncryptionAlgorithm.Aes128"/> or <see cref="EncryptionAlgorithm.Aes256"/> (RC4 always encrypts it).
    /// </summary>
    public bool EncryptMetadata { get; set; } = true;

    /// <summary>Printing is allowed.</summary>
    public bool AllowPrinting { get; set; } = true;

    /// <summary>Printing in full quality is allowed (otherwise only a degraded print). Not known to <see cref="EncryptionAlgorithm.Rc4_40"/>.</summary>
    public bool AllowHighQualityPrinting { get; set; } = true;

    /// <summary>Changing the content is allowed.</summary>
    public bool AllowModification { get; set; } = true;

    /// <summary>Copying and extracting text and graphics is allowed.</summary>
    public bool AllowContentExtraction { get; set; } = true;

    /// <summary>Adding and changing annotations (comments) and filling forms is allowed.</summary>
    public bool AllowAnnotation { get; set; } = true;

    /// <summary>Filling form fields is allowed, even when <see cref="AllowAnnotation"/> is not. Not known to <see cref="EncryptionAlgorithm.Rc4_40"/>.</summary>
    public bool AllowFillingForms { get; set; } = true;

    /// <summary>Inserting, rotating and deleting pages is allowed. Not known to <see cref="EncryptionAlgorithm.Rc4_40"/>.</summary>
    public bool AllowAssembly { get; set; } = true;

    /// <summary>Extracting text for accessibility (screen readers) is allowed. Not known to <see cref="EncryptionAlgorithm.Rc4_40"/>.</summary>
    public bool AllowAccessibilityExtraction { get; set; } = true;
}

/// <summary>How an attached file relates to the document (/AFRelationship, PDF 2.0 and PDF/A-3).</summary>
public enum AttachmentRelationship
{
    /// <summary>The relationship is not known or fits no other value.</summary>
    Unspecified,

    /// <summary>The data the document presents (for example the XML of an e-invoice, a CSV of a table).</summary>
    Data,

    /// <summary>The source the document was made from.</summary>
    Source,

    /// <summary>Another representation of the same content.</summary>
    Alternative,

    /// <summary>Additional material.</summary>
    Supplement,
}

/// <summary>A file for <see cref="PdfOperation.AddAttachment"/>: either <see cref="FilePath"/> or <see cref="Data"/>.</summary>
public sealed class AttachmentOptions
{
    /// <summary>The name of the attachment in the document (the key of the name tree); null = <see cref="FileName"/>.</summary>
    public string? Key { get; set; }

    /// <summary>The file to embed. Its name and dates are the defaults for <see cref="FileName"/> and the dates.</summary>
    public string? FilePath { get; set; }

    /// <summary>The content to embed, instead of <see cref="FilePath"/>.</summary>
    public byte[]? Data { get; set; }

    /// <summary>The file name shown by viewers and used when the attachment is saved.</summary>
    public string? FileName { get; set; }

    /// <summary>A description shown by viewers.</summary>
    public string? Description { get; set; }

    /// <summary>The media type, for example <c>text/xml</c>.</summary>
    public string? MimeType { get; set; }

    /// <summary>When the file was created.</summary>
    public DateTimeOffset? CreationDate { get; set; }

    /// <summary>When the file was last changed.</summary>
    public DateTimeOffset? ModificationDate { get; set; }

    /// <summary>The relationship of the file to the document.</summary>
    public AttachmentRelationship Relationship { get; set; } = AttachmentRelationship.Unspecified;

    /// <summary>Replace an existing attachment with the same key (default); <c>false</c> = that is an error.</summary>
    public bool Replace { get; set; } = true;
}

/// <summary>An operation on an existing PDF failed: the file is not a PDF, is damaged, or a request does not fit the document.</summary>
public class PdfOperationException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PdfOperationException(string message) : base(message) { }

    /// <summary>Creates the exception with the error that caused it.</summary>
    public PdfOperationException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>An encrypted PDF could not be opened: the password is missing or wrong.</summary>
public sealed class PdfPasswordException : PdfOperationException
{
    /// <summary>Creates the exception.</summary>
    public PdfPasswordException(string message) : base(message) { }
}
