using System.Globalization;
using BlitzPdf.Fonts;
using BlitzPdf.Pdf;
using BlitzPdf.Text;

namespace BlitzPdf.Operations;

/// <summary>
/// Draws what form fields look like with their new values. The drawings of all changed fields are written as the pages
/// of one small PDF, so they share their embedded fonts, and each page becomes the appearance of a widget.
/// </summary>
internal sealed class FormAppearances
{
    private sealed record Job(FormField Field, FormFillOptions Options, string? OnState);

    private readonly Dictionary<PdfDict, Job> _jobs = [];

    public bool Contains(PdfDict widget) => _jobs.ContainsKey(widget);

    public void AddText(FormField field, PdfDict widget, FormFillOptions options) => _jobs[widget] = new Job(field, options, null);

    /// <summary>A check box or radio button without a drawing of its ticked state.</summary>
    public void AddMark(FormField field, PdfDict widget, string onState, FormFillOptions options) => _jobs[widget] = new Job(field, options, onState);

    /// <summary>Draws all changed fields (after this nothing is waiting any more).</summary>
    public void Draw()
    {
        var jobs = _jobs.Select(j => (Widget: j.Key, Job: j.Value, Box: Box.Of(j.Key))).Where(j => j.Box is { Width: > 0, Height: > 0 }).ToList();
        _jobs.Clear();
        if (jobs.Count == 0)
            return;

        using var output = new MemoryStream();
        using (var writer = new PdfDocumentWriter(output))
        {
            using var canvas = new ContentStream { Resources = writer };
            foreach (var (widget, job, box) in jobs)
            {
                foreach (var ticked in job.OnState is null ? (ReadOnlySpan<bool>)[false] : [true, false])
                {
                    var page = writer.BeginPage(box.Width, box.Height);
                    canvas.Clear();
                    canvas.SaveState();
                    canvas.Transform(1, 0, 0, -1, 0, box.Height);
                    Frame(canvas, box);
                    if (job.OnState is null)
                        Text(canvas, writer, job, widget, box);
                    else if (ticked)
                        Mark(canvas, box, widget);
                    canvas.RestoreState();
                    writer.AddContent(page, canvas);
                    writer.CompletePage(page);
                }
            }
            writer.Close();
        }

        var pages = new PdfReader(output.ToArray(), null).Pages;
        var stamper = new PageStamper();
        var next = 0;
        foreach (var (widget, job, box) in jobs)
        {
            var appearance = widget.GetDict("AP")?.ShallowCopy() ?? new PdfDict(1);
            if (job.OnState is { } on)
            {
                var states = (appearance.Get("N") as PdfDict)?.ShallowCopy() ?? new PdfDict(2);
                states.Set(on, Turned(stamper.FormOf(pages[next++]).XObject, box));
                var off = Turned(stamper.FormOf(pages[next++]).XObject, box);
                if (!states.Contains("Off"))
                    states.Set("Off", off);
                appearance.Set("N", states);
            }
            else
            {
                appearance.Set("N", Turned(stamper.FormOf(pages[next++]).XObject, box));
                appearance.Remove("R"); // drawings of the old value
                appearance.Remove("D");
            }
            widget.Set("AP", appearance);
        }
    }

    /// <summary>The form of a widget whose content is turned (/MK /R).</summary>
    private static PdfIndirect Turned(PdfIndirect form, Box box) => Turned(form, box.Width, box.Height, box.Rotate);

    /// <param name="w">Width of the content as it is read.</param>
    /// <param name="h">Height of the content as it is read.</param>
    public static PdfIndirect Turned(PdfIndirect form, double w, double h, int rotate)
    {
        double[]? matrix = rotate switch
        {
            90 => [0, 1, -1, 0, h, 0],
            180 => [-1, 0, 0, -1, w, h],
            270 => [0, -1, 1, 0, 0, w],
            _ => null,
        };
        if (matrix is not null && form.Resolve() is PdfStm stream)
            stream.Dict.Set("Matrix", new PdfArr(matrix.Select(v => (PdfObj)new PdfReal(v))));
        return form;
    }

    // ---- Frame and marks -------------------------------------------------------------------------------------

    /// <summary>The size of a widget in the direction its content is read, and its frame.</summary>
    private readonly record struct Box(double Width, double Height, int Rotate, double Border, Color? BorderColor, Color? Background, string Style)
    {
        /// <summary>Space between the edge and the content.</summary>
        public double Inset => Math.Max(1, Border) * (Style is "B" or "I" ? 2 : 1);

        public static Box Of(PdfDict widget)
        {
            if (widget.GetArr("Rect") is not { Count: >= 4 } rect)
                return default;
            var (width, height) = (Math.Abs(rect.Number(2) - rect.Number(0)), Math.Abs(rect.Number(3) - rect.Number(1)));
            var look = widget.GetDict("MK");
            var rotate = (int)(((look?.GetInt("R") ?? 0) % 360 + 360) % 360) / 90 * 90;
            if (rotate is 90 or 270)
                (width, height) = (height, width);
            var border = ColorOf(look?.GetArr("BC"));
            var style = widget.GetDict("BS");
            var thickness = border is null ? 0 : style?.Contains("W") == true ? PdfDict.AsNumber(style.Get("W")) : 1;
            return new Box(width, height, rotate, Math.Max(0, thickness), border, ColorOf(look?.GetArr("BG")), style?.GetName("S") ?? "S");
        }
    }

    private static Color? ColorOf(PdfArr? c) => c?.Count switch
    {
        1 => Gray(c.Number(0)),
        3 => Color.FromRgb(Byte(c.Number(0)), Byte(c.Number(1)), Byte(c.Number(2))),
        4 => Cmyk(c.Number(0), c.Number(1), c.Number(2), c.Number(3)),
        _ => null,
    };

    private static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);

    private static Color Gray(double v) => Color.FromRgb(Byte(v), Byte(v), Byte(v));

    private static Color Cmyk(double c, double m, double y, double k) =>
        Color.FromRgb(Byte(1 - Math.Min(1, c + k)), Byte(1 - Math.Min(1, m + k)), Byte(1 - Math.Min(1, y + k)));

    private static void Frame(ContentStream cs, Box box)
    {
        if (box.Background is { } background)
            cs.FillRectangle(0, 0, box.Width, box.Height, background);
        if (box.BorderColor is not { } color || box.Border <= 0)
            return;
        cs.SaveState();
        cs.SetStrokeColor(color);
        cs.SetLineWidth(box.Border);
        if (box.Style == "D")
            cs.SetDash([3]);
        if (box.Style == "U")
        {
            cs.MoveTo(0, box.Height - box.Border / 2);
            cs.LineTo(box.Width, box.Height - box.Border / 2);
        }
        else
        {
            cs.Rectangle(box.Border / 2, box.Border / 2, Math.Max(0, box.Width - box.Border), Math.Max(0, box.Height - box.Border));
        }
        cs.Stroke();
        cs.RestoreState();
    }

    /// <summary>A tick, cross, circle or square in the middle (/MK /CA names a character of ZapfDingbats).</summary>
    private static void Mark(ContentStream cs, Box box, PdfDict widget)
    {
        var size = Math.Min(box.Width, box.Height) - 2 * box.Inset;
        if (size <= 0)
            return;
        var (x, y) = ((box.Width - size) / 2, (box.Height - size) / 2);
        double X(double v) => x + v * size;
        double Y(double v) => y + v * size;
        cs.SetFillColor(Color.Black);
        cs.SetStrokeColor(Color.Black);
        cs.SetLineWidth(size * 0.13);
        switch (PdfText.Decode(widget.GetDict("MK")?.GetBytes("CA")))
        {
            case "l":
                cs.Arc(X(0.5), Y(0.5), size * 0.28, size * 0.28, 0, 2 * Math.PI, move: true);
                cs.Fill();
                break;
            case "8" or "5" or "6" or "7":
                cs.MoveTo(X(0.18), Y(0.18));
                cs.LineTo(X(0.82), Y(0.82));
                cs.MoveTo(X(0.82), Y(0.18));
                cs.LineTo(X(0.18), Y(0.82));
                cs.Stroke();
                break;
            case "n":
                cs.Rectangle(X(0.2), Y(0.2), size * 0.6, size * 0.6);
                cs.Fill();
                break;
            case "u":
                cs.MoveTo(X(0.5), Y(0.12));
                cs.LineTo(X(0.85), Y(0.5));
                cs.LineTo(X(0.5), Y(0.88));
                cs.LineTo(X(0.15), Y(0.5));
                cs.ClosePath();
                cs.Fill();
                break;
            default:
                cs.MoveTo(X(0.16), Y(0.55));
                cs.LineTo(X(0.4), Y(0.8));
                cs.LineTo(X(0.85), Y(0.2));
                cs.Stroke();
                break;
        }
    }

    // ---- Text ------------------------------------------------------------------------------------------------

    private const double MinAutoSize = 4, MaxMultilineAutoSize = 12;

    /// <summary>Font, size (0 = as large as fits) and color from a default appearance string such as <c>/Helv 12 Tf 0 g</c>.</summary>
    private static (string Font, double Size, Color Color) Parse(string appearance)
    {
        var (font, size, color) = ("", 0.0, Color.Black);
        var tokens = appearance.Replace("/", " /", StringComparison.Ordinal).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        double At(int i) => i >= 0 && double.TryParse(tokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0;
        for (var i = 0; i < tokens.Length; i++)
        {
            switch (tokens[i])
            {
                case "Tf" when i >= 2:
                    (font, size) = (tokens[i - 2].TrimStart('/'), Math.Abs(At(i - 1)));
                    break;
                case "g": color = Gray(At(i - 1)); break;
                case "rg": color = Color.FromRgb(Byte(At(i - 3)), Byte(At(i - 2)), Byte(At(i - 1))); break;
                case "k": color = Cmyk(At(i - 4), At(i - 3), At(i - 2), At(i - 1)); break;
            }
        }
        return (font, size, color);
    }

    private static TextStyle Style(FormField field, PdfDict widget, FormFillOptions options, FontLibrary fonts, out double size)
    {
        var (font, wanted, color) = Parse(field.DefaultAppearance(widget));
        size = wanted;
        var name = field.Font(widget, font)?.GetName("BaseFont") ?? font;
        if (name.IndexOf('+') is > 0 and var plus)
            name = name[(plus + 1)..];
        var bold = name.Contains("Bold", StringComparison.OrdinalIgnoreCase) || name is "HeBo" or "HeBO" or "TiBo" or "TiBI" or "CoBo" or "CoBO";
        var italic = name.Contains("Italic", StringComparison.OrdinalIgnoreCase) || name.Contains("Oblique", StringComparison.OrdinalIgnoreCase)
            || name is "HeOb" or "HeBO" or "TiIt" or "TiBI" or "CoOb" or "CoBO";
        var family = options.FontFamily;
        if (family is null)
        {
            // "Arial,Bold" and "Calibri-Italic" name a family that may be registered.
            var own = name.Split(',', '-')[0].Replace("PSMT", "", StringComparison.Ordinal).Replace("MT", "", StringComparison.Ordinal);
            family = own.Length > 0 && fonts.Find(own) is not null ? own : TextStyle.Default.FontFamily;
        }
        else if (fonts.Find(family) is null)
        {
            throw new PdfOperationException($"The font family '{family}' for the form is not registered.");
        }
        return TextStyle.Default with { FontFamily = family, FontWeight = bold ? 700 : 400, Italic = italic, Color = color };
    }

    private static void Text(ContentStream cs, PdfDocumentWriter writer, Job job, PdfDict widget, Box box)
    {
        var field = job.Field;
        var fonts = job.Options.Fonts ?? FontLibrary.Default;
        var style = Style(field, widget, job.Options, fonts, out var size);
        var alignment = field.Alignment(widget) switch { 1 => TextAlignment.Center, 2 => TextAlignment.Right, _ => TextAlignment.Left };
        var (inset, width, height) = (box.Inset, box.Width - 4 * box.Inset, box.Height - 2 * box.Inset);
        if (width <= 0 || height <= 0)
            return;
        cs.Rectangle(inset, inset, box.Width - 2 * inset, height);
        cs.Clip();

        TextLayout Lay(string text, double fontSize, double maxWidth) => new TextBlock(text, style with { FontSize = fontSize }, alignment, fonts).Layout(maxWidth);
        void Show(TextLayout layout, double x, double y, double maxWidth) =>
            TextRenderer.Draw(cs, writer, layout, 0, layout.Lines.Length, x, y, maxWidth, alignment, null);

        if (field.Kind == PdfFormFieldKind.ListBox)
        {
            var selected = field.Values();
            var fontSize = size > 0 ? size : 12;
            var y = inset;
            var top = (int)Math.Max(0, (field.Inherited("TI") as PdfInt)?.Value ?? 0);
            foreach (var (export, display) in field.Choices().Skip(top))
            {
                var line = Lay(Line(display), fontSize, 1e9);
                if (y >= box.Height)
                    break;
                if (selected.Contains(export))
                    cs.FillRectangle(inset, y, box.Width - 2 * inset, line.Height, Color.FromRgb(153, 193, 218));
                Show(line, 2 * inset, y, width);
                y += line.Height;
            }
            return;
        }

        var value = field.Values() is [var first, ..] ? first : "";
        if (field.Kind == PdfFormFieldKind.ComboBox)
            value = field.Choices().FirstOrDefault(c => c.Export == value).Display ?? value;
        if (value.Length == 0)
            return;
        if ((field.Flags & FormField.PasswordFlag) != 0 && field.Kind == PdfFormFieldKind.Text)
            value = new string('•', value.Length);

        if (field.Kind == PdfFormFieldKind.Text && field.IsMultiline)
        {
            var text = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            var fontSize = size;
            if (fontSize <= 0)
                for (fontSize = MaxMultilineAutoSize; fontSize > MinAutoSize && Lay(text, fontSize, width).Height > height; fontSize -= 0.5) { }
            Show(Lay(text, fontSize, width), 2 * inset, inset, width);
            return;
        }

        value = Line(value);
        if (size <= 0)
        {
            // As large as the height allows, and smaller if the text is too long for that.
            var one = Lay(value, 10, 1e9);
            size = Math.Max(MinAutoSize, Math.Min(height / one.Height, field.MaxLength is null || !Comb() ? width / Math.Max(one.Width, 1e-6) : double.PositiveInfinity) * 10);
        }
        if (Comb() && field.MaxLength is { } cells)
        {
            var cell = box.Width / cells;
            var i = 0;
            for (var e = StringInfo.GetTextElementEnumerator(value); e.MoveNext() && i < cells; i++)
            {
                var letter = Lay((string)e.Current, size, 1e9);
                TextRenderer.Draw(cs, writer, letter, 0, 1, i * cell, (box.Height - letter.Height) / 2, cell, TextAlignment.Center, null);
            }
            return;
        }
        var layout = Lay(value, size, 1e9);
        // Text that is too long stays at its start, where reading begins.
        if (layout.Width > width)
            alignment = TextAlignment.Left;
        Show(layout, 2 * inset, (box.Height - layout.Height) / 2, width);

        bool Comb() => field.Kind == PdfFormFieldKind.Text && (field.Flags & FormField.CombFlag) != 0;
    }

    /// <summary>A text for one line.</summary>
    private static string Line(string text) => text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
}
