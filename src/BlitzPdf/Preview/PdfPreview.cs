using System.Globalization;
using System.Net;
using System.Text;
using BlitzPdf.Preview;

[assembly: System.Reflection.Metadata.MetadataUpdateHandler(typeof(PdfPreviewHotReload))]

namespace BlitzPdf
{
    /// <summary>Settings of <see cref="PdfPreview.Show(Func{PdfDocument}, PdfPreviewOptions?)"/>.</summary>
    public sealed class PdfPreviewOptions
    {
        /// <summary>Port of the local preview server (http://localhost:port/). Default 12500; 0 picks a free one.</summary>
        public int Port { get; set; } = 12500;

        /// <summary>Opens the preview in the default browser. Default true.</summary>
        public bool OpenBrowser { get; set; } = true;

        /// <summary>
        /// Remembers which line of code created every box, so the preview can show it and jump to it in the editor
        /// (needs debug symbols). Default true.
        /// </summary>
        public bool CaptureSource { get; set; } = true;

        /// <summary>Files or folders whose change regenerates the document (XML templates, data files, images).</summary>
        public IList<string> WatchPaths { get; } = [];
    }

    /// <summary>
    /// Live preview while designing a document: a local page in the browser that shows the pages, redraws them when
    /// the code changes (.NET Hot Reload, <c>dotnet watch</c>) or a watched file is saved, lists the boxes of a page
    /// with their place and size, highlights them, measures distances and shows the code that created a box.
    /// <code>
    /// using var preview = PdfPreview.Show(() => InvoiceDocument.Create(data));
    /// preview.WaitForExit();
    /// </code>
    /// For development only: the server answers requests from this computer, without any protection, and is not meant for production.
    /// </summary>
    public static class PdfPreview
    {
        /// <summary>Starts a preview of the document <paramref name="create"/> builds; it is called again on every refresh.</summary>
        public static PdfPreviewSession Show(Func<PdfDocument> create, PdfPreviewOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(create);
            return new PdfPreviewSession(create, options ?? new PdfPreviewOptions());
        }

        /// <summary>Starts a preview of one document (it is drawn again only by <see cref="PdfPreviewSession.Refresh"/>).</summary>
        public static PdfPreviewSession ShowInPreview(this PdfDocument document, PdfPreviewOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(document);
            return Show(() => document, options);
        }
    }

    /// <summary>A running live preview. Dispose it to stop the server.</summary>
    public sealed class PdfPreviewSession : IDisposable
    {
        private readonly Func<PdfDocument> _create;
        private readonly PdfPreviewOptions _options;
        private readonly HttpListener _listener = new();
        private readonly List<FileSystemWatcher> _watchers = [];
        private readonly Lock _sync = new();
        private readonly ManualResetEventSlim _stopped = new();
        private readonly Timer _debounce;
        private Snapshot _snapshot = new(0, [], [], [], null, [], 0);
        private volatile bool _disposed;

        private sealed record Snapshot(int Version, string[] Pages, (double Width, double Height)[] Sizes, byte[] Pdf, string? Error,
            InspectedBox[] Boxes, double Milliseconds);

        internal PdfPreviewSession(Func<PdfDocument> create, PdfPreviewOptions options)
        {
            _create = create;
            _options = options;
            var port = options.Port > 0 ? options.Port : FreePort();
            Url = $"http://localhost:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _debounce = new Timer(_ => Refresh());
            Refresh();
            PdfPreviewHotReload.Register(this);

            foreach (var path in options.WatchPaths)
            {
                var full = Path.GetFullPath(path);
                var watcher = Directory.Exists(full)
                    ? new FileSystemWatcher(full) { IncludeSubdirectories = true }
                    : new FileSystemWatcher(Path.GetDirectoryName(full)!, Path.GetFileName(full));
                watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
                watcher.Changed += (_, _) => RefreshSoon();
                watcher.Created += (_, _) => RefreshSoon();
                watcher.Renamed += (_, _) => RefreshSoon();
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }

            var thread = new Thread(Serve) { IsBackground = true, Name = "BlitzPdf preview" };
            thread.Start();
            if (options.OpenBrowser)
            {
                try
                {
                    using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Url) { UseShellExecute = true });
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
                {
                    // No browser to start (a server, a container): the address is still served.
                }
            }
        }

        /// <summary>Address of the preview page.</summary>
        public string Url { get; }

        /// <summary>Number of pages of the last successful drawing.</summary>
        public int PageCount => _snapshot.Pages.Length;

        /// <summary>The message of the last drawing, when it failed (the preview keeps showing the last good pages).</summary>
        public string? LastError => _snapshot.Error;

        /// <summary>Builds and draws the document again; open preview pages update themselves.</summary>
        public void Refresh()
        {
            if (_disposed)
                return;
            lock (_sync)
            {
                var previous = _snapshot;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    PdfDocument document;
                    if (_options.CaptureSource)
                    {
                        PreviewInspector.ResetSources();
                        PreviewInspector.Active = true;
                        PreviewInspector.CaptureSources = true;
                    }
                    try
                    {
                        document = _create() ?? throw new InvalidOperationException("The preview function returned no document.");
                        // Boxes are created while the document is drawn too (page content is composed lazily).
                        var inspector = new PreviewInspector();
                        var outer = document.Inspector;
                        document.Inspector = inspector;
                        string[] pages;
                        try
                        {
                            pages = [.. document.ToSvg()];
                        }
                        finally
                        {
                            document.Inspector = outer;
                        }
                        var boxes = inspector.Take();
                        var pdf = document.ToArray();
                        watch.Stop();
                        _snapshot = new Snapshot(previous.Version + 1, pages, [.. pages.Select(SizeOf)], pdf, null, boxes, watch.Elapsed.TotalMilliseconds);
                    }
                    finally
                    {
                        PreviewInspector.CaptureSources = false;
                        PreviewInspector.Active = false;
                    }
                }
                catch (Exception e)
                {
                    // The page shows the error above the last good pages.
                    _snapshot = previous with { Version = previous.Version + 1, Error = e is Layout.LayoutException or TemplateException ? e.Message : e.ToString() };
                }
            }
        }

        /// <summary>Blocks until the preview is disposed (or the process is stopped).</summary>
        public void WaitForExit() => _stopped.Wait();

        /// <summary>Stops the server.</summary>
        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            PdfPreviewHotReload.Unregister(this);
            foreach (var watcher in _watchers)
                watcher.Dispose();
            _debounce.Dispose();
            try
            {
                _listener.Stop();
                _listener.Close();
            }
            catch (ObjectDisposedException)
            {
            }
            _stopped.Set();
        }

        /// <summary>Editors save a file in several steps: one refresh shortly after the last of them.</summary>
        internal void RefreshSoon()
        {
            if (!_disposed)
                _debounce.Change(150, Timeout.Infinite);
        }

        private static int FreePort()
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private static (double, double) SizeOf(string svg)
        {
            static double Attribute(string svg, string name)
            {
                var at = svg.IndexOf(name + "=\"", StringComparison.Ordinal);
                if (at < 0)
                    return 0;
                at += name.Length + 2;
                var end = svg.IndexOf('"', at);
                return double.TryParse(svg.AsSpan(at, end - at).TrimEnd("pt"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
            }
            return (Attribute(svg, " width"), Attribute(svg, " height"));
        }

        private void Serve()
        {
            while (!_disposed)
            {
                HttpListenerContext context;
                try
                {
                    context = _listener.GetContext();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
                try
                {
                    Handle(context);
                }
                catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException)
                {
                    // The browser went away in the middle of an answer.
                }
            }
        }

        /// <summary>The document is for this computer only.</summary>
        internal static bool IsLocal(IPAddress? remote) =>
            remote is not null && IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);

        private void Handle(HttpListenerContext context)
        {
            if (!IsLocal(context.Request.RemoteEndPoint?.Address))
            {
                // On Windows "localhost" only means the name in the request, not where it comes from.
                context.Response.StatusCode = 403;
                context.Response.Close();
                return;
            }
            var path = context.Request.Url?.AbsolutePath ?? "/";
            var snapshot = _snapshot;
            var response = context.Response;
            response.Headers["Cache-Control"] = "no-store";
            if (path == "/")
            {
                Send(response, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PreviewPage.Html));
            }
            else if (path == "/version")
            {
                Send(response, "text/plain", Encoding.ASCII.GetBytes(snapshot.Version.ToString(CultureInfo.InvariantCulture)));
            }
            else if (path == "/state")
            {
                Send(response, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(State(snapshot)));
            }
            else if (path == "/refresh")
            {
                Refresh();
                Send(response, "text/plain", "ok"u8.ToArray());
            }
            else if (path == "/document.pdf")
            {
                Send(response, "application/pdf", snapshot.Pdf);
            }
            else if (path.StartsWith("/page/", StringComparison.Ordinal)
                     && int.TryParse(path.AsSpan(6).TrimEnd(".svg"), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                     && index < snapshot.Pages.Length)
            {
                Send(response, "image/svg+xml", Encoding.UTF8.GetBytes(snapshot.Pages[index]));
            }
            else
            {
                response.StatusCode = 404;
                response.Close();
            }
        }

        private static void Send(HttpListenerResponse response, string type, byte[] body)
        {
            response.ContentType = type;
            response.ContentLength64 = body.Length;
            response.OutputStream.Write(body);
            response.Close();
        }

        private static string State(Snapshot s)
        {
            var sb = new StringBuilder(4096 + s.Boxes.Length * 96);
            sb.Append("{\"version\":").Append(s.Version)
                .Append(",\"milliseconds\":").Append(Number(s.Milliseconds))
                .Append(",\"error\":");
            Json(sb, s.Error);
            sb.Append(",\"pages\":[");
            for (var i = 0; i < s.Sizes.Length; i++)
            {
                if (i > 0)
                    sb.Append(',');
                sb.Append("{\"width\":").Append(Number(s.Sizes[i].Width)).Append(",\"height\":").Append(Number(s.Sizes[i].Height)).Append('}');
            }
            sb.Append("],\"boxes\":[");
            for (var i = 0; i < s.Boxes.Length; i++)
            {
                var b = s.Boxes[i];
                if (i > 0)
                    sb.Append(',');
                sb.Append("{\"p\":").Append(b.Page).Append(",\"d\":").Append(b.Depth)
                    .Append(",\"x\":").Append(Number(b.X)).Append(",\"y\":").Append(Number(b.Y))
                    .Append(",\"w\":").Append(Number(b.Width)).Append(",\"h\":").Append(Number(b.Height))
                    .Append(",\"n\":");
                Json(sb, b.Name);
                sb.Append(",\"s\":");
                Json(sb, b.Source);
                sb.Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private static string Number(double value) =>
            double.IsFinite(value) ? Math.Round(value, 2).ToString(CultureInfo.InvariantCulture) : "0";

        private static void Json(StringBuilder sb, string? text)
        {
            if (text is null)
            {
                sb.Append("null");
                return;
            }
            sb.Append('"');
            foreach (var c in text)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ' || c == '<' || c == '>' || c == '&' || c is '\u2028' or '\u2029')
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}

namespace BlitzPdf.Preview
{
    /// <summary>Called by the runtime after .NET Hot Reload applied a code change: every open preview is drawn again.</summary>
    internal static class PdfPreviewHotReload
    {
        private static readonly List<PdfPreviewSession> Sessions = [];

        public static void Register(PdfPreviewSession session)
        {
            lock (Sessions)
                Sessions.Add(session);
        }

        public static void Unregister(PdfPreviewSession session)
        {
            lock (Sessions)
                Sessions.Remove(session);
        }

        /// <summary>The method name the runtime looks for (see <c>MetadataUpdateHandlerAttribute</c>).</summary>
        public static void UpdateApplication(Type[]? updatedTypes)
        {
            _ = updatedTypes;
            PdfPreviewSession[] sessions;
            lock (Sessions)
                sessions = [.. Sessions];
            foreach (var session in sessions)
                session.RefreshSoon();
        }
    }
}
