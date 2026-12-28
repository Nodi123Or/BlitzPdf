using System.Globalization;

namespace BlitzPdf.Operations;

/// <summary>Reads the field hierarchy of an AcroForm (ISO 32000-1, 12.7).</summary>
internal static class FormTree
{
    public static List<FormField> Read(PdfDict catalog, IReadOnlyList<PdfIndirect> pages)
    {
        var fields = new List<FormField>();
        if (catalog.GetDict("AcroForm") is not { } form)
            return fields;
        var pageOf = new Dictionary<PdfDict, int>();
        for (var i = 0; i < pages.Count; i++)
            if (pages[i].Resolve() is PdfDict page && page.GetArr("Annots") is { } annots)
                foreach (var annot in annots.Items)
                    if (annot.Resolve() is PdfDict widget)
                        pageOf.TryAdd(widget, i + 1);

        var seen = new HashSet<PdfDict>();
        if (form.GetArr("Fields") is { } roots)
            foreach (var root in roots.Items)
                if (root.Resolve() is PdfDict dict)
                    Add(dict, "", []);
        return fields;

        void Add(PdfDict dict, string prefix, List<PdfDict> above)
        {
            if (above.Count > 32 || !seen.Add(dict))
                return;
            var name = dict.Contains("T") ? PdfText.Decode(dict.GetBytes("T")) is var own && prefix.Length > 0 ? prefix + "." + own : own : prefix;
            List<PdfDict> chain = [dict, .. above];
            // The kids are fields of their own if they have names, otherwise the places where this field is shown.
            var kids = dict.GetArr("Kids")?.Items.Select(k => k.Resolve()).OfType<PdfDict>().ToList() ?? [];
            if (kids.Count > 0 && kids.Any(k => k.Contains("T") || k.Contains("Kids")))
            {
                foreach (var kid in kids)
                    Add(kid, name, chain);
                return;
            }
            var field = new FormField(name, chain, form, kids.Count > 0 ? kids : [dict]);
            if (field.Type is null)
                return;
            foreach (var widget in field.Widgets)
                if (pageOf.TryGetValue(widget, out var page))
                    field.Page = field.Page is { } first ? Math.Min(first, page) : page;
            fields.Add(field);
        }
    }

    public static string Unknown(string name, List<FormField> fields)
    {
        if (fields.Count == 0)
            return $"The PDF has no form fields, so '{name}' cannot be filled in.";
        // The last part of the name is often all that is known.
        var similar = fields.Select(f => f.Name).Distinct(StringComparer.Ordinal)
            .Where(n => n.Contains(name, StringComparison.OrdinalIgnoreCase) || name.Contains(n, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Last(n), Last(name), StringComparison.OrdinalIgnoreCase))
            .DefaultIfEmpty().ToList();
        var list = similar[0] is null ? fields.Select(f => f.Name).Distinct(StringComparer.Ordinal).ToList() : similar!;
        return $"The form has no field '{name}'. {(similar[0] is null ? "Fields" : "Similar fields")}: {string.Join(", ", list.Take(10).Select(n => $"'{n}'"))}{(list.Count > 10 ? ", …" : "")}. " +
            "FormFields lists them all; FormFillOptions.IgnoreUnknownFields leaves unknown ones out.";

        static string Last(string text) => text[(text.LastIndexOf('.') + 1)..];
    }

    /// <summary>Draws the fields of a page into its content and removes them.</summary>
    public static void Flatten(PdfIndirect pageRef, PageStamper stamper)
    {
        if (pageRef.Resolve() is not PdfDict page || page.GetArr("Annots") is not { } annots)
            return;
        var kept = new PdfArr();
        var forms = new List<(PdfIndirect Form, PageStamper.Matrix Place)>();
        foreach (var raw in annots.Items)
        {
            if (raw.Resolve() is not PdfDict annot || annot.GetName("Subtype") != "Widget")
            {
                kept.Add(raw);
                continue;
            }
            const int hidden = 2, noView = 32;
            if ((annot.GetInt("F") & (hidden | noView)) != 0 || Appearance(annot) is not { } appearance || appearance.Resolve() is not PdfStm stream)
                continue;
            if (Place(annot.GetArr("Rect"), stream.Dict) is { } place)
            {
                if (stream.Dict.GetName("Subtype") != "Form")
                    stream.Dict.Set("Subtype", PdfName.Of("Form")); // sometimes missing in appearances, but required for "Do"
                forms.Add((appearance as PdfIndirect ?? new PdfIndirect(stream), place));
            }
        }
        if (kept.Count == annots.Count)
            return;
        if (kept.Count == 0)
            page.Remove("Annots");
        else
            page.Set("Annots", kept);
        if (forms.Count > 0)
            stamper.Append(page, forms);
    }

    /// <summary>The normal appearance of a widget in its current state.</summary>
    private static PdfObj? Appearance(PdfDict widget)
    {
        var normal = widget.GetDict("AP")?.GetRaw("N");
        return normal?.Resolve() switch
        {
            PdfStm => normal,
            PdfDict states when widget.GetName("AS") is { } state => states.GetRaw(state),
            _ => null,
        };
    }

    /// <summary>Where an appearance goes (12.5.5, algorithm 8.1): its transformed bounding box fills the rectangle.</summary>
    private static PageStamper.Matrix? Place(PdfArr? rect, PdfDict appearance)
    {
        if (rect is not { Count: >= 4 } || appearance.GetArr("BBox") is not { Count: >= 4 } box)
            return null;
        var matrix = appearance.GetArr("Matrix") is { Count: >= 6 } m
            ? new PageStamper.Matrix(m.Number(0), m.Number(1), m.Number(2), m.Number(3), m.Number(4), m.Number(5))
            : new PageStamper.Matrix(1, 0, 0, 1, 0, 0);
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        for (var corner = 0; corner < 4; corner++)
        {
            var (x, y) = (box.Number(corner % 2 * 2), box.Number(corner / 2 * 2 + 1));
            var (px, py) = (x * matrix.A + y * matrix.C + matrix.E, x * matrix.B + y * matrix.D + matrix.F);
            (minX, maxX) = (Math.Min(minX, px), Math.Max(maxX, px));
            (minY, maxY) = (Math.Min(minY, py), Math.Max(maxY, py));
        }
        if (!(maxX > minX) || !(maxY > minY))
            return null;
        var (left, right) = (Math.Min(rect.Number(0), rect.Number(2)), Math.Max(rect.Number(0), rect.Number(2)));
        var (bottom, top) = (Math.Min(rect.Number(1), rect.Number(3)), Math.Max(rect.Number(1), rect.Number(3)));
        var (scaleX, scaleY) = ((right - left) / (maxX - minX), (top - bottom) / (maxY - minY));
        return new PageStamper.Matrix(scaleX, 0, 0, scaleY, left - minX * scaleX, bottom - minY * scaleY);
    }
}

/// <summary>A field with a value: its dictionary, the groups above it and the places where it is shown.</summary>
internal sealed class FormField(string name, List<PdfDict> chain, PdfDict form, List<PdfDict> widgets)
{
    private const int ReadOnlyFlag = 1, RequiredFlag = 1 << 1, MultilineFlag = 1 << 12, RadioFlag = 1 << 15, ButtonFlag = 1 << 16,
        ComboFlag = 1 << 17, EditFlag = 1 << 18, MultiSelectFlag = 1 << 21;

    public const int PasswordFlag = 1 << 13, CombFlag = 1 << 24;

    public string Name { get; } = name;

    public PdfDict Dict { get; } = chain[0];

    public List<PdfDict> Widgets { get; } = widgets;

    public int? Page { get; set; }

    /// <summary>An entry that the groups above can also have.</summary>
    public PdfObj? Inherited(string key) => chain.Select(d => d.Get(key)).FirstOrDefault(v => v is not null);

    public string? Type => (Inherited("FT") as PdfName)?.Value;

    public long Flags => (Inherited("Ff") as PdfInt)?.Value ?? 0;

    public bool IsMultiline => (Flags & MultilineFlag) != 0;

    public int? MaxLength => (Inherited("MaxLen") as PdfInt)?.Value is > 0 and < int.MaxValue and var length ? (int)length : null;

    /// <summary>The default appearance: font, size and color of the text (also from the whole form).</summary>
    public string DefaultAppearance(PdfDict widget) =>
        PdfText.Decode(widget.GetBytes("DA") ?? (Inherited("DA") as PdfStr)?.Value ?? form.GetBytes("DA"));

    public PdfDict? Font(PdfDict widget, string font) =>
        widget.GetDict("AP")?.GetStm("N")?.Dict.GetDict("Resources")?.GetDict("Font")?.GetDict(font)
        ?? form.GetDict("DR")?.GetDict("Font")?.GetDict(font);

    public int Alignment(PdfDict widget) => (int)(widget.Get("Q") is PdfInt own ? own.Value : (Inherited("Q") as PdfInt)?.Value ?? form.GetInt("Q"));

    public PdfFormFieldKind Kind => Type switch
    {
        "Tx" => PdfFormFieldKind.Text,
        "Ch" => (Flags & ComboFlag) != 0 ? PdfFormFieldKind.ComboBox : PdfFormFieldKind.ListBox,
        "Sig" => PdfFormFieldKind.Signature,
        _ => (Flags & ButtonFlag) != 0 ? PdfFormFieldKind.PushButton : (Flags & RadioFlag) != 0 ? PdfFormFieldKind.RadioButton : PdfFormFieldKind.CheckBox,
    };

    // ---- Reading ---------------------------------------------------------------------------------------------

    public PdfFormField Describe() => new(Name)
    {
        Kind = Kind,
        Values = Values(),
        Options = Kind switch
        {
            PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton => [.. States().Select(s => s.Label).Distinct(StringComparer.Ordinal)],
            PdfFormFieldKind.ComboBox or PdfFormFieldKind.ListBox => [.. Choices().Select(c => c.Export)],
            _ => [],
        },
        Description = Dict.GetBytes("TU") is { } description ? PdfText.Decode(description) : null,
        Page = Page,
        MaxLength = Kind == PdfFormFieldKind.Text ? MaxLength : null,
        IsMultiline = Kind == PdfFormFieldKind.Text && IsMultiline,
        IsReadOnly = (Flags & ReadOnlyFlag) != 0,
        IsRequired = (Flags & RequiredFlag) != 0,
    };

    public IReadOnlyList<string> Values()
    {
        var value = Inherited("V");
        switch (Kind)
        {
            case PdfFormFieldKind.PushButton or PdfFormFieldKind.Signature:
                return [];
            case PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton:
            {
                var state = (value as PdfName)?.Value;
                if (state is null or "Off")
                    return [];
                return [States().FirstOrDefault(s => s.State == state).Label ?? Utf8(state)];
            }
            default:
                IReadOnlyList<string> texts = value switch
                {
                    PdfStr text => [PdfText.Decode(text.Value)],
                    PdfStm stream => [PdfText.Decode(stream.Decode())],
                    PdfArr several => [.. several.Items.Select(i => i.Resolve()).OfType<PdfStr>().Select(s => PdfText.Decode(s.Value))],
                    _ => [],
                };
                return texts is [""] ? [] : texts;
        }
    }

    /// <summary>The bytes of a name are meant to be UTF-8.</summary>
    private static string Utf8(string name)
    {
        try
        {
            return new System.Text.UTF8Encoding(false, true).GetString(System.Text.Encoding.Latin1.GetBytes(name));
        }
        catch (ArgumentException)
        {
            return name;
        }
    }

    /// <summary>The ticked state of each widget, and the text that stands for it (/Opt, otherwise the state itself).</summary>
    public List<(PdfDict Widget, string State, string Label)> States()
    {
        var result = new List<(PdfDict, string, string)>();
        var labels = Inherited("Opt") as PdfArr;
        for (var i = 0; i < Widgets.Count; i++)
        {
            var state = OnState(Widgets[i]) ?? (Kind == PdfFormFieldKind.RadioButton ? i.ToString(CultureInfo.InvariantCulture) : "Yes");
            var label = labels is not null && i < labels.Count && labels[i] is PdfStr text ? PdfText.Decode(text.Value) : Utf8(state);
            result.Add((Widgets[i], state, label));
        }
        return result;
    }

    private static string? OnState(PdfDict widget)
    {
        foreach (var key in (ReadOnlySpan<string>)["N", "D"])
        {
            if (widget.GetDict("AP")?.Get(key) is not PdfDict states)
                continue;
            for (var i = 0; i < states.Count; i++)
                if (states.KeyAt(i) != "Off")
                    return states.KeyAt(i);
        }
        return widget.GetName("AS") is { } state and not "Off" ? state : null;
    }

    public List<(string Export, string Display)> Choices()
    {
        var result = new List<(string, string)>();
        if (Inherited("Opt") is not PdfArr options)
            return result;
        for (var i = 0; i < options.Count; i++)
        {
            switch (options[i])
            {
                case PdfStr text:
                    result.Add((PdfText.Decode(text.Value), PdfText.Decode(text.Value)));
                    break;
                case PdfArr { Count: >= 2 } pair:
                    result.Add((PdfText.Decode((pair[0] as PdfStr)?.Value), PdfText.Decode((pair[1] as PdfStr)?.Value)));
                    break;
            }
        }
        return result;
    }

    // ---- Writing ---------------------------------------------------------------------------------------------

    private static bool? YesNo(string value) => value.Trim().ToLowerInvariant() switch
    {
        "true" or "yes" or "on" or "1" => true,
        "false" or "no" or "off" or "0" or "" => false,
        _ => null,
    };

    /// <summary>The state for a value of a check box or radio button; "Off" = not ticked.</summary>
    private string StateOf(string value)
    {
        var states = States();
        foreach (var (_, state, label) in states)
            if (label == value)
                return state;
        foreach (var (_, state, _) in states)
            if (state == value)
                return state;
        if (YesNo(value) == false)
            return "Off";
        var different = states.Select(s => s.State).Distinct(StringComparer.Ordinal).ToList();
        if (YesNo(value) == true && Kind == PdfFormFieldKind.CheckBox && different.Count == 1)
            return different[0];
        throw new PdfOperationException($"The field '{Name}' cannot have the value '{value}'. Possible: {List(states.Select(s => s.Label))}" +
            (Kind == PdfFormFieldKind.CheckBox && different.Count == 1 ? ", 'true', 'false'." : "."));
    }

    private static string List(IEnumerable<string> values)
    {
        var all = values.Distinct(StringComparer.Ordinal).ToList();
        return string.Join(", ", all.Take(12).Select(v => $"'{v}'")) + (all.Count > 12 ? ", …" : "");
    }

    /// <summary>The value is one the field can have; otherwise an error.</summary>
    public void Check(IReadOnlyList<string>? values)
    {
        var several = Kind == PdfFormFieldKind.ListBox && (Flags & MultiSelectFlag) != 0;
        if (values is { Count: > 1 } && !several)
            throw new PdfOperationException($"The field '{Name}' takes one value, not {values.Count}.");
        switch (Kind)
        {
            case PdfFormFieldKind.PushButton or PdfFormFieldKind.Signature:
                throw new PdfOperationException($"The field '{Name}' is a {(Kind == PdfFormFieldKind.Signature ? "signature" : "button")} and has no value to fill in.");
            case PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton:
                if (values is not null)
                    StateOf(values[0]);
                break;
            case PdfFormFieldKind.Text:
                if (values is not null && MaxLength is { } limit && values[0].Length > limit)
                    throw new PdfOperationException($"The text for the field '{Name}' has {values[0].Length} characters; the field takes at most {limit}.");
                break;
            default:
            {
                if (values is null || Kind == PdfFormFieldKind.ComboBox && (Flags & EditFlag) != 0)
                    break;
                var choices = Choices();
                foreach (var value in values)
                    if (value.Length > 0 && !choices.Any(c => c.Export == value || c.Display == value))
                        throw new PdfOperationException($"The field '{Name}' has no option '{value}'. Possible: {List(choices.Select(c => c.Export))}.");
                break;
            }
        }
    }

    public void Set(IReadOnlyList<string>? values, FormAppearances appearances, FormFillOptions options)
    {
        // The value belongs to the field itself, not to a group above it.
        Dict.Remove("RV"); // the same text with formatting
        switch (Kind)
        {
            case PdfFormFieldKind.CheckBox or PdfFormFieldKind.RadioButton:
            {
                var state = values is null ? "Off" : StateOf(values[0]);
                Dict.Set("V", PdfName.Of(state));
                foreach (var (widget, on, _) in States())
                {
                    var drawn = widget.GetDict("AP")?.Get("N") is PdfDict states && states.Contains(on);
                    if (!drawn)
                        appearances.AddMark(this, widget, on, options);
                    widget.Set("AS", PdfName.Of(on == state ? on : "Off"));
                }
                return;
            }
            case PdfFormFieldKind.Text:
                Dict.Set("V", PdfText.Encode(values is null ? "" : values[0]));
                break;
            default:
            {
                var choices = Choices();
                var selected = new List<int>();
                var exports = new List<PdfObj>();
                foreach (var value in values ?? [])
                {
                    var index = choices.FindIndex(c => c.Export == value);
                    if (index < 0)
                        index = choices.FindIndex(c => c.Display == value);
                    if (index >= 0)
                        selected.Add(index);
                    exports.Add(PdfText.Encode(index >= 0 ? choices[index].Export : value));
                }
                if (exports.Count == 0)
                    Dict.Remove("V");
                else
                    Dict.Set("V", exports.Count == 1 ? exports[0] : new PdfArr(exports));
                selected.Sort();
                if (selected.Count == 0)
                    Dict.Remove("I");
                else
                    Dict.Set("I", new PdfArr(selected.Select(i => (PdfObj)PdfInt.Of(i))));
                break;
            }
        }
        foreach (var widget in Widgets)
            appearances.AddText(this, widget, options);
    }

    /// <summary>Has the fields drawn that have no appearance in the file and are not waiting for one already.</summary>
    public void DrawIfMissing(FormAppearances appearances, FormFillOptions options)
    {
        if (Kind is PdfFormFieldKind.Text or PdfFormFieldKind.ComboBox or PdfFormFieldKind.ListBox)
            foreach (var widget in Widgets)
                if (widget.GetDict("AP")?.GetStm("N") is null && !appearances.Contains(widget))
                    appearances.AddText(this, widget, options);
    }
}
