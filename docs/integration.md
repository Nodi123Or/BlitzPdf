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
