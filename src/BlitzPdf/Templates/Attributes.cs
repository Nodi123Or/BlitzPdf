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

    public bool HasText => Font is not null || Size is not null || Weight is not null || Italic is not null || Underline is not null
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
    }

    public TextStyle ApplyText(TextStyle s)
    {
        if (Font is not null) s = s.WithFont(Font);
        if (Size is { } size) s = s.WithSize(size);
        if (Weight is { } weight) s = s.WithWeight(weight);
        if (Italic is { } italic) s = s.Italicized(italic);
        if (Color is { } color) s = s.WithColor(color);
        if (Underline is { } underline) s = s.Underlined(underline);
        if (Strike is { } strike) s = s.StruckThrough(strike);
        if (LetterSpacing is { } ls) s = s.WithLetterSpacing(ls);
        if (LineHeight is { } lh) s = s.WithLineHeight(lh);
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
        if (includeText && HasText) box.TextStyle(ApplyText);
    }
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
        && !p.HasText;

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
        ["font", "size", "weight", "bold", "italic", "underline", "strike", "color", "letter-spacing", "line-height"];

    public static readonly HashSet<string> BoxAttributes =
    [
        "margin", "margin-top", "margin-right", "margin-bottom", "margin-left", "margin-vertical", "margin-horizontal",
        "padding", "padding-top", "padding-right", "padding-bottom", "padding-left", "padding-vertical", "padding-horizontal",
        "background", "border", "border-top", "border-right", "border-bottom", "border-left", "border-color",
        "align", "width", "min-width", "max-width", "height", "min-height", "max-height",
        "link", "keep-together", "bookmark", "bookmark-level",
    ];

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
            if (c is not null) p.BorderColor = c;
        },
        "border-top" => (p, v) => { var (w, c) = Border(v, colors); p.BorderTop = w; if (c is not null) p.BorderColor = c; },
        "border-right" => (p, v) => { var (w, c) = Border(v, colors); p.BorderRight = w; if (c is not null) p.BorderColor = c; },
        "border-bottom" => (p, v) => { var (w, c) = Border(v, colors); p.BorderBottom = w; if (c is not null) p.BorderColor = c; },
        "border-left" => (p, v) => { var (w, c) = Border(v, colors); p.BorderLeft = w; if (c is not null) p.BorderColor = c; },
        "border-color" => (p, v) => p.BorderColor = colors.Parse(v),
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
        "font" => (p, v) => p.Font = v.Trim(),
        "size" => (p, v) => p.Size = Positive(v),
        "weight" => (p, v) => p.Weight = Weight(v),
        "bold" => (p, v) => p.Weight = Bool(v) ? 700 : 400,
        "italic" => (p, v) => p.Italic = Bool(v),
        "underline" => (p, v) => p.Underline = Bool(v),
        "strike" => (p, v) => p.Strike = Bool(v),
        "color" => (p, v) => p.Color = colors.Parse(v),
        "letter-spacing" => (p, v) => p.LetterSpacing = Number(v),
        "line-height" => (p, v) => p.LineHeight = Positive(v),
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
        _ => throw new FormatException($"unknown text alignment '{value}' (left/center/right/justify)."),
    };

    public static PageSize PageSize(string value)
    {
        var s = value.Trim();
        switch (s.ToLowerInvariant())
        {
            case "a3": return BlitzPdf.PageSize.A3;
            case "a4": return BlitzPdf.PageSize.A4;
            case "a5": return BlitzPdf.PageSize.A5;
            case "a6": return BlitzPdf.PageSize.A6;
            case "letter": return BlitzPdf.PageSize.Letter;
            case "legal": return BlitzPdf.PageSize.Legal;
        }
        var parts = Split(s);
        return parts.Length == 2
            ? new PageSize(Positive(parts[0]), Positive(parts[1]))
            : throw new FormatException($"unknown page size '{value}' (A3–A6, Letter, Legal or 'width height' in pt).");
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
        throw new FormatException($"unknown color '{value}' (#RRGGBB or a name from <styles>: {string.Join(", ", _named.Keys)}).");
    }

    /// <summary>Like <see cref="Parse"/>, but "none"/"transparent"/empty means no color.</summary>
    public Color? ParseOptional(string value) =>
        value.Trim().ToLowerInvariant() is "" or "none" or "transparent" ? null : Parse(value);
}
