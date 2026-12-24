using System.Buffers.Binary;
using BlitzPdf.Fonts;
using BlitzPdf.Pdf;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Fonts;

public class FontFaceTests
{
    internal static FontFace Lato(string style) => FontFace.Load(TestFiles.Font($"Lato-{style}.ttf"));

    [Fact]
    public void Parses_lato_regular_metrics()
    {
        var f = Lato("Regular");

        Assert.Equal("Lato", f.FamilyName);
        Assert.Equal("Lato-Regular", f.PostScriptName);
        Assert.Equal(400, f.Weight);
        Assert.False(f.IsItalic);
        Assert.False(f.IsCff);
        Assert.Equal(2000, f.UnitsPerEm);
        Assert.Equal(1974, f.Ascender);
        Assert.Equal(-426, f.Descender);
        Assert.Equal(new FontBoundingBox(-1093, -537, 2685, 2157), f.BoundingBox);
        Assert.True(f.NumGlyphs > 2500);
        Assert.Equal(0, f.EmbeddingFlags & 0x2); // embedding allowed
    }

    [Theory]
    [InlineData("Bold", 700, false, "Lato-Bold")]
    [InlineData("Semibold", 600, false, "Lato-Semibold")]
    [InlineData("Italic", 400, true, "Lato-Italic")]
    [InlineData("BoldItalic", 700, true, "Lato-BoldItalic")]
    public void Parses_style_and_typographic_family(string file, int weight, bool italic, string postScript)
    {
        var f = Lato(file);
        Assert.Equal("Lato", f.FamilyName); // typographic family (name ID 16), not "Lato Semibold"
        Assert.Equal(weight, f.Weight);
        Assert.Equal(italic, f.IsItalic);
        Assert.Equal(postScript, f.PostScriptName);
    }

    [Fact]
    public void Italic_angle_is_read()
        => Assert.Equal(-7, Math.Round(Lato("Italic").ItalicAngle));

    [Fact]
    public void Maps_latin_extended_letters_and_measures_text()
    {
        var f = Lato("Regular");
        foreach (var c in "čćžšđČĆŽŠĐ")
            Assert.True(f.HasGlyph(c), $"Lato has no '{c}'");

        Assert.Equal(0, f.GetGlyphId(0x4E2D)); // '中' does not exist in Lato → .notdef

        // 'A' in Lato Regular: width 1354 units (677 per 1000 in /W).
        Assert.Equal(1354, f.GetAdvance(f.GetGlyphId('A')));
        Assert.Equal(1354 * 9.0 / 2000, f.MeasureText("A", 9), 6);
        Assert.Equal(f.MeasureText("AB", 10), f.MeasureText("A", 10) + f.MeasureText("B", 10), 9);
    }

    [Fact]
    public void Loads_font_from_ttc_collection()
    {
        var collection = TestFiles.FontCollection(
            File.ReadAllBytes(TestFiles.Font("Lato-Regular.ttf")),
            File.ReadAllBytes(TestFiles.TestFont("NotoSans-Regular.ttf")));
        var path = Path.Combine(Path.GetTempPath(), $"blitzpdf-{Guid.NewGuid():N}.ttc");
        File.WriteAllBytes(path, collection);
        try
        {
            var first = FontFace.Load(path, 0);
            var second = FontFace.Load(path, 1);
            Assert.Equal("Lato-Regular", first.PostScriptName);
            Assert.Equal("NotoSans-Regular", second.PostScriptName);
            Assert.True(second.HasGlyph('č'));
            Assert.Equal(second.PostScriptName, FontFace.Load(collection, 1).PostScriptName);
            Assert.Throws<ArgumentOutOfRangeException>(() => FontFace.Load(path, 99));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Loads_cff_opentype_font()
    {
        var f = FontFace.Load(Path.Combine(AppContext.BaseDirectory, "TestFonts", "SourceSans3-Regular.otf"));
        Assert.True(f.IsCff);
        Assert.Equal("Source Sans 3", f.FamilyName);
        Assert.True(f.HasGlyph('č'));
    }

    [Fact]
    public void Rejects_invalid_data()
    {
        Assert.Throws<FontFormatException>(() => FontFace.Load(new byte[100]));
        Assert.Throws<FontFormatException>(() => FontFace.Load("%PDF-1.7 not a font at all"u8.ToArray()));

        var truncated = File.ReadAllBytes(TestFiles.Font("Lato-Regular.ttf"))[..5000];
        Assert.Throws<FontFormatException>(() => FontFace.Load(truncated));
    }
}

public class FontLibraryTests
{
    [Theory]
    [InlineData(400, false, "Lato-Regular")]
    [InlineData(600, false, "Lato-Semibold")]
    [InlineData(700, false, "Lato-Bold")]
    [InlineData(400, true, "Lato-Italic")]
    [InlineData(700, true, "Lato-BoldItalic")]
    [InlineData(500, false, "Lato-Regular")]   // no 500 → 400 (CSS)
    [InlineData(550, false, "Lato-Semibold")]  // >500 → heavier first
    [InlineData(800, false, "Lato-Bold")]      // nothing heavier → nearest lighter
    [InlineData(300, false, "Lato-Regular")]   // nothing lighter → nearest heavier
    [InlineData(600, true, "Lato-SemiboldItalic")]
    public void Default_library_resolves_lato_styles(int weight, bool italic, string expected)
        => Assert.Equal(expected, FontLibrary.Default.Get("lato", weight, italic).PostScriptName);

    [Fact]
    public void Built_in_metadata_matches_parsed_fonts()
    {
        foreach (var (w, i) in new[] { (400, false), (400, true), (600, false), (600, true), (700, false), (700, true) })
        {
            var face = FontLibrary.Default.Get("Lato", w, i);
            Assert.Equal(w, face.Weight);
            Assert.Equal(i, face.IsItalic);
        }
    }

    [Fact]
    public void Fonts_are_cached_per_process()
        => Assert.Same(FontLibrary.Default.Get("Lato"), FontLibrary.Default.Get("Lato"));

    [Fact]
    public void Unknown_family_is_reported()
    {
        Assert.Null(FontLibrary.Default.Find("Nonexistent"));
        var e = Assert.Throws<KeyNotFoundException>(() => FontLibrary.Default.Get("Nonexistent"));
        Assert.Contains("Lato", e.Message);
    }

    [Fact]
    public void Custom_library_registers_files_and_replaces_duplicates()
    {
        var lib = new FontLibrary();
        lib.Register(TestFiles.Font("Lato-Regular.ttf"));
        var replacement = lib.Register(TestFiles.Font("Lato-Regular.ttf"));

        Assert.Equal(["Lato"], lib.Families);
        Assert.Same(replacement, lib.Get("Lato"));
        Assert.Equal("Lato-Regular", lib.Get("Lato", 700).PostScriptName); // the only one available
    }

    [Theory]
    [InlineData(400, 400, 0)]
    public void Exact_weight_has_best_rank(int candidate, int desired, int rank)
        => Assert.Equal(rank, FontLibrary.WeightRank(candidate, desired));
}

public class FontSubsetterTests
{
    private static (FontFace Face, bool[] Used) Use(string text)
    {
        var face = FontFaceTests.Lato("Regular");
        var used = new bool[face.NumGlyphs];
        used[0] = true;
        foreach (var c in text)
            used[face.GetGlyphId(c)] = true;
        return (face, used);
    }

    [Fact]
    public void Subset_keeps_glyph_ids_and_empties_unused_glyphs()
    {
        var (face, used) = Use("Hello čž");
        FontSubsetter.AddCompositeComponents(face, used);
        var subset = FontFace.Load(FontSubsetter.Subset(face, used));

        var maxUsed = Array.LastIndexOf(used, true);
        Assert.Equal(maxUsed + 1, subset.NumGlyphs);

        foreach (var c in "Hello")
        {
            var g = face.GetGlyphId(c);
            Assert.Equal(face.GlyphData(g).Length, subset.GlyphData(g).Length);
            Assert.Equal(face.GetAdvance(g), subset.GetAdvance(g));
        }

        var unused = face.GetGlyphId('Q');
        Assert.True(face.GlyphData(unused).Length > 0);
        Assert.Equal(0, subset.GlyphData(unused).Length);
    }

    [Fact]
    public void Subset_is_much_smaller_and_has_valid_checksums()
    {
        var (face, used) = Use("Online shops for everyone – čćžšđ");
        FontSubsetter.AddCompositeComponents(face, used);
        var bytes = FontSubsetter.Subset(face, used);

        Assert.True(bytes.Length < face.Data.Length / 5, $"Subset {bytes.Length} B, original {face.Data.Length} B");

        // The checksum of the whole file must be 0xB1B0AFBA (head.checkSumAdjustment).
        Assert.Equal(0xB1B0AFBAu, FontSubsetter.Checksum(bytes));

        // Checksum of every table (except 'head', where checkSumAdjustment is not counted).
        var numTables = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4));
        for (var i = 0; i < numTables; i++)
        {
            var rec = bytes.AsSpan(12 + 16 * i);
            var tag = System.Text.Encoding.ASCII.GetString(rec[..4]);
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(rec[8..]);
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(rec[12..]);
            Assert.Equal(0, offset % 4);
            if (tag == "head")
                continue;
            Assert.Equal(BinaryPrimitives.ReadUInt32BigEndian(rec[4..]), FontSubsetter.Checksum(bytes.AsSpan(offset, (length + 3) & ~3)));
        }
    }

    [Fact]
    public void Composite_glyph_components_are_included()
    {
        var face = FontFaceTests.Lato("Regular");
        ushort composite = 0;
        for (var g = 1; g < face.NumGlyphs && composite == 0; g++)
        {
            var data = face.GlyphData((ushort)g);
            if (data.Length >= 10 && BinaryPrimitives.ReadInt16BigEndian(data) < 0)
                composite = (ushort)g;
        }
        Assert.SkipWhen(composite == 0, "Lato has no composite glyphs");

        var used = new bool[face.NumGlyphs];
        used[composite] = true;
        FontSubsetter.AddCompositeComponents(face, used);

        var components = Enumerable.Range(1, face.NumGlyphs - 1).Where(g => used[g] && g != composite).ToList();
        Assert.NotEmpty(components);

        var subset = FontFace.Load(FontSubsetter.Subset(face, used));
        foreach (var c in components)
            Assert.Equal(face.GlyphData((ushort)c).Length, subset.GlyphData((ushort)c).Length);
    }
}

public class EmbeddedFontPdfTests
{
    internal const string Sample = "What it sells – čćžšđ ČĆŽŠĐ";

    internal static byte[] BuildDocument(params (FontFace Face, string Text)[] lines)
    {
        var ms = new MemoryStream();
        using (var doc = new PdfDocumentWriter(ms))
        {
            doc.Metadata.CreationDate = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            using var content = new ContentStream();
            var page = PageSize.A4.Landscape();
            Span<ushort> glyphs = stackalloc ushort[256];

            content.BeginText();
            var y = page.Height - 60;
            foreach (var (face, text) in lines)
            {
                var font = doc.GetFont(face);
                content.SetFont(font, 16);
                content.SetTextPosition(40, y);
                content.ShowGlyphs(glyphs[..font.Encode(text, glyphs)]);
                y -= 30;
            }
            content.EndText();

            doc.AddPage(page.Width, page.Height, content);
            doc.Close();
        }
        return ms.ToArray();
    }

    private static readonly string[] Styles = ["Regular", "Bold", "Semibold", "Italic"];

    private static byte[] FourStyles() =>
        BuildDocument(Styles.Select(s => (FontFaceTests.Lato(s), $"{s}: {Sample}")).ToArray());

    [Fact]
    public void Text_in_all_four_styles_extracts_exactly()
    {
        var text = PdfRasterizer.PageText(FourStyles(), 0);
        foreach (var style in Styles)
            Assert.Contains($"{style}: {Sample}", text);
    }

    [Fact]
    public void Fonts_are_embedded_as_type0_cid_subsets()
    {
        var s = PdfStructure.Parse(FourStyles());

        var type0 = s.FindObjects("/Subtype/Type0").ToList();
        Assert.Equal(4, type0.Count);
        foreach (var t in type0)
        {
            var dict = s.DictionaryOf(t);
            Assert.Matches(@"/BaseFont/[A-Z]{6}\+Lato-", dict);
            Assert.Contains("/Encoding/Identity-H", dict);
            Assert.Contains("/ToUnicode", dict);
        }

        var cid = s.FindObjects("/Subtype/CIDFontType2").ToList();
        Assert.Equal(4, cid.Count);
        Assert.All(cid, c => Assert.Contains("/CIDToGIDMap/Identity", s.DictionaryOf(c)));

        var fontFiles = s.FindObjects("/Length1").ToList();
        Assert.Equal(4, fontFiles.Count);
        foreach (var f in fontFiles)
        {
            var compressed = int.Parse(System.Text.RegularExpressions.Regex.Match(s.DictionaryOf(f), @"/Length (\d+)").Groups[1].Value);
            Assert.True(compressed < 20 * 1024, $"Font file {f} has {compressed} B (target < 20 KB).");
            var decoded = FontFace.Load(s.StreamData(f)); // the subset is a valid font
            Assert.True(decoded.NumGlyphs > 0);
        }
    }

    [Fact]
    public void Descriptor_metrics_come_from_the_font()
    {
        var s = PdfStructure.Parse(BuildDocument((FontFaceTests.Lato("Regular"), "x")));
        var d = s.DictionaryOf(s.FindObjects("/Type/FontDescriptor").Single());

        Assert.Contains("/FontBBox[-546.5 -268.5 1342.5 1078.5]", d);
        Assert.Contains("/Ascent 987", d);
        Assert.Contains("/Descent -213", d);
        Assert.Contains("/ItalicAngle 0", d);
    }

    [Fact]
    public void Text_renders_visible_glyphs()
    {
        var page = PdfRasterizer.Render(FourStyles(), 0);
        Assert.True(page.InkRatio() > 0.005, $"Too little rendered text ({page.InkRatio():P3}).");
    }

    [Fact]
    public void Missing_glyphs_fall_back_to_notdef_without_breaking_document()
    {
        var face = FontFaceTests.Lato("Regular");
        var pdf = BuildDocument((face, "Hello 中文 😀 world"));

        // The document is valid and the text before the missing characters is readable.
        PdfStructure.Parse(pdf);
        Assert.StartsWith("Hello ", PdfRasterizer.PageText(pdf, 0));
        Assert.True(PdfRasterizer.Render(pdf, 0).InkRatio() > 0);

        // Note: PDFium (Docnet) truncates the extracted text by the number of .notdef glyphs, so
        // "world" is not checked. Fallback fonts avoid .notdef in practice.
        Span<ushort> glyphs = stackalloc ushort[32];
        using var doc = new PdfDocumentWriter(new MemoryStream());
        var count = doc.GetFont(face).Encode("a中😀b", glyphs);
        Assert.Equal(4, count); // surrogate pair = one glyph
        Assert.Equal([face.GetGlyphId('a'), 0, 0, face.GetGlyphId('b')], glyphs[..count].ToArray());
    }

    [Fact]
    public void Same_face_is_embedded_once_per_document()
    {
        var face = FontFaceTests.Lato("Regular");
        var s = PdfStructure.Parse(BuildDocument((face, "First line"), (face, "Second line")));
        Assert.Single(s.FindObjects("/Subtype/Type0"));
    }

    [Fact]
    public void Output_is_deterministic()
        => Assert.Equal(FourStyles(), FourStyles());

    [Fact]
    public void Third_party_truetype_font_embeds_and_extracts()
    {
        var pdf = BuildDocument((FontFace.Load(TestFiles.TestFont("NotoSans-Regular.ttf")), Sample));
        Assert.Contains(Sample, PdfRasterizer.PageText(pdf, 0));
    }

    [Fact]
    public void Cff_font_is_embedded_whole_and_extracts()
    {
        var otf = FontFace.Load(Path.Combine(AppContext.BaseDirectory, "TestFonts", "SourceSans3-Regular.otf"));
        var pdf = BuildDocument((otf, Sample));

        var s = PdfStructure.Parse(pdf);
        Assert.Contains("/FontFile3", s.DictionaryOf(s.FindObjects("/Type/FontDescriptor").Single()));
        Assert.Contains(Sample, PdfRasterizer.PageText(pdf, 0));
        Assert.True(PdfRasterizer.Render(pdf, 0).InkRatio() > 0.001);
    }
}
