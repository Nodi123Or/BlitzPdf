# Text and fonts

- [Text and style](#text-and-style)
- [Rich text](#rich-text)
- [Decorations, superscript and background](#decorations-superscript-and-background)
- [Links and elements inside a text](#links-and-elements-inside-a-text)
- [Alignment and justification](#alignment-and-justification)
- [Paragraphs](#paragraphs)
- [Tabs](#tabs)
- [Where a style comes from](#where-a-style-comes-from)
- [Line breaks](#line-breaks)
- [Your own fonts](#your-own-fonts)
- [Characters that a font does not have](#characters-that-a-font-does-not-have)
- [Emoji](#emoji)
- [Right-to-left and complex scripts](#right-to-left-and-complex-scripts)
- [Ligatures and other OpenType features](#ligatures-and-other-opentype-features)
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
| `Italicized()`, `Underlined()`, `StruckThrough()`, `Overlined()` | Each takes `false` to turn it off again. |
| `WithDecoration(color, thickness, style)` | How those lines look; see [decorations](#decorations-superscript-and-background). |
| `Superscript()`, `Subscript()`, `NormalPosition()` | Smaller and raised, or lowered. |
| `WithBackground(color)` | A color behind the text. |
| `WithFont("Family")`, `WithFont("Family", "Fallback", ...)` | A [registered font](#your-own-fonts), and fonts for [characters that it does not have](#characters-that-a-font-does-not-have). |
| `WithLetterSpacing(em)` | Extra space after every character, as a fraction of the font size. |
| `WithWordSpacing(em)` | Extra width of every space, as a fraction of the font size. |
| `WithLineHeight(factor)` | Line height as a multiple of the font size. `null` is the natural height of the font. |
| `WithParagraphSpacing(points)`, `WithFirstLineIndent(points)`, `ClampLines(n)` | See [paragraphs](#paragraphs). |
| `WithBreakAnywhere()` | See [line breaks](#line-breaks). |
| `WithDirection(direction)` | See [right-to-left text](#right-to-left-and-complex-scripts). |
| `EnableFontFeature(tag)`, `DisableFontFeature(tag)` | See [OpenType features](#ligatures-and-other-opentype-features). |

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
[page numbers](pages.md#page-numbers). `Line("text")` is a span that ends with a line break.

## Decorations, superscript and background

<!-- snippet kind=fragment image=text-decorations.png -->
```csharp
container.Text(text =>
{
    text.Style(s => s.WithLineHeight(1.6));
    text.Span("Overlined", s => s.Overlined());
    text.Span(", ");
    text.Span("wavy red", s => s.Underlined().WithDecoration(Colors.Red.Medium, style: TextDecorationStyle.Wavy));
    text.Span(", ");
    text.Span("double", s => s.Underlined().WithDecoration(style: TextDecorationStyle.Double));
    text.Span(", ");
    text.Span("thick dotted", s => s.Underlined().WithDecoration(thickness: 2, style: TextDecorationStyle.Dotted));
    text.Span(", ");
    text.Span("struck", s => s.StruckThrough().WithDecoration(Colors.Grey.Medium));
    text.Span(", ");
    text.Span("marked", s => s.WithBackground(Colors.Yellow.Lighten3));
    text.Span(". Water is H");
    text.Span("2", s => s.Subscript());
    text.Span("O, and E = mc");
    text.Span("2", s => s.Superscript());
    text.Span(".");
});
```

![Decorated text, a marked word, subscript and superscript](images/text-decorations.png)

`WithDecoration` sets the color, the thickness (as a multiple of the thickness that the font asks for) and the style
of underline, strikethrough and overline together: `Solid`, `Double`, `Wavy`, `Dotted` or `Dashed`. An argument that
is left out keeps its value. Without a color, the lines have the color of the text.

`WithShadow(1.5, 1.5, color)` draws a sharp shadow behind the text, moved to the right and down. It is not part of the
text, so nothing is found or copied twice.

## Links and elements inside a text

<!-- snippet kind=fragment image=text-links.png -->
```csharp
container.Column(column =>
{
    column.Spacing = 8;
    column.Item().Text(text =>
    {
        text.Span("Read the ");
        text.Hyperlink("documentation", "https://example.com/docs", s => s.Underlined().WithColor("#1A73E8"));
        text.Span(" or jump to the ");
        text.SectionLink("terms", "terms", s => s.Underlined().WithColor("#1A73E8"));
        text.Span(". Status: ");
        text.Element(box => box.Width(9).Height(9).Background(Colors.Green.Medium).CornerRadius(4.5));
        text.Span(" paid ");
        text.Element(box => box.Background(Colors.Grey.Lighten3).CornerRadius(3).Padding(1, 5).Text("v2", s => s.WithSize(8)),
            InlineAlignment.Middle);
    });
    column.Item().Section("terms").Text("Terms: payment within 14 days.");
});
```

![A sentence with two links, a dot and a badge](images/text-links.png)

- `Hyperlink(text, uri)` is a span that opens a web page, a `mailto:` or a `tel:` address. Only this part of the
  sentence is clickable. It gets no style by itself, so underline or color it.
- `SectionLink(text, name)` jumps to the box with [`Section(name)`](advanced-layout.md#sections-and-links-inside-the-document).
  The section may also be in a file that is [merged later](operations.md#bookmarks-and-links).
- `Element(box => ...)` puts any content into the line like a word: an icon, a small image, a badge. It has its
  natural size, so give an image or a chart a width or a height. A high element makes its line higher.

| `InlineAlignment` | The element sits |
|---|---|
| `AboveBaseline` (default) | with its bottom on the baseline. |
| `Bottom` | with its bottom at the bottom of the text (the descenders). |
| `Middle` | with its middle at the middle of the text. |
| `Top` | with its top at the top of the text. |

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
A text without any alignment starts at the side where reading starts: left, and right for
[right-to-left text](#right-to-left-and-complex-scripts). `TextAlignment.Start` and `TextAlignment.End` name these
sides directly.

## Paragraphs

A line break (`\n`) ends a paragraph. These settings are for the paragraphs of one text:

<!-- snippet kind=fragment image=text-paragraphs.png -->
```csharp
const string Story = "The first line of every paragraph is indented, and there is some space after it.\n" +
                     "The second paragraph follows. Both come from one text with a line break in it.";

container.Row(row =>
{
    row.Spacing = 16;
    row.Relative().Text(Story, s => s.WithSize(10).WithFirstLineIndent(14).WithParagraphSpacing(6));
    row.Relative().Text(Story, s => s.WithSize(10).ClampLines(3));
});
```

![Two paragraphs with an indent, and a text cut after three lines](images/text-paragraphs.png)

| Method of `TextStyle` | |
|---|---|
| `WithParagraphSpacing(points)` | Space after every paragraph. |
| `WithFirstLineIndent(points)` | Indent of the first line of every paragraph. A negative number is a hanging indent: the first line starts at the left edge, and the others are moved to the right. |
| `ClampLines(maxLines, ellipsis = "…")` | Shows at most this many lines. A text that is cut ends with the ellipsis. A shorter text does not change. |

They belong to the whole text. A rich text takes them from its first span, so set them with `text.Style(...)`.

## Tabs

A tab (`\t`) is a space, unless the style has tab stops. A stop has a position in points from the left edge of the text,
an alignment, and optionally characters that fill the gap. `TabStop.AtEnd` is at the right edge:

<!-- snippet kind=fragment image=text-tabs.png -->
```csharp
container.Column(column =>
{
    column.Spacing = 12;
    column.Item().Text("Summary\t2\nResults\t14\nOutlook\t127", s => s.WithTabStops(TabStop.AtEnd(".")));
    column.Item().Text("Paper\t12.50\tkg\nInk\t0.75\tl\nCartons\t140.00\tpieces",
        s => s.WithTabStops(new TabStop(140, TabAlignment.Right), new TabStop(150)));
    column.Item().Text("1.\tWith a hanging indent, a tab in the first line goes to the place where the other lines start.",
        s => s.WithFirstLineIndent(-18));
});
```

![Numbers at the right edge with dots, numbers under each other, and a hanging indent](images/text-tabs.png)

| `TabAlignment` | The text after the tab |
|---|---|
| `Left` (default) | starts at the stop. |
| `Center` | is centered on it. |
| `Right` | ends there. |

For a table of contents, combine the tab with `SectionLink` and `BeginPageNumberOfSection`; see
[Sections and links inside the document](advanced-layout.md#sections-and-links-inside-the-document). A tab to which no
stop is left is a space. Tab stops belong to the whole text, like the settings of [Paragraphs](#paragraphs).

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

- `\n` starts a new line. So do `\r\n`, `\r` and the other line separators of Unicode, such as `U+2028`.
- Lines break at spaces, after hyphens between letters, and after `/`, `?` and `!`. A word that is wider than the line
  is broken between characters.
- Chinese and Japanese text breaks between its characters, but a line never starts with `，`, `。`, `」` or a small kana,
  and never ends with `（` or `「`. Latin words and numbers inside such text stay whole. Korean text breaks at its spaces.
- A non-breaking space (`\u00A0`) keeps two words together, for example `10\u00A0kg`.
- A soft hyphen (`\u00AD`) marks a place where a word may be broken. It is invisible, unless the line ends there:
  then a hyphen is drawn. Words are not hyphenated on their own.
- A zero width space (`\u200B`) marks a place where a word may be broken without a hyphen. It is not part of the text
  that readers copy.
- `WithBreakAnywhere()` lets a line break after any character. Use it for long identifiers, paths and URLs in narrow
  columns.

<!-- snippet kind=fragment image=text-breaks.png width=300 -->
```csharp
container.Row(row =>
{
    row.Spacing = 12;
    row.Relative().Background("#F2F5F8").Padding(5).Text("Donau\u00ADdampf\u00ADschiff\u00ADfahrts\u00ADgesellschaft");
    row.Relative().Background("#F2F5F8").Padding(5).Text("C:/Users/ada/Documents/reports/2026/q1.pdf", s => s.WithBreakAnywhere());
});
```

![A word broken at soft hyphens and a path broken anywhere](images/text-breaks.png)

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
- Register a file for every weight and style that you use, or a [variable font](#variable-fonts). BlitzPdf does not
  imitate bold or italic.
- `RegisterDirectory(path)` registers every font file of a folder and its subfolders, and returns how many it found.
  Files that are not usable fonts are skipped.
- `RegisterEmbeddedResource(assembly, "Roboto-Regular.ttf")` registers a font that is an embedded resource of your
  assembly. The end of the resource name is enough.
- **Installed fonts are not used unless you ask for them.** Copy the files with your application, and documents look
  the same on every machine. `RegisterSystemFonts()` registers the fonts that are installed on the computer; then a
  document depends on the machine that creates it. It reads hundreds of files, so call it once when the application
  starts. `FontLibrary.SystemFontFolders()` lists the folders that it reads.
- To give only some documents a font, use a copy of the library:
  `var fonts = FontLibrary.Default.Clone(); fonts.Register(...); new PdfDocument { Fonts = fonts }`.

An unknown family throws a `KeyNotFoundException` that lists the known ones. Only the glyphs that a document uses are
embedded.

### Variable fonts

A variable font has all weights in one file; most families of Google Fonts exist in this form. Register the `.ttf` file,
and every weight between its lowest and highest one works:

<!-- snippet kind=none -->
```csharp
FontLibrary.Default.Register("fonts/Inter-Variable.ttf");
column.Item().Text("Any weight", s => s.WithFont("Inter").WithWeight(650));
```

Italic text uses the slant axis of the font (`slnt` or `ital`) when no italic font of the family is registered. Other axes
keep their default. `FontFace.Axes` lists them, and `WithVariation` makes a font with other values:

<!-- snippet kind=none -->
```csharp
var flex = FontFace.Load("fonts/RobotoFlex.ttf");
FontLibrary.Default.Register(flex.WithVariation(("wdth", 75)), "Roboto Condensed");
```

The first use of a weight takes a moment (about 10 to 50 ms for a font with 1,000 to 2,500 glyphs), then it is kept.
Kerning is that of the default weight. Variable fonts with CFF2 outlines (`.otf`) are rejected with a
`FontFormatException`.

## Characters that a font does not have

Fallback families are tried in order for characters that are missing in the font of the text:

<!-- snippet kind=none -->
```csharp
FontLibrary.Default.Register("fonts/NotoSans-Regular.ttf");       // Greek, Cyrillic
FontLibrary.Default.Register("fonts/NotoSansJP-Regular.otf");     // Japanese
FontLibrary.Default.SetFallbackFamilies("Noto Sans", "Noto Sans JP");
```

A fallback family that is not registered when a document needs it is an error (`KeyNotFoundException`), like any
other unknown font family.

A style can also have its own list. These families are tried first, before those of the library:

<!-- snippet kind=none -->
```csharp
document.TextStyle = document.TextStyle.WithFont("Roboto", "Noto Sans", "Noto Sans JP");
```

A character without any font is drawn as an empty box. After saving, `MissingCharacters` lists all of them:

<!-- snippet kind=none -->
```csharp
document.Save("report.pdf");
foreach (var missing in document.MissingCharacters)
    logger.LogWarning("No font for {Character}", missing);     // U+4E2D '中' (Lato)
```

To get an error instead, set `ThrowOnMissingGlyphs` on the
font library. Saving the document then throws a `MissingGlyphException` (`BlitzPdf.Fonts`) with the `CodePoint` and the
`FontFamily`:

<!-- snippet kind=none -->
```csharp
var fonts = FontLibrary.Default.Clone();
fonts.ThrowOnMissingGlyphs = true;
var document = new PdfDocument { Fonts = fonts };
```

## Emoji

Emoji are characters like others: register a font that has them, and make it a fallback.

<!-- snippet kind=none -->
```csharp
FontLibrary.Default.Register("fonts/Noto-COLRv1.ttf");
FontLibrary.Default.SetFallbackFamilies("Noto Color Emoji");
```

- They are drawn **in color** with a TrueType font that has the tables `COLR` and `CPAL`: Segoe UI Emoji of Windows,
  Twemoji, and the `Noto-COLRv1.ttf` version of Noto Color Emoji. They are vector graphics, each is in the file once, and
  they can be found and copied as text.
- Skin tones, families, flags and keycaps are one picture if the font has it. The Windows font has no country flags.
- Fonts whose emoji are pixel images (`CBDT`, `sbix`) or SVG documents cannot be used. The usual `NotoColorEmoji.ttf` on
  Linux is one of them.
- Two details are simplified: a gradient that fades out has one opacity, and a sweep gradient has one color.

## Right-to-left and complex scripts

Hebrew, Arabic and the other right-to-left scripts are laid out from right to left, and a text that mixes directions
is ordered by the Unicode bidirectional algorithm. Nothing has to be switched on: the direction of a paragraph comes
from its first letter with a direction, and a right-to-left paragraph is aligned to the right.

The built-in Lato font has no Hebrew, Arabic or Indic letters, so register a font that has them:

<!-- snippet kind=none -->
```csharp
FontLibrary.Default.Register("fonts/NotoSansArabic-Regular.ttf");
FontLibrary.Default.Register("fonts/NotoSansHebrew-Regular.ttf");

column.Item().Text("مرحبا بالعالم", s => s.WithFont("Noto Sans Arabic"));
column.Item().Text("שלום עולם", s => s.WithFont("Noto Sans Hebrew"));

// A Hebrew word in an English sentence: the sentence stays left to right, the word reads right to left.
column.Item().Text("The word שלום means peace.", s => s.WithFont("Lato", "Noto Sans Hebrew"));
```

| `WithDirection(...)` | |
|---|---|
| `TextDirection.Auto` (default) | The direction of the first letter that has one: Latin is left to right, Arabic and Hebrew are right to left. |
| `TextDirection.LeftToRight`, `TextDirection.RightToLeft` | A fixed direction, for example for a paragraph that starts with a number or a Latin product name. |

The direction belongs to the whole text, like the settings of [paragraphs](#paragraphs). To turn rows, tables and
alignment as well, use [`ContentFromRightToLeft()`](advanced-layout.md#right-to-left-content).

| Script | Support |
|---|---|
| Hebrew | Right to left, with marks. |
| Arabic, Syriac, N'Ko, Mandaic, Adlam, Hanifi Rohingya, Mongolian | The letters are joined: every letter gets its initial, medial, final or isolated form, and the ligatures and mark positions of the font are applied. All of them except Mongolian run from right to left. |
| Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada, Malayalam | Syllables are reordered and the conjuncts, half forms and vowel signs of the font are applied. This is a basic shaper: it does not insert a dotted circle into broken sequences and does not have the special cases of single fonts. |
| Thai, Lao | Marks are positioned. There is **no dictionary**, so a line breaks only at spaces, not between words. |
| Khmer, Myanmar, Tibetan, Sinhala | **No dedicated shaper.** The general features of the font are applied, but letters are not reordered, so text in these scripts can come out wrong. |

Text that was shaped this way can still be searched and copied.

## Ligatures and other OpenType features

Plain text in Latin, Greek or Cyrillic takes a fast path: glyphs come straight from the font, and only **kerning** is
applied. **Ligatures are not applied by default**: "office" is drawn with the single letters f, f and i.

The full OpenType shaper runs for a paragraph when

- a style in it switches a feature on or off, or
- it contains text in a complex script (Hebrew, Arabic, Indic, Thai and so on). The whole paragraph, with its Latin
  parts, is then shaped with the default features of the font, standard ligatures included.

<!-- snippet kind=fragment image=text-features.png -->
```csharp
container.Column(column =>
{
    column.Spacing = 4;
    column.Item().Text("office waffle: the fast path, without ligatures", s => s.WithSize(16));
    column.Item().Text("office waffle: with standard ligatures", s => s.WithSize(16).EnableFontFeature(FontFeatures.StandardLigatures));
});
```

![The same words without and with ligatures](images/text-features.png)

`EnableFontFeature` and `DisableFontFeature` take the four-letter tag of the feature. The class `FontFeatures` has a
constant for every registered tag, for example:

| Constant | Tag | |
|---|---|---|
| `FontFeatures.StandardLigatures` | `liga` | fi, fl, ffi and so on as one glyph. |
| `FontFeatures.DiscretionaryLigatures` | `dlig` | Decorative ligatures. |
| `FontFeatures.Kerning` | `kern` | On by default; `DisableFontFeature` turns it off. |
| `FontFeatures.SmallCapitals` | `smcp` | Small capitals instead of lower case letters. |
| `FontFeatures.TabularFigures` | `tnum` | Digits of equal width, for columns of numbers. |
| `FontFeatures.OldstyleFigures`, `FontFeatures.LiningFigures` | `onum`, `lnum` | The shape of digits. |
| `FontFeatures.Fractions` | `frac` | 1/2 as a fraction. |

A feature does something only if the font has it; a feature that the font does not have is ignored. To use ligatures
everywhere, enable them once: `document.TextStyle = document.TextStyle.EnableFontFeature(FontFeatures.StandardLigatures)`.
The shaper is slower than the fast path, so do this when you want the ligatures and not by habit. Text with ligatures
is still found and copied as its letters.

## What the font engine supports

| | |
|---|---|
| Fonts | TrueType, OpenType (TrueType and CFF outlines), collections, and [variable fonts](#variable-fonts) with TrueType outlines. |
| Kerning | From the `GPOS` or `kern` table. |
| OpenType features | `GSUB` and `GPOS`: ligatures, small capitals, figures, mark positioning and so on, when [a feature is enabled or the script needs it](#ligatures-and-other-opentype-features). |
| Directions and scripts | Left-to-right, right-to-left and mixed text; Arabic and Indic shaping, with [limits for some scripts](#right-to-left-and-complex-scripts). |
| Color fonts | `COLR` (versions 0 and 1) with TrueType outlines, for [emoji](#emoji). |
| Searching and copying | All text is real text with a Unicode map, also in TrueType fonts that show two letters with one glyph (such as fonts of capitals). |
| Embedding rights | A font that forbids embedding is rejected. |
| Not supported | Automatic hyphenation (use [soft hyphens](#line-breaks)), dictionary line breaking for Thai, vertical text, variable fonts with CFF2 outlines. |
