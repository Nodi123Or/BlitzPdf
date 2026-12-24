# Images and graphics

- [Images](#images)
- [Fitting an image into a box](#fitting-an-image-into-a-box)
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

JPEG files (baseline and progressive; gray, RGB and CMYK) go into the PDF unchanged. PNG files of all kinds work,
including transparency. Other formats, such as WebP and GIF, must be converted first.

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

<!-- snippet kind=fragment image=image-fit.png -->
```csharp
container.Row(row =>
{
    row.Spacing = 10;
    foreach (var fit in new[] { ImageFit.Height, ImageFit.Area, ImageFit.Stretch })
        row.Relative().Height(60).Background("#EEF3F8").Image(photo, fit);
});
```

![Height, Area and Stretch](images/image-fit.png)

`Width` in a box that is too low, and `Height` in one that is too narrow, do not fit and cause a `LayoutException`.
`Area` always fits.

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
| Supported | Shapes and paths, groups, `use`, `symbol`, transforms, linear and radial gradients, clip paths, text, embedded PNG and JPEG, `style` attributes and simple style sheets. |
| Ignored | Filters, masks, patterns, markers, animations, scripts, `foreignObject`, and everything that would have to be loaded from the network. |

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
