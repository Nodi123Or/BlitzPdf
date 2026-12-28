# Integration

- [ASP.NET Core](#aspnet-core)
- [Blazor and MVC](#blazor-and-mvc)
- [Many documents at once](#many-documents-at-once)
- [Threads](#threads)
- [Containers and Linux](#containers-and-linux)
- [Native AOT](#native-aot)
- [Testing](#testing)

## ASP.NET Core

<!-- snippet kind=none -->
```csharp
app.MapGet("/invoices/{id:int}.pdf", async (int id, InvoiceService invoices) =>
{
    var invoice = await invoices.FindAsync(id);
    if (invoice is null)
        return Results.NotFound();

    var pdf = InvoiceDocument.Create(invoice).ToArray();
    return Results.File(pdf, "application/pdf", $"invoice-{invoice.Number}.pdf");   // omit the name to show it in the browser
});
```

Load the data first (asynchronously), then create the document. Generating a PDF is work for the processor, so the API
is synchronous. `WriteTo(Response.Body)` fails because ASP.NET Core forbids synchronous writes; use `ToArray()`, or
write to a `MemoryStream`.

## Blazor and MVC

In MVC, return `File(document.ToArray(), "application/pdf")`. In Blazor Server and in WebAssembly, create the bytes the
same way and hand them to the browser with a `DotNetStreamReference`.

## Many documents at once

Documents are independent of each other:

<!-- snippet kind=none -->
```csharp
var logo = Image.FromFile("logo.png");                  // shared
Parallel.ForEach(invoices, invoice =>
    InvoiceDocument.Create(invoice, logo).Save($"out/{invoice.Number}.pdf"));
```

## Threads

| | |
|---|---|
| Can be shared by all threads | `Image`, `SvgImage`, `FontLibrary`, `PdfTemplate`, `TextStyle` |
| Belongs to one thread at a time | `PdfDocument` and everything you get while you describe it |

Large documents use additional threads while they are saved. Therefore, style functions (`s => s.Bold()`) must not
change anything outside of themselves.

## Stopping a document

Everything that writes a document takes a `CancellationToken`: `WriteTo`, `ToArray`, `Save`, `ToImages`, `ToSvg` and
the other exports, `PdfTemplate.Render`, and the output methods of `PdfOperation`. In a web application, pass the one
of the request, so that the work ends when the user leaves:

<!-- snippet kind=none -->
```csharp
app.MapGet("/report", (HttpContext context) =>
    Results.File(CreateReport().ToArray(context.RequestAborted), "application/pdf"));
```

The token is checked between two pages (`PdfOperation`: between two objects), and then an `OperationCanceledException`
is thrown. A canceled `WriteTo` leaves the part that was already written.

`Save` replaces an existing file only after the new one is complete. After an error or a cancellation the old file still
has its content, and no unfinished file stays behind.

## Files and data from users

A file from somebody else can be small and still describe a huge amount of data. Such files are refused:

| Limit | Default | Exception |
|---|---|---|
| `ResourceLimits.MaxImagePixels`: the largest image that is decoded | 100 million pixels (up to 2 GB of memory for a PNG with transparency, less for others) | `ImageFormatException` |
| `ResourceLimits.MaxDecodedPdfBytes`: what one stream of a loaded PDF, and the structure of the whole file, may unpack to | 256 MB | `PdfOperationException` |
| `ResourceLimits.MaxDecodedXlsxBytes`: what an Excel file may unpack to, and the size of the table made from a sheet (8 bytes per cell, also an empty one) | 256 MB | `FormatException` |
| `ResourceLimits.MaxSvgElements`: the elements of an SVG after its references (`<use>`, markers, patterns, clip paths) are followed | 1 million | `ImageFormatException` |

The limits apply to the whole process. Set them once, at the start, lower for a server with many users or higher for
very large scans or sheets:

<!-- snippet kind=none -->
```csharp
ResourceLimits.MaxImagePixels = 25_000_000;
ResourceLimits.MaxDecodedPdfBytes = 64 * 1024 * 1024;
ResourceLimits.MaxDecodedXlsxBytes = 64 * 1024 * 1024;
ResourceLimits.MaxSvgElements = 100_000;
```

They are per image and per file, so also limit the size of an upload and how many are processed at once. Reading a sheet
can use several times more memory than the file unpacks to.

Some limits are fixed: a PDF whose objects overlap and a JPEG with more than 100 scans are refused, and a glyph with an
endless outline is drawn blank. Content that is nested too deeply for the stack of the thread (several hundred boxes
inside each other) is a `LayoutException`, not a crash.

An SVG loaded with `SvgImage.FromFile` can show images from its own folder and the folders below it. An SVG loaded from
bytes, a string or a stream reads no files, so load files from users that way. Nothing is ever fetched from the internet.

In a template, a path that comes from data cannot leave the folder of the template; see
[Paths from data](templates.md#paths-from-data). The template itself is trusted like code: do not load templates that
users wrote.

## Containers and Linux

There is nothing to install: no fonts, no native packages. The `chiseled` and `alpine` images of .NET work as they are.
If your application formats numbers with a culture, note that some small images run in the
[invariant globalization mode](https://learn.microsoft.com/dotnet/core/runtime-config/globalization).

## Native AOT

BlitzPdf is marked as compatible with trimming and Native AOT. Only templates that read your own classes need a step:
mark the classes with [`[PdfModel]`](data.md#trimming-and-native-aot).

## Testing

The output is deterministic. With fixed dates (or none) in `document.Info` and an explicit culture, a snapshot test can
compare bytes:

<!-- snippet kind=none -->
```csharp
[Fact]
public void Invoice_is_unchanged()
{
    var pdf = InvoiceDocument.Create(TestData.Invoice).ToArray();
    Assert.Equal(File.ReadAllBytes("snapshots/invoice.pdf"), pdf);
}
```

A new version of BlitzPdf may write the same document with different bytes, so expect to renew such snapshots after an
update. A simpler test only calls `ToArray()`: it already finds content that does not fit (`LayoutException`) and errors
in templates.
