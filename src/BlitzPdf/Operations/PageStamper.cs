using System.Globalization;
using System.Text;

namespace BlitzPdf.Operations;

/// <summary>
/// Places pages of another document under or over pages: the source page becomes a form XObject (its content
/// stream is shared, not copied), drawn scaled to fit and centered, upright as both pages appear in a viewer
/// (the /Rotate of both pages is taken into account). The content of the target page is wrapped in q/Q.
/// </summary>
internal sealed class PageStamper
{
    private readonly Dictionary<PdfIndirect, Form> _forms = [];
    private PdfIndirect? _save;
    private PdfIndirect? _restore;
    private int _nameCounter;

    public readonly record struct Form(PdfIndirect XObject, double Width, double Height);

    /// <summary>An affine transformation [a b c d e f] in the row-vector convention of PDF.</summary>
    public readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public Matrix Then(Matrix m) => new(
            A * m.A + B * m.C, A * m.B + B * m.D,
            C * m.A + D * m.C, C * m.B + D * m.D,
            E * m.A + F * m.C + m.E, E * m.B + F * m.D + m.F);

        public (double X, double Y) Apply(double x, double y) => (x * A + y * C + E, x * B + y * D + F);

        public Matrix Invert()
        {
            var det = A * D - B * C;
            return new(D / det, -B / det, -C / det, A / det, (C * F - D * E) / det, (B * E - A * F) / det);
        }
    }

    /// <summary>The visible box of a page (TrimBox, else CropBox, else MediaBox) and its rotation.</summary>
    internal static (double X, double Y, double Width, double Height, int Rotate) Geometry(PdfDict page)
    {
        var box = page.GetArr("TrimBox") ?? page.GetArr("CropBox") ?? page.GetArr("MediaBox");
        double x0 = 0, y0 = 0, x1 = 612, y1 = 792;
        if (box is { Count: >= 4 })
        {
            x0 = Math.Min(box.Number(0), box.Number(2));
            x1 = Math.Max(box.Number(0), box.Number(2));
            y0 = Math.Min(box.Number(1), box.Number(3));
            y1 = Math.Max(box.Number(1), box.Number(3));
        }
        if (!(x1 - x0 > 0) || !(y1 - y0 > 0) || !double.IsFinite(x1 - x0) || !double.IsFinite(y1 - y0))
            (x0, y0, x1, y1) = (0, 0, 612, 792);
        var rotate = (int)((page.GetInt("Rotate") % 360 + 360) % 360) / 90 * 90;
        return (x0, y0, x1 - x0, y1 - y0, rotate);
    }

    /// <summary>Maps the box of a page to its upright view with the lower left corner at the origin.</summary>
    public static Matrix ToView(double x, double y, double width, double height, int rotate) => rotate switch
    {
        90 => new(0, -1, 1, 0, -y, x + width),
        180 => new(-1, 0, 0, -1, x + width, y + height),
        270 => new(0, 1, -1, 0, y + height, -x),
        _ => new(1, 0, 0, 1, -x, -y),
    };

    /// <summary>A page as a form XObject.</summary>
    public Form FormOf(PdfIndirect sourcePage)
    {
        if (_forms.TryGetValue(sourcePage, out var form))
            return form;
        var page = sourcePage.Resolve() as PdfDict ?? new PdfDict();
        var (x, y, width, height, rotate) = Geometry(page);
        var m = ToView(x, y, width, height, rotate);

        var dict = new PdfDict(8);
        dict.Set("Type", PdfName.Of("XObject"));
        dict.Set("Subtype", PdfName.Of("Form"));
        dict.Set("BBox", new PdfArr([new PdfReal(x), new PdfReal(y), new PdfReal(x + width), new PdfReal(y + height)]));
        dict.Set("Matrix", new PdfArr([new PdfReal(m.A), new PdfReal(m.B), new PdfReal(m.C), new PdfReal(m.D), new PdfReal(m.E), new PdfReal(m.F)]));
        dict.Set("Resources", page.GetRaw("Resources") ?? new PdfDict(0));
        if (page.GetRaw("Group") is { } group)
            dict.Set("Group", group);

        PdfStm stream;
        var contents = page.Get("Contents");
        if (contents is PdfArr { Count: 1 } one)
            contents = one[0];
        if (contents is PdfStm single)
        {
            // One content stream: the form uses the same (still compressed) data.
            if (single.Dict.GetRaw("Filter") is { } filter)
                dict.Set("Filter", filter);
            if (single.Dict.GetRaw("DecodeParms") is { } parms)
                dict.Set("DecodeParms", parms);
            stream = single.WithDict(dict);
        }
        else
        {
            var joined = new MemoryStream();
            if (contents is PdfArr parts)
            {
                for (var i = 0; i < parts.Count; i++)
                {
                    if (parts[i] is not PdfStm part)
                        continue;
                    joined.Write(part.Decode(Math.Max(0, ResourceLimits.MaxDecodedPdfBytes - joined.Length)));
                    joined.WriteByte((byte)'\n');
                }
            }
            dict.Set("Filter", PdfName.Of("FlateDecode"));
            stream = new PdfStm(dict, StreamFilters.Deflate(joined.GetBuffer().AsSpan(0, (int)joined.Length)));
        }

        var (viewWidth, viewHeight) = rotate is 90 or 270 ? (height, width) : (width, height);
        form = new Form(new PdfIndirect(stream), viewWidth, viewHeight);
        _forms.Add(sourcePage, form);
        return form;
    }

    /// <summary>Draws <paramref name="sourcePage"/> under or over the content of <paramref name="targetPage"/>.</summary>
    public void Apply(PdfIndirect targetPage, PdfIndirect sourcePage, bool under)
    {
        if (targetPage.Resolve() is not PdfDict page)
            return;
        var form = FormOf(sourcePage);
        var (x, y, width, height, rotate) = Geometry(page);
        var (viewWidth, viewHeight) = rotate is 90 or 270 ? (height, width) : (width, height);
        var scale = Math.Min(viewWidth / form.Width, viewHeight / form.Height);
        var fit = new Matrix(scale, 0, 0, scale, (viewWidth - form.Width * scale) / 2, (viewHeight - form.Height * scale) / 2);
        var cm = fit.Then(ToView(x, y, width, height, rotate).Invert());

        Append(page, [(form.XObject, cm)], under);
    }

    /// <summary>Draws forms, each with its transformation, over or under the content of a page.</summary>
    public void Append(PdfDict page, List<(PdfIndirect Form, Matrix Place)> forms, bool under = false)
    {
        // The resources may be shared with other pages: this page gets its own copy with the forms added.
        var resources = page.GetDict("Resources")?.ShallowCopy() ?? new PdfDict();
        var xobjects = resources.GetDict("XObject")?.ShallowCopy() ?? new PdfDict();
        var drawing = new StringBuilder();
        foreach (var (form, cm) in forms)
        {
            string name;
            do
                name = "BzL" + (++_nameCounter).ToString(CultureInfo.InvariantCulture);
            while (xobjects.Contains(name));
            xobjects.Set(name, form);
            drawing.Append(CultureInfo.InvariantCulture, $"q {Num(cm.A)} {Num(cm.B)} {Num(cm.C)} {Num(cm.D)} {Num(cm.E)} {Num(cm.F)} cm /{name} Do Q\n");
        }
        resources.Set("XObject", xobjects);
        page.Set("Resources", resources);

        var draw = drawing.ToString();
        _save ??= Content("q\n");
        _restore ??= Content("\nQ\n");

        var contents = new PdfArr();
        if (under)
        {
            contents.Add(Content(draw));
            contents.Add(_save);
        }
        else
            contents.Add(_save);
        switch (page.GetRaw("Contents"))
        {
            case PdfIndirect slot when slot.Resolve() is PdfStm:
                contents.Add(slot);
                break;
            case { } raw when raw.Resolve() is PdfArr existing:
                foreach (var item in existing.Items)
                    if (item is PdfIndirect && item.Resolve() is PdfStm)
                        contents.Add(item);
                break;
        }
        contents.Add(_restore);
        if (!under)
            contents.Add(Content(draw));
        page.Set("Contents", contents);
    }

    private static string Num(double value) => (Math.Abs(value) < 1e-7 ? 0 : value).ToString("0.######", CultureInfo.InvariantCulture);

    private static PdfIndirect Content(string text) => new(new PdfStm(new PdfDict(1), Encoding.ASCII.GetBytes(text)));
}
