using System.Text;
using System.Text.RegularExpressions;
using BlitzPdf.Operations;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Operations;

/// <summary>The reader on files BlitzPdf's own writer does not produce, and on damaged files.</summary>
public sealed class PdfReaderTests
{
    private static RawPdf TwoPages(string catalogExtra = "", string page1Extra = "", string page2Extra = "")
    {
        var pdf = new RawPdf();
        pdf.Object(1, $"<</Type/Catalog/Pages 2 0 R{catalogExtra}>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R 5 0 R]/Count 2{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "One", page1Extra);
        pdf.Page(5, 2, "Two", page2Extra);
        return pdf;
    }

    [Fact]
    public void Inherited_page_attributes_move_with_the_page()
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[7 0 R 8 0 R]/Count 3{RawPdf.PageTreeAttributes}>>");
        pdf.Object(7, "<</Type/Pages/Parent 2 0 R/Kids[3 0 R]/Count 1/Rotate 90/CropBox[0 0 300 400]>>");
        pdf.Object(8, "<</Type/Pages/Parent 2 0 R/Kids[5 0 R 9 0 R]/Count 2>>");
        pdf.Page(3, 7, "One");
        pdf.Page(5, 8, "Two");
        pdf.Page(9, 8, "Three", "/MediaBox[0 0 500 800]/Rotate 0");
        var source = pdf.Finish();
        Assert.Equal(["One", "Two", "Three"], Ops.Texts(source));

        var result = PdfOperation.Load(source).TakePages("3,1").UseObjectStreams(false).ToArray();
        Assert.Equal(["Three", "One"], Ops.Texts(result));
        var first = PdfRasterizer.Render(result, 0, 1);
        var second = PdfRasterizer.Render(result, 1, 1);
        Assert.Equal((500, 800), (first.Width, first.Height));
        Assert.Equal((400, 300), (second.Width, second.Height)); // crop box, rotated
        // One flat page tree; the old nodes are gone.
        Assert.Single(Regex.Matches(Ops.Latin1(result), @"/Type/Pages\b"));
        Assert.DoesNotContain("(Two)", Ops.Latin1(result));
    }

    [Fact]
    public void Indirect_and_wrong_stream_lengths()
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R 5 0 R 7 0 R]/Count 3{RawPdf.PageTreeAttributes}>>");
        const string one = "BT /F1 24 Tf 72 700 Td (Indirect) Tj ET";
        const string two = "BT /F1 24 Tf 72 700 Td (Too short) Tj ET";
        const string three = "BT /F1 24 Tf 72 700 Td (Too long) Tj ET";
        pdf.Object(3, "<</Type/Page/Parent 2 0 R/Contents 4 0 R>>");
        pdf.Stream(4, "", Encoding.ASCII.GetBytes(one), length: "9 0 R");
        pdf.Object(5, "<</Type/Page/Parent 2 0 R/Contents 6 0 R>>");
        pdf.Stream(6, "", Encoding.ASCII.GetBytes(two), length: "5");
        pdf.Object(7, "<</Type/Page/Parent 2 0 R/Contents 8 0 R>>");
        pdf.Stream(8, "", Encoding.ASCII.GetBytes(three), length: "5000");
        pdf.Object(9, one.Length.ToString());
        var result = PdfOperation.Load(pdf.Finish()).UseObjectStreams(false).ToArray();
        Assert.Equal(["Indirect", "Too short", "Too long"], Ops.Texts(result));
        var text = Ops.Latin1(result);
        Assert.Contains($"/Length {one.Length}>>", text);
        Assert.Contains($"/Length {two.Length}>>", text);
        Assert.Contains($"/Length {three.Length}>>", text);
        Assert.DoesNotContain("/Length 9 0 R", text);
    }

    [Fact]
    public void Incremental_updates_replace_objects()
    {
        var original = TwoPages().Finish();
        var update = RawPdf.Update(original);
        update.Stream(4, "", "BT /F1 24 Tf 72 700 Td (Updated) Tj ET");
        update.Object(10, "<</Title(From the update)>>");
        var updated = update.Finish("/Root 1 0 R/Info 10 0 R", previous: RawPdf.StartXref(original), minSize: 11);

        var result = PdfOperation.Load(updated).UseObjectStreams(false).ToArray();
        Assert.Equal(["Updated", "Two"], Ops.Texts(result));
        Assert.Contains("(From the update)", Ops.Latin1(result));
        Assert.DoesNotContain("(One)", Ops.Latin1(result)); // the replaced object is not written
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Damaged_cross_reference_table_is_rebuilt(bool wrongOffsets)
    {
        var pdf = TwoPages();
        var bytes = wrongOffsets
            ? pdf.Finish("/Root 1 0 R", brokenXref: true)
            : Encoding.Latin1.GetBytes(Ops.Latin1(pdf.Finish()).Replace("startxref\n", "startxref\n99"));
        var result = PdfOperation.Load(bytes).ToArray();
        Assert.Equal(["One", "Two"], Ops.Texts(result));
    }

    [Fact]
    public void Missing_cross_reference_data_is_rebuilt()
    {
        var full = Ops.Latin1(TwoPages().Finish());
        // No xref, no trailer: only the objects.
        var cut = Encoding.Latin1.GetBytes(full[..full.LastIndexOf("xref\n0 ", StringComparison.Ordinal)]);
        Assert.Equal(["One", "Two"], Ops.Texts(PdfOperation.Load(cut).ToArray()));

        // The newest of two versions of an object wins.
        var twice = Encoding.Latin1.GetBytes(Ops.Latin1(cut) + "4 0 obj\n<</Length 39>>\nstream\nBT /F1 24 Tf 72 700 Td (Newest) Tj ET   \nendstream\nendobj\n");
        Assert.Equal(["Newest", "Two"], Ops.Texts(PdfOperation.Load(twice).ToArray()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Damaged_files_with_object_streams_are_rebuilt(bool keepXrefStream)
    {
        var source = Ops.Pdf(3, bookmarks: true);
        var text = Ops.Latin1(source);
        Assert.Contains("/Type/ObjStm", text);
        var damaged = keepXrefStream
            ? Regex.Replace(text, @"startxref\n\d+", "startxref\n17")
            // Cut in the middle of the cross-reference stream: the catalog has to be found in an object stream.
            : text[..(int)(RawPdf.StartXref(source) + 40)];
        var result = PdfOperation.Load(Encoding.Latin1.GetBytes(damaged)).ToArray();
        Assert.Equal(Ops.Labels("Page", 1, 2, 3), Ops.Texts(result));
        if (keepXrefStream)
            Assert.Contains("(Operations <test>)", Ops.Latin1(PdfOperation.Load(result).UseObjectStreams(false).ToArray()));
    }

    [Theory]
    [InlineData(EncryptionAlgorithm.Rc4_128, true)]
    [InlineData(EncryptionAlgorithm.Aes256, true)]
    [InlineData(EncryptionAlgorithm.Aes128, false)]
    public void Damaged_encrypted_files_are_rebuilt(EncryptionAlgorithm algorithm, bool objectStreams)
    {
        var encrypted = PdfOperation.Load(Ops.Pdf(2))
            .Encrypt(new EncryptionOptions { Algorithm = algorithm, UserPassword = "pw" })
            .UseObjectStreams(objectStreams)
            .ToArray();
        var damaged = Encoding.Latin1.GetBytes(Regex.Replace(Ops.Latin1(encrypted), @"startxref\n\d+", "startxref\n12"));
        Assert.Throws<PdfPasswordException>(() => PdfOperation.Load(damaged));
        var result = PdfOperation.Load(damaged, "pw").Decrypt().ToArray();
        Assert.Equal(Ops.Labels("Page", 1, 2), Ops.Texts(result));
    }

    [Fact]
    public void A_wrong_offset_of_one_object_triggers_the_rebuild()
    {
        var text = Ops.Latin1(TwoPages().Finish());
        // The entry of object 6 (content of page 2) points into the middle of another object.
        var entries = Regex.Matches(text, @"\d{10} 00000 n \n");
        var entry = entries[5];
        var broken = text[..entry.Index] + "0000000123 00000 n \n" + text[(entry.Index + entry.Length)..];
        Assert.Equal(["One", "Two"], Ops.Texts(PdfOperation.Load(Encoding.Latin1.GetBytes(broken)).ToArray()));
    }

    [Fact]
    public void A_table_that_hides_the_pages_is_not_trusted()
    {
        // The cross-reference table reads without error but lists the page tree (object 2) as free.
        var text = Ops.Latin1(TwoPages().Finish());
        var entries = Regex.Matches(text, @"\d{10} 00000 n \n");
        var hidden = text[..entries[1].Index] + "0000000000 65535 f \n" + text[(entries[1].Index + entries[1].Length)..];
        var operation = PdfOperation.Load(Encoding.Latin1.GetBytes(hidden));
        Assert.Equal(2, operation.PageCount);
        Assert.Equal(["One", "Two"], Ops.Texts(operation.ToArray()));
    }

    [Fact]
    public void Bytes_before_the_header_shift_all_offsets()
    {
        var source = TwoPages().Finish();
        var shifted = (byte[])[.. "Content-Type: application/pdf\r\n\r\n"u8, .. source];
        Assert.Equal(["One", "Two"], Ops.Texts(PdfOperation.Load(shifted).ToArray()));
        var compact = Ops.Pdf(2);
        Assert.Equal(Ops.Labels("Page", 1, 2), Ops.Texts(PdfOperation.Load((byte[])[.. "junk\n"u8, .. compact]).ToArray()));
    }

    [Fact]
    public void Hybrid_files_list_compressed_objects_in_a_cross_reference_stream()
    {
        // The font (object 7) lives in the object stream 8; the classic table lists it as free.
        var pdf = new RawPdf("1.5");
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R>>");
        pdf.Object(2, "<</Type/Pages/Kids[3 0 R]/Count 1/MediaBox[0 0 612 792]/Resources<</Font<</F1 7 0 R>>>>>>");
        pdf.Page(3, 2, "Hybrid");
        const string font = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>";
        pdf.Stream(8, "/Type/ObjStm/N 1/First 4", "7 0 " + font);
        var streamOffset = pdf.Position;
        // Cross-reference stream for object 7 only: type 2, object stream 8, index 0.
        pdf.Stream(9, "/Type/XRef/Size 10/W[1 2 1]/Index[7 1]", [2, 0, 8, 0]);
        var bytes = pdf.Finish($"/Root 1 0 R/XRefStm {streamOffset}");
        Assert.Matches(@"0000000000 65535 f \n\d{10} 00000 n \n\d{10} 00000 n \ntrailer", Ops.Latin1(bytes)); // 7 is free in the table

        var result = PdfOperation.Load(bytes).UseObjectStreams(false).ToArray();
        Assert.Contains("/BaseFont/Helvetica", Ops.Latin1(result));
        Assert.Equal(["Hybrid"], Ops.Texts(result));
    }

    [Fact]
    public void Cross_reference_stream_with_index_sections_and_predictor()
    {
        // Written by hand: xref stream with two /Index sections, the PNG "Up" predictor and a 0-width type field.
        var pdf = new RawPdf("1.5");
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R]/Count 1{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "Stream");
        var full = pdf.Finish();
        var text = Ops.Latin1(full);
        var xrefAt = (int)RawPdf.StartXref(full);
        var offsets = Regex.Matches(text[xrefAt..], @"(\d{10}) 00000 n").Select(m => int.Parse(m.Groups[1].Value)).ToArray();

        var rows = new List<byte[]>();
        foreach (var offset in offsets.Append(xrefAt)) // objects 1–4 and the stream itself (6)
            rows.Add([(byte)(offset >> 8), (byte)offset, 0]);
        var predicted = new MemoryStream();
        var previous = new byte[3];
        foreach (var row in rows)
        {
            predicted.WriteByte(2);
            for (var i = 0; i < 3; i++)
                predicted.WriteByte((byte)(row[i] - previous[i]));
            previous = row;
        }
        var body = new RawPdf("1.5");
        var head = text[..xrefAt];
        var output = new MemoryStream();
        output.Write(Encoding.Latin1.GetBytes(head));
        var data = PdfOperationLayerTests.Zlib(predicted.ToArray());
        output.Write(Encoding.Latin1.GetBytes($"6 0 obj\n<</Type/XRef/Size 7/W[0 2 1]/Index[1 4 6 1]/Root 1 0 R/Filter/FlateDecode/DecodeParms<</Predictor 12/Columns 3>>/Length {data.Length}>>\nstream\n"));
        output.Write(data);
        output.Write(Encoding.Latin1.GetBytes($"\nendstream\nendobj\nstartxref\n{xrefAt}\n%%EOF\n"));
        Assert.Equal(["Stream"], Ops.Texts(PdfOperation.Load(output.ToArray()).ToArray()));
    }

    [Fact]
    public void Syntax_of_all_object_types_survives()
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R/Test 7 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R]/Count 1{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "Syntax");
        pdf.Object(7, """
            << /Int 42 /Neg -17 /Real 3.25 /NegReal -.5 /Exp +12. % a comment
               /Precise [419.555905511811 0.000000123 -0.00000000987654321]
               /True true /False false /Null null
               /Name /A#20B#2Fc /Empty /
               /Literal (a\(b\)c \\ \101\102\7 (nested (parens)) line1\
            line2 \n\t)
               /Hex <48656C6C6F20576F726C6> /EmptyString () /EmptyHex <>
               /Array [ 1 2.5 /N (s) [ 3 [ 4 ] ] << /K 5 >> null 3 0 R ]
               /Dict << /A << /B << /C [ ] >> >> >>
               /Big 12345678901 /Ref 3 0 R/Tight[/a/b(c)<64>1 2]
            >>
            """);
        var result = PdfOperation.Load(pdf.Finish()).UseObjectStreams(false).ToArray();
        var reader = new PdfReader(result, null);
        var d = reader.Catalog.GetDict("Test")!;
        Assert.Equal(42, d.GetInt("Int"));
        Assert.Equal(-17, d.GetInt("Neg"));
        Assert.Equal(3.25, ((PdfReal)d.Get("Real")!).Value);
        Assert.Equal(-0.5, ((PdfReal)d.Get("NegReal")!).Value);
        Assert.Equal(12, d.GetInt("Exp"));
        Assert.True(d.GetBool("True", false));
        Assert.False(d.GetBool("False", true));
        Assert.Null(d.Get("Null"));
        Assert.Equal("A B/c", d.GetName("Name"));
        Assert.Equal("", d.GetName("Empty"));
        Assert.Equal("a(b)c \\ AB\u0007 (nested (parens)) line1line2 \n\t", Encoding.Latin1.GetString(d.GetBytes("Literal")!));
        Assert.Equal("Hello Worl`", Encoding.Latin1.GetString(d.GetBytes("Hex")!));
        Assert.Empty(d.GetBytes("EmptyString")!);
        Assert.Empty(d.GetBytes("EmptyHex")!);
        var array = d.GetArr("Array")!;
        Assert.Equal(8, array.Count);
        Assert.Equal(2.5, array.Number(1));
        Assert.Equal(4, ((PdfArr)((PdfArr)array[4])[1]).Number(0));
        Assert.Equal(5, ((PdfDict)array[5]).GetInt("K"));
        Assert.Same(PdfNull.Instance, array[6]);
        Assert.Equal("Page", ((PdfDict)array[7]).GetName("Type"));
        Assert.Empty(d.GetDict("Dict")!.GetDict("A")!.GetDict("B")!.GetArr("C")!.Items);
        Assert.Equal(12345678901, d.GetInt("Big"));
        Assert.Same(array[7], d.Get("Ref"));
        Assert.Equal(6, d.GetArr("Tight")!.Count);
        Assert.Contains("/Name/A#20B#2Fc", Ops.Latin1(result));
        // Real numbers keep every digit of the source.
        Assert.Contains("/Precise[419.555905511811 0.000000123 -0.00000000987654321]", Ops.Latin1(result));
        Assert.Equal(["Syntax"], Ops.Texts(result));
    }

    [Fact]
    public void Links_destinations_and_fields_of_removed_pages_are_dropped()
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R/Names<</Dests 20 0 R>>/Dests<</old [7 0 R/Fit]/kept [3 0 R/Fit]>>/AcroForm<</Fields[30 0 R 31 0 R 32 0 R]/DA(/F1 10 Tf)>>/OpenAction[5 0 R/Fit]/Outlines 40 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R 5 0 R 7 0 R]/Count 3{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "One", "/Annots[10 0 R 11 0 R 12 0 R 13 0 R 14 0 R 30 0 R 34 0 R]");
        pdf.Page(5, 2, "Two", "/Annots[31 0 R 35 0 R]");
        pdf.Page(7, 2, "Three");
        pdf.Object(10, "<</Type/Annot/Subtype/Link/Rect[0 0 10 10]/Dest[7 0 R/XYZ 0 0 null]/Contents(to three)>>");
        pdf.Object(11, "<</Type/Annot/Subtype/Link/Rect[0 0 10 10]/Dest(sec2)/Contents(to two by name)>>");
        pdf.Object(12, "<</Type/Annot/Subtype/Link/Rect[0 0 10 10]/A<</S/URI/URI(https://example.org/)>>/Contents(uri)>>");
        pdf.Object(13, "<</Type/Annot/Subtype/Link/Rect[0 0 10 10]/A<</S/GoTo/D[5 0 R/Fit]>>/Contents(action to two)>>");
        pdf.Object(14, "<</Type/Annot/Subtype/Link/Rect[0 0 10 10]/Dest/kept/Contents(to one by name)>>");
        pdf.Object(20, "<</Names[(sec1)[3 0 R/Fit](sec2)<</D[5 0 R/Fit]>>(sec3)[7 0 R/Fit]]>>");
        pdf.Object(30, "<</Type/Annot/Subtype/Widget/FT/Tx/T(field1)/Rect[0 0 10 10]/P 3 0 R>>");
        pdf.Object(31, "<</Type/Annot/Subtype/Widget/FT/Tx/T(field2)/Rect[0 0 10 10]/P 5 0 R>>");
        pdf.Object(32, "<</FT/Tx/T(group)/Kids[34 0 R 35 0 R]>>");
        pdf.Object(34, "<</Type/Annot/Subtype/Widget/Parent 32 0 R/Rect[0 0 10 10]/T(kid-on-1)>>");
        pdf.Object(35, "<</Type/Annot/Subtype/Widget/Parent 32 0 R/Rect[0 0 10 10]/T(kid-on-2)>>");
        pdf.Object(40, "<</Type/Outlines/First 41 0 R/Last 43 0 R/Count 4>>");
        pdf.Object(41, "<</Title(Chapter one)/Parent 40 0 R/Next 42 0 R/Dest[3 0 R/Fit]>>");
        pdf.Object(42, "<</Title(Chapter two)/Parent 40 0 R/Prev 41 0 R/Next 43 0 R/Dest[5 0 R/Fit]/First 44 0 R/Last 44 0 R/Count 1>>");
        pdf.Object(43, "<</Title(Chapter three)/Parent 40 0 R/Prev 42 0 R/A<</S/GoTo/D(sec3)>>>>");
        pdf.Object(44, "<</Title(Section in one)/Parent 42 0 R/Dest[3 0 R/Fit]>>");
        var source = pdf.Finish();

        // Everything stays when all pages stay.
        var all = Ops.Latin1(PdfOperation.Load(source).UseObjectStreams(false).ToArray());
        foreach (var marker in (string[])["(to three)", "(to two by name)", "(uri)", "(action to two)", "(sec3)", "(field2)", "(kid-on-2)", "(Chapter three)", "/OpenAction", "/old"])
            Assert.Contains(marker, all);

        var result = PdfOperation.Load(source).TakePages("1").UseObjectStreams(false).ToArray();
        var text = Ops.Latin1(result);
        Assert.Equal(["One"], Ops.Texts(result));
        Assert.Single(Regex.Matches(text, @"/Type/Page\b"));
        foreach (var gone in (string[])["(to three)", "(to two by name)", "(action to two)", "(sec2)", "(sec3)", "(field2)", "(kid-on-2)", "(Chapter three)", "/OpenAction", "/old", "(Two)", "(Three)"])
            Assert.DoesNotContain(gone, text);
        foreach (var kept in (string[])["(uri)", "(to one by name)", "(sec1)", "/kept", "(field1)", "(kid-on-1)", "(group)", "(Chapter one)", "(Section in one)"])
            Assert.Contains(kept, text);
        // "Chapter two" lost its page but still has a section: it stays as a heading without a destination.
        var chapterTwo = Regex.Match(text, @"\d+ 0 obj\n<<[^\n]*Chapter two[^\n]*\nendobj").Value;
        Assert.Contains("/First", chapterTwo);
        Assert.DoesNotContain("/Dest", chapterTwo);
        Assert.DoesNotContain("null", Regex.Replace(text, @"/XYZ [\d. ]+null", ""));

        var reader = new PdfReader(result, null);
        var outlines = reader.Catalog.GetDict("Outlines")!;
        Assert.Equal(3, outlines.GetInt("Count"));
        var first = outlines.GetDict("First")!;
        var last = outlines.GetDict("Last")!;
        Assert.Equal("Chapter one", PdfText.Decode(first.GetBytes("Title")));
        Assert.Equal("Chapter two", PdfText.Decode(last.GetBytes("Title")));
        Assert.Same(last, first.GetDict("Next"));
        Assert.Same(first, last.GetDict("Prev"));
        Assert.False(last.Contains("Next"));
        Assert.False(first.Contains("Prev"));
        Assert.Equal(2, reader.Catalog.GetDict("AcroForm")!.GetArr("Fields")!.Count);
        Assert.Equal(4, reader.Pages[0].Resolve() is PdfDict page ? page.GetArr("Annots")!.Count : -1); // uri, named link to page 1, two widgets

        // Keeping pages 1 and 3 keeps what leads to page 3.
        var both = Ops.Latin1(PdfOperation.Load(source).TakePages("1,3").UseObjectStreams(false).ToArray());
        Assert.Contains("(to three)", both);
        Assert.Contains("(sec3)", both);
        Assert.Contains("(Chapter three)", both);
        Assert.DoesNotContain("(sec2)", both);
    }

    [Fact]
    public void Merged_pages_bring_their_links_and_fields()
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R/Names<</Dests<</Names[(second)[5 0 R/Fit]]>>>>/AcroForm<</Fields[30 0 R 31 0 R]/DA(/F1 10 Tf)>>>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R 5 0 R]/Count 2{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "One", "/Annots[11 0 R 30 0 R]");
        pdf.Page(5, 2, "Two", "/Annots[31 0 R]");
        pdf.Object(11, "<</Type/Annot/Subtype/Link/Rect[0 0 10 10]/Dest(second)/Contents(named link)>>");
        pdf.Object(30, "<</Type/Annot/Subtype/Widget/FT/Tx/T(field1)/Rect[0 0 10 10]/P 3 0 R>>");
        pdf.Object(31, "<</Type/Annot/Subtype/Widget/FT/Tx/T(field2)/Rect[0 0 10 10]/P 5 0 R>>");
        var other = pdf.Finish();

        var result = PdfOperation.Load(Ops.Pdf(1)).MergeFile(other).UseObjectStreams(false).ToArray();
        Assert.Equal(["Page 1", "One", "Two"], Ops.Texts(result));
        var reader = new PdfReader(result, null);
        var fields = reader.Catalog.GetDict("AcroForm")!.GetArr("Fields")!;
        Assert.Equal(["field1", "field2"], fields.Items.Select(f => PdfText.Decode(((PdfDict)f.Resolve()).GetBytes("T"))));
        // The named destination of the other file became an explicit one that points to the merged page.
        var link = (PdfDict)((PdfDict)reader.Pages[1].Resolve()).GetArr("Annots")![0];
        Assert.Same(reader.Pages[2], link.GetArr("Dest")!.Items[0]);

        // Only the first page: the link to the missing page and the field of that page are not taken.
        var one = PdfOperation.Load(Ops.Pdf(1)).MergeFile(other, "1").UseObjectStreams(false).ToArray();
        var text = Ops.Latin1(one);
        Assert.DoesNotContain("(named link)", text);
        Assert.DoesNotContain("(field2)", text);
        Assert.Contains("(field1)", text);
        Assert.DoesNotContain("(Two)", text);
    }

    [Fact]
    public void Page_tree_loops_and_missing_objects_do_not_hang()
    {
        var pdf = new RawPdf();
        pdf.Object(1, "<</Type/Catalog/Pages 2 0 R/Missing 99 0 R/Far 123456789 0 R>>");
        pdf.Object(2, $"<</Type/Pages/Kids[3 0 R 2 0 R 6 0 R 98 0 R]/Count 9{RawPdf.PageTreeAttributes}>>");
        pdf.Page(3, 2, "Only");
        pdf.Object(6, "<</Type/Pages/Parent 2 0 R/Kids[2 0 R 3 0 R]/Count 2>>");
        var operation = PdfOperation.Load(pdf.Finish());
        Assert.Equal(1, operation.PageCount);
        var result = operation.UseObjectStreams(false).ToArray();
        Assert.Equal(["Only"], Ops.Texts(result));
        Assert.Contains("/Missing null", Ops.Latin1(result));
    }
}
