using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using BlitzPdf.Data;
using BlitzPdf.Images;
using BlitzPdf.Templates;

namespace BlitzPdf;

/// <summary>
/// XML document template (<c>*.blitzpdf.xml</c>). Parsed and compiled once; then rendered with any
/// data: C# objects, JSON, dictionaries, <see cref="TabularData"/> (CSV, XLSX, SQL)…
/// <code>
/// var template = PdfTemplate.Load("shops.blitzpdf.xml");
/// template.CreateDocument(new { shops }, new Dictionary&lt;string, object?&gt; { ["source"] = "shops.xlsx" }).Save("shops.pdf");
/// </code>
/// The instance is thread-safe: the same template can be rendered in parallel.
/// </summary>
public sealed class PdfTemplate
{
    private readonly CompiledDocument _document;
    private readonly string _baseDirectory;
    private readonly Lock _folderLock = new();
    private string[] _allowedFolders;
    private readonly ConcurrentDictionary<string, Image> _imageFiles = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<byte[], Image> _imageBytes = [];
    private readonly ConcurrentDictionary<string, SvgImage> _svgFiles = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<byte[], SvgImage> _svgBytes = [];
    private readonly ConcurrentDictionary<string, Action<Box, IReadOnlyDictionary<string, DataItem>>> _codeComponents = new(StringComparer.Ordinal);

    private PdfTemplate(CompiledDocument document, string baseDirectory)
    {
        _document = document;
        _baseDirectory = baseDirectory;
        _allowedFolders = [TemplatePaths.Combine(baseDirectory, ".")]; // also right for "" (the current directory)
    }

    /// <summary>Loads a template from a file; relative paths (fonts, images) are resolved against the template folder.</summary>
    public static PdfTemplate Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var full = Path.GetFullPath(path);
        using var reader = new StreamReader(full, detectEncodingFromByteOrderMarks: true);
        return Compile(reader, Path.GetFileName(full), Path.GetDirectoryName(full)!);
    }

    /// <summary>Loads a template from a stream.</summary>
    /// <param name="baseDirectory">Folder for relative paths (default: the current directory).</param>
    /// <param name="name">Name used in error messages.</param>
    public static PdfTemplate Load(Stream stream, string? baseDirectory = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return Compile(reader, name, baseDirectory ?? Directory.GetCurrentDirectory());
    }

    /// <summary>Template from XML text.</summary>
    public static PdfTemplate Parse(string xml, string? baseDirectory = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        return Compile(new StringReader(xml), name, baseDirectory ?? Directory.GetCurrentDirectory());
    }

    private static PdfTemplate Compile(TextReader reader, string? name, string baseDirectory) =>
        new(new TemplateCompiler(name, baseDirectory).Compile(reader), baseDirectory);

    /// <summary>
    /// Registers a C# component for <c>&lt;use component="name" … /&gt;</c>. Attributes that are not box/text
    /// attributes are passed as arguments (expression values, e.g. <c>party="{invoice.Seller}"</c>).
    /// </summary>
    public PdfTemplate RegisterComponent(string name, Action<Box, IReadOnlyDictionary<string, DataItem>> compose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(compose);
        _codeComponents[name] = compose;
        return this;
    }

    /// <summary>
    /// Allows paths that come from data (<c>src="{product.Photo}"</c>) to lead into this folder too. Without it such a
    /// path must stay in the folder of the template, because the data may come from a user: a path to any other file,
    /// or to another computer, is a <see cref="TemplateException"/>. Paths written in the template itself are not
    /// limited. A symbolic link inside an allowed folder is followed.
    /// </summary>
    /// <param name="folder">The folder; subfolders are included. A relative path starts at the folder of the template.</param>
    public PdfTemplate AllowFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var full = TemplatePaths.Combine(_baseDirectory, folder);
        lock (_folderLock)
            _allowedFolders = [.. _allowedFolders, full];
        return this;
    }

    private string ResolvePath(string path, SourceLocation location, bool fromData)
    {
        // Checked before the file system is asked: already looking for a file on another computer would contact it.
        if (fromData)
        {
            var full = TemplatePaths.Combine(_baseDirectory, path);
            if (!Array.Exists(Volatile.Read(ref _allowedFolders), folder => TemplatePaths.IsInside(folder, full)))
                throw new TemplateException($"The path '{path}' comes from data and leads out of the template folder. Allow its folder with PdfTemplate.AllowFolder, or pass the bytes of the file.", location);
        }
        return TemplatePaths.ResolveFile(_baseDirectory, path);
    }

    /// <summary>Culture for formatting numbers and dates (the document's <c>culture</c> attribute, otherwise invariant).</summary>
    public CultureInfo Culture => _document.Culture ?? CultureInfo.InvariantCulture;

    /// <summary>
    /// Creates a document from data. Fields of the root data are directly available in expressions (<c>{shops}</c>),
    /// and <paramref name="variables"/> take precedence (e.g. <c>source</c>, <c>now</c>, images).
    /// </summary>
    public PdfDocument CreateDocument(object? data = null, IReadOnlyDictionary<string, object?>? variables = null)
    {
        var root = data is DataItem item ? item : DataItem.From(data);
        var vars = new Dictionary<string, DataItem>(StringComparer.Ordinal);
        if (variables is not null)
            foreach (var (key, value) in variables)
                vars[key] = value is DataItem d ? d : DataItem.From(value);
        var now = vars.TryGetValue("now", out var n) && n.Scalar is DateTime dt ? dt : DateTime.Now;
        var ctx = new RenderContext(root, vars, Culture, now, this);

        var document = new PdfDocument();
        if (_document.Fonts is { } fonts)
            document.Fonts = fonts;
        document.ImageRasterDpi = _document.ImageDpi;
        document.ImageCompressionQuality = _document.ImageQuality;
        document.PdfA = _document.PdfA;
        document.PdfUA = _document.PdfUA;
        document.Tagged = _document.Tagged;
        document.OutlineFromHeadings = _document.OutlineFromHeadings;
        var info = document.Info;
        foreach (var (name, (value, location)) in _document.Info)
        {
            switch (name)
            {
                case "title": info.Title = value.Evaluate(null, ctx); break;
                case "author": info.Author = value.Evaluate(null, ctx); break;
                case "subject": info.Subject = value.Evaluate(null, ctx); break;
                case "keywords": info.Keywords = value.Evaluate(null, ctx); break;
                case "creator": info.Creator = value.Evaluate(null, ctx); break;
                case "producer": info.Producer = value.Evaluate(null, ctx); break;
                case "language": info.Language = value.Evaluate(null, ctx); break;
                case "creation-date": info.CreationDate = ToDate(name, value.EvaluateItem(null, ctx), location); break;
                case "modified-date": info.ModifiedDate = ToDate(name, value.EvaluateItem(null, ctx), location); break;
            }
        }
        var style = _document.TextStyle.Evaluate(null, ctx);
        if (style.HasText)
            document.TextStyle = style.ApplyText(document.TextStyle);

        Node.EmitAll(_document.Children, new DocumentEmitter(document), null, ctx);
        return document;
    }

    /// <summary>Renders the PDF directly into a stream.</summary>
    /// <param name="output">The stream; it is left open.</param>
    /// <param name="data">The root data, see <see cref="CreateDocument"/>.</param>
    /// <param name="variables">Additional variables, see <see cref="CreateDocument"/>.</param>
    /// <param name="cancellationToken">Stops the work, between two pages, with an <see cref="OperationCanceledException"/>.</param>
    public void Render(Stream output, object? data = null, IReadOnlyDictionary<string, object?>? variables = null, CancellationToken cancellationToken = default) =>
        CreateDocument(data, variables).WriteTo(output, cancellationToken);

    private static DateTimeOffset? ToDate(string attribute, DataItem item, SourceLocation location) => item.Scalar switch
    {
        null => null,
        DateTimeOffset o => o,
        // A date without a time zone is taken as UTC, not as the zone of the machine: the same template and data
        // give the same file everywhere.
        DateTime { Kind: DateTimeKind.Unspecified } d => new DateTimeOffset(d, TimeSpan.Zero),
        DateTime d => new DateTimeOffset(d),
        DateOnly d => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
        string { Length: 0 } => null,
        string s when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) => parsed,
        var other => throw new TemplateException($"Attribute '{attribute}' = '{other}' is not a date.", location),
    };

    internal ComponentDefinition? FindComponent(string name) => _document.Components.GetValueOrDefault(name);

    internal Action<Box, IReadOnlyDictionary<string, DataItem>>? FindCodeComponent(string name) => _codeComponents.GetValueOrDefault(name);

    /// <summary>Image from a value: <see cref="Image"/>, bytes or a path (relative to the template folder); cached.</summary>
    internal Image ResolveImage(DataItem value, SourceLocation location, bool fromData)
    {
        try
        {
            return value.Value switch
            {
                Image image => image,
                byte[] bytes => _imageBytes.GetValue(bytes, Image.FromBytes),
                string { Length: > 0 } path => _imageFiles.GetOrAdd(ResolvePath(path, location, fromData), static p =>
                    File.Exists(p) ? Image.FromFile(p) : throw new FileNotFoundException($"Image '{p}' does not exist.", p)),
                null or string => throw new TemplateException("<image src> is empty.", location),
                var other => throw new TemplateException($"<image src>: a value of type {other.GetType().Name} is not an image (expected Image, byte[] or a path).", location),
            };
        }
        catch (Exception e) when (e is ImageFormatException or IOException or UnauthorizedAccessException)
        {
            // Image error with its template location (otherwise the user does not know which <image> is at fault).
            throw new TemplateException($"<image src>: {e.Message}", location, e);
        }
    }

    /// <summary>The content of an attachment from a value: bytes, or a path relative to the template folder (then also its file name).</summary>
    internal (byte[] Data, string? FileName) ResolveAttachment(DataItem value, SourceLocation location, bool fromData)
    {
        try
        {
            switch (value.Value)
            {
                case byte[] bytes:
                    return (bytes, null);
                case string { Length: > 0 } path:
                    var file = ResolvePath(path, location, fromData);
                    return (File.ReadAllBytes(file), Path.GetFileName(file));
                case null or string:
                    throw new TemplateException("<attachment src> is empty.", location);
                default:
                    throw new TemplateException($"<attachment src>: a value of type {value.Value.GetType().Name} is not a file (expected byte[] or a path).", location);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new TemplateException($"<attachment src>: {e.Message}", location, e);
        }
    }

    /// <summary>
    /// SVG from a value: <see cref="SvgImage"/>, bytes, markup (text starting with '&lt;') or a path relative to the
    /// template folder. Files and byte arrays are parsed once and cached.
    /// </summary>
    internal SvgImage ResolveSvg(DataItem value, SourceLocation location, bool fromData)
    {
        try
        {
            return value.Value switch
            {
                SvgImage svg => svg,
                byte[] bytes => _svgBytes.GetValue(bytes, SvgImage.FromBytes),
                string text when text.TrimStart().StartsWith('<') => SvgImage.Parse(text),
                string { Length: > 0 } path => _svgFiles.GetOrAdd(ResolvePath(path, location, fromData), static p =>
                    File.Exists(p) ? SvgImage.FromFile(p) : throw new FileNotFoundException($"SVG '{p}' does not exist.", p)),
                null or string => throw new TemplateException("<svg src> is empty.", location),
                var other => throw new TemplateException($"<svg src>: a value of type {other.GetType().Name} is not an SVG image (expected SvgImage, byte[], markup or a path).", location),
            };
        }
        catch (Exception e) when (e is ImageFormatException or IOException or UnauthorizedAccessException)
        {
            throw new TemplateException($"<svg src>: {e.Message}", location, e);
        }
    }
}

/// <summary>Template error: syntax, unknown element/attribute, invalid expression or value during rendering.</summary>
public sealed class TemplateException : Exception
{
    internal TemplateException(string message, SourceLocation location, Exception? inner = null)
        : base($"{location}: {message}", inner)
    {
        FileName = location.File;
        Line = location.Line;
        Column = location.Column;
    }

    /// <summary>Template file name (if known).</summary>
    public string? FileName { get; }

    /// <summary>Line (1-based); 0 if unknown.</summary>
    public int Line { get; }

    /// <summary>Column (1-based); 0 if unknown.</summary>
    public int Column { get; }
}
