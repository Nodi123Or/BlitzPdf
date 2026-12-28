# Existing PDF files

`PdfOperation` works on PDF files that already exist, whoever made them: it selects and reorders pages, merges files,
draws the pages of one file over or under those of another, fills in forms, signs, encrypts and decrypts, attaches
files, adds bookmarks, extends the metadata and writes files for fast web view. Like the rest of BlitzPdf it is managed code without other packages.

- [How it works](#how-it-works)
- [Loading](#loading)
- [Selecting pages](#selecting-pages)
- [Merging files](#merging-files)
- [Overlay and underlay](#overlay-and-underlay)
- [Bookmarks and links](#bookmarks-and-links)
- [Forms](#forms)
- [Digital signatures](#digital-signatures)
- [Encryption](#encryption)
- [Attachments](#attachments)
- [XMP metadata](#xmp-metadata)
- [Fast web view](#fast-web-view)
- [Saving](#saving)
- [Errors](#errors)
- [Limits](#limits)

## How it works

Load a file, chain the steps, and save:

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

// Two files to work with.
Sample("Report", pages: 6).Save("report.pdf");
Sample("Appendix", pages: 2).Save("appendix.pdf");

PdfOperation.LoadFile("report.pdf")
    .TakePages("1-3,z")                                         // pages 1 to 3 and the last one
    .MergeFile("appendix.pdf")                                  // then the appendix
    .Encrypt(new EncryptionOptions { UserPassword = "secret" })
    .Save("result.pdf");

var document = Sample("Summary", pages: 1);

static PdfDocument Sample(string title, int pages)
{
    var sample = new PdfDocument();
    sample.AddPage(PageSize.A6, 24, page => page.Content.Column(column =>
    {
        for (var number = 1; number <= pages; number++)
        {
            if (number > 1)
                column.Item().PageBreak();
            column.Item().Text($"{title}, page {number}", s => s.WithSize(16).Bold());
        }
    }));
    return sample;
}
```

- Every step returns the same object, so the steps can be chained.
- Nothing is written before `Save`, `ToArray` or `WriteTo`. These can be called more than once.
- Text, fonts, images, links and form fields of the pages are kept as they are. Nothing is drawn again, except the
  form fields that you fill in.
- An object is not thread-safe. Use one for each thread.

## Loading

| Method | |
|---|---|
| `PdfOperation.LoadFile(path, password?)` | A file. |
| `PdfOperation.Load(bytes, password?)` | A byte array. Do not change the array while the operation is in use. |
| `PdfOperation.Load(stream, password?)` | A stream, read to its end. It stays open. |
| `PdfOperation.Load(document)` | A `PdfDocument` that you just described: it is rendered and loaded, so every step also works on new documents. |

`PageCount` is the number of pages at this point, and `IsEncrypted` tells whether the loaded file is encrypted. For an
encrypted file, pass the user password or the owner password. Files with small damage, such as a broken
cross-reference table, are repaired while they are loaded.

## Selecting pages

`TakePages` keeps the pages of the selection, in the order of the selection. It selects, removes, reorders and repeats
pages. The notation is that of the tool qpdf:

| Selection | Pages of a document with 6 pages |
|---|---|
| `"1-3,5"` | 1, 2, 3, 5 |
| `"z"` | 6: `z` is the last page. |
| `"r2"` | 5: `r2` is the second page from the end, `r1` the last one. |
| `"3-z"` | 3, 4, 5, 6 |
| `"z-1"` | 6, 5, 4, 3, 2, 1: a range can run backwards. |
| `"1-z:odd"` | 1, 3, 5: `:odd` and `:even` keep every second page **of the selection**. |
| `"1-z:even"` | 2, 4, 6 |
| `"2,2,2"` | Page 2 three times. |

Page numbers start at 1 and mean the pages at this point of the chain. Bookmarks, named destinations and links that
lead to a removed page are removed. A selection that is not valid, or that names a page that does not exist, throws a
`PdfOperationException`.

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A6, 24, page => page.Content.Column(column =>
{
    column.Item().Text("Page 1");
    column.Item().PageBreak();
    column.Item().Text("Page 2");
    column.Item().PageBreak();
    column.Item().Text("Page 3");
}));

byte[] reversed = PdfOperation.Load(document).TakePages("z-1").ToArray();
byte[] firstOnly = PdfOperation.Load(document).TakePages("1").ToArray();
```

## Merging files

`MergeFile` appends the pages of another file, `Merge` those of a `PdfDocument`. Both take a selection of pages and,
for files, a password:

<!-- snippet kind=none -->
```csharp
PdfOperation.LoadFile("cover.pdf")
    .MergeFile("chapter-1.pdf")
    .MergeFile("chapter-2.pdf", pageSelector: "2-z")            // without its first page
    .MergeFile("protected.pdf", password: "secret")
    .Merge(summaryDocument)                                     // a PdfDocument
    .Save("book.pdf");
```

Links inside the appended pages keep working, and their form fields are added to the form of the result. The
bookmarks of the appended pages follow those of the pages before them. The metadata and the settings of the result are
those of the file that was loaded first.

To merge documents that you create with BlitzPdf, [`PdfDocument.Merge`](pages.md#merging-documents) is faster and
can number the pages through.

## Overlay and underlay

`OverlayFile` draws pages of another PDF **over** the pages: a stamp, a watermark. `UnderlayFile` draws them **under**
the pages: letterhead, a background. The page of the other file is scaled to fit and centered.

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

// Letterhead: a PDF with one page. In practice this is a file from your designer.
var paper = new PdfDocument();
paper.AddPage(PageSize.A4, 0, page =>
{
    page.Header.Background("#1F4E79").Padding(20).Text("Northwind Supplies Ltd.", s => s.WithColor(Color.White).Bold());
    page.Content.Empty();
    page.Footer.Height(12).Background("#2E86C1").Empty();
});
byte[] letterhead = paper.ToArray();

var document = new PdfDocument();
document.AddPage(PageSize.A4, new Margins(100, 50, 60, 50), page => page.Content.Column(column =>
{
    column.Item().Text("Dear customer,");
    column.Item().PageBreak();
    column.Item().Text("Yours sincerely");
}));

// The one page of the letterhead goes under every page of the letter.
byte[] letter = PdfOperation.Load(document)
    .UnderlayFile(letterhead, new OverlayOptions { SourcePages = "", RepeatSourcePages = "1" })
    .ToArray();
```

Without options, page 1 of the other file goes onto page 1, page 2 onto page 2 and so on. `OverlayOptions` changes
that:

| Property | |
|---|---|
| `TargetPages` | The pages that get a layer, as a [selection](#selecting-pages). Default: all. |
| `SourcePages` | The pages of the other file that are drawn, one for each target page, in order. Default: all. An empty text means none. |
| `RepeatSourcePages` | The pages of the other file that are repeated on the target pages that are left when `SourcePages` are used up. |
| `Password` | The password of the other file. |

| Task | Options |
|---|---|
| One page of letterhead on every page | `SourcePages = ""`, `RepeatSourcePages = "1"` |
| A first-page design, then a second design on all other pages | `SourcePages = "1"`, `RepeatSourcePages = "2"` |
| A stamp on the last page only | `TargetPages = "z"`, `SourcePages = "1"` |

Both methods take a path or a byte array.

## Bookmarks and links

`Bookmarks` lists the outline of the file. `AddBookmark` adds an entry after the existing ones, `RemoveBookmarks`
removes all of them:

<!-- snippet kind=none -->
```csharp
PdfOperation.LoadFile("report.pdf")
    .MergeFile("terms.pdf")
    .AddBookmark("Terms", page: 12)
    .AddBookmark("Payment", page: 13, level: 1)      // below "Terms"
    .Save("report-with-terms.pdf");
```

A new document can link to a page of a file that is merged later. `SectionLink("terms")` leads to a name that the
document does not have, and `AddSection` says where it is:

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var letter = new PdfDocument();
letter.AddPage(page => page.Content.SectionLink("terms").Text("Our terms are attached."));

var terms = new PdfDocument();
terms.AddPage(page => page.Content.Text("Terms of delivery"));

byte[] both = PdfOperation.Load(letter)
    .Merge(terms)
    .AddSection("terms", page: 2)
    .ToArray();

var document = letter;
```

`top` is the distance from the top of the page in points, for both methods.

## Forms

> **Experimental.** Forms may still change until version 1.0. Try the result with your own files, and in the viewers that your
> readers use, before you rely on it.

`FormFields` lists the fields of a form (AcroForm), and `FillForm` fills them in:

<!-- snippet kind=none -->
```csharp
var form = PdfOperation.LoadFile("application.pdf");
foreach (var field in form.FormFields)
    Console.WriteLine($"{field.Name} ({field.Kind}), page {field.Page}: {string.Join(", ", field.Options)}");

form.FillForm(new Dictionary<string, string?>
    {
        ["person.name"] = "Ana Kovač",
        ["country"] = "BA",               // an option of a list, by its value or its label
        ["newsletter"] = "true",          // a check box; "false" or null clears it
    })
    .FlattenForm()                        // optional: the fields become part of the page
    .Save("application-filled.pdf");
```

| | |
|---|---|
| `FormFields` | `Name`, `Kind`, `Value` and `Values`, `Options`, `Description`, `Page`, `MaxLength`, `IsMultiline`, `IsReadOnly`, `IsRequired`. |
| `FillForm(values, options)` | Fills in several fields. A name that the form does not have is an error, unless `IgnoreUnknownFields` is set. |
| `SetField(name, values)` | One field; several values for a list with several selections. |
| `FlattenForm()` | Draws all fields on their pages and removes the form. The result cannot be changed in a viewer any more. |

The values are drawn with a font of BlitzPdf, so every viewer and printer shows the same. Choose another one with
`FormFillOptions.FontFamily`. Forms made with XFA (some old forms of authorities) are filled through their normal
fields; a form that has only XFA has no fields here. Scripts of a form are not run.

## Digital signatures

> **Experimental.** Signatures may still change until version 1.0. Try the result with your own files, and in the viewers that your
> readers use, before you rely on it.

`Sign` adds a digital signature (PAdES). Viewers then show who signed the document, and that it was not changed:

<!-- snippet kind=none -->
```csharp
var certificate = X509CertificateLoader.LoadPkcs12FromFile("signer.pfx", password);      // .NET 9 and later

PdfOperation.LoadFile("contract.pdf")
    .Sign(new PdfSignatureOptions
    {
        Certificate = certificate,
        Reason = "Approved",
        TimestampServer = new Uri("http://timestamp.example.com"),
        Place = new PdfSignaturePlace(Page: 1, X: 350, Y: 700, Width: 180, Height: 60),
    })
    .Save("contract-signed.pdf");
```

| `PdfSignatureOptions` | |
|---|---|
| `Certificate` | The certificate of the signer with its private key, RSA or ECDSA. |
| `AdditionalCertificates` | The certificates between the signer's and the root. |
| `SignData` | Signs with a key in another place, such as a smart card or a cloud service. It gets the data and the hash algorithm. |
| `TimestampServer`, `TimestampRequest` | A time stamp server (RFC 3161), or a function that asks one. The server gets a hash, not the document. |
| `Reason`, `Location`, `ContactInfo`, `Name`, `SigningTime` | Shown by the viewer. |
| `Place`, `Appearance` | Where the signature is drawn, in points from the top left corner of the page, and what is drawn there. Without a place, only the list of the viewer shows it. |
| `FieldName` | An empty signature field of the form to use, or the name of the new field. |
| `HashAlgorithm` | SHA-256, SHA-384 or SHA-512. |

- The signature is made when the file is written, after all other steps. Several `Sign` steps give several signatures.
- **A file that is only signed is extended, not written anew**, so the signatures that it has already stay valid.
  Together with other steps this is not possible: that is a `PdfOperationException` when the file is signed already.
- A signed PDF/A or PDF/UA document still conforms. The exception is a second *visible* signature in a PDF/UA document: it
  is not added to the structure for screen readers, because that change would make the first signature invalid.
- **The certificate must be valid now, and at the `SigningTime`.** One that has expired or is not valid yet is an
  `ArgumentException`.
- **A document can forbid further signatures.** If an earlier signature allows no changes at all (DocMDP, level 1), or
  locks the field (FieldMDP), `Sign` ends with a `PdfOperationException` when the result is written.
- In a certified document that allows signatures (DocMDP, level 2 or 3), sign an empty field that is there already, with
  `FieldName`, or sign without a `Place`. Some validators take a new *visible* field for a forbidden change.
- Whether a viewer *trusts* the signature depends on the certificate. One that you made yourself is shown as unknown.
- The signature has the PAdES level B-B, and B-T with a time stamp. Certificate revocation data (B-LT) is not added.
- To find the place in your own document, use
  [`CapturePosition`](advanced-layout.md#where-content-was-drawn).

## Encryption

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(page => page.Content.Text("Confidential"));

byte[] encrypted = PdfOperation.Load(document)
    .Encrypt(new EncryptionOptions
    {
        UserPassword = "open-me",           // needed to open the file
        OwnerPassword = "change-me",        // gives full access
        AllowPrinting = false,
        AllowContentExtraction = false,
    })
    .ToArray();

// Open it again and remove the encryption.
byte[] plain = PdfOperation.Load(encrypted, "open-me").Decrypt().ToArray();
```

| Property of `EncryptionOptions` | Default | |
|---|---|---|
| `UserPassword` | none | The password that opens the file. Without one, everybody can open the file, and only the permissions apply. |
| `OwnerPassword` | the user password | The password that gives full access. Set it when you restrict permissions; otherwise everybody who can open the file is its owner. |
| `Algorithm` | `Aes256` | See below. |
| `EncryptMetadata` | `true` | `false` leaves the XMP metadata readable for search tools. This needs AES. |
| `AllowPrinting`, `AllowHighQualityPrinting` | `true` | Printing, and printing in full quality. |
| `AllowModification` | `true` | Changing the content. |
| `AllowContentExtraction` | `true` | Copying text and graphics. |
| `AllowAnnotation`, `AllowFillingForms` | `true` | Comments and form fields. |
| `AllowAssembly` | `true` | Inserting, rotating and deleting pages. |
| `AllowAccessibilityExtraction` | `true` | Reading the text for screen readers. |

| `EncryptionAlgorithm` | |
|---|---|
| `Aes256` | AES with a 256-bit key (PDF 2.0; current viewers read it). The default. |
| `Aes128` | AES with a 128-bit key (PDF 1.6). |
| `Rc4_128` | RC4 with a 128-bit key (PDF 1.4). Weak. |
| `Rc4_40` | RC4 with a 40-bit key (PDF 1.1). Broken; only for software that knows nothing else. It does not know the permissions for high-quality printing, forms, assembly and accessibility. |

**Permissions are a request, not a protection.** A viewer that respects them asks for the owner password before it
prints or copies. Software that ignores them can do everything once the file is open. Only the user password keeps
the content secret.

- A file that was loaded with its password **stays encrypted** as it was, unless you call `Encrypt` or `Decrypt`.
- `Decrypt()` writes the result without encryption. `RemoveRestrictions()` is another name for it.
- The user password is enough to load a file; `Decrypt` then also removes the permissions.

## Attachments

`AddAttachment` embeds a file in the PDF. Viewers list it in their attachment panel:

<!-- snippet kind=program -->
```csharp
using System.Text;
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(page => page.Content.Text("The figures of this report are attached as a CSV file."));

byte[] withData = PdfOperation.Load(document)
    .AddAttachment(new AttachmentOptions
    {
        FileName = "figures.csv",
        Data = Encoding.UTF8.GetBytes("month;revenue\nJan;42300\nFeb;39800\n"),
        MimeType = "text/csv",
        Description = "The figures of the report",
        Relationship = AttachmentRelationship.Data,
    })
    .ToArray();
```

| Property of `AttachmentOptions` | |
|---|---|
| `FilePath` or `Data` | The file to embed, or its content. With `FilePath`, the name and the dates of the file are the defaults. |
| `FileName` | The name that viewers show and use when the attachment is saved. |
| `Key` | The name of the attachment inside the document. Default: `FileName`. |
| `Description`, `MimeType` | Shown by viewers. |
| `CreationDate`, `ModificationDate` | |
| `Relationship` | How the file relates to the document: `Unspecified` (default), `Data`, `Source`, `Alternative` or `Supplement`. |
| `Replace` | `true` (default): an attachment with the same key is replaced. `false`: that is a `PdfOperationException`. |

An attachment needs a `Key` or a `FileName`.

## XMP metadata

The property `XmpMetadata` is the XMP packet of the file as text, or null. `ExtendMetadata` adds your own `rdf:Description` elements to the XMP metadata of the document. A document without XMP
metadata first gets a packet from its title, author and dates.

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument { Info = { Title = "Order 2026-0042" } };
document.AddPage(page => page.Content.Text("Order 2026-0042"));

byte[] tagged = PdfOperation.Load(document)
    .ExtendMetadata("""
        <rdf:Description rdf:about="" xmlns:shop="https://example.com/ns/shop/1.0/">
          <shop:OrderNumber>2026-0042</shop:OrderNumber>
          <shop:Customer>Contoso Design Studio</shop:Customer>
        </rdf:Description>
        """)
    .ToArray();
```

Pass complete elements with their namespace declarations. Text that is not well-formed is refused. The metadata is written without compression, so that other tools find it.

## Fast web view

`Linearize()` orders the file so that a viewer that loads it over a network can show the first page before the rest
has arrived:

<!-- snippet kind=none -->
```csharp
PdfOperation.LoadFile("catalog.pdf").Linearize().Save("catalog-web.pdf");
```

A linearized file is somewhat larger than the normal output.

## Saving

| Method | |
|---|---|
| `Save(path)` | Writes a file. An existing file is overwritten, also the one that was loaded; it is replaced only after the result was written completely. |
| `ToArray()` | The result as a byte array. |
| `WriteTo(stream)` | Writes to a stream, which stays open. |
| `UseObjectStreams(false)` | Writes a classic cross-reference table for very old software. The default packs small objects together, which gives the smallest file. |

Every write gives the file a new identifier, and encryption uses random values. So, unlike a `PdfDocument`, two runs
do not give the same bytes.

## Errors

| Exception | |
|---|---|
| `PdfPasswordException` | The file is encrypted, and the password is missing or wrong. |
| `PdfOperationException` | The data is not a PDF, the file is damaged beyond repair, a page selection is not valid, an attachment exists already, a form field does not exist or does not take the value, or the result would have no pages. `PdfPasswordException` derives from it. |
| `FileNotFoundException`, `IOException` | From the file system. |

Parts of a file are read when a step needs them, so damage in a file can show up in any step, not only when it is
loaded.

## Limits

- **Security handlers with certificates (public keys) are not supported.** Only files with passwords can be opened
  and written.
- **A file that unpacks to more than 256 MB of structure is refused**, as protection against files made to use up the
  memory. Change it with `ResourceLimits.MaxDecodedPdfBytes`; see
  [Files and data from users](integration.md#files-and-data-from-users).
- **Files larger than 2 GB are not supported.** A file is read into memory as a whole.
- When pages are removed from a **tagged PDF**, the structure tree stays whole, with the entries of the removed pages.
- The file is written anew, so a **digital signature** of the loaded file is not valid any more. Only a file to which
  nothing but [`Sign`](#digital-signatures) is applied keeps them.
- There is no way to change the content of a page, to create form fields or to extract text.
