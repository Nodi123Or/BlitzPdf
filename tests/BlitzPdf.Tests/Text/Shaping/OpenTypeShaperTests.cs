using BlitzPdf.Fonts;
using BlitzPdf.Tests.Fonts;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text.Shaping;

namespace BlitzPdf.Tests.Text.Shaping;

/// <summary>Shaping with the fonts bundled in the repository (Lato, Noto Sans, Source Sans 3).</summary>
public class OpenTypeShaperTests
{
    private static readonly FontFace Lato = FontFaceTests.Lato("Regular");
    private static readonly FontFace Noto = FontFace.Load(TestFiles.TestFont("NotoSans-Regular.ttf"));
    private static readonly FontFace SourceSans = FontFace.Load(TestFiles.TestFont("SourceSans3-Regular.otf"));

    internal static GlyphBuffer Shape(FontFace face, string text, ScriptTag script, bool rightToLeft = false,
        FontFeatureSet? features = null)
    {
        var buffer = new GlyphBuffer();
        OpenTypeShaper.Shape(face, text.AsSpan(), script, rightToLeft, features, buffer);
        return buffer;
    }

    internal static ushort[] Glyphs(GlyphBuffer b) => b.Glyphs.AsSpan(0, b.Count).ToArray();

    internal static int[] Clusters(GlyphBuffer b) => b.Clusters.AsSpan(0, b.Count).ToArray();

    private static ushort[] Cmap(FontFace face, string text) => text.EnumerateRunes().Select(r => face.GetGlyphId(r.Value)).ToArray();

    private static FontFeatureSet Features(string tag, int value = 1) => FontFeatureSet.Create((tag, value));

    [Fact]
    public void Lato_fi_becomes_one_ligature_glyph()
    {
        var b = Shape(Lato, "fi", ScriptTag.Latin);
        Assert.Equal(1, b.Count);
        Assert.NotEqual(Lato.GetGlyphId('f'), b.Glyphs[0]);
        Assert.NotEqual(Lato.GetGlyphId('i'), b.Glyphs[0]);
        Assert.Equal(Lato.GetGlyphId(0xFB01), b.Glyphs[0]); // the font also maps U+FB01 to the ligature
        Assert.Equal(0, b.Clusters[0]);
        Assert.Equal(Lato.GetAdvance(b.Glyphs[0]), b.XAdvances[0]);

        // In running text: clusters keep pointing at the first character of each ligature.
        b = Shape(Lato, "a fine flat", ScriptTag.Latin);
        Assert.Equal(9, b.Count);
        Assert.Equal([0, 1, 2, 4, 5, 6, 7, 9, 10], Clusters(b));
        Assert.Equal(Lato.GetGlyphId(0xFB01), b.Glyphs[2]);
        Assert.DoesNotContain(b.Glyphs[6], Cmap(Lato, "fl")); // the fl ligature
    }

    [Fact]
    public void Ligatures_can_be_switched_off()
    {
        var b = Shape(Lato, "fi", ScriptTag.Latin, features: Features(BlitzPdf.FontFeatures.StandardLigatures, 0));
        Assert.Equal(Cmap(Lato, "fi"), Glyphs(b));
        Assert.Equal([0, 1], Clusters(b));

        // Zero-width non-joiner between the letters also prevents the ligature; the ZWNJ itself becomes invisible.
        b = Shape(Lato, "f\u200Ci", ScriptTag.Latin);
        Assert.Equal(3, b.Count);
        Assert.Equal(Lato.GetGlyphId('f'), b.Glyphs[0]);
        Assert.Equal(Lato.GetGlyphId('i'), b.Glyphs[2]);
        Assert.Equal(0, b.XAdvances[1]);
    }

    [Fact]
    public void Kerning_matches_the_pair_kerning_of_the_font_and_can_be_switched_off()
    {
        foreach (var face in new[] { Lato, Noto, SourceSans })
        {
            const string Text = "AVATAR To, Wo. LT";
            var glyphs = Cmap(face, Text);
            var b = Shape(face, Text, ScriptTag.Latin);
            Assert.Equal(glyphs, Glyphs(b));
            var kerned = false;
            for (var i = 0; i < glyphs.Length; i++)
            {
                var kern = i + 1 < glyphs.Length ? face.GetKerning(glyphs[i], glyphs[i + 1]) : 0;
                kerned |= kern != 0;
                Assert.Equal(face.GetAdvance(glyphs[i]) + kern, b.XAdvances[i]);
                Assert.Equal(0, b.XOffsets[i]);
                Assert.Equal(0, b.YOffsets[i]);
            }
            Assert.True(kerned);

            b = Shape(face, Text, ScriptTag.Latin, features: Features(BlitzPdf.FontFeatures.Kerning, 0));
            for (var i = 0; i < glyphs.Length; i++)
                Assert.Equal(face.GetAdvance(glyphs[i]), b.XAdvances[i]);
        }
    }

    [Fact]
    public void Combining_mark_composes_with_its_base_when_the_font_has_the_precomposed_glyph()
    {
        var b = Shape(Noto, "e\u0301", ScriptTag.Latin);
        Assert.Equal([Noto.GetGlyphId(0x00E9)], Glyphs(b));
        Assert.Equal(0, b.Clusters[0]);

        // Marks in non-canonical order: a + acute + dot below = U+1EA1 (a with dot below) + acute.
        b = Shape(Noto, "a\u0301\u0323", ScriptTag.Latin);
        Assert.Equal(2, b.Count);
        Assert.Equal(Noto.GetGlyphId(0x1EA1), b.Glyphs[0]);
        Assert.True(b.IsMark(1));

        // A precomposed character the font lacks is decomposed (Lato has no x with acute; nothing has).
        b = Shape(Lato, "\u1E8D", ScriptTag.Latin); // x with diaeresis
        if (Lato.GetGlyphId(0x1E8D) == 0 && Lato.GetGlyphId(0x0308) != 0)
            Assert.Equal([Lato.GetGlyphId('x'), Lato.GetGlyphId(0x0308)], Glyphs(b));
    }

    [Fact]
    public void Combining_acute_is_attached_to_its_base_with_gpos_mark_positioning()
    {
        // No precomposed x-acute exists, so the mark must be positioned over the x by the 'mark' feature.
        var b = Shape(Noto, "x\u0301", ScriptTag.Latin);
        Assert.Equal(Cmap(Noto, "x\u0301"), Glyphs(b));
        Assert.False(b.IsMark(0));
        Assert.True(b.IsMark(1));
        Assert.Equal(Noto.GetAdvance(b.Glyphs[0]), b.XAdvances[0]);
        Assert.Equal(0, b.XAdvances[1]);
        Assert.NotEqual(0, b.XOffsets[1]);
        // The offset is relative to the pen position after the base, so it points back over the base.
        var markX = b.XAdvances[0] + b.XOffsets[1];
        Assert.InRange(markX, 0, b.XAdvances[0] * 2);

        // On a capital the same mark sits higher or further right than on the lower-case letter.
        var upper = Shape(Noto, "X\u0301", ScriptTag.Latin);
        Assert.True(upper.YOffsets[1] != b.YOffsets[1] || upper.XOffsets[1] != b.XOffsets[1] || upper.Glyphs[1] != b.Glyphs[1]);

        // Two stacked marks: the second attaches to the first (mark-to-mark), so it is positioned differently.
        var two = Shape(Noto, "x\u0301\u0301", ScriptTag.Latin);
        Assert.Equal(3, two.Count);
        Assert.True(two.YOffsets[2] > two.YOffsets[1]);
        Assert.Equal(0, two.XAdvances[2]);
    }

    [Fact]
    public void User_features_substitute_glyphs()
    {
        // Small capitals: lower-case letters change, capitals do not.
        var plain = Shape(SourceSans, "Abc", ScriptTag.Latin);
        var smcp = Shape(SourceSans, "Abc", ScriptTag.Latin, features: Features(BlitzPdf.FontFeatures.SmallCapitals));
        Assert.Equal(plain.Glyphs[0], smcp.Glyphs[0]);
        Assert.NotEqual(plain.Glyphs[1], smcp.Glyphs[1]);
        Assert.NotEqual(plain.Glyphs[2], smcp.Glyphs[2]);
        Assert.Equal(SourceSans.GetAdvance(smcp.Glyphs[1]), smcp.XAdvances[1] - SourceSans.GetKerning(smcp.Glyphs[1], smcp.Glyphs[2]));

        // Fractions: 1/2 becomes numerator, fraction slash, denominator.
        var frac = Shape(SourceSans, "1/2", ScriptTag.Latin, features: Features(BlitzPdf.FontFeatures.Fractions));
        Assert.Equal(3, frac.Count);
        var digits = Cmap(SourceSans, "1/2");
        for (var i = 0; i < 3; i++)
            Assert.NotEqual(digits[i], frac.Glyphs[i]);
        Assert.NotEqual(frac.Glyphs[0], Shape(SourceSans, "2/1", ScriptTag.Latin, features: Features("frac")).Glyphs[2]); // numr != dnom

        foreach (var (tag, text) in new[]
                 {
                     (BlitzPdf.FontFeatures.Superscript, "x2"), (BlitzPdf.FontFeatures.OldstyleFigures, "123"),
                     (BlitzPdf.FontFeatures.StylisticSet2, "agl"), (BlitzPdf.FontFeatures.SlashedZero, "0"),
                     (BlitzPdf.FontFeatures.SmallCapitalsFromCapitals, "ABC"),
                 })
        {
            var b = Shape(SourceSans, text, ScriptTag.Latin, features: Features(tag));
            Assert.True(SourceSans.Layout.HasFeature(tag), tag);
            Assert.Equal(text.Length, b.Count);
            var cmap = Cmap(SourceSans, text);
            for (var i = 0; i < b.Count; i++)
                Assert.True(cmap[i] != b.Glyphs[i], $"{tag}: glyph {i} of \"{text}\" unchanged");
        }

        // A feature the font does not have changes nothing.
        Assert.False(Lato.Layout.HasFeature("zzzz"));
        Assert.Equal(Glyphs(Shape(Lato, "office", ScriptTag.Latin)), Glyphs(Shape(Lato, "office", ScriptTag.Latin, features: Features("zzzz"))));
    }

    [Fact]
    public void Feature_sets_compare_by_content()
    {
        var a = FontFeatureSet.Create(("smcp", 1), ("liga", 0));
        var b = FontFeatureSet.Default.With("liga", 0).With("smcp");
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, FontFeatureSet.Default);
        Assert.NotEqual(a, a.With("smcp", 0));
        Assert.Equal(a, a.With("smcp", 2).With("smcp", 1));
        Assert.Throws<ArgumentException>(() => FontFeatureSet.Default.With("toolong"));

        // Equal feature sets share one cached plan.
        Assert.Same(Lato.Layout.GetPlan(ScriptTag.Latin, false, a), Lato.Layout.GetPlan(ScriptTag.Latin, false, b));
        Assert.Same(Lato.Layout.GetPlan(ScriptTag.Latin, false), Lato.Layout.GetPlan(ScriptTag.Latin, false, FontFeatureSet.Default));
        Assert.NotSame(Lato.Layout.GetPlan(ScriptTag.Latin, false), Lato.Layout.GetPlan(ScriptTag.Latin, false, a));
    }

    [Fact]
    public void Fast_path_queries()
    {
        Assert.False(Lato.NeedsComplexShaping(ScriptTag.Latin));
        Assert.False(Lato.NeedsComplexShaping(ScriptTag.Cyrillic));
        Assert.True(Lato.NeedsComplexShaping(ScriptTag.Arabic));
        Assert.True(Lato.NeedsComplexShaping(ScriptTag.Devanagari));
        Assert.True(Lato.HasSubstitutionFeatures(ScriptTag.Latin)); // liga

        var plan = Lato.Layout.GetPlan(ScriptTag.Latin, rightToLeft: false);
        Assert.False(plan.IsComplex);
        Assert.True(plan.HasSubstitutions);
        Assert.True(plan.KerningEnabled);
        Assert.True(plan.RequiresEngine(Lato.GetGlyphId('f'))); // starts the fi/fl ligatures
        Assert.False(plan.RequiresEngine(Lato.GetGlyphId('a')));
        Assert.False(plan.RequiresEngine(Lato.GetGlyphId(' ')));
        Assert.False(plan.RequiresEngine(Lato.GetGlyphId('A'))); // kerned only
        Assert.True(plan.RequiresEngine(Lato.GetGlyphId(0x0301))); // a combining mark is positioned by 'mark'

        // The promise behind RequiresEngine: where it is false for every glyph, cmap + advances + pair kerning is
        // exactly what the shaper produces (the soft hyphen is left out: default ignorables are hidden by the shaper).
        foreach (var face in new[] { Lato, Noto, SourceSans })
        {
            plan = face.Layout.GetPlan(ScriptTag.Latin, false);
            var simple = string.Concat(Enumerable.Range(0x20, 0x250).Where(c => c is < 0x7F or > 0xA0 and not 0xAD)
                .Where(c => face.GetGlyphId(c) != 0 && !plan.RequiresEngine(face.GetGlyphId(c))).Select(c => (char)c));
            Assert.True(simple.Length > 40, face.ToString());
            var random = new Random(7);
            var text = string.Concat(Enumerable.Range(0, 2000).Select(_ => simple[random.Next(simple.Length)]));
            var b = Shape(face, text, ScriptTag.Latin);
            Assert.Equal(text.Length, b.Count);
            for (var i = 0; i < b.Count; i++)
            {
                var glyph = face.GetGlyphId(text[i]);
                Assert.Equal(glyph, b.Glyphs[i]);
                var kern = i + 1 < b.Count ? face.GetKerning(glyph, face.GetGlyphId(text[i + 1])) : 0;
                Assert.True(face.GetAdvance(glyph) + kern == b.XAdvances[i],
                    $"{face}: U+{(int)text[i]:X4} before U+{(i + 1 < b.Count ? text[i + 1] : 0):X4}: {face.GetAdvance(glyph)} + {kern} != {b.XAdvances[i]}");
                Assert.Equal(0, b.XOffsets[i] | b.YOffsets[i]);
            }
        }
    }

    [Fact]
    public void Shaping_does_not_allocate_once_the_plan_and_buffer_are_warm()
    {
        var text = "The quick brown fox jumps over the lazy dog; office waffle AVATAR To. e\u0301 x\u0301".ToCharArray();
        // On .NET 8, code that the JIT has not optimized yet allocates 64 bytes whenever it reads a constant table of
        // numbers (RuntimeHelpers.CreateSpan). Only the marks need such tables, and optimizing can take long here.
        if (Environment.Version.Major == 8)
            text = text.Where(c => c < 128).ToArray();
        var codePoints = text.Select(c => (int)c).ToArray();
        var buffer = new GlyphBuffer();
        var plan = Lato.Layout.GetPlan(ScriptTag.Latin, false);
        for (var i = 0; i < 20; i++)
            OpenTypeShaper.Shape(plan, codePoints, buffer);

        // The smallest of a few rounds: a real per-call allocation shows up in every round.
        var perCall = long.MaxValue;
        var viaFace = long.MaxValue;
        for (var round = 0; round < 5; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
                OpenTypeShaper.Shape(plan, codePoints, buffer);
            perCall = Math.Min(perCall, (GC.GetAllocatedBytesForCurrentThread() - before) / 100);

            // Looking the plan up by font, script and features does not allocate either.
            before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
                OpenTypeShaper.Shape(Lato, codePoints, ScriptTag.Latin, false, null, buffer);
            viaFace = Math.Min(viaFace, (GC.GetAllocatedBytesForCurrentThread() - before) / 100);
        }
        Assert.Equal(0, perCall);
        Assert.Equal(0, viaFace);
    }

    [Fact]
    public void Clusters_of_utf16_text_are_char_indices()
    {
        var b = Shape(Noto, "a\U0001D49C" + "b", ScriptTag.Latin); // a, MATHEMATICAL SCRIPT CAPITAL A (surrogate pair), b
        Assert.Equal(3, b.Count);
        Assert.Equal([0, 1, 3], Clusters(b));
        Assert.Equal(0x1D49C, b.CodePoints[1]);
    }

    [Fact]
    public void Right_to_left_runs_mirror_brackets_and_stay_in_logical_order()
    {
        var b = Shape(Noto, "(a]", ScriptTag.Latin, rightToLeft: true);
        Assert.Equal([Noto.GetGlyphId(')'), Noto.GetGlyphId('a'), Noto.GetGlyphId('[')], Glyphs(b));
        Assert.Equal([0, 1, 2], Clusters(b));

        b = Shape(Noto, "(a]", ScriptTag.Latin, rightToLeft: false);
        Assert.Equal(Cmap(Noto, "(a]"), Glyphs(b));
    }

    [Fact]
    public void Default_ignorable_characters_are_invisible_and_missing_glyphs_are_notdef()
    {
        var b = Shape(Lato, "a\u00ADb\u200Bc", ScriptTag.Latin); // soft hyphen, zero width space
        Assert.Equal(5, b.Count);
        Assert.Equal(0, b.XAdvances[1]);
        Assert.Equal(0, b.XAdvances[3]);
        Assert.Equal(Lato.GetGlyphId(' '), b.Glyphs[1]);

        b = Shape(Lato, "a\u4E2Db", ScriptTag.Latin);
        Assert.Equal(new ushort[] { Lato.GetGlyphId('a'), 0, Lato.GetGlyphId('b') }, Glyphs(b));
        Assert.Equal(Lato.GetAdvance(0), b.XAdvances[1]);

        b = Shape(Lato, "", ScriptTag.Latin);
        Assert.Equal(0, b.Count);
    }

    [Fact]
    public void Font_without_layout_tables_falls_back_to_cmap_and_advances()
    {
        var subset = FontFace.Load(FontSubsetter.Subset(Lato, Enumerable.Repeat(true, 200).ToArray()));
        Assert.False(subset.Layout.HasSubstitutions);
        Assert.False(subset.HasSubstitutionFeatures(ScriptTag.Latin));
        const string Text = "!\"#$%&";
        var b = Shape(subset, Text, ScriptTag.Latin);
        Assert.Equal(Cmap(subset, Text), Glyphs(b));
        for (var i = 0; i < b.Count; i++)
            Assert.Equal(subset.GetAdvance(b.Glyphs[i]), b.XAdvances[i]);
    }

    [Fact]
    public void Damaged_layout_tables_never_throw_or_hang()
    {
        var text = "The office waffle AVATAR To. e\u0301 x\u0301\u0323 fi fl ffi 1/2".AsSpan();
        var buffer = new GlyphBuffer();
        var random = new Random(12345);
        foreach (var file in new[] { TestFiles.Font("Lato-Regular.ttf"), TestFiles.TestFont("NotoSans-Regular.ttf"), TestFiles.TestFont("SourceSans3-Regular.otf") })
        {
            var original = File.ReadAllBytes(file);
            // The table directory: tag, checksum, offset, length per table.
            var tables = new List<(int Offset, int Length)>();
            int numTables = original[4] << 8 | original[5];
            for (var t = 0; t < numTables; t++)
            {
                var record = original.AsSpan(12 + t * 16, 16);
                var tag = System.Text.Encoding.ASCII.GetString(record[..4]);
                if (tag is "GSUB" or "GPOS" or "GDEF")
                    tables.Add((System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(record[8..]),
                        System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(record[12..])));
            }
            Assert.NotEmpty(tables);

            for (var round = 0; round < 150; round++)
            {
                var data = (byte[])original.Clone();
                var mutations = 1 + random.Next(12);
                for (var m = 0; m < mutations; m++)
                {
                    var (offset, length) = tables[random.Next(tables.Count)];
                    // Mostly near the start of the table, where the headers and lookup lists are.
                    var at = offset + (random.Next(3) == 0 ? random.Next(length) : random.Next(Math.Min(length, 2048)));
                    data[at] = (byte)random.Next(256);
                }

                FontFace face;
                try
                {
                    face = FontFace.Load(data);
                }
                catch (FontFormatException)
                {
                    continue;
                }

                foreach (var features in new[] { null, FontFeatureSet.Create(("smcp", 1), ("frac", 1), ("onum", 1)) })
                {
                    OpenTypeShaper.Shape(face, text, ScriptTag.Latin, false, features, buffer);
                    Assert.InRange(buffer.Count, 1, text.Length * 8);
                    OpenTypeShaper.Shape(face, text, ScriptTag.Arabic, true, features, buffer);
                    OpenTypeShaper.Shape(face, text, ScriptTag.Devanagari, false, features, buffer);
                }
                _ = face.HasSubstitutionFeatures(ScriptTag.Latin);
            }
        }
    }

    [Fact]
    public void Armenian_ligature()
    {
        var armenian = FontFace.Load(TestFiles.TestFont("NotoSansArmenian-Regular.ttf"));
        Assert.False(armenian.NeedsComplexShaping(ScriptTag.Parse("armn")));
        // MEN + NOW has a standard ligature (U+FB13) in Armenian fonts.
        var b = Shape(armenian, "\u0574\u0576", ScriptTag.Parse("armn"));
        Assert.SkipWhen(armenian.GetGlyphId(0xFB13) == 0, "font has no men-now ligature");
        Assert.Equal([armenian.GetGlyphId(0xFB13)], Glyphs(b));
    }

    [Fact]
    public void Public_feature_tag_constants()
    {
        Assert.Equal("liga", BlitzPdf.FontFeatures.StandardLigatures);
        Assert.Equal("kern", BlitzPdf.FontFeatures.Kerning);
        Assert.Equal("smcp", BlitzPdf.FontFeatures.SmallCapitals);
        Assert.Equal("tnum", BlitzPdf.FontFeatures.TabularFigures);
        Assert.Equal("ss01", BlitzPdf.FontFeatures.StylisticSet1);
        Assert.Equal("ss20", BlitzPdf.FontFeatures.StylisticSet20);
        Assert.Equal("cv07", BlitzPdf.FontFeatures.CharacterVariant(7));
        Assert.Equal("cv99", BlitzPdf.FontFeatures.CharacterVariant(99));
        Assert.Throws<ArgumentOutOfRangeException>(() => BlitzPdf.FontFeatures.CharacterVariant(0));

        // Every constant is a valid four-character OpenType tag, and no tag is listed twice.
        var tags = typeof(BlitzPdf.FontFeatures).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToArray();
        Assert.True(tags.Length > 100);
        Assert.All(tags, t => Assert.Matches("^[a-z0-9]{4}$", t));
        Assert.Equal(tags.Length, tags.Distinct().Count());
    }
}
