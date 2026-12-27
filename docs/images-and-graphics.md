# Images and graphics

- [Images](#images)
- [Fitting an image into a box](#fitting-an-image-into-a-box)
- [Smaller files with large images](#smaller-files-with-large-images)
- [An image made for its space](#an-image-made-for-its-space)
- [SVG](#svg)
- [Lines](#lines)
- [QR codes](#qr-codes)
- [Barcodes](#barcodes)
- [Example: a shipping label](#example-a-shipping-label)

## Images

<!-- snippet kind=program image=images.png crop=content scale=1.5 -->
```csharp
using BlitzPdf;
using BlitzPdf.Images;

var logo = Image.FromFile("logo.png");              // also FromBytes and FromStream
var photo = Image.FromFile("photo.png");

var document = new PdfDocument();
document.AddPage(PageSize.A5.Landscape(), 30, page => page.Content.Column(column =>
{
    column.Item().Row(row =>
    {
        row.Spacing = 12;
        row.Constant(60).Image(logo);
        row.Relative().Image(photo);
        row.Constant(130).AlignTop().Column(framed => framed.Item().Border(1).Padding(6).Image(photo));
    });
}));
```

![A logo and two photos](images/images.png)

| Format | |
|---|---|
| JPEG | Baseline and progressive; gray, RGB and CMYK. The file goes into the PDF unchanged. |
| PNG | All kinds, including transparency. |
| WebP | Lossy and lossless, with transparency. Of an animation, the first frame is used. |
| BMP | Windows bitmaps. |

A colour profile (ICC) in a JPEG, PNG or WebP file goes into the PDF too, so photos in Adobe RGB or Display P3 keep their
colours. Profiles that say sRGB are left out, because readers assume it. `ToImages()` does not use profiles.

WebP and BMP pictures are decoded and stored without loss. Other formats, such as GIF and TIFF, must be converted
first. `image.Format`, `image.Width` and `image.Height` tell what was loaded.

**Load an image once and reuse the instance**, for example in a static field. An instance is thread-safe, prepared only
once, and stored only once in a document that shows it many times. An unsupported or damaged
file throws an `ImageFormatException`: when it is loaded, or when the document is saved if only the pixels of a PNG are
damaged.

## Fitting an image into a box

The image takes the full width of its box, and its height follows. The second argument changes that:

| `ImageFit` | |
|---|---|
| `Width` (default) | Full width of the box. |
| `Height` | Full height of the box. |
| `Area` | As large as possible inside the box. **Use this when the box has a fixed height.** |
| `Stretch` | Exactly the size of the box, without keeping the proportions. |
| `Cover` | Fills the whole box and keeps the proportions. What sticks out is cut off. |

<!-- snippet kind=fragment image=image-fit.png width=520 -->
```csharp
container.Row(row =>
{
    row.Spacing = 10;
    foreach (var fit in new[] { ImageFit.Height, ImageFit.Area, ImageFit.Stretch, ImageFit.Cover })
        row.Relative().Height(60).Background("#EEF3F8").Image(photo, fit);
});
```

![Height, Area, Stretch and Cover](images/image-fit.png)

`Width` in a box that is too low, and `Height` in one that is too narrow, do not fit and cause a `LayoutException`.
`Area`, `Stretch` and `Cover` always fit.

## Smaller files with large images

A photo from a camera has far more pixels than a page needs. Two settings make the PDF smaller:

<!-- snippet kind=program -->
```csharp
using BlitzPdf;
using BlitzPdf.Images;

var photo = Image.FromFile("photo.png");

var document = new PdfDocument
{
    ImageRasterDpi = 150,                                       // for all images of the document
    ImageCompressionQuality = ImageCompressionQuality.High,
};
document.AddPage(page => page.Content.Column(column =>
{
    column.Spacing = 10;
    column.Item().Width(200).Image(photo);
    column.Item().Width(200).Image(photo.WithRasterDpi(300).WithCompressionQuality(ImageCompressionQuality.Best));   // for one image
}));
```

| Setting | |
|---|---|
| `document.ImageRasterDpi`, `image.WithRasterDpi(dpi)` | An image that is shown smaller than its pixels allow is stored scaled down to this resolution (pixels per inch). 150 is enough for screens, 300 for print. 0 is "as it is", which is the default. |
| `document.ImageCompressionQuality`, `image.WithCompressionQuality(quality)` | `Best` (the default) stores images without loss. `VeryHigh`, `High`, `Medium`, `Low` and `VeryLow` store the color as JPEG with quality 90, 75, 50, 25 and 10. `WithCompressionQuality(80)` takes the JPEG quality as a number from 1 to 100. |

- The setting of an image wins over the one of the document. `WithRasterDpi(0)` keeps one image at full resolution.
- `With...` returns a new `Image` that shares its data with the original, so calling it is cheap.
- An image is never made larger, and a copy is used only when it is really smaller than the original.
- A JPEG file is not compressed again only to change its quality. Transparency is always kept without loss.
- The same image at two sizes is stored once for each size.

## An image made for its space

When a picture is produced by code (a map, a chart from another library), it is best made in exactly the size that
it gets on the page. Pass a function instead of an image. It gets the size of the box in points and returns the image,
or `null` for nothing:

<!-- snippet kind=none -->
```csharp
container.Height(200).Image(size => Image.FromBytes(RenderMap(width: size.Width * 4, height: size.Height * 4)));
container.Height(200).Svg(size => RenderChartAsSvg(size.Width, size.Height));
```

The picture fills the box, so give the box a size. `Svg` takes a function that returns SVG markup.

## SVG

SVG drawings are drawn as vector graphics, and their text remains text:

<!-- snippet kind=fragment image=svg.png -->
```csharp
var icon = SvgImage.Parse("""
    <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
      <rect x="4" y="4" width="56" height="56" rx="14" fill="#1F4E79" />
      <path d="M18 34 L28 44 L46 22" fill="none" stroke="#fff" stroke-width="6" stroke-linecap="round" />
    </svg>
    """);

container.Row(row =>
{
    row.Spacing = 16;
    row.Constant(30).Svg(icon);
    row.Constant(60).Svg(icon);
    row.Constant(90).Svg(icon);
});
```

![One icon in three sizes](images/svg.png)

`SvgImage` also has `FromFile`, `FromBytes` and `FromStream`. Reuse the instance, as with images. This is also the way
to use charts from another charting library: let it export SVG.

| | |
|---|---|
| Supported | Shapes and paths, groups, `use`, `symbol`, transforms, linear and radial gradients, patterns, markers, clip paths, text, embedded PNG and JPEG, `style` attributes and simple style sheets. |
| Simplified | Strokes and text cannot be filled with a gradient or a pattern. They get one color: the average of the gradient, or the first one of the pattern. |
| Ignored | Filters, masks, animations, scripts, `foreignObject`, and everything that would have to be loaded from the network. |

Text in an SVG uses the [registered fonts](text-and-fonts.md#your-own-fonts). An unknown font family is replaced by the
font of the surrounding text.

## Lines

<!-- snippet kind=fragment image=lines.png -->
```csharp
container.Column(column =>
{
    column.Spacing = 8;
    column.Item().LineHorizontal(1);
    column.Item().LineHorizontal(3, Color.FromHex("#1F4E79"));
    column.Item().Height(30).Row(row =>
    {
        row.Relative().AlignMiddle().Text("Left");
        row.Constant(12).LineVertical(1, Color.FromHex("#999999"));
        row.Relative().AlignMiddle().Text("Right");
    });
});
```

![Horizontal and vertical lines](images/lines.png)

A horizontal line is as wide as its box and a vertical one as high. For a line along a box, a border is simpler.

A line can be dashed, or change its color along its length:

<!-- snippet kind=fragment image=lines-dashed.png -->
```csharp
container.Column(column =>
{
    column.Spacing = 10;
    column.Item().LineHorizontal(1, dash: [4, 2]);
    column.Item().LineHorizontal(2, Color.FromHex("#1F4E79"), [1, 3]);
    column.Item().LineHorizontal(3, [Colors.Blue.Medium, Colors.Pink.Medium, Colors.Orange.Medium]);
});
```

![A dashed, a dotted and a gradient line](images/lines-dashed.png)

`dash` has the lengths of dashes and gaps in points: `[4, 2]` is 4 points of line and 2 points of gap. A gradient
needs at least two colors, and `LineVertical` has the same arguments.

## QR codes

`QrCode` draws the largest square that fits into its box, so give the box a width:

<!-- snippet kind=fragment image=qr-code.png -->
```csharp
container.Row(row =>
{
    row.Spacing = 16;
    row.Constant(90).QrCode("https://example.com");
    row.Constant(90).QrCode("https://example.com", QrErrorCorrection.High, Color.FromHex("#1F4E79"));
});
```

![Two QR codes](images/qr-code.png)

The size and encoding are chosen for the text. Error correction (`Low`, `Medium`, `Quartile`, `High`) decides how much
of the code may be damaged: 7, 15, 25 or 30 %.

## Barcodes

<!-- snippet kind=fragment image=barcodes.png -->
```csharp
container.Row(row =>
{
    row.Spacing = 30;
    row.Constant(200).Code128("ORDER-2026-0042", showText: true);
    row.Constant(130).Ean13("400638133393", showText: true);
});
```

![A Code 128 and an EAN-13 barcode](images/barcodes.png)

Code 128 takes any ASCII text. EAN-13 takes 12 digits and adds the check digit, or 13 digits and verifies it. The
height of the bars is 20 % of the width (EAN-13: 60 %) unless the box has a height. Invalid content throws an `ArgumentException` at once.

## Example: a shipping label

<!-- snippet kind=program image=label.png scale=1.8 -->
```csharp
using BlitzPdf;

var document = new PdfDocument();
document.AddPage(PageSize.FromMillimeters(100, 130), 14, page => page.Content.Border(1.5).Column(column =>
{
    column.Item().Padding(10).Column(to =>
    {
        to.Item().Text("SHIP TO", s => s.WithSize(7).SemiBold().WithColor("#6B7785"));
        to.Item().Text("Anna Schmidt", s => s.WithSize(16).Bold());
        to.Item().Text("Lindenstraße 21\n10969 Berlin, Germany");
    });
    column.Item().LineHorizontal(1);
    column.Item().Padding(10).Row(row =>
    {
        row.Spacing = 12;
        row.Constant(80).QrCode("https://example.com/track/QP2026118000457");
        row.Relative().AlignMiddle().Column(info =>
        {
            info.Item().Text("Express", s => s.WithSize(18).Bold());
            info.Item().Text("Parcel 1 of 1, 2.4 kg", s => s.WithSize(9));
        });
    });
    column.Item().LineHorizontal(1);
    column.Item().Padding(12).Code128("QP2026118000457", showText: true);
}));
```

![The shipping label](images/label.png)
