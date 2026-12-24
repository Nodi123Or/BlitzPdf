# Export to images and SVG

A document can be saved as pictures or as SVG files instead of a PDF: for a preview on a web page, a thumbnail, or a
test that compares pictures. The layout is the one of the PDF, so the pages look the same. No other program or
package is needed.

- [Images](#images)
- [Options](#options)
- [SVG](#svg)
- [Speed and memory](#speed-and-memory)

## Images

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A6, 24, page => page.Content.Column(column =>
{
    column.Item().Text("First page", s => s.WithSize(18).Bold());
    column.Item().PageBreak();
    column.Item().Text("Second page", s => s.WithSize(18).Bold());
}));

// One file for each page: page-1.png, page-2.png. The index starts at 0.
document.SaveImages(index => $"page-{index + 1}.png");

// Or in memory: one encoded picture for each page.
IReadOnlyList<byte[]> pictures = document.ToImages(new ImageExportOptions { Format = ImageExportFormat.Jpeg, Dpi = 144 });

// Or one after the other, when there are many pages.
foreach (byte[] picture in document.EnumerateImages(new ImageExportOptions { Dpi = 72 }))
    Console.WriteLine($"{picture.Length} bytes");
```

| Method of `PdfDocument` | |
|---|---|
| `ToImages(options?)` | All pages as a list of encoded pictures, in the order of the pages. |
| `EnumerateImages(options?)` | The pages one at a time, as they are asked for. Only the pixels of one page are in memory. |
| `SaveImages(index => path, options?)` | Writes one file for each page. The function gets the index of the page, from 0, and returns the path. Existing files are overwritten. |

Without options the pictures are PNG files with 288 DPI.

## Options

| Property of `ImageExportOptions` | Default | |
|---|---|---|
| `Format` | `Png` | `ImageExportFormat.Png`, `Jpeg` or `Webp`. |
| `Dpi` | 288 | Pixels per inch. 72 is one pixel for each point; 144 suits screens; 288 gives 2381 × 3368 pixels for an A4 page. The largest value is 4800. |
| `Quality` | 90 | For JPEG: 1 (smallest file) to 100 (best picture). PNG ignores it. |
| `TransparentBackground` | `false` | Leaves the page transparent where nothing is drawn, instead of white. PNG and WebP; a JPEG is always opaque. |
| `PngCompression` | `Fastest` | The compression level of PNG files. `Optimal` and `SmallestSize` give smaller files and take longer. |

| Format | |
|---|---|
| PNG | Without loss. The best choice for text and line graphics. |
| JPEG | With loss, without transparency. Small files for pages with photos. |
| WebP | **Without loss only.** The pictures are exact, like PNG, and usually smaller. `Quality` does not change the picture; it only sets how hard the encoder works, and a higher value gives a slightly smaller file. |

The format does not follow the file name: for `page-1.jpg`, also set `Format = ImageExportFormat.Jpeg`.

## SVG

<!-- snippet kind=program -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.A6, 24, page => page.Content.Text("A page as SVG", s => s.WithSize(18).Bold()));

document.SaveSvg(index => $"page-{index + 1}.svg");

IReadOnlyList<string> pages = document.ToSvg();        // one SVG document for each page
foreach (string svg in document.EnumerateSvg())        // or one at a time
    Console.WriteLine($"{svg.Length} characters");
```

Every page is a complete SVG document with the size of the page in points.

- **Text is written as outlines**, not as text. The page needs no fonts and looks exactly like the PDF, but the text
  cannot be selected or searched.
- Images are embedded in the file.
- `SaveSvg` writes UTF-8 files and overwrites existing ones.

## Speed and memory

- A document is laid out once for each call. To get a PDF and pictures, call `ToArray()` and `ToImages()`; both
  can be called on the same document.
- Pages are drawn on several threads. `ToImages` and `SaveImages` hold several pages in memory at the same time (an A4
  page at 288 DPI has about 32 MB of pixels); `EnumerateImages` holds one.
- The time and the memory grow with the square of `Dpi`. Use 72 to 144 for previews.
- A document without pages throws an `InvalidOperationException`, like `Save`.
