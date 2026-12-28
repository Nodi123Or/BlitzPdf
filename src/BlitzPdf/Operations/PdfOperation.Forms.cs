using BlitzPdf.Fonts;
using BlitzPdf.Operations;

namespace BlitzPdf;

/// <summary>What a form field is; see <see cref="PdfFormField"/>.</summary>
public enum PdfFormFieldKind
{
    /// <summary>A text box.</summary>
    Text,

    /// <summary>A box that is ticked or not.</summary>
    CheckBox,

    /// <summary>A group of buttons of which one is selected.</summary>
    RadioButton,

    /// <summary>A drop-down list, possibly with a text of one's own.</summary>
    ComboBox,

    /// <summary>A list that is always open, possibly with several selected entries.</summary>
    ListBox,

    /// <summary>A button that does something; it has no value.</summary>
    PushButton,

    /// <summary>A place for a digital signature.</summary>
    Signature,
}

/// <summary>A field of a PDF form; see <see cref="PdfOperation.FormFields"/>.</summary>
public sealed class PdfFormField
{
    internal PdfFormField(string name) => Name = name;

    /// <summary>The full name, with the names of the groups it is in: <c>address.city</c>.</summary>
    public string Name { get; }

    /// <summary>What the field is.</summary>
    public PdfFormFieldKind Kind { get; internal init; }

    /// <summary>
    /// The value: the text, or the selected option. Null for an empty field, a box that is not ticked and a group without
    /// a selection. For a list with several selected entries the first one; see <see cref="Values"/>.
    /// </summary>
    public string? Value => Values.Count == 0 ? null : Values[0];

    /// <summary>All selected entries of a list; otherwise <see cref="Value"/> alone, or nothing.</summary>
    public IReadOnlyList<string> Values { get; internal init; } = [];

    /// <summary>The values that a check box, a radio button or a list can have.</summary>
    public IReadOnlyList<string> Options { get; internal init; } = [];

    /// <summary>The description that viewers show for the field; null if it has none.</summary>
    public string? Description { get; internal init; }

    /// <summary>The first page with the field, starting at 1; null if no page shows it.</summary>
    public int? Page { get; internal init; }

    /// <summary>The largest number of characters of a text; null = no limit.</summary>
    public int? MaxLength { get; internal init; }

    /// <summary>A text box with several lines.</summary>
    public bool IsMultiline { get; internal init; }

    /// <summary>Viewers do not let the user change the field (<see cref="PdfOperation.FillForm"/> still can).</summary>
    public bool IsReadOnly { get; internal init; }

    /// <summary>The form asks for a value.</summary>
    public bool IsRequired { get; internal init; }

    /// <summary>The name, the kind and the value.</summary>
    public override string ToString() => $"{Name} ({Kind}): {string.Join(", ", Values)}";
}

/// <summary>Settings for <see cref="PdfOperation.FillForm"/>.</summary>
public sealed class FormFillOptions
{
    /// <summary>
    /// The font family of the filled-in texts; null = the family the form asks for if it is registered, otherwise the
    /// built-in one. The font is embedded, so every character it has (and its fallback families have) can be used.
    /// </summary>
    public string? FontFamily { get; set; }

    /// <summary>Where the fonts come from; null = <see cref="FontLibrary.Default"/>.</summary>
    public FontLibrary? Fonts { get; set; }

    /// <summary>Values for fields that the form does not have are left out; by default they are an error.</summary>
    public bool IgnoreUnknownFields { get; set; }
}

public sealed partial class PdfOperation
{
    private readonly FormAppearances _appearances = new();

    /// <summary>The fields of the form (AcroForm), in the order of the file; empty for a document without a form.</summary>
    /// <remarks>Experimental: details may still change until version 1.0.</remarks>
    public IReadOnlyList<PdfFormField> FormFields => Guarded(() =>
        FormTree.Read(_primary.Catalog, _pages).Select(f => f.Describe()).ToList());

    /// <summary>
    /// Fills in form fields. A text field takes the text, a check box <c>"true"</c> or <c>"false"</c> (or the name of its
    /// ticked state), a radio button or a list one of its <see cref="PdfFormField.Options"/>. Null empties a field.
    /// <code>
    /// PdfOperation.LoadFile("application.pdf")
    ///     .FillForm(new Dictionary&lt;string, string?&gt;
    ///     {
    ///         ["name"] = "Ana Kovač",
    ///         ["address.city"] = "Sarajevo",
    ///         ["newsletter"] = "true",
    ///     })
    ///     .FlattenForm()
    ///     .Save("filled.pdf");
    /// </code>
    /// Scripts of the form (calculated totals, number formats) do not run: fill in those fields too.
    /// </summary>
    /// <remarks>Experimental: details may still change until version 1.0.</remarks>
    /// <exception cref="PdfOperationException">The form has no such field, or the field cannot have the value.</exception>
    public PdfOperation FillForm(IReadOnlyDictionary<string, string?> values, FormFillOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        return Fill([.. values.Select(v => (v.Key, (IReadOnlyList<string>?)(v.Value is null ? null : [v.Value])))], options);
    }

    /// <summary>Fills in one form field; several values select several entries of a list. See <see cref="FillForm"/>.</summary>
    /// <remarks>Experimental: details may still change until version 1.0.</remarks>
    /// <param name="name">The full name of the field.</param>
    /// <param name="values">The value; none, or null, empties the field.</param>
    /// <exception cref="PdfOperationException">The form has no such field, or the field cannot have the value.</exception>
    public PdfOperation SetField(string name, params string?[]? values)
    {
        ArgumentNullException.ThrowIfNull(name);
        string[] given = [.. (values ?? []).OfType<string>()];
        return Fill([(name, given.Length == 0 ? null : given)], null);
    }

    private PdfOperation Fill(List<(string Name, IReadOnlyList<string>? Values)> values, FormFillOptions? options) => Guarded(() =>
    {
        options ??= new FormFillOptions();
        var fields = FormTree.Read(_primary.Catalog, _pages);
        // Everything is checked before the first field changes.
        var changes = new List<(FormField Field, IReadOnlyList<string>? Values)>();
        foreach (var (name, value) in values)
        {
            var found = false;
            foreach (var field in fields)
            {
                if (field.Name != name)
                    continue;
                field.Check(value);
                changes.Add((field, value));
                found = true;
            }
            if (!found && !options.IgnoreUnknownFields)
                throw new PdfOperationException(FormTree.Unknown(name, fields));
        }
        foreach (var (field, value) in changes)
            field.Set(value, _appearances, options);
        if (changes.Count > 0 && _primary.Catalog.GetDict("AcroForm") is { } form)
        {
            form.Remove("XFA"); // a second description of the same form, with the old values
            if (form.GetBool("NeedAppearances", false))
            {
                // Viewers were asked to draw all fields; now they are all drawn here.
                foreach (var field in fields)
                    field.DrawIfMissing(_appearances, options);
                form.Remove("NeedAppearances");
            }
        }
        return changes.Count > 0 ? Changed() : this;
    });

    /// <summary>
    /// Turns the form into ordinary page content: the fields look as they do now and can no longer be changed. This also
    /// applies to signature fields, whose signature is lost.
    /// </summary>
    /// <remarks>Experimental: details may still change until version 1.0.</remarks>
    public PdfOperation FlattenForm() => Guarded(() =>
    {
        // Viewers show the value of a field also when the file has no drawing of it.
        foreach (var field in FormTree.Read(_primary.Catalog, _pages))
            field.DrawIfMissing(_appearances, new FormFillOptions());
        _appearances.Draw();
        var stamper = _stamper ??= new PageStamper();
        foreach (var page in new HashSet<PdfIndirect>(_pages))
            FormTree.Flatten(page, stamper);
        _primary.Catalog.Remove("AcroForm");
        return Changed();
    });
}
