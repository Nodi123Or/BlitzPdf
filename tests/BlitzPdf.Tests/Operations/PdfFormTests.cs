using System.Text;
using BlitzPdf.Operations;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Operations;

/// <summary>Reading, filling in and flattening forms (AcroForm).</summary>
public class PdfFormTests
{
    /// <summary>
    /// A form of 300 × 400 pt written by hand: a group with two text fields that inherit from it, a text field with
    /// cells, a multi-line one, check boxes with and without drawings, a radio group with labels, a drop-down list, a
    /// list with several selections, a button and a signature.
    /// </summary>
    private static byte[] Form(string acroForm = "", string moreFields = "", string name = "/MK<</BC[0]/BG[1 1 0.8]>>")
    {
        var pdf = new RawPdf()
            .Object(1, $"<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[10 0 R 13 0 R 14 0 R 15 0 R 16 0 R 17 0 R 20 0 R 21 0 R 22 0 R 23 0 R{moreFields}]/DA(/Helv 0 Tf 0 g)/DR<</Font<</Helv 5 0 R>>>>{acroForm}>>>>")
            .Object(2, "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2>>")
            .Object(3, "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 400]/Resources<<>>/Annots[11 0 R 12 0 R 13 0 R 14 0 R 15 0 R 16 0 R 18 0 R 19 0 R 20 0 R 21 0 R 22 0 R 23 0 R 30 0 R]>>")
            .Object(4, "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 400]/Resources<<>>/Annots[24 0 R]>>")
            .Object(5, "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>")
            // The group "person" with name and city (which inherit type, look and alignment).
            .Object(10, "<</T(person)/FT/Tx/DA(/Helv 12 Tf 1 0 0 rg)/Kids[11 0 R 12 0 R]>>")
            .Object(11, $"<</Type/Annot/Subtype/Widget/Parent 10 0 R/T(name)/TU(Full name)/Rect[10 370 160 390]{name}>>")
            .Object(12, "<</Type/Annot/Subtype/Widget/Parent 10 0 R/T(city)/Ff 3/Q 2/Rect[170 370 290 390]/V(Mostar)>>")
            .Object(13, "<</Type/Annot/Subtype/Widget/FT/Tx/T(code)/Ff 16777216/MaxLen 6/Rect[10 340 130 360]>>")
            .Object(14, "<</Type/Annot/Subtype/Widget/FT/Tx/T(notes)/Ff 4096/Rect[10 280 160 330]>>")
            .Object(15, "<</Type/Annot/Subtype/Widget/FT/Btn/T(plain)/Rect[170 340 190 360]/MK<</CA(n)>>>>")
            .Object(16, "<</Type/Annot/Subtype/Widget/FT/Btn/T(drawn)/Rect[200 340 220 360]/AS/Off/AP<</N<</Ja 25 0 R/Off 26 0 R>>>>>>")
            .Object(17, "<</FT/Btn/T(size)/Ff 32768/Opt[(small)(large)]/Kids[18 0 R 19 0 R]>>")
            .Object(18, "<</Type/Annot/Subtype/Widget/Parent 17 0 R/Rect[230 340 250 360]/AS/Off/AP<</N<</0 25 0 R/Off 26 0 R>>>>>>")
            .Object(19, "<</Type/Annot/Subtype/Widget/Parent 17 0 R/Rect[260 340 280 360]/AS/Off/AP<</N<</1 25 0 R/Off 26 0 R>>>>>>")
            .Object(20, "<</Type/Annot/Subtype/Widget/FT/Ch/T(country)/Ff 131072/Opt[[(BA)(Bosnia)][(HR)(Croatia)]]/Rect[170 300 290 320]>>")
            .Object(21, "<</Type/Annot/Subtype/Widget/FT/Ch/T(langs)/Ff 2097152/Opt[(de)(en)(fr)]/Rect[170 230 290 290]/DA(/Helv 12 Tf 0 g)>>")
            .Object(22, "<</Type/Annot/Subtype/Widget/FT/Btn/T(send)/Ff 65536/Rect[10 10 60 30]>>")
            .Object(23, "<</Type/Annot/Subtype/Widget/FT/Sig/T(signature)/Rect[70 10 160 30]>>")
            .Object(24, "<</Type/Annot/Subtype/Widget/FT/Tx/T(second page)/Rect[10 370 160 390]/F 2>>")
            .Stream(25, "/Type/XObject/Subtype/Form/BBox[0 0 10 10]", "0 0 1 rg 0 0 10 10 re f")
            .Stream(26, "/Type/XObject/Subtype/Form/BBox[0 0 10 10]", "0 1 0 rg 0 0 10 10 re f")
            .Object(30, "<</Type/Annot/Subtype/Link/Rect[0 0 5 5]/A<</S/URI/URI(https://example.org)>>>>");
        return pdf.Finish();
    }

    private static Dictionary<string, PdfFormField> Fields(byte[] pdf) => PdfOperation.Load(pdf).FormFields.ToDictionary(f => f.Name);

    private static (int R, int G, int B) At(byte[] pdf, double x, double y)
    {
        var page = PdfRasterizer.Render(pdf, 0, 4, annotations: true);
        return page.Pixel((int)(x * 4), (int)((400 - y) * 4)); // y from the bottom, as in the file
    }

    /// <summary>Part of the pixels in a rectangle of the file that are dark or colored.</summary>
    private static double Ink(byte[] pdf, double x0, double y0, double x1, double y1, Func<(int R, int G, int B), bool>? wanted = null)
    {
        var page = PdfRasterizer.Render(pdf, 0, 3, annotations: true);
        int hits = 0, all = 0;
        for (var y = (int)((400 - y1) * 3); y < (int)((400 - y0) * 3); y++)
        {
            for (var x = (int)(x0 * 3); x < (int)(x1 * 3); x++, all++)
            {
                var p = page.Pixel(x, y);
                if (wanted is null ? p.R + p.G + p.B < 500 : wanted(p))
                    hits++;
            }
        }
        return hits / (double)all;
    }

    [Fact]
    public void Fields_are_listed_with_what_they_inherit()
    {
        var fields = PdfOperation.Load(Form()).FormFields;
        Assert.Equal(["person.name", "person.city", "code", "notes", "plain", "drawn", "size", "country", "langs", "send", "signature"], fields.Select(f => f.Name));
        Assert.Equal([PdfFormFieldKind.Text, PdfFormFieldKind.Text, PdfFormFieldKind.Text, PdfFormFieldKind.Text, PdfFormFieldKind.CheckBox, PdfFormFieldKind.CheckBox,
            PdfFormFieldKind.RadioButton, PdfFormFieldKind.ComboBox, PdfFormFieldKind.ListBox, PdfFormFieldKind.PushButton, PdfFormFieldKind.Signature], fields.Select(f => f.Kind));
        var by = fields.ToDictionary(f => f.Name);
        Assert.Equal("Mostar", by["person.city"].Value);
        Assert.True(by["person.city"].IsReadOnly && by["person.city"].IsRequired);
        Assert.Equal("Full name", by["person.name"].Description);
        Assert.Equal(6, by["code"].MaxLength);
        Assert.True(by["notes"].IsMultiline);
        Assert.Equal(["small", "large"], by["size"].Options);
        Assert.Equal(["Ja"], by["drawn"].Options);
        Assert.Equal(["BA", "HR"], by["country"].Options);
        Assert.All(fields, f => Assert.Equal(1, f.Page));
        Assert.Equal(2, Fields(Form(moreFields: " 24 0 R"))["second page"].Page);
        Assert.Empty(PdfOperation.Load(Ops.Pdf(1)).FormFields);
    }

    [Fact]
    public void Values_are_written_drawn_and_read_back()
    {
        var operation = PdfOperation.Load(Form()).FillForm(new Dictionary<string, string?>
        {
            ["person.name"] = "Ana Kovačević",
            ["person.city"] = "Žepče",
            ["code"] = "A1-B2",
            ["notes"] = "One line\nand another line that is long enough to be broken",
            ["plain"] = "true",
            ["drawn"] = "Ja",
            ["size"] = "large",
            ["country"] = "Croatia",
        }).SetField("langs", "fr", "de");
        var pdf = operation.ToArray();
        var fields = Fields(pdf);
        Assert.Equal("Ana Kovačević", fields["person.name"].Value);
        Assert.Equal("One line\nand another line that is long enough to be broken", fields["notes"].Value);
        Assert.Equal(("Yes", "Ja", "large", "HR"), (fields["plain"].Value, fields["drawn"].Value, fields["size"].Value, fields["country"].Value));
        Assert.Equal(["fr", "de"], fields["langs"].Values);

        // What viewers show (PDFium draws the appearances).
        var flat = PdfOperation.Load(pdf).FlattenForm().ToArray();
        var text = Ops.Texts(flat)[0].Replace("\n", " ").Replace("\r", "");
        foreach (var part in (string[])["Ana Kovačević", "Žepče", "One line", "and another line", "Croatia", "de", "en", "fr"])
            Assert.Contains(part, text);
        Assert.Equal((0, 0, 255), At(pdf, 210, 350));   // the check box shows its ticked state
        Assert.Equal((0, 255, 0), At(pdf, 240, 350));   // the first radio button is off
        Assert.Equal((0, 0, 255), At(pdf, 270, 350));
        Assert.Equal((0, 0, 0), At(pdf, 180, 350));     // no drawing in the file: a square (/CA n)
        Assert.Equal((255, 255, 204), At(pdf, 155, 385)); // the background of the name
        Assert.Equal((0, 0, 0), At(pdf, 10.4, 380));      // and its border
        Assert.True(Ink(pdf, 12, 372, 100, 388, p => p.R > 150 && p.G < 100 && p.B < 100) > 0.05); // red text, from /DA of the group
        Assert.Equal((153, 193, 218), At(pdf, 280, 280)); // "de" is selected
        Assert.Equal((255, 255, 255), At(pdf, 280, 268));
    }

    [Fact]
    public void Cells_alignment_and_automatic_size()
    {
        var pdf = PdfOperation.Load(Form()).SetField("code", "iiiii").SetField("person.city", "x").SetField("notes", string.Join(' ', Enumerable.Repeat("words", 60))).ToArray();
        // Six cells of 20 pt: five letters in the middle of theirs, the last cell empty.
        for (var cell = 0; cell < 6; cell++)
        {
            Assert.Equal(cell < 5, Ink(pdf, 10 + cell * 20 + 6, 341, 10 + cell * 20 + 14, 359) > 0.02);
            Assert.Equal(0, Ink(pdf, 10 + cell * 20 + 0.5, 341, 10 + cell * 20 + 5, 359));
        }
        Assert.Equal(0, Ink(pdf, 170, 371, 270, 389)); // aligned to the right
        Assert.True(Ink(pdf, 278, 371, 290, 389, p => p.G < 150) > 0.02);
        // 60 words are made small enough for the box; nothing is cut off at the bottom.
        Assert.Equal(60, Ops.Texts(PdfOperation.Load(pdf).FlattenForm().ToArray())[0].Split([' ', '\n', '\r']).Count(w => w == "words"));
    }

    [Fact]
    public void Fields_can_be_emptied()
    {
        var filled = PdfOperation.Load(Form()).SetField("drawn", "true").SetField("size", "0").SetField("country", "BA").SetField("person.name", "x").ToArray();
        Assert.Equal("small", Fields(filled)["size"].Value); // the state works as well as the label
        var empty = PdfOperation.Load(filled).SetField("drawn", "false").SetField("size", null).SetField("country").SetField("person.name", "").SetField("person.city", (string?)null).ToArray();
        Assert.All(Fields(empty).Values, f => Assert.Null(f.Value));
        Assert.Equal((0, 255, 0), At(empty, 210, 350));
        Assert.Equal(0, Ink(empty, 172, 372, 288, 388));
    }

    [Fact]
    public void Wrong_names_and_values_are_errors_and_change_nothing()
    {
        var operation = PdfOperation.Load(Form());
        string Error(string name, params string?[] values) => Assert.Throws<PdfOperationException>(() => operation.SetField(name, values)).Message;
        Assert.Contains("no field 'name'. Similar fields: 'person.name'", Error("name", "x"));
        Assert.Contains("Fields: 'person.name', 'person.city', 'code'", Error("xyz", "x"));
        Assert.Contains("7 characters; the field takes at most 6", Error("code", "1234567"));
        Assert.Contains("Possible: 'small', 'large'", Error("size", "true"));
        Assert.Contains("Possible: 'Ja', 'true', 'false'", Error("drawn", "Nein"));
        Assert.Contains("no option 'DE'. Possible: 'BA', 'HR'", Error("country", "DE"));
        Assert.Contains("takes one value, not 2", Error("country", "BA", "HR"));
        Assert.Contains("is a button", Error("send", "x"));
        Assert.Contains("is a signature", Error("signature", "x"));
        Assert.Throws<PdfOperationException>(() => operation.FillForm(new Dictionary<string, string?> { ["person.name"] = "changed", ["nothing"] = "x" }));
        Assert.Null(operation.FormFields[0].Value);
        operation.FillForm(new Dictionary<string, string?> { ["person.name"] = "changed", ["nothing"] = "x" }, new FormFillOptions { IgnoreUnknownFields = true });
        Assert.Equal("changed", operation.FormFields[0].Value);
        Assert.Contains("has no form fields", Assert.Throws<PdfOperationException>(() => PdfOperation.Load(Ops.Pdf(1)).SetField("a", "b")).Message);
        Assert.Contains("'Nope' for the form is not registered", Assert.Throws<PdfOperationException>(() =>
            PdfOperation.Load(Form()).FillForm(new Dictionary<string, string?> { ["notes"] = "x" }, new FormFillOptions { FontFamily = "Nope" }).ToArray()).Message);
    }

    [Fact]
    public void Flattening_keeps_the_look_and_other_annotations()
    {
        var filled = PdfOperation.Load(Form()).SetField("person.name", "Ana").SetField("drawn", "true").SetField("size", "large");
        var before = PdfRasterizer.Render(filled.ToArray(), 0, 2, annotations: true);
        var flat = filled.FlattenForm().ToArray();
        Assert.True(before.DiffRatio(PdfRasterizer.Render(flat, 0, 2)) < 0.01); // the fields without a drawing have another font
        Assert.Contains("Mostar", Ops.Texts(flat)[0]);
        var reader = new PdfReader(flat, null);
        Assert.Null(reader.Catalog.GetDict("AcroForm"));
        Assert.Single(((PdfDict)reader.Pages[0].Resolve()).GetArr("Annots")!.Items); // the link
        Assert.False(((PdfDict)reader.Pages[1].Resolve()).Contains("Annots"));
        Assert.Empty(PdfOperation.Load(flat).FormFields);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Turned_fields_are_filled_in_turned(int degrees)
    {
        // 150 × 20 pt: the text starts at another side.
        var pdf = PdfOperation.Load(Form(name: $"/MK<</R {degrees}>>/Q 0/DA(/Helv 8 Tf 0 g)")).SetField("person.name", degrees == 180 ? "III" : "I").ToArray();
        double Part(double x0, double y0, double x1, double y1) => Ink(pdf, x0, y0, x1, y1);
        switch (degrees)
        {
            case 180: Assert.True(Part(130, 371, 159, 389) > 0.01 && Part(11, 371, 100, 389) == 0); break;
            case 90: Assert.True(Part(11, 371, 159, 380) > 0.002 && Part(11, 381, 159, 389) == 0); break;
            default: Assert.True(Part(11, 380, 159, 389) > 0.002 && Part(11, 371, 159, 378) == 0); break;
        }
    }

    [Fact]
    public void Forms_that_ask_viewers_to_draw_are_drawn_and_xfa_is_removed()
    {
        var pdf = PdfOperation.Load(Form("/NeedAppearances true/XFA(old)")).SetField("person.name", "Ana").ToArray();
        var form = new PdfReader(pdf, null).Catalog.GetDict("AcroForm")!;
        Assert.False(form.Contains("NeedAppearances") || form.Contains("XFA"));
        Assert.Contains("Mostar", Ops.Texts(PdfOperation.Load(pdf).FlattenForm().ToArray())[0]); // had a value, but no drawing
    }

    [Fact]
    public void Forms_work_together_with_the_other_operations()
    {
        // Filled in, merged with a second copy, filled in again (both have the same names), encrypted.
        var pdf = PdfOperation.Load(Form()).SetField("person.name", "first")
            .MergeFile(PdfOperation.Load(Form()).SetField("person.name", "second").ToArray())
            .TakePages("3,1")
            .Encrypt(new EncryptionOptions { UserPassword = "x" }).ToArray();
        var fields = PdfOperation.Load(pdf, "x").FormFields.Where(f => f.Name == "person.name").Select(f => (f.Value, f.Page));
        Assert.Equal([("first", 2), ("second", 1)], fields);
        var both = PdfOperation.Load(pdf, "x").SetField("person.name", "both").FlattenForm().Decrypt().ToArray();
        Assert.All(Ops.Texts(both), t => Assert.Contains("both", t));
        // The operation can be written more than once.
        var operation = PdfOperation.Load(Form()).SetField("notes", "again");
        Assert.Equal(Encoding.Latin1.GetString(operation.ToArray()).Length, Encoding.Latin1.GetString(operation.ToArray()).Length);
    }
}
