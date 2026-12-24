# Text and fonts

- [Text and style](#text-and-style)
- [Rich text](#rich-text)
- [Alignment and justification](#alignment-and-justification)
- [Where a style comes from](#where-a-style-comes-from)
- [Line breaks](#line-breaks)
- [Your own fonts](#your-own-fonts)
- [Characters that a font does not have](#characters-that-a-font-does-not-have)
- [What the font engine supports](#what-the-font-engine-supports)

## Text and style

The second argument of `Text` is a function that takes the inherited style and returns a changed one:

<!-- snippet kind=fragment image=text-styles.png -->
```csharp
container.Column(column =>
{
    column.Spacing = 4;
    column.Item().Text("The default: Lato, 12 points, black");
    column.Item().Text("Large, bold and blue", s => s.WithSize(18).Bold().WithColor("#1F4E79"));
    column.Item().Text("Italic and underlined", s => s.Italicized().Underlined());
    column.Item().Text("SMALL LABEL", s => s.WithSize(8).SemiBold().WithLetterSpacing(0.1).WithColor("#6B7785"));
});
```

![Four text styles](images/text-styles.png)

| Method of `TextStyle` | |
|---|---|
| `WithSize(points)` | Font size. |
| `WithColor("#hex")`, `WithColor(color)` | Color. |
| `Bold()`, `SemiBold()`, `Normal()`, `Light()`, `WithWeight(100–900)` | Weight. The nearest weight of the family is used. |
| `Italicized()`, `Underlined()`, `StruckThrough()` | Each takes `false` to turn it off again. |
| `WithFont("Family")` | A [registered font](#your-own-fonts). |
| `WithLetterSpacing(em)` | Extra space, as a fraction of the font size. |
| `WithLineHeight(factor)` | Line height as a multiple of the font size. `null` is the natural height of the font. |

A `TextStyle` is an immutable record, so styles can be stored in static fields and shared. A style function should
only return a new style: it may run on another thread, and its result is reused.

## Rich text

To mix styles in one paragraph, build the text from spans:

<!-- snippet kind=fragment image=rich-text.png -->
```csharp
container.Text(text =>
{
    text.Alignment = TextAlignment.Justify;
    text.Style(s => s.WithSize(11));
    text.Span("Spans flow as one paragraph, so a ");
    text.Span("bold", s => s.Bold());
    text.Span(" or ");
    text.Span("colored", s => s.WithColor("#C0392B"));
    text.Span(" word can stand anywhere, and lines break as if the text had a single style.");
});
```

![A paragraph with several styles](images/rich-text.png)

`Style` changes all spans, `Alignment` belongs to the paragraph, and `PageNumber()` and `TotalPages()` insert
[page numbers](pages.md#page-numbers).

## Alignment and justification

<!-- snippet kind=fragment image=text-alignment.png -->
```csharp
const string Sample = "Typesetting is the composition of text by means of arranging physical type or its digital " +
                      "equivalents for visual display.";

container.Row(row =>
{
    row.Spacing = 14;
    row.Relative().Text(Sample);
    row.Relative().Text(Sample, alignment: TextAlignment.Right);
    row.Relative().Text(Sample, alignment: TextAlignment.Justify);
});
```

![Left, right and justified text](images/text-alignment.png)

Without its own alignment, a text follows the alignment of its box: `AlignRight().Text(...)` is right-aligned.

## Where a style comes from

Each level changes what it gets from the one before:

1. `document.TextStyle`
2. `page.TextStyle`
3. `TextStyle(...)` of every box around the text, from the outside in
4. `text.Style(...)` of a rich text
5. the function passed to `Text`, `Span`, `PageNumber` or `TotalPages`

<!-- snippet kind=fragment image=text-inheritance.png -->
```csharp
container.Background("#1F4E79").Padding(10).TextStyle(s => s.WithColor(Color.White)).Column(column =>
{
    column.Item().Text("White, from the box");
    column.Item().Text("White and bold", s => s.Bold());
});
```

![Text that inherits its color](images/text-inheritance.png)

## Line breaks

- `\n` starts a new line.
- Lines break at spaces, after hyphens between letters, and after `/`, `?` and `!`. A word that is wider than the line
  is broken between characters.
- A non-breaking space (`\u00A0`) keeps two words together, for example `10\u00A0kg`.

## Your own fonts

The package contains Lato in regular, semibold and bold, each with italics. It covers the Latin script. Register other
fonts once, when the application starts:

<!-- snippet kind=none -->
```csharp
FontLibrary.Default.Register(Path.Combine(AppContext.BaseDirectory, "fonts", "Roboto-Regular.ttf"));
FontLibrary.Default.Register(Path.Combine(AppContext.BaseDirectory, "fonts", "Roboto-Bold.ttf"));

document.TextStyle = document.TextStyle.WithFont("Roboto");
```

- `Register` takes a path, a byte array or a stream with a `.ttf`, `.otf` or `.ttc` file. The family, weight and style
  come from the file. `Register(FontFace.Load(path), "Brand")` uses another family name.
- Register a file for every weight and style that you use. BlitzPdf does not imitate bold or italic.
- **Installed fonts are never used.** Copy the files with your application, and documents look the same on every
  machine.
- To give only some documents a font, use a copy of the library:
  `var fonts = FontLibrary.Default.Clone(); fonts.Register(...); new PdfDocument { Fonts = fonts }`.

An unknown family throws a `KeyNotFoundException` that lists the known ones. Only the glyphs that a document uses are
embedded.

## Characters that a font does not have

Fallback families are tried in order for characters that are missing in the font of the text:

<!-- snippet kind=none -->
```csharp
FontLibrary.Default.Register("fonts/NotoSans-Regular.ttf");       // Greek, Cyrillic
FontLibrary.Default.Register("fonts/NotoSansJP-Regular.otf");     // Japanese
FontLibrary.Default.SetFallbackFamilies("Noto Sans", "Noto Sans JP");
```

A character without any font is drawn as an empty box.

## What the font engine supports

| | |
|---|---|
| Fonts | TrueType, OpenType (TrueType and CFF outlines) and collections. |
| Kerning | From the `GPOS` or `kern` table. |
| Searching and copying | All text is real text with a Unicode map. |
| Embedding rights | A font that forbids embedding is rejected. |
| Not supported | Ligatures, right-to-left text, shaping of Arabic and Indic scripts, hyphenation, axes of variable fonts. |
