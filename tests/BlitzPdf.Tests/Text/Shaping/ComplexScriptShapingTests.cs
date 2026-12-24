using BlitzPdf.Fonts;
using BlitzPdf.Text.Shaping;
using static BlitzPdf.Tests.Text.Shaping.OpenTypeShaperTests;

namespace BlitzPdf.Tests.Text.Shaping;

/// <summary>
/// Arabic, Hebrew, Indic and Thai shaping. No font for these scripts is bundled with the repository, so the tests use
/// fonts installed with Windows and are skipped where a font is missing. Expectations are written against the font's own
/// cmap (presentation forms) or as structural facts, not as glyph numbers, so that they hold across font versions.
/// </summary>
public class ComplexScriptShapingTests
{
    private const string Beh = "\u0628", Lam = "\u0644", Alef = "\u0627", Fatha = "\u064E", Shadda = "\u0651", Damma = "\u064F";
    private const string Ka = "\u0915", Ra = "\u0930", Ssa = "\u0937", Ta = "\u0924", Virama = "\u094D", MatraI = "\u093F";

    private static FontFace? SystemFont(string file, int index = 0)
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (string.IsNullOrEmpty(folder))
            return null;
        var path = Path.Combine(folder, file);
        return File.Exists(path) ? FontFace.Load(path, index) : null;
    }

    /// <summary>The first installed font of the list that has a glyph for the probe character.</summary>
    private static FontFace Require(int probe, params string[] files)
    {
        foreach (var file in files)
        {
            var face = SystemFont(file);
            if (face is not null && face.GetGlyphId(probe) != 0)
                return face;
        }
        Assert.Skip($"None of the fonts {string.Join(", ", files)} is installed.");
        return null!;
    }

    private static FontFace ArabicFont() => Require(0xFE91, "tahoma.ttf", "times.ttf", "arial.ttf");

    private static FontFace DevanagariFont() => Require(0x0915, "Nirmala.ttc", "Nirmala.ttf", "mangal.ttf");

    // ----- Arabic ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Arabic_letters_take_initial_medial_and_final_forms()
    {
        var face = ArabicFont();
        var isolated = face.GetGlyphId(0x0628);

        var b = Shape(face, Beh + Beh + Beh, ScriptTag.Arabic, rightToLeft: true);
        Assert.Equal(3, b.Count);
        Assert.Equal([0, 1, 2], Clusters(b)); // logical order
        Assert.All(Glyphs(b), g => Assert.NotEqual(isolated, g));
        Assert.Equal(3, Glyphs(b).Distinct().Count());
        // The font maps the Unicode presentation forms to the same glyphs.
        Assert.Equal(face.GetGlyphId(0xFE91), b.Glyphs[0]); // initial
        Assert.Equal(face.GetGlyphId(0xFE92), b.Glyphs[1]); // medial
        Assert.Equal(face.GetGlyphId(0xFE90), b.Glyphs[2]); // final

        // Alone, or separated by a space, the letter keeps its isolated form.
        b = Shape(face, Beh + " " + Beh, ScriptTag.Arabic, rightToLeft: true);
        Assert.Equal(new[] { isolated, face.GetGlyphId(' '), isolated }, Glyphs(b));

        // ALEF joins only to the letter before it: beh-alef-beh = initial, final, isolated.
        b = Shape(face, Beh + Alef + Beh, ScriptTag.Arabic, rightToLeft: true);
        Assert.Equal(new[] { face.GetGlyphId(0xFE91), face.GetGlyphId(0xFE8E), isolated }, Glyphs(b));

        // Zero width joiner / non-joiner force and break the connection.
        b = Shape(face, Beh + "\u200D", ScriptTag.Arabic, rightToLeft: true);
        Assert.Equal(face.GetGlyphId(0xFE91), b.Glyphs[0]);
        b = Shape(face, Beh + "\u200C" + Beh, ScriptTag.Arabic, rightToLeft: true);
        Assert.Equal(isolated, b.Glyphs[0]);
        Assert.Equal(isolated, b.Glyphs[2]);

        // Marks are transparent to joining.
        b = Shape(face, Beh + Fatha + Beh, ScriptTag.Arabic, rightToLeft: true);
        Assert.Equal(face.GetGlyphId(0xFE91), b.Glyphs[0]);
        Assert.Equal(face.GetGlyphId(0xFE90), b.Glyphs[2]);
    }

    [Fact]
    public void Arabic_lam_alef_forms_the_mandatory_ligature()
    {
        var face = ArabicFont();
        var b = Shape(face, Lam + Alef, ScriptTag.Arabic, rightToLeft: true);
        Assert.Equal([face.GetGlyphId(0xFEFB)], Glyphs(b));
        Assert.Equal(0, b.Clusters[0]);

        // After a joining letter: the final form of the ligature; the cluster covers both characters.
        b = Shape(face, Beh + Lam + Alef + Beh, ScriptTag.Arabic, rightToLeft: true);
        Assert.Equal(new[] { face.GetGlyphId(0xFE91), face.GetGlyphId(0xFEFC), face.GetGlyphId(0x0628) }, Glyphs(b));
        Assert.Equal([0, 1, 3], Clusters(b));
    }

    [Fact]
    public void Arabic_harakat_are_positioned_on_their_base()
    {
        var face = ArabicFont();
        var b = Shape(face, Beh + Fatha + Beh + Shadda + Damma, ScriptTag.Arabic, rightToLeft: true);
        Assert.True(b.Count is 4 or 5); // shadda + damma may form one glyph
        Assert.False(b.IsMark(0));
        Assert.True(b.IsMark(1));
        Assert.Equal(0, b.XAdvances[1]);
        Assert.True(b.XOffsets[1] != 0 || b.YOffsets[1] != 0, "fatha was not positioned");
        for (var i = 3; i < b.Count; i++)
        {
            Assert.True(b.IsMark(i));
            Assert.Equal(0, b.XAdvances[i]);
            Assert.True(b.XOffsets[i] != 0 || b.YOffsets[i] != 0, "mark was not positioned");
        }

        // The same mark on different letters gets different offsets (anchors are per base glyph).
        var onAlef = Shape(face, Alef + Fatha, ScriptTag.Arabic, rightToLeft: true);
        var onBeh = Shape(face, Beh + Fatha, ScriptTag.Arabic, rightToLeft: true);
        Assert.NotEqual((onAlef.XOffsets[1], onAlef.YOffsets[1]), (onBeh.XOffsets[1], onBeh.YOffsets[1]));
    }

    [Fact]
    public void Arabic_marks_on_a_ligature_attach_to_their_own_component()
    {
        var face = ArabicFont();
        // lam + fatha + alef + fatha: one ligature with a fatha on each half.
        var b = Shape(face, Lam + Fatha + Alef + Fatha, ScriptTag.Arabic, rightToLeft: true);
        Assert.Equal(3, b.Count);
        Assert.Equal(face.GetGlyphId(0xFEFB), b.Glyphs[0]);
        Assert.True(b.IsMark(1) && b.IsMark(2));
        Assert.Equal(b.Glyphs[1], b.Glyphs[2]);
        // The lam is the right half of the ligature, the alef the left half: the two marks must not coincide, and the
        // mark of the lam (first in logical order) is further right.
        Assert.True(b.XOffsets[1] > b.XOffsets[2], $"{b.XOffsets[1]} vs {b.XOffsets[2]}");
    }

    [Fact]
    public void Arabic_run_mirrors_brackets()
    {
        var face = ArabicFont();
        var b = Shape(face, "(" + Beh + ")", ScriptTag.Arabic, rightToLeft: true);
        Assert.Equal(new[] { face.GetGlyphId(')'), face.GetGlyphId(0x0628), face.GetGlyphId('(') }, Glyphs(b));
    }

    [Fact]
    public void Arabic_plan_is_complex()
    {
        var face = ArabicFont();
        Assert.True(face.NeedsComplexShaping(ScriptTag.Arabic));
        Assert.True(face.HasSubstitutionFeatures(ScriptTag.Arabic));
        Assert.True(face.Layout.GetPlan(ScriptTag.Arabic, true).IsComplex);
        Assert.True(face.Layout.HasFeature("init"));
    }

    // ----- Hebrew ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Hebrew_points_are_positioned_or_composed()
    {
        var face = Require(0x05D0, "arial.ttf", "times.ttf", "tahoma.ttf");
        // bet + dagesh + patah
        var b = Shape(face, "\u05D1\u05BC\u05B7", ScriptTag.Hebrew, rightToLeft: true);
        Assert.InRange(b.Count, 2, 3);
        if (b.Count == 2)
            Assert.Equal(face.GetGlyphId(0xFB31), b.Glyphs[0]); // composed to BET WITH DAGESH
        for (var i = 1; i < b.Count; i++)
        {
            Assert.True(b.IsMark(i));
            Assert.Equal(0, b.XAdvances[i]);
        }
        Assert.True(b.XOffsets[b.Count - 1] != 0 || b.YOffsets[b.Count - 1] != 0, "patah was not positioned");
    }

    // ----- Devanagari -----------------------------------------------------------------------------------------------

    [Fact]
    public void Devanagari_i_matra_is_reordered_before_the_base()
    {
        var face = DevanagariFont();
        var b = Shape(face, Ka + MatraI, ScriptTag.Devanagari);
        Assert.Equal(2, b.Count);
        Assert.Equal(face.GetGlyphId(0x0915), b.Glyphs[1]);
        Assert.NotEqual(face.GetGlyphId(0x0915), b.Glyphs[0]); // the matra (possibly a width variant of it)
        Assert.True(b.XAdvances[0] > 0);
        Assert.Equal([0, 0], Clusters(b)); // one syllable, one cluster

        // Before the whole conjunct: ta + virama + ka + i = matra, conjunct (or half ta + ka).
        b = Shape(face, Ta + Virama + Ka + MatraI, ScriptTag.Devanagari);
        var plain = Shape(face, Ta + Virama + Ka, ScriptTag.Devanagari);
        Assert.Equal(plain.Count + 1, b.Count);
        Assert.Equal(Glyphs(plain), Glyphs(b)[1..]);

        // Two syllables: each matra moves only within its own syllable.
        b = Shape(face, Ka + MatraI + Ka + MatraI, ScriptTag.Devanagari);
        Assert.Equal(4, b.Count);
        Assert.Equal(b.Glyphs[0], b.Glyphs[2]);
        Assert.Equal(face.GetGlyphId(0x0915), b.Glyphs[1]);
        Assert.Equal(face.GetGlyphId(0x0915), b.Glyphs[3]);
        Assert.Equal([0, 0, 2, 2], Clusters(b));
    }

    [Fact]
    public void Devanagari_ra_virama_forms_a_reph_after_the_base()
    {
        var face = DevanagariFont();
        var b = Shape(face, Ra + Virama + Ka, ScriptTag.Devanagari);
        Assert.Equal(2, b.Count);
        Assert.Equal(face.GetGlyphId(0x0915), b.Glyphs[0]);
        var reph = b.Glyphs[1];
        Assert.NotEqual(face.GetGlyphId(0x0930), reph);
        Assert.NotEqual(face.GetGlyphId(0x094D), reph);
        Assert.True(b.IsMark(1));
        Assert.Equal(0, b.XAdvances[1]);

        // With an i-matra: matra, base, reph.
        b = Shape(face, Ra + Virama + Ka + MatraI, ScriptTag.Devanagari);
        Assert.Equal(3, b.Count);
        Assert.Equal(face.GetGlyphId(0x0915), b.Glyphs[1]);
        Assert.Equal(reph, b.Glyphs[2]);

        // Ra + virama at the end of a word is not a reph: the ra is the base and keeps a visible virama.
        b = Shape(face, Ra + Virama, ScriptTag.Devanagari);
        Assert.Equal(2, b.Count);
        Assert.NotEqual(reph, b.Glyphs[0]);
        Assert.NotEqual(reph, b.Glyphs[1]);
    }

    [Fact]
    public void Devanagari_conjuncts_and_explicit_joiners()
    {
        var face = DevanagariFont();
        var ka = face.GetGlyphId(0x0915);
        var ssa = face.GetGlyphId(0x0937);
        var virama = face.GetGlyphId(0x094D);

        // ka + virama + ssa = the akhand ligature "ksha".
        var b = Shape(face, Ka + Virama + Ssa, ScriptTag.Devanagari);
        Assert.Equal(1, b.Count);
        Assert.DoesNotContain(b.Glyphs[0], new[] { ka, ssa, virama });
        var ksha = b.Glyphs[0];

        // ka + virama + ra = one glyph (rakar).
        b = Shape(face, Ka + Virama + Ra, ScriptTag.Devanagari);
        Assert.Equal(1, b.Count);
        Assert.NotEqual(ka, b.Glyphs[0]);

        // ZWNJ after the virama: no conjunct; ka with a visible virama, then ssa.
        b = Shape(face, Ka + Virama + "\u200C" + Ssa, ScriptTag.Devanagari);
        Assert.Equal(4, b.Count);
        Assert.Equal(ka, b.Glyphs[0]);
        Assert.Equal(virama, b.Glyphs[1]);
        Assert.Equal(0, b.XAdvances[2]); // the ZWNJ itself is invisible
        Assert.Equal(ssa, b.Glyphs[3]);

        // ZWJ after the virama: half form of ka, then the full ssa.
        b = Shape(face, Ka + Virama + "\u200D" + Ssa, ScriptTag.Devanagari);
        Assert.Equal(3, b.Count);
        Assert.DoesNotContain(b.Glyphs[0], new[] { ka, ksha, virama });
        Assert.Equal(ssa, b.Glyphs[2]);
        Assert.True(b.XAdvances[0] < face.GetAdvance(ka)); // a half form is narrower

        // A word: "namaste" = na, ma, s-half + ta ligature or half form, e-matra on top.
        b = Shape(face, "\u0928\u092E\u0938\u094D\u0924\u0947", ScriptTag.Devanagari);
        Assert.Equal(face.GetGlyphId(0x0928), b.Glyphs[0]);
        Assert.Equal(face.GetGlyphId(0x092E), b.Glyphs[1]);
        Assert.DoesNotContain(virama, Glyphs(b));
        Assert.True(b.IsMark(b.Count - 1));
        Assert.Equal([0, 1], Clusters(b)[..2]);
        Assert.All(Clusters(b)[2..], c => Assert.Equal(2, c));
    }

    [Fact]
    public void Indic_plan_prefers_the_version_2_script_tag()
    {
        var face = DevanagariFont();
        var plan = face.Layout.GetPlan(ScriptTag.Devanagari, false);
        Assert.True(plan.IsComplex);
        var tag = new ScriptTag(plan.GsubScript).ToString();
        Assert.Contains(tag, new[] { "dev3", "dev2", "deva" });
        if (face.Layout.Gsub is { } gsub && gsub.FindScript(FontFace.Tag("dev2")) >= 0)
            Assert.NotEqual("deva", tag);
    }

    // ----- Other Indic scripts ----------------------------------------------------------------------------------------

    [Fact]
    public void Bengali_and_tamil_split_matras_surround_the_base()
    {
        var face = Require(0x0995, "Nirmala.ttc", "Nirmala.ttf", "vrinda.ttf");
        // ka + o-matra: the two-part vowel sign is split into a left part and a right part around the consonant.
        var b = Shape(face, "\u0995\u09CB", ScriptTag.Bengali);
        Assert.Equal(3, b.Count);
        Assert.Equal(face.GetGlyphId(0x0995), b.Glyphs[1]);
        Assert.All(Clusters(b), c => Assert.Equal(0, c));

        // Bengali i-matra before the base.
        b = Shape(face, "\u0995\u09BF", ScriptTag.Bengali);
        Assert.Equal(2, b.Count);
        Assert.Equal(face.GetGlyphId(0x0995), b.Glyphs[1]);

        Assert.SkipWhen(face.GetGlyphId(0x0B95) == 0, "font has no Tamil");
        b = Shape(face, "\u0B95\u0BCA", ScriptTag.Tamil);
        Assert.Equal(3, b.Count);
        Assert.Equal(face.GetGlyphId(0x0BC6), b.Glyphs[0]);
        Assert.Equal(face.GetGlyphId(0x0B95), b.Glyphs[1]);
        Assert.Equal(face.GetGlyphId(0x0BBE), b.Glyphs[2]);
    }

    // ----- Thai -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Thai_marks_are_positioned_and_sara_am_is_split()
    {
        var face = Require(0x0E01, "LeelawUI.ttf", "tahoma.ttf", "Nirmala.ttc");
        // ko kai + sara i + mai ek: two marks stacked above the consonant.
        var b = Shape(face, "\u0E01\u0E34\u0E48", ScriptTag.Thai);
        Assert.Equal(3, b.Count);
        Assert.Equal(face.GetGlyphId(0x0E01), b.Glyphs[0]);
        Assert.True(b.IsMark(1) && b.IsMark(2));
        Assert.Equal(0, b.XAdvances[1]);
        Assert.Equal(0, b.XAdvances[2]);
        Assert.Equal(b.XAdvances[0], face.GetAdvance(b.Glyphs[0]));

        // ko kai + mai tho + sara am: the nikhahit of SARA AM goes before the tone mark, the sara aa stays last.
        Assert.SkipWhen(face.GetGlyphId(0x0E4D) == 0 || face.GetGlyphId(0x0E32) == 0, "font lacks nikhahit / sara aa");
        b = Shape(face, "\u0E01\u0E49\u0E33", ScriptTag.Thai);
        Assert.Equal(4, b.Count);
        Assert.Equal(face.GetGlyphId(0x0E01), b.Glyphs[0]);
        Assert.True(b.IsMark(1) && b.IsMark(2));
        Assert.Equal(face.GetGlyphId(0x0E32), b.Glyphs[3]);
        Assert.All(Clusters(b), c => Assert.Equal(0, c));
    }
}
