using System.Globalization;
using BlitzPdf.Text;

namespace BlitzPdf.Templates;

/// <summary>XML attribute with its position (for error messages).</summary>
internal sealed record RawAttribute(string Name, string Value, SourceLocation Location);

/// <summary>Position in the template file.</summary>
internal readonly record struct SourceLocation(string? File, int Line, int Column)
{
    public override string ToString() =>
        Line > 0 ? $"{File ?? "template"}({Line},{Column})" : File ?? "template";
}

/// <summary>
/// All common attributes of one element (box model + text style). Null means "not set".
/// Applied through the public <see cref="Box"/> API, so a template produces the same layout as C# code.
/// </summary>
internal sealed class BoxPatch
{
    public double? MarginTop, MarginRight, MarginBottom, MarginLeft;
    public double? PaddingTop, PaddingRight, PaddingBottom, PaddingLeft;
    public double? BorderTop, BorderRight, BorderBottom, BorderLeft;
    public Color? BorderColor, Background;
    public HAlign? HAlign;
    public VAlign? VAlign;
    public double? Width, MinWidth, MaxWidth, Height, MinHeight, MaxHeight;
    public string? Link;
    public bool? KeepTogether;
    public string? Bookmark;
    public int? BookmarkLevel;

    public string? Font;
    public double? Size;
    public int? Weight;
    public bool? Italic, Underline, Strike;
    public Color? Color;
    public double? LetterSpacing;
    public double? LineHeight;

    /// <summary>The rarely used attributes (see <see cref="PatchExtras"/>); null = none is set.</summary>
    public PatchExtras? Extra;

    /// <summary>The extras, created when the first one is set.</summary>
    public PatchExtras X => Extra ??= new PatchExtras();

    public bool HasText => Extra is { HasText: true } || Font is not null || Size is not null || Weight is not null || Italic is not null || Underline is not null
                           || Strike is not null || Color is not null || LetterSpacing is not null || LineHeight is not null;

    public BoxPatch Clone() => (BoxPatch)MemberwiseClone();

    /// <summary>Copies all fields (no allocation); a test checks that no field is left out.</summary>
    public void CopyFrom(BoxPatch other)
    {
        MarginTop = other.MarginTop;
        MarginRight = other.MarginRight;
        MarginBottom = other.MarginBottom;
        MarginLeft = other.MarginLeft;
        PaddingTop = other.PaddingTop;
        PaddingRight = other.PaddingRight;
        PaddingBottom = other.PaddingBottom;
        PaddingLeft = other.PaddingLeft;
        BorderTop = other.BorderTop;
        BorderRight = other.BorderRight;
        BorderBottom = other.BorderBottom;
        BorderLeft = other.BorderLeft;
        BorderColor = other.BorderColor;
        Background = other.Background;
        HAlign = other.HAlign;
        VAlign = other.VAlign;
        Width = other.Width;
        MinWidth = other.MinWidth;
        MaxWidth = other.MaxWidth;
        Height = other.Height;
        MinHeight = other.MinHeight;
        MaxHeight = other.MaxHeight;
        Link = other.Link;
        KeepTogether = other.KeepTogether;
        Bookmark = other.Bookmark;
        BookmarkLevel = other.BookmarkLevel;
        Font = other.Font;
        Size = other.Size;
        Weight = other.Weight;
        Italic = other.Italic;
        Underline = other.Underline;
        Strike = other.Strike;
        Color = other.Color;
        LetterSpacing = other.LetterSpacing;
        LineHeight = other.LineHeight;
        Extra = other.Extra is { } extra ? extra with { } : null; // a copy: the setters change it in place
    }

    public TextStyle ApplyText(TextStyle s)
    {
        if (Font is not null) s = Extra?.FontFallbacks is { } fallbacks ? s.WithFont(Font, fallbacks) : s.WithFont(Font);
        if (Size is { } size) s = s.WithSize(size);
        if (Weight is { } weight) s = s.WithWeight(weight);
        if (Italic is { } italic) s = s.Italicized(italic);
        if (Color is { } color) s = s.WithColor(color);
        if (Underline is { } underline) s = s.Underlined(underline);
        if (Strike is { } strike) s = s.StruckThrough(strike);
        if (LetterSpacing is { } ls) s = s.WithLetterSpacing(ls);
        if (LineHeight is { } lh) s = s.WithLineHeight(lh);
        if (Extra is { HasText: true } extra) s = extra.ApplyText(s);
        return s;
    }

    /// <summary>Box attributes; text ones only if <paramref name="includeText"/> (otherwise the element uses them itself).</summary>
    public void ApplyBox(Box box, bool includeText = true)
    {
        if (MarginTop is { } mt) box.MarginTop(mt);
        if (MarginRight is { } mr) box.MarginRight(mr);
        if (MarginBottom is { } mb) box.MarginBottom(mb);
        if (MarginLeft is { } ml) box.MarginLeft(ml);
        if (PaddingTop is { } pt) box.PaddingTop(pt);
        if (PaddingRight is { } pr) box.PaddingRight(pr);
        if (PaddingBottom is { } pb) box.PaddingBottom(pb);
        if (PaddingLeft is { } pl) box.PaddingLeft(pl);
        if (BorderTop is { } bt) box.BorderTop(bt);
        if (BorderRight is { } br) box.BorderRight(br);
        if (BorderBottom is { } bb) box.BorderBottom(bb);
        if (BorderLeft is { } bl) box.BorderLeft(bl);
        if (BorderColor is { } bc) box.BorderColor(bc);
        if (Extra?.BorderColors is { } sides)
            for (var i = 0; i < 4; i++)
                box.BorderSideColor(i, sides[i]);
        if (Background is { } bg) box.Background(bg);
        if (HAlign is not null || VAlign is not null) box.Align(HAlign, VAlign);
        if (Width is { } w) box.Width(w);
        if (MinWidth is { } minW) box.MinWidth(minW);
        if (MaxWidth is { } maxW) box.MaxWidth(maxW);
        if (Height is { } h) box.Height(h);
        if (MinHeight is { } minH) box.MinHeight(minH);
        if (MaxHeight is { } maxH) box.MaxHeight(maxH);
        if (Link is { Length: > 0 } link) box.Link(link);
        if (KeepTogether == true) box.KeepTogether();
        if (Bookmark is { Length: > 0 } bookmark) box.Bookmark(bookmark, BookmarkLevel ?? 0);
        Extra?.ApplyBox(box);
        if (includeText && HasText) box.TextStyle(ApplyText);
    }
}

/// <summary>
/// Attributes that few elements use (appearance beyond the basic box model, transformations, flow rules, text
/// details), kept aside so that the patch of an ordinary element stays small. A record: copied with <c>with</c>.
/// </summary>
internal sealed record PatchExtras
{
    // Appearance
    public double? RadiusTopLeft, RadiusTopRight, RadiusBottomRight, RadiusBottomLeft;
    public (double Angle, Color[] Colors)? BackgroundGradient, BorderGradient;
    public Color?[]? BorderColors;
    public BorderAlignment? BorderAlign;
    public BoxShadow? Shadow;

    // Transformations and size
    public double? Rotate, OffsetX, OffsetY, ScaleX, ScaleY, AspectRatio, EnsureSpace;
    public ImageFit? AspectFit;
    public int? Turn, ZIndex;
    public bool? RightToLeft;
    public bool? FlipHorizontal, FlipVertical, ScaleToFit, ExtendHorizontal, ExtendVertical, ShrinkHorizontal, ShrinkVertical, Unconstrained;

    // Flow
    public bool? ShowEntire, ShowOnce, SkipOnce, Repeat, StopPaging;
    public PageFilter? ShowOn;

    // Names
    public string? Section, SectionLink, Capture, DebugLabel, DebugName;
    public bool? Debug;

    // Tagged PDF
    public string? Semantic, Alt, Lang;
    public bool? Artifact;
    public TableHeaderScope? HeaderScope;

    // Text
    public string[]? FontFallbacks;
    public Color? TextBackground, DecorationColor;
    public bool HasTextBackground;
    public bool? Overline, BreakAnywhere;
    public double? DecorationThickness, WordSpacing, ParagraphSpacing, FirstLineIndent;
    public TextDecorationStyle? DecorationStyle;
    public TextPosition? Position;
    public TextDirection? Direction;
    public int? MaxLines;
    public string? Ellipsis;
    public Text.TabStop[]? TabStops;
    public Text.TextShadow? TextShadow;
    public (string Tag, bool Enabled)[]? FontFeatures;

    public bool HasText => FontFallbacks is not null || HasTextBackground || DecorationColor is not null || Overline is not null
                           || BreakAnywhere is not null || DecorationThickness is not null || WordSpacing is not null || ParagraphSpacing is not null
                           || FirstLineIndent is not null || DecorationStyle is not null || Position is not null || Direction is not null
                           || MaxLines is not null || FontFeatures is not null || TabStops is not null || TextShadow is not null;

    public TextStyle ApplyText(TextStyle s)
    {
        if (HasTextBackground) s = s.WithBackground(TextBackground);
        if (Overline is { } overline) s = s.Overlined(overline);
        if (DecorationColor is not null || DecorationThickness is not null || DecorationStyle is not null)
            s = s.WithDecoration(DecorationColor, DecorationThickness, DecorationStyle);
        if (Position is { } position)
            s = position switch { TextPosition.Superscript => s.Superscript(), TextPosition.Subscript => s.Subscript(), _ => s.NormalPosition() };
        if (WordSpacing is { } ws) s = s.WithWordSpacing(ws);
        if (ParagraphSpacing is { } ps) s = s.WithParagraphSpacing(ps);
        if (FirstLineIndent is { } indent) s = s.WithFirstLineIndent(indent);
        if (TabStops is { } stops) s = s.WithTabStops(stops);
        if (TextShadow is { } shadow) s = s.WithShadow(shadow);
        if (MaxLines is { } lines) s = s.ClampLines(lines, Ellipsis ?? "…");
        if (BreakAnywhere is { } anywhere) s = s.WithBreakAnywhere(anywhere);
        if (Direction is { } direction) s = s.WithDirection(direction);
        if (FontFeatures is { } features)
            foreach (var (tag, enabled) in features)
                s = enabled ? s.EnableFontFeature(tag) : s.DisableFontFeature(tag);
        return s;
    }

    public void ApplyBox(Box box)
    {
        if (RadiusTopLeft is { } tl) box.CornerRadiusTopLeft(tl);
        if (RadiusTopRight is { } tr) box.CornerRadiusTopRight(tr);
        if (RadiusBottomRight is { } br) box.CornerRadiusBottomRight(br);
        if (RadiusBottomLeft is { } bl) box.CornerRadiusBottomLeft(bl);
        if (BackgroundGradient is { } bg) box.BackgroundGradient(bg.Angle, bg.Colors);
        if (BorderGradient is { } bdg) box.BorderGradient(bdg.Angle, bdg.Colors);
        if (BorderAlign is { } align) box.BorderAlign(align);
        if (Shadow is { } shadow) box.Shadow(shadow);
        if (Rotate is { } rotate) box.Rotate(rotate);
        if (Turn == 1) box.RotateRight();
        else if (Turn == -1) box.RotateLeft();
        else if (Turn == 2) box.RotateRight().RotateRight();
        if (OffsetX is not null || OffsetY is not null) box.Offset(OffsetX ?? 0, OffsetY ?? 0);
        if (ScaleX is not null || ScaleY is not null) box.Scale(ScaleX ?? 1, ScaleY ?? 1);
        if (ScaleToFit == true) box.ScaleToFit();
        if (FlipHorizontal == true) box.FlipHorizontal();
        if (FlipVertical == true) box.FlipVertical();
        if (ZIndex is { } z) box.ZIndex(z);
        if (RightToLeft is { } rtl) _ = rtl ? box.ContentFromRightToLeft() : box.ContentFromLeftToRight();
        if (AspectRatio is { } ratio) box.AspectRatio(ratio, AspectFit ?? ImageFit.Width);
        if (ExtendHorizontal == true) box.ExtendHorizontal();
        if (ExtendVertical == true) box.ExtendVertical();
        if (ShrinkHorizontal == true) box.ShrinkHorizontal();
        if (ShrinkVertical == true) box.ShrinkVertical();
        if (Unconstrained == true) box.Unconstrained();
        if (EnsureSpace is { } space) box.EnsureSpace(space);
        if (ShowEntire == true) box.ShowEntire();
        if (ShowOnce == true) box.ShowOnce();
        if (SkipOnce == true) box.SkipOnce();
        if (Repeat == true) box.Repeat();
        if (StopPaging == true) box.StopPaging();
        if (ShowOn is { } filter && filter != PageFilter.All) box.ShowIf(page => filter.Matches(page));
        if (Section is { Length: > 0 } section) box.Section(section);
        if (SectionLink is { Length: > 0 } link) box.SectionLink(link);
        if (Capture is { Length: > 0 } capture) box.CapturePosition(capture);
        if (Debug == true || DebugLabel is { Length: > 0 }) box.DebugArea(DebugLabel);
        if (DebugName is { Length: > 0 } name) box.DebugPointer(name);
        if (Artifact == true)
            box.SemanticIgnore();
        else if (Semantic is not null || Alt is not null || HeaderScope is not null)
        {
            // Alternative text alone describes a figure; a header scope alone makes a header cell.
            var type = Semantic ?? (HeaderScope is not null ? "TH" : "Figure");
            if (type == "TH")
                box.SemanticTableHeaderCell(HeaderScope ?? TableHeaderScope.Column);
            box.SemanticTag(type, Alt, Lang);
        }
        else if (Lang is { Length: > 0 } lang)
            box.SemanticLanguage(lang);
    }
}

/// <summary>The pages an element with <c>show-on</c> appears on.</summary>
internal enum PageFilter { All, First, NotFirst, Last, NotLast, Odd, Even }

internal static class PageFilterExtensions
{
    /// <summary>"Last" needs the page count, which is known in headers and footers only; elsewhere such an element is hidden.</summary>
    public static bool Matches(this PageFilter filter, PagePosition page) => filter switch
    {
        PageFilter.First => page.PageNumber == 1,
        PageFilter.NotFirst => page.PageNumber != 1,
        PageFilter.Last => page.TotalPages > 0 && page.PageNumber == page.TotalPages,
        PageFilter.NotLast => page.TotalPages > 0 && page.PageNumber != page.TotalPages,
        PageFilter.Odd => page.PageNumber % 2 == 1,
        PageFilter.Even => page.PageNumber % 2 == 0,
        _ => true,
    };
}

/// <summary>Element attributes compiled into a patch: constants once, expressions on every render.</summary>
internal sealed class PatchProgram
{
    private readonly BoxPatch _constant;
    private readonly (Action<BoxPatch, string> Set, Interpolation Value, RawAttribute Source)[] _dynamic;

    /// <summary>Some dynamic attribute changes the text style (otherwise the text style is always constant).</summary>
    private readonly bool _dynamicText;

    /// <summary>Cached text style of the constant part (one delegate for all boxes of this element).</summary>
    private Func<TextStyle, TextStyle>? _constantText;

    public PatchProgram(BoxPatch constant, (Action<BoxPatch, string>, Interpolation, RawAttribute)[] dynamic)
    {
        _constant = constant;
        _dynamic = dynamic;
        foreach (var (_, _, source) in dynamic)
            _dynamicText |= AttributeParsers.TextAttributes.Contains(source.Name);
    }

    public static readonly PatchProgram Empty = new(new BoxPatch(), []);

    public bool IsEmpty => _dynamic.Length == 0 && IsBlank(_constant);

    private static bool IsBlank(BoxPatch p) => p.MarginTop is null && p.MarginRight is null && p.MarginBottom is null && p.MarginLeft is null
        && p.PaddingTop is null && p.PaddingRight is null && p.PaddingBottom is null && p.PaddingLeft is null
        && p.BorderTop is null && p.BorderRight is null && p.BorderBottom is null && p.BorderLeft is null && p.BorderColor is null
        && p.Background is null && p.HAlign is null && p.VAlign is null && p.Width is null && p.MinWidth is null && p.MaxWidth is null
        && p.Height is null && p.MinHeight is null && p.MaxHeight is null && p.Link is null && p.KeepTogether is null && p.Bookmark is null
        && p.Extra is null && !p.HasText;

    /// <summary>
    /// Applies the patch to a box. Dynamic attributes are evaluated into a per-thread buffer instead of a copy
    /// of the whole patch; a copy is made only when the patch carries a text style (the box keeps it).
    /// </summary>
    public void ApplyTo(Box box, Scope? scope, RenderContext ctx)
    {
        if (_dynamic.Length == 0)
        {
            _constant.ApplyBox(box, includeText: false);
            ApplyConstantText(box);
            return;
        }

        var scratch = t_scratch;
        t_scratch = null; // an expression that (indirectly) applies a patch again gets its own object
        scratch ??= new BoxPatch();
        try
        {
            scratch.CopyFrom(_constant);
            SetDynamic(scratch, scope, ctx);
            if (_dynamicText && scratch.HasText)
            {
                scratch.Clone().ApplyBox(box); // the box keeps the text style computed for this box
            }
            else
            {
                scratch.ApplyBox(box, includeText: false);
                ApplyConstantText(box);
            }
        }
        finally
        {
            t_scratch = scratch;
        }
    }

    private void ApplyConstantText(Box box)
    {
        if (_constant.HasText)
            box.TextStyle(_constantText ??= _constant.ApplyText);
    }

    [ThreadStatic]
    private static BoxPatch? t_scratch;

    private void SetDynamic(BoxPatch patch, Scope? scope, RenderContext ctx)
    {
        foreach (var (set, value, source) in _dynamic)
        {
            var text = value.Evaluate(scope, ctx);
            try
            {
                set(patch, text);
            }
            catch (FormatException e)
            {
                throw new TemplateException($"Attribute '{source.Name}' = '{text}': {e.Message}", source.Location, e);
            }
        }
    }

    public BoxPatch Evaluate(Scope? scope, RenderContext ctx)
    {
        if (_dynamic.Length == 0)
            return _constant;
        var patch = _constant.Clone();
        SetDynamic(patch, scope, ctx);
        return patch;
    }
}

/// <summary>Parsing of attribute values (numbers, colors, alignment…).</summary>
internal static class AttributeParsers
{
    public static readonly HashSet<string> TextAttributes =
    [
        "font", "size", "weight", "bold", "italic", "underline", "strike", "color", "letter-spacing", "line-height",
        "text-background", "overline", "decoration-color", "decoration-thickness", "decoration-style", "position", "word-spacing",
        "paragraph-spacing", "first-line-indent", "tab-stops", "text-shadow", "max-lines", "ellipsis", "break-anywhere", "direction", "font-features",
    ];

    public static readonly HashSet<string> BoxAttributes =
    [
        "margin", "margin-top", "margin-right", "margin-bottom", "margin-left", "margin-vertical", "margin-horizontal",
        "padding", "padding-top", "padding-right", "padding-bottom", "padding-left", "padding-vertical", "padding-horizontal",
        "background", "border", "border-top", "border-right", "border-bottom", "border-left", "border-color",
        "align", "width", "min-width", "max-width", "height", "min-height", "max-height",
        "link", "keep-together", "bookmark", "bookmark-level",
        "radius", "radius-top-left", "radius-top-right", "radius-bottom-right", "radius-bottom-left",
        "background-gradient", "border-gradient", "border-align", "shadow",
        "rotate", "turn", "offset", "scale", "scale-to-fit", "flip", "z-index", "content-direction", "aspect-ratio", "extend", "shrink", "unconstrained",
        "show-entire", "ensure-space", "show-once", "skip-once", "repeat", "stop-paging", "show-on",
        "section", "section-link", "capture", "debug", "debug-name",
        "semantic", "alt", "lang", "artifact", "header-scope",
    ];

    /// <summary>Values of <c>semantic</c>: a short name, or a standard structure type as it is (<c>Note</c>, <c>Sect</c>…).</summary>
    public static string SemanticType(string value)
    {
        var s = value.Trim();
        return s.ToLowerInvariant() switch
        {
            "h1" => "H1", "h2" => "H2", "h3" => "H3", "h4" => "H4", "h5" => "H5", "h6" => "H6",
            ['h', .. var level] when int.TryParse(level, NumberStyles.None, CultureInfo.InvariantCulture, out _) => "H" + level,
            "p" or "paragraph" => "P",
            "list" or "l" => "L",
            "list-item" or "li" => "LI",
            "list-label" or "lbl" => "Lbl",
            "list-body" or "lbody" => "LBody",
            "table" => "Table",
            "thead" => "THead",
            "tbody" => "TBody",
            "tfoot" => "TFoot",
            "tr" => "TR",
            "th" => "TH",
            "td" => "TD",
            "toc" => "TOC",
            "toc-item" or "toci" => "TOCI",
            "blockquote" => "BlockQuote",
            "quote" => "Quote",
            "code" => "Code",
            "caption" => "Caption",
            "link" => "Link",
            "image" or "figure" => "Figure",
            "formula" => "Formula",
            "section" or "sect" => "Sect",
            "article" or "art" => "Art",
            "part" => "Part",
            "div" or "division" => "Div",
            "document" => "Document",
            "span" => "Span",
            "index" => "Index",
            "note" => "Note",
            "" => throw new FormatException("expected a semantic tag (h1…h6, p, list, list-item, list-label, list-body, table, thead, tbody, tfoot, tr, th, td, toc, toc-item, blockquote, quote, code, caption, link, figure, formula, section, article, part, div, document, span, index)."),
            _ => s,
        };
    }

    /// <summary>Setter for a common attribute (box or text); null if the name is not a common attribute.</summary>
    public static Action<BoxPatch, string>? Setter(string name, ColorTable colors) => name switch
    {
        "margin" => (p, v) => (p.MarginTop, p.MarginRight, p.MarginBottom, p.MarginLeft) = Sides(v),
        "margin-top" => (p, v) => p.MarginTop = Length(v),
        "margin-right" => (p, v) => p.MarginRight = Length(v),
        "margin-bottom" => (p, v) => p.MarginBottom = Length(v),
        "margin-left" => (p, v) => p.MarginLeft = Length(v),
        "margin-vertical" => (p, v) => p.MarginTop = p.MarginBottom = Length(v),
        "margin-horizontal" => (p, v) => p.MarginLeft = p.MarginRight = Length(v),
        "padding" => (p, v) => (p.PaddingTop, p.PaddingRight, p.PaddingBottom, p.PaddingLeft) = Sides(v),
        "padding-top" => (p, v) => p.PaddingTop = Length(v),
        "padding-right" => (p, v) => p.PaddingRight = Length(v),
        "padding-bottom" => (p, v) => p.PaddingBottom = Length(v),
        "padding-left" => (p, v) => p.PaddingLeft = Length(v),
        "padding-vertical" => (p, v) => p.PaddingTop = p.PaddingBottom = Length(v),
        "padding-horizontal" => (p, v) => p.PaddingLeft = p.PaddingRight = Length(v),
        "background" => (p, v) => p.Background = colors.ParseOptional(v),
        "border" => (p, v) =>
        {
            var (w, c) = Border(v, colors);
            p.BorderTop = p.BorderRight = p.BorderBottom = p.BorderLeft = w;
            if (c is not null) SetBorderColor(p, c.Value);
        },
        "border-top" => (p, v) => { var (w, c) = Border(v, colors); p.BorderTop = w; SetBorderColor(p, 0, c); },
        "border-right" => (p, v) => { var (w, c) = Border(v, colors); p.BorderRight = w; SetBorderColor(p, 1, c); },
        "border-bottom" => (p, v) => { var (w, c) = Border(v, colors); p.BorderBottom = w; SetBorderColor(p, 2, c); },
        "border-left" => (p, v) => { var (w, c) = Border(v, colors); p.BorderLeft = w; SetBorderColor(p, 3, c); },
        "border-color" => (p, v) => SetBorderColor(p, colors.Parse(v)),
        "align" => (p, v) => Align(p, v),
        "width" => (p, v) => p.Width = Length(v),
        "min-width" => (p, v) => p.MinWidth = Length(v),
        "max-width" => (p, v) => p.MaxWidth = Length(v),
        "height" => (p, v) => p.Height = Length(v),
        "min-height" => (p, v) => p.MinHeight = Length(v),
        "max-height" => (p, v) => p.MaxHeight = Length(v),
        "link" => (p, v) => p.Link = v,
        "keep-together" => (p, v) => p.KeepTogether = Bool(v),
        "bookmark" => (p, v) => p.Bookmark = v,
        "bookmark-level" => (p, v) => p.BookmarkLevel = (int)Number(v),
        "font" => (p, v) =>
        {
            // "Inter, Noto Sans": the first family, then the families to look in for characters it does not have.
            var families = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            p.Font = families.Length > 0 ? families[0] : v.Trim();
            if (families.Length > 1)
                p.X.FontFallbacks = families[1..];
            else if (p.Extra is not null)
                p.Extra.FontFallbacks = null;
        },
        "size" => (p, v) => p.Size = Positive(v),
        "weight" => (p, v) => p.Weight = Weight(v),
        "bold" => (p, v) => p.Weight = Bool(v) ? 700 : 400,
        "italic" => (p, v) => p.Italic = Bool(v),
        "underline" => (p, v) => p.Underline = Bool(v),
        "strike" => (p, v) => p.Strike = Bool(v),
        "color" => (p, v) => p.Color = colors.Parse(v),
        "letter-spacing" => (p, v) => p.LetterSpacing = Number(v),
        "line-height" => (p, v) => p.LineHeight = Positive(v),
        "text-background" => (p, v) => { p.X.TextBackground = colors.ParseOptional(v); p.X.HasTextBackground = true; },
        "overline" => (p, v) => p.X.Overline = Bool(v),
        "decoration-color" => (p, v) => p.X.DecorationColor = colors.Parse(v),
        "decoration-thickness" => (p, v) => p.X.DecorationThickness = Positive(v),
        "decoration-style" => (p, v) => p.X.DecorationStyle = Choice(v, ("solid", TextDecorationStyle.Solid), ("double", TextDecorationStyle.Double),
            ("wavy", TextDecorationStyle.Wavy), ("dotted", TextDecorationStyle.Dotted), ("dashed", TextDecorationStyle.Dashed)),
        "position" => (p, v) => p.X.Position = Choice(v, ("normal", TextPosition.Normal), ("superscript", TextPosition.Superscript), ("super", TextPosition.Superscript),
            ("subscript", TextPosition.Subscript), ("sub", TextPosition.Subscript)),
        "word-spacing" => (p, v) => p.X.WordSpacing = Number(v),
        "paragraph-spacing" => (p, v) => p.X.ParagraphSpacing = Length(v),
        "first-line-indent" => (p, v) => p.X.FirstLineIndent = Number(v),
        "tab-stops" => (p, v) => p.X.TabStops = TabStops(v),
        "text-shadow" => (p, v) => p.X.TextShadow = TextShadow(v, colors),
        "max-lines" => (p, v) => p.X.MaxLines = Count(v),
        "ellipsis" => (p, v) => p.X.Ellipsis = v,
        "break-anywhere" => (p, v) => p.X.BreakAnywhere = Bool(v),
        "direction" => (p, v) => p.X.Direction = Choice(v, ("auto", TextDirection.Auto), ("ltr", TextDirection.LeftToRight), ("rtl", TextDirection.RightToLeft)),
        "font-features" => (p, v) => p.X.FontFeatures = Features(v),
        "radius" => (p, v) => (p.X.RadiusTopLeft, p.X.RadiusTopRight, p.X.RadiusBottomRight, p.X.RadiusBottomLeft) = Sides(v),
        "radius-top-left" => (p, v) => p.X.RadiusTopLeft = Length(v),
        "radius-top-right" => (p, v) => p.X.RadiusTopRight = Length(v),
        "radius-bottom-right" => (p, v) => p.X.RadiusBottomRight = Length(v),
        "radius-bottom-left" => (p, v) => p.X.RadiusBottomLeft = Length(v),
        "background-gradient" => (p, v) => p.X.BackgroundGradient = Gradient(v, colors),
        "border-gradient" => (p, v) => p.X.BorderGradient = Gradient(v, colors),
        "border-align" => (p, v) => p.X.BorderAlign = Choice(v, ("middle", BorderAlignment.Middle), ("inside", BorderAlignment.Inside), ("outside", BorderAlignment.Outside)),
        "shadow" => (p, v) => p.X.Shadow = Shadow(v, colors),
        "rotate" => (p, v) => p.X.Rotate = Number(v),
        "turn" => (p, v) => p.X.Turn = Choice(v, ("none", 0), ("right", 1), ("left", -1), ("around", 2)),
        "offset" => (p, v) => (p.X.OffsetX, p.X.OffsetY) = Pair(v, Number),
        "scale" => (p, v) => (p.X.ScaleX, p.X.ScaleY) = Pair(v, Positive),
        "scale-to-fit" => (p, v) => p.X.ScaleToFit = Bool(v),
        "flip" => (p, v) => (p.X.FlipHorizontal, p.X.FlipVertical) = Choice(v, ("none", ((bool?)false, (bool?)false)), ("horizontal", (true, false)),
            ("vertical", (false, true)), ("both", (true, true))),
        "z-index" => (p, v) => p.X.ZIndex = (int)Number(v),
        "content-direction" => (p, v) => p.X.RightToLeft = Choice(v, ("ltr", false), ("rtl", true)),
        "aspect-ratio" => (p, v) =>
        {
            var parts = Split(v);
            if (parts.Length is < 1 or > 2)
                throw new FormatException($"expected 'ratio [width|height|area]', got '{v}'.");
            p.X.AspectRatio = Positive(parts[0]);
            p.X.AspectFit = parts.Length == 2 ? Choice(parts[1], ("width", ImageFit.Width), ("height", ImageFit.Height), ("area", ImageFit.Area)) : ImageFit.Width;
        },
        "extend" => (p, v) => (p.X.ExtendHorizontal, p.X.ExtendVertical) = Directions(v),
        "shrink" => (p, v) => (p.X.ShrinkHorizontal, p.X.ShrinkVertical) = Directions(v),
        "unconstrained" => (p, v) => p.X.Unconstrained = Bool(v),
        "show-entire" => (p, v) => p.X.ShowEntire = Bool(v),
        "ensure-space" => (p, v) => p.X.EnsureSpace = Length(v),
        "show-once" => (p, v) => p.X.ShowOnce = Bool(v),
        "skip-once" => (p, v) => p.X.SkipOnce = Bool(v),
        "repeat" => (p, v) => p.X.Repeat = Bool(v),
        "stop-paging" => (p, v) => p.X.StopPaging = Bool(v),
        "show-on" => (p, v) => p.X.ShowOn = Choice(v, ("all", PageFilter.All), ("first", PageFilter.First), ("not-first", PageFilter.NotFirst),
            ("last", PageFilter.Last), ("not-last", PageFilter.NotLast), ("odd", PageFilter.Odd), ("even", PageFilter.Even)),
        "section" => (p, v) => p.X.Section = v.Trim(),
        "section-link" => (p, v) => p.X.SectionLink = v.Trim(),
        "capture" => (p, v) => p.X.Capture = v.Trim(),
        "debug" => (p, v) =>
        {
            // true/false, or the label to show.
            var s = v.Trim().ToLowerInvariant();
            if (s is "true" or "false" or "yes" or "no" or "1" or "0" or "")
                (p.X.Debug, p.X.DebugLabel) = (Bool(v), null);
            else
                (p.X.Debug, p.X.DebugLabel) = (true, v.Trim());
        },
        "debug-name" => (p, v) => p.X.DebugName = v.Trim(),
        "semantic" => (p, v) => p.X.Semantic = SemanticType(v),
        "alt" => (p, v) => p.X.Alt = v,
        "lang" => (p, v) => p.X.Lang = v.Trim(),
        "artifact" => (p, v) => p.X.Artifact = Bool(v),
        "header-scope" => (p, v) => p.X.HeaderScope = Choice(v, ("column", TableHeaderScope.Column), ("row", TableHeaderScope.Row), ("both", TableHeaderScope.Both)),
        _ => null,
    };

    public static double Number(string value)
    {
        var s = value.Trim();
        if (s.EndsWith("pt", StringComparison.OrdinalIgnoreCase))
            s = s[..^2];
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
            ? d
            : throw new FormatException($"expected a number, got '{value}'.");
    }

    /// <summary>Length (margin, padding, border, dimension): a number ≥ 0.</summary>
    public static double Length(string value) =>
        Number(value) is var d && d >= 0 ? d : throw new FormatException($"expected a number ≥ 0, got '{value}'.");

    /// <summary>Font size, line height: a number &gt; 0.</summary>
    public static double Positive(string value) =>
        Number(value) is var d && d > 0 ? d : throw new FormatException($"expected a number > 0, got '{value}'.");

    /// <summary>CSS notation: 1 value (all), 2 (vertical horizontal), 3 (top horizontal bottom), 4 (top right bottom left).</summary>
    public static (double, double, double, double) Sides(string value)
    {
        var parts = Split(value);
        var n = parts.Select(Length).ToArray();
        return n.Length switch
        {
            1 => (n[0], n[0], n[0], n[0]),
            2 => (n[0], n[1], n[0], n[1]),
            3 => (n[0], n[1], n[2], n[1]),
            4 => (n[0], n[1], n[2], n[3]),
            _ => throw new FormatException($"expected 1–4 numbers, got '{value}'."),
        };
    }

    /// <summary>One of the named values.</summary>
    public static T Choice<T>(string value, params (string Name, T Value)[] choices)
    {
        var s = value.Trim().ToLowerInvariant();
        foreach (var (name, result) in choices)
            if (name == s)
                return result;
        throw new FormatException($"expected {string.Join(", ", choices.Select(c => c.Name).Distinct().SkipLast(1))} or {choices[^1].Name}, got '{value}'.");
    }

    /// <summary>An integer ≥ 1.</summary>
    public static int Count(string value) =>
        Number(value) is var d && d >= 1 && d <= 100_000 && d == Math.Floor(d) ? (int)d : throw new FormatException($"expected an integer ≥ 1, got '{value}'.");

    /// <summary>One value (for both) or two.</summary>
    private static (double?, double?) Pair(string value, Func<string, double> parse)
    {
        var parts = Split(value);
        return parts.Length switch
        {
            1 => (parse(parts[0]), parse(parts[0])),
            2 => (parse(parts[0]), parse(parts[1])),
            _ => throw new FormatException($"expected 1 or 2 numbers, got '{value}'."),
        };
    }

    private static (bool?, bool?) Directions(string value) => value.Trim().ToLowerInvariant() switch
    {
        "true" or "yes" or "1" or "both" => (true, true),
        "false" or "no" or "0" or "" or "none" => (false, false),
        "horizontal" => (true, false),
        "vertical" => (false, true),
        _ => throw new FormatException($"expected true, false, horizontal or vertical, got '{value}'."),
    };

    /// <summary>"[angle] color color …": the angle (degrees, 0 = left to right, 90 = top to bottom) is optional.</summary>
    public static (double Angle, Color[] Colors) Gradient(string value, ColorTable colors)
    {
        var parts = Split(value);
        var angle = 0.0;
        var first = 0;
        if (parts.Length > 0 && double.TryParse(parts[0].EndsWith("deg", StringComparison.OrdinalIgnoreCase) ? parts[0][..^3] : parts[0],
                NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && double.IsFinite(a))
        {
            angle = a;
            first = 1;
        }
        if (parts.Length - first < 2)
            throw new FormatException($"expected '[angle] color color …' with at least two colors, got '{value}'.");
        return (angle, [.. parts.Skip(first).Select(colors.Parse)]);
    }

    /// <summary>"offset-x offset-y [blur [spread]] [color]", as in CSS box-shadow.</summary>
    /// <summary>Stops separated by commas: <c>100</c>, <c>center 200</c>, <c>right end .</c> (alignment, position in pt or "end", leader).</summary>
    private static TabStop[] TabStops(string value)
    {
        var stops = new List<TabStop>();
        foreach (var stop in value.Split(','))
        {
            double? position = null;
            TabAlignment? alignment = null;
            string? leader = null;
            foreach (var part in Split(stop))
            {
                if (position is null && alignment is null && part.ToLowerInvariant() is "left" or "center" or "right")
                    alignment = Enum.Parse<TabAlignment>(part, ignoreCase: true);
                else if (position is null)
                    position = part.Equals("end", StringComparison.OrdinalIgnoreCase) ? double.PositiveInfinity : Positive(part);
                else
                    leader = leader is null ? part : throw new FormatException($"expected '[left|center|right] position [leader]', got '{stop.Trim()}'.");
            }
            if (position is null)
                throw new FormatException($"a tab stop needs a position in '{value}'.");
            stops.Add(new TabStop(position.Value, alignment ?? (double.IsInfinity(position.Value) ? TabAlignment.Right : TabAlignment.Left), leader));
        }
        return [.. stops];
    }

    /// <summary><c>1 1 #888</c>: offset to the right, offset down, color.</summary>
    private static TextShadow TextShadow(string value, ColorTable colors)
    {
        var parts = Split(value);
        return parts.Length == 3
            ? new TextShadow(Number(parts[0]), Number(parts[1]), colors.Parse(parts[2]))
            : throw new FormatException($"expected 'x y color', got '{value}'.");
    }

    private static BoxShadow Shadow(string value, ColorTable colors)
    {
        var parts = Split(value);
        var numbers = new List<double>();
        Color? color = null;
        foreach (var part in parts)
        {
            if (color is null && numbers.Count < 4 && double.TryParse(part.EndsWith("pt", StringComparison.OrdinalIgnoreCase) ? part[..^2] : part,
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n))
                numbers.Add(n);
            else if (color is null)
                color = colors.Parse(part);
            else
                throw new FormatException($"expected 'offset-x offset-y [blur [spread]] [color]', got '{value}'.");
        }
        if (numbers.Count < 2 || numbers.Count > 2 && numbers[2] < 0)
            throw new FormatException($"expected 'offset-x offset-y [blur [spread]] [color]', got '{value}'.");
        return new BoxShadow
        {
            OffsetX = numbers[0],
            OffsetY = numbers[1],
            Blur = numbers.Count > 2 ? numbers[2] : 0,
            Spread = numbers.Count > 3 ? numbers[3] : 0,
            Color = color ?? Color.Black.WithAlpha(0.25),
        };
    }

    /// <summary>"liga -kern smcp": four-letter OpenType tags; a leading minus turns the feature off.</summary>
    private static (string, bool)[] Features(string value)
    {
        var parts = Split(value);
        var result = new (string, bool)[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var off = parts[i].StartsWith('-');
            var tag = parts[i].TrimStart('-', '+');
            if (tag.Length != 4)
                throw new FormatException($"'{parts[i]}' is not an OpenType feature tag (four characters, e.g. liga, smcp, tnum; -liga turns one off).");
            result[i] = (tag, !off);
        }
        return result;
    }

    /// <summary>Lengths of dashes and gaps: "4 2".</summary>
    public static double[] Dash(string value)
    {
        var parts = Split(value).Select(Length).ToArray();
        return parts.Length > 0 && parts.Any(p => p > 0) ? parts : throw new FormatException($"expected lengths of dashes and gaps (e.g. \"4 2\"), got '{value}'.");
    }

    public static bool Bool(string value) => value.Trim().ToLowerInvariant() switch
    {
        "true" or "1" or "yes" => true,
        "false" or "0" or "no" or "" => false,
        _ => throw new FormatException($"expected true/false, got '{value}'."),
    };

    public static int Weight(string value) => value.Trim().ToLowerInvariant() switch
    {
        "thin" => 100,
        "extralight" or "extra-light" => 200,
        "light" => 300,
        "normal" or "regular" => 400,
        "medium" => 500,
        "semibold" or "semi-bold" => 600,
        "bold" => 700,
        "extrabold" or "extra-bold" => 800,
        "black" => 900,
        var s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var w) && w is >= 1 and <= 1000
            ? w
            : throw new FormatException($"unknown weight '{value}' (thin…black or 100–900)."),
    };

    /// <summary>One color for all sides.</summary>
    private static void SetBorderColor(BoxPatch p, Color color)
    {
        p.BorderColor = color;
        if (p.Extra is { } extra)
            extra.BorderColors = null;
    }

    /// <summary>The color of one side (0 = top, then clockwise). The array is replaced, because copies of a patch share it.</summary>
    private static void SetBorderColor(BoxPatch p, int side, Color? color)
    {
        if (color is null)
            return;
        var sides = p.Extra?.BorderColors is { } existing ? (Color?[])existing.Clone() : new Color?[4];
        sides[side] = color;
        p.X.BorderColors = sides;
    }

    private static (double Width, Color? Color) Border(string value, ColorTable colors)
    {
        var parts = Split(value);
        return parts.Length switch
        {
            1 => (Length(parts[0]), null),
            2 => (Length(parts[0]), colors.Parse(parts[1])),
            _ => throw new FormatException($"expected 'width [color]', got '{value}'."),
        };
    }

    private static void Align(BoxPatch p, string value)
    {
        foreach (var token in Split(value))
        {
            switch (token.ToLowerInvariant())
            {
                case "left": p.HAlign = BlitzPdf.HAlign.Left; break;
                case "center": p.HAlign = BlitzPdf.HAlign.Center; break;
                case "right": p.HAlign = BlitzPdf.HAlign.Right; break;
                case "start": p.HAlign = BlitzPdf.HAlign.Start; break;
                case "end": p.HAlign = BlitzPdf.HAlign.End; break;
                case "top": p.VAlign = BlitzPdf.VAlign.Top; break;
                case "middle": p.VAlign = BlitzPdf.VAlign.Middle; break;
                case "bottom": p.VAlign = BlitzPdf.VAlign.Bottom; break;
                default: throw new FormatException($"unknown alignment '{token}' (left/center/right, top/middle/bottom).");
            }
        }
    }

    public static TextAlignment TextAlign(string value) => value.Trim().ToLowerInvariant() switch
    {
        "left" => TextAlignment.Left,
        "center" => TextAlignment.Center,
        "right" => TextAlignment.Right,
        "justify" => TextAlignment.Justify,
        "start" => TextAlignment.Start,
        "end" => TextAlignment.End,
        _ => throw new FormatException($"unknown text alignment '{value}' (left/center/right/justify/start/end)."),
    };

    public static PageSize PageSize(string value)
    {
        var s = value.Trim();
        if (NamedPageSizes.TryGetValue(s, out var named))
            return named;
        var parts = Split(s);
        return parts.Length == 2
            ? new PageSize(Positive(parts[0]), Positive(parts[1]))
            : throw new FormatException($"unknown page size '{value}' (A0–A10, B0–B10, C0–C10, Letter, Legal, Tabloid, Ledger, Executive… or 'width height' in pt).");
    }

    /// <summary>The static sizes of <see cref="BlitzPdf.PageSize"/> by name (case-insensitive).</summary>
    private static readonly Dictionary<string, PageSize> NamedPageSizes = BuildPageSizes();

    private static Dictionary<string, PageSize> BuildPageSizes()
    {
        var sizes = new Dictionary<string, PageSize>(StringComparer.OrdinalIgnoreCase)
        {
            ["Letter"] = BlitzPdf.PageSize.Letter, ["Legal"] = BlitzPdf.PageSize.Legal, ["Tabloid"] = BlitzPdf.PageSize.Tabloid,
            ["Ledger"] = BlitzPdf.PageSize.Ledger, ["Executive"] = BlitzPdf.PageSize.Executive, ["Statement"] = BlitzPdf.PageSize.Statement,
            ["Folio"] = BlitzPdf.PageSize.Folio, ["Postcard"] = BlitzPdf.PageSize.Postcard,
            ["ArchA"] = BlitzPdf.PageSize.ArchA, ["ArchB"] = BlitzPdf.PageSize.ArchB, ["ArchC"] = BlitzPdf.PageSize.ArchC,
            ["ArchD"] = BlitzPdf.PageSize.ArchD, ["ArchE"] = BlitzPdf.PageSize.ArchE,
            ["EnvelopeDL"] = BlitzPdf.PageSize.EnvelopeDL, ["EnvelopeC5"] = BlitzPdf.PageSize.EnvelopeC5, ["Envelope10"] = BlitzPdf.PageSize.Envelope10,
        };
        PageSize[] a = [BlitzPdf.PageSize.A0, BlitzPdf.PageSize.A1, BlitzPdf.PageSize.A2, BlitzPdf.PageSize.A3, BlitzPdf.PageSize.A4, BlitzPdf.PageSize.A5,
            BlitzPdf.PageSize.A6, BlitzPdf.PageSize.A7, BlitzPdf.PageSize.A8, BlitzPdf.PageSize.A9, BlitzPdf.PageSize.A10];
        PageSize[] b = [BlitzPdf.PageSize.B0, BlitzPdf.PageSize.B1, BlitzPdf.PageSize.B2, BlitzPdf.PageSize.B3, BlitzPdf.PageSize.B4, BlitzPdf.PageSize.B5,
            BlitzPdf.PageSize.B6, BlitzPdf.PageSize.B7, BlitzPdf.PageSize.B8, BlitzPdf.PageSize.B9, BlitzPdf.PageSize.B10];
        PageSize[] c = [BlitzPdf.PageSize.C0, BlitzPdf.PageSize.C1, BlitzPdf.PageSize.C2, BlitzPdf.PageSize.C3, BlitzPdf.PageSize.C4, BlitzPdf.PageSize.C5,
            BlitzPdf.PageSize.C6, BlitzPdf.PageSize.C7, BlitzPdf.PageSize.C8, BlitzPdf.PageSize.C9, BlitzPdf.PageSize.C10];
        for (var i = 0; i <= 10; i++)
        {
            sizes[$"A{i}"] = a[i];
            sizes[$"B{i}"] = b[i];
            sizes[$"C{i}"] = c[i];
        }
        return sizes;
    }

    public static string[] Split(string value) =>
        value.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Named colors from &lt;styles&gt; + hex notation.</summary>
internal sealed class ColorTable
{
    private readonly Dictionary<string, Color> _named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = Color.Black,
        ["white"] = Color.White,
    };

    public void Add(string name, Color color) => _named[name] = color;

    public bool Contains(string name) => _named.ContainsKey(name);

    public Color Parse(string value)
    {
        var s = value.Trim();
        if (_named.TryGetValue(s, out var c))
            return c;
        if (s.StartsWith('#'))
            return Color.FromHex(s);
        throw new FormatException($"unknown color '{value}' (#RRGGBB, #AARRGGBB or a name from <styles>: {string.Join(", ", _named.Keys)}).");
    }

    /// <summary>Like <see cref="Parse"/>, but "none"/"transparent"/empty means no color.</summary>
    public Color? ParseOptional(string value) =>
        value.Trim().ToLowerInvariant() is "" or "none" or "transparent" ? (Color?)null : Parse(value);
}
