# Live preview

The live preview shows a document in the browser while you write it. When you change the code, the pages are drawn
again within a moment, without starting the program again. The page also shows every box with its place and size, so
you can see why something is where it is.

> **For development only.** The preview starts a small web server that answers requests from your own computer. Every
> program and user on it can read the document. Do not call it in production code.

- [Starting the preview](#starting-the-preview)
- [Hot reload](#hot-reload)
- [What the page shows](#what-the-page-shows)
- [Templates and other files](#templates-and-other-files)
- [Options](#options)
- [The session](#the-session)

## Starting the preview

Put the document into a function, and pass the function to `PdfPreview.Show`:

<!-- snippet kind=none -->
```csharp
using BlitzPdf;

using var preview = PdfPreview.Show(() => InvoiceDocument.Create(SampleData.Invoice()));
preview.WaitForExit();
```

`Show` starts the server, opens `http://localhost:12500/` in the default browser and returns. `WaitForExit()` keeps a
console program alive until you stop it with Ctrl+C. The function is called again every time the preview is drawn, so
it must build the whole document.

For a document that you already have, `document.ShowInPreview()` does the same. This preview shows that one document
and is drawn again only when you call `Refresh()`.

## Hot reload

Start the program with .NET Hot Reload:

<!-- snippet kind=none -->
```text
dotnet watch
```

Now save a change in your code. `dotnet watch` applies it to the running program, BlitzPdf notices that and draws the
document again, and the page in the browser updates itself. Changes that Hot Reload cannot apply need a
restart of the program; `dotnet watch` tells you when that is the case.

## What the page shows

| | |
|---|---|
| Pages | All pages below each other, with a zoom from 50 % to 300 %. |
| Box list | The boxes of the page that you clicked, nested as in your code. Names from `DebugPointer("name")` appear here. |
| Highlight | Point at a box on a page to see its frame. Click to keep it selected. |
| Details | Of the selected box: its content, position and size in points and millimeters, and its page. |
| Jump to code | The file and line that created the box. A click opens that line in VS Code. |
| Measure | Click **Measure**, or hold Shift, and drag on a page: the distance in points and millimeters, with its horizontal and vertical part. The position of the mouse is always shown below the pages. |
| Errors | If the document cannot be created, the message is shown above the last good pages. |
| PDF | The link **PDF** opens the real PDF of the current state. |
| Time | How long the last drawing took. |

The file and line of a box need debug symbols, which a Debug build has. The link uses the `vscode://`
address; other editors do not react to it, but the file name and the line are still shown.

## Templates and other files

Hot Reload sees changes of C# code only. For an XML template, a data file or an image, tell the preview which files
or folders to watch. The document is drawn again when one of them is saved:

<!-- snippet kind=none -->
```csharp
var options = new PdfPreviewOptions();
options.WatchPaths.Add("templates");                 // a folder, with its subfolders
options.WatchPaths.Add("data/sample-order.json");    // or a single file

using var preview = PdfPreview.Show(
    () => PdfTemplate.Load("templates/order.blitzpdf.xml").CreateDocument(LoadSampleOrder()),
    options);
preview.WaitForExit();
```

Load the template inside the function, so that the changed file is read again.

## Options

| Property of `PdfPreviewOptions` | Default | |
|---|---|---|
| `Port` | 12500 | The port of the server. 0 takes a free one; `preview.Url` has the address. |
| `OpenBrowser` | `true` | Opens the page in the default browser. |
| `CaptureSource` | `true` | Remembers the line of code that created every box, for the jump to the code. It needs debug symbols. |
| `WatchPaths` | empty | Files and folders whose change draws the document again. |

## The session

`Show` and `ShowInPreview` return a `PdfPreviewSession`. Dispose it to stop the server.

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A6, 24, page => page.Content.Text("Preview"));

// No browser and a free port, for example in a script.
using var preview = document.ShowInPreview(new PdfPreviewOptions { Port = 0, OpenBrowser = false });

Console.WriteLine(preview.Url);            // http://localhost:<port>/
Console.WriteLine(preview.PageCount);      // 1
Console.WriteLine(preview.LastError);      // null when the last drawing worked
preview.Refresh();                         // build and draw the document again
```

| Member | |
|---|---|
| `Url` | The address of the page. |
| `PageCount` | The number of pages of the last drawing that worked. |
| `LastError` | The message of the last drawing if it failed, otherwise `null`. The page keeps showing the last good pages. |
| `Refresh()` | Builds and draws the document again. Open pages update themselves. |
| `WaitForExit()` | Blocks until the session is disposed or the process is stopped. |
