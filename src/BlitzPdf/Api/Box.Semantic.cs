using BlitzPdf.Layout;

namespace BlitzPdf;

/// <summary>What the cells a table header cell describes are (the <c>Scope</c> attribute of a <c>TH</c> element).</summary>
public enum TableHeaderScope
{
    /// <summary>The cells below it: the header of a column.</summary>
    Column,

    /// <summary>The cells beside it: the header of a row.</summary>
    Row,

    /// <summary>Both the cells of its row and of its column.</summary>
    Both,
}

// Semantic tags: the logical structure of a tagged PDF (PDF/UA, PDF/A level a), read by screen readers and used for
// reflow and text export.
public sealed partial class Box
{
    private static readonly HashSet<string> StandardTypes = new(StringComparer.Ordinal)
    {
        "Document", "Part", "Art", "Sect", "Div", "BlockQuote", "Caption", "TOC", "TOCI", "Index", "NonStruct", "Private",
        "P", "H", "H1", "H2", "H3", "H4", "H5", "H6", "L", "LI", "Lbl", "LBody",
        "Table", "TR", "TH", "TD", "THead", "TBody", "TFoot",
        "Span", "Quote", "Note", "Reference", "BibEntry", "Code", "Link", "Annot", "Ruby", "RB", "RT", "RP", "Warichu", "WT", "WP",
        "Figure", "Formula", "Form",
    };

    /// <summary>
    /// Gives the box a structure element of the given standard type (ISO 32000-1, 14.8.4: <c>"P"</c>, <c>"H1"</c>,
    /// <c>"Sect"</c>, <c>"Figure"</c>…) in the logical structure of a tagged PDF. The typed methods
    /// (<see cref="SemanticParagraph"/>, <see cref="SemanticHeading1"/>…) are shortcuts for it.
    /// <para>
    /// Semantic tags take effect in a tagged document only (<see cref="PdfDocument.Tagged"/>, PDF/UA, PDF/A level a);
    /// otherwise they change nothing. In a tagged document text without a tag of its own becomes a paragraph
    /// (<c>P</c>), a table gets its table structure and a hyperlink a <c>Link</c> element by themselves; everything
    /// else that is not inside a figure (backgrounds, borders, lines, images without alternative text, page headers and
    /// footers) is marked as an artifact.
    /// </para>
    /// <para>
    /// The tag sits around the background and border of the box (next to <see cref="Bookmark"/> in the order of the
    /// box model); the decoration itself is an artifact. A box has one tag: nest a box (<see cref="Nested"/>) for
    /// another. Content that continues on the next page stays one structure element.
    /// </para>
    /// </summary>
    /// <param name="type">A standard structure type.</param>
    /// <param name="alternativeText">Text that stands for the content when it cannot be seen (figures, formulas, links).</param>
    /// <param name="language">Language of the content as a BCP 47 tag (<c>"de-DE"</c>), when it differs from the document's.</param>
    /// <exception cref="ArgumentException">The type is not a standard structure type.</exception>
    /// <exception cref="InvalidOperationException">The box already has another semantic tag.</exception>
    public Box SemanticTag(string type, string? alternativeText = null, string? language = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        if (!StandardTypes.Contains(type) && Pdf.StructureBuilder.HeadingLevel(type) == 0)
            throw new ArgumentException($"'{type}' is not a standard structure type of PDF 1.7 (P, H1…H6, Sect, Div, L, LI, Table, Figure, Span, …).", nameof(type));
        var info = S.Semantic ??= new SemanticInfo();
        if (info.Artifact)
            throw new InvalidOperationException("The box is marked as an artifact (SemanticIgnore); it cannot have a semantic tag as well.");
        if (info.Type is not null && info.Type != type)
            throw new InvalidOperationException($"The box already has the semantic tag '{info.Type}'. Nest a box (Nested()) for another tag.");
        info.Type = type;
        if (alternativeText is not null)
            info.Alt = alternativeText;
        if (language is not null)
            info.Lang = language;
        S.Between = true;
        return this;
    }

    /// <summary>The whole document (<c>Document</c>). Without it the document element is added automatically.</summary>
    public Box SemanticDocument() => SemanticTag("Document");

    /// <summary>A large division of a document (<c>Part</c>).</summary>
    public Box SemanticPart() => SemanticTag("Part");

    /// <summary>A self-contained body of text (<c>Art</c>).</summary>
    public Box SemanticArticle() => SemanticTag("Art");

    /// <summary>A section: content that belongs together, usually with a heading (<c>Sect</c>).</summary>
    public Box SemanticSection() => SemanticTag("Sect");

    /// <summary>A generic block-level group (<c>Div</c>).</summary>
    public Box SemanticDivision() => SemanticTag("Div");

    /// <summary>One or more paragraphs quoted from elsewhere (<c>BlockQuote</c>).</summary>
    public Box SemanticBlockQuote() => SemanticTag("BlockQuote");

    /// <summary>A caption of a table, figure or list (<c>Caption</c>).</summary>
    public Box SemanticCaption() => SemanticTag("Caption");

    /// <summary>An index (<c>Index</c>).</summary>
    public Box SemanticIndex() => SemanticTag("Index");

    /// <summary>A table of contents (<c>TOC</c>); its entries are <see cref="SemanticTableOfContentsItem"/>.</summary>
    public Box SemanticTableOfContents() => SemanticTag("TOC");

    /// <summary>An entry of a table of contents (<c>TOCI</c>).</summary>
    public Box SemanticTableOfContentsItem() => SemanticTag("TOCI");

    /// <summary>A paragraph (<c>P</c>). Text without a tag becomes a paragraph by itself.</summary>
    public Box SemanticParagraph() => SemanticTag("P");

    /// <summary>
    /// A heading of level 1 (<c>H1</c>). Headings also become outline entries (bookmarks) unless the box has a
    /// <see cref="Bookmark"/> of its own or <see cref="PdfDocument.OutlineFromHeadings"/> is off.
    /// </summary>
    public Box SemanticHeading1() => SemanticTag("H1");

    /// <summary>A heading of level 2 (<c>H2</c>); see <see cref="SemanticHeading1"/>.</summary>
    public Box SemanticHeading2() => SemanticTag("H2");

    /// <summary>A heading of level 3 (<c>H3</c>); see <see cref="SemanticHeading1"/>.</summary>
    public Box SemanticHeading3() => SemanticTag("H3");

    /// <summary>A heading of level 4 (<c>H4</c>); see <see cref="SemanticHeading1"/>.</summary>
    public Box SemanticHeading4() => SemanticTag("H4");

    /// <summary>A heading of level 5 (<c>H5</c>); see <see cref="SemanticHeading1"/>.</summary>
    public Box SemanticHeading5() => SemanticTag("H5");

    /// <summary>A heading of level 6 (<c>H6</c>); see <see cref="SemanticHeading1"/>.</summary>
    public Box SemanticHeading6() => SemanticTag("H6");

    /// <summary>
    /// A heading of the given level, 1 to 20; see <see cref="SemanticHeading1"/>. PDF has the levels 1 to 6: deeper ones are
    /// written as <c>H7</c> and so on and marked as a kind of <c>H6</c>; in the outline every level is a level of its own.
    /// </summary>
    public Box SemanticHeading(int level)
    {
        if (level is < 1 or > Pdf.StructureBuilder.MaxHeadingLevel)
            throw new ArgumentOutOfRangeException(nameof(level), level, $"A heading level is 1 to {Pdf.StructureBuilder.MaxHeadingLevel}.");
        return SemanticTag("H" + level.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>A list (<c>L</c>) of <see cref="SemanticListItem"/>.</summary>
    public Box SemanticList() => SemanticTag("L");

    /// <summary>An item of a list (<c>LI</c>): a <see cref="SemanticListLabel"/> and a <see cref="SemanticListItemBody"/>. Text directly in it is its body.</summary>
    public Box SemanticListItem() => SemanticTag("LI");

    /// <summary>The bullet or number of a list item (<c>Lbl</c>).</summary>
    public Box SemanticListLabel() => SemanticTag("Lbl");

    /// <summary>The content of a list item (<c>LBody</c>).</summary>
    public Box SemanticListItemBody() => SemanticTag("LBody");

    /// <summary>
    /// A table (<c>Table</c>). A <see cref="Table"/> gets its structure (<c>Table</c>, <c>THead</c>, <c>TBody</c>,
    /// <c>TFoot</c>, <c>TR</c>, <c>TH</c>, <c>TD</c>) by itself in a tagged document; this tag is for tables laid out by
    /// other means (rows and columns), together with the row and cell tags, or around a table together with its
    /// <see cref="SemanticCaption"/>.
    /// </summary>
    public Box SemanticTable() => SemanticTag("Table");

    /// <summary>The header rows of a table (<c>THead</c>).</summary>
    public Box SemanticTableHeader() => SemanticTag("THead");

    /// <summary>The body rows of a table (<c>TBody</c>).</summary>
    public Box SemanticTableBody() => SemanticTag("TBody");

    /// <summary>The footer rows of a table (<c>TFoot</c>).</summary>
    public Box SemanticTableFooter() => SemanticTag("TFoot");

    /// <summary>A row of a table (<c>TR</c>).</summary>
    public Box SemanticTableRow() => SemanticTag("TR");

    /// <summary>A data cell of a table (<c>TD</c>). On a cell of a <see cref="Table"/> it replaces the cell's automatic tag.</summary>
    public Box SemanticTableCell() => SemanticTag("TD");

    /// <summary>
    /// A header cell of a table (<c>TH</c>) with its scope. On a cell of a <see cref="Table"/> it turns the cell into a
    /// header cell, e.g. the first cell of every row: <c>table.Cell().SemanticTableHeaderCell(TableHeaderScope.Row).Text(name)</c>.
    /// Cells of the table header are column header cells by themselves.
    /// </summary>
    public Box SemanticTableHeaderCell(TableHeaderScope scope = TableHeaderScope.Column)
    {
        SemanticTag("TH");
        S.Semantic!.Scope = (byte)((int)scope + 1);
        return this;
    }

    /// <summary>A header cell for the cells beside it, i.e. the header of a row (<c>TH</c>, scope: row).</summary>
    public Box SemanticHorizontalHeader() => SemanticTableHeaderCell(TableHeaderScope.Row);

    /// <summary>A header cell for the cells below it, i.e. the header of a column (<c>TH</c>, scope: column).</summary>
    public Box SemanticVerticalHeader() => SemanticTableHeaderCell(TableHeaderScope.Column);

    /// <summary>A part of a line of text without a meaning of its own (<c>Span</c>), e.g. to give it a language.</summary>
    public Box SemanticSpan() => SemanticTag("Span");

    /// <summary>A quotation within a line of text (<c>Quote</c>).</summary>
    public Box SemanticQuote() => SemanticTag("Quote");

    /// <summary>Computer code (<c>Code</c>).</summary>
    public Box SemanticCode() => SemanticTag("Code");

    /// <summary>
    /// A link (<c>Link</c>). A box with <see cref="Link"/> or <see cref="SectionLink"/> gets the element by itself; this
    /// tag adds a description of the link, which is also the <c>Contents</c> of its annotation.
    /// </summary>
    /// <param name="alternativeText">What the link leads to, for readers who cannot see it.</param>
    public Box SemanticLink(string alternativeText)
    {
        ArgumentNullException.ThrowIfNull(alternativeText);
        return SemanticTag("Link", alternativeText);
    }

    /// <summary>An image with the text that stands for it (<c>Figure</c>). An image without it is an artifact.</summary>
    /// <param name="alternativeText">What the image shows.</param>
    public Box SemanticImage(string alternativeText) => SemanticFigure(alternativeText);

    /// <summary>
    /// A figure (<c>Figure</c>): everything the box draws (an image, a chart, a drawing with its labels) is one
    /// illustration, described by the alternative text.
    /// </summary>
    /// <param name="alternativeText">What the figure shows.</param>
    public Box SemanticFigure(string alternativeText)
    {
        ArgumentNullException.ThrowIfNull(alternativeText);
        return SemanticTag("Figure", alternativeText);
    }

    /// <summary>A mathematical formula (<c>Formula</c>) with the text that stands for it.</summary>
    /// <param name="alternativeText">The formula in words.</param>
    public Box SemanticFormula(string alternativeText)
    {
        ArgumentNullException.ThrowIfNull(alternativeText);
        return SemanticTag("Formula", alternativeText);
    }

    /// <summary>
    /// The language of the content of the box as a BCP 47 tag (<c>"de-DE"</c>), when it differs from
    /// <see cref="DocumentInfo.Language"/>. It applies to the semantic tag of this box, or without one to the
    /// structure elements inside it.
    /// </summary>
    public Box SemanticLanguage(string language)
    {
        ArgumentException.ThrowIfNullOrEmpty(language);
        (S.Semantic ??= new SemanticInfo()).Lang = language;
        S.Between = true;
        return this;
    }

    /// <summary>
    /// The content of the box is decoration that is not part of the logical structure (an artifact): it is skipped by
    /// screen readers. Semantic tags inside it have no effect.
    /// </summary>
    public Box SemanticIgnore()
    {
        var info = S.Semantic ??= new SemanticInfo();
        if (info.Type is not null)
            throw new InvalidOperationException($"The box has the semantic tag '{info.Type}'; it cannot be an artifact as well.");
        info.Artifact = true;
        S.Between = true;
        return this;
    }
}
