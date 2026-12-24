using BlitzPdf.Text.Shaping;

namespace BlitzPdf.Tests.Text.Shaping;

public class ScriptItemizerTests
{
    private static List<ScriptRun> Itemize(string text)
    {
        var runs = new List<ScriptRun>();
        ScriptItemizer.Itemize(text.AsSpan(), runs);
        return runs;
    }

    [Theory]
    [InlineData('a', "Latin")]
    [InlineData('Z', "Latin")]
    [InlineData('é', "Latin")]
    [InlineData('1', "Common")]
    [InlineData(' ', "Common")]
    [InlineData(0x0301, "Inherited")]
    [InlineData(0x03B1, "Greek")]
    [InlineData(0x0416, "Cyrillic")]
    [InlineData(0x0531, "Armenian")]
    [InlineData(0x05D0, "Hebrew")]
    [InlineData(0x0628, "Arabic")]
    [InlineData(0x064E, "Inherited")]
    [InlineData(0x0710, "Syriac")]
    [InlineData(0x07CA, "Nko")]
    [InlineData(0x0915, "Devanagari")]
    [InlineData(0x0995, "Bengali")]
    [InlineData(0x0A15, "Gurmukhi")]
    [InlineData(0x0A95, "Gujarati")]
    [InlineData(0x0B95, "Tamil")]
    [InlineData(0x0C15, "Telugu")]
    [InlineData(0x0C95, "Kannada")]
    [InlineData(0x0D15, "Malayalam")]
    [InlineData(0x0E01, "Thai")]
    [InlineData(0x0E81, "Lao")]
    [InlineData(0x1820, "Mongolian")]
    [InlineData(0x4E2D, "Han")]
    [InlineData(0x3042, "Hiragana")]
    [InlineData(0xAC00, "Hangul")]
    public void Script_of_character(int codePoint, string script) =>
        Assert.Equal(Enum.Parse<UnicodeScript>(script), ScriptItemizer.GetScript(codePoint));

    [Fact]
    public void Single_script_text_is_one_run()
    {
        var runs = Itemize("Hello, world! 123");
        Assert.Equal([new ScriptRun(0, 17, UnicodeScript.Latin)], runs);
        Assert.Equal(ScriptTag.Latin, runs[0].Tag);
        Assert.Equal(17, runs[0].Length);
    }

    [Fact]
    public void Common_and_inherited_characters_join_the_surrounding_script()
    {
        // Latin, then Arabic with a harakat and digits, then Devanagari.
        var text = "abc, \u0628\u064E\u0628 12 \u0915\u093F!";
        var runs = Itemize(text);
        Assert.Equal(3, runs.Count);
        Assert.Equal(UnicodeScript.Latin, runs[0].Script);
        Assert.Equal(UnicodeScript.Arabic, runs[1].Script);
        Assert.Equal(UnicodeScript.Devanagari, runs[2].Script);

        // Runs cover the text without gaps; punctuation and spaces stay with the script before them.
        Assert.Equal(0, runs[0].Start);
        Assert.Equal(text.IndexOf('\u0628'), runs[0].End);
        Assert.Equal(runs[0].End, runs[1].Start);
        Assert.Equal(text.IndexOf('\u0915'), runs[1].End);
        Assert.Equal(runs[1].End, runs[2].Start);
        Assert.Equal(text.Length, runs[2].End);
    }

    [Fact]
    public void Leading_common_characters_take_the_first_real_script()
    {
        var runs = Itemize("(\u05D0\u05D1)");
        Assert.Equal([new ScriptRun(0, 4, UnicodeScript.Hebrew)], runs);

        runs = Itemize("123 ...");
        Assert.Single(runs);
        Assert.Equal(new ScriptRun(0, 7, UnicodeScript.Common), runs[0]);
        Assert.Equal(ScriptTag.Default, runs[0].Tag);

        Assert.Empty(Itemize(""));
    }

    [Fact]
    public void Code_point_and_utf16_overloads_agree()
    {
        var text = "a\uD83A\uDD00\uD83A\uDD01 b"; // Adlam letters are surrogate pairs
        var runs = Itemize(text);
        Assert.Equal(3, runs.Count);
        Assert.Equal(new ScriptRun(1, 6, UnicodeScript.Adlam), runs[1]);

        var cpRuns = new List<ScriptRun>();
        ScriptItemizer.Itemize([0x61, 0x1E900, 0x1E901, 0x20, 0x62], cpRuns);
        Assert.Equal(3, cpRuns.Count);
        Assert.Equal(new ScriptRun(1, 4, UnicodeScript.Adlam), cpRuns[1]);
    }

    [Fact]
    public void Script_tags()
    {
        Assert.Equal("arab", ScriptTag.Arabic.ToString());
        Assert.Equal("nko ", ScriptTag.Nko.ToString());
        Assert.Equal(ScriptTag.Devanagari, ScriptTag.Parse("deva"));
        Assert.Equal(ScriptTag.Arabic, ScriptTag.FromScript(UnicodeScript.Arabic));
        Assert.Equal(ScriptTag.Thai, ScriptTag.FromScript(UnicodeScript.Thai));
        Assert.Equal(ScriptTag.Latin, ScriptTag.FromScript(UnicodeScript.Latin));

        Assert.False(ScriptTag.Latin.IsComplex);
        Assert.False(ScriptTag.Cyrillic.IsComplex);
        Assert.True(ScriptTag.Arabic.IsComplex);
        Assert.True(ScriptTag.Hebrew.IsComplex);
        Assert.True(ScriptTag.Devanagari.IsComplex);
        Assert.True(ScriptTag.Thai.IsComplex);

        Assert.Equal(ShaperKind.Arabic, ScriptTag.Syriac.Kind);
        Assert.Equal(ShaperKind.Arabic, ScriptTag.Mongolian.Kind);
        Assert.Equal(ShaperKind.Indic, ScriptTag.Tamil.Kind);
        Assert.Equal(ShaperKind.Default, ScriptTag.Thai.Kind);
        Assert.Equal(ShaperKind.Default, ScriptTag.Latin.Kind);
    }

    [Fact]
    public void Unicode_properties_used_by_the_shapers()
    {
        Assert.Equal(BidiClass.L, UnicodeTables.GetBidiClass('a'));
        Assert.Equal(BidiClass.R, UnicodeTables.GetBidiClass(0x05D0));
        Assert.Equal(BidiClass.AL, UnicodeTables.GetBidiClass(0x0628));
        Assert.Equal(BidiClass.EN, UnicodeTables.GetBidiClass('7'));
        Assert.Equal(BidiClass.AN, UnicodeTables.GetBidiClass(0x0661));
        Assert.Equal(BidiClass.NSM, UnicodeTables.GetBidiClass(0x0301));
        Assert.Equal(BidiClass.RLI, UnicodeTables.GetBidiClass(0x2067));
        Assert.Equal(BidiClass.B, UnicodeTables.GetBidiClass('\n'));

        Assert.Equal(JoiningType.Dual, UnicodeTables.GetJoiningType(0x0628));
        Assert.Equal(JoiningType.Right, UnicodeTables.GetJoiningType(0x0627));
        Assert.Equal(JoiningType.Transparent, UnicodeTables.GetJoiningType(0x064E));
        Assert.Equal(JoiningType.NonJoining, UnicodeTables.GetJoiningType('a'));

        Assert.Equal(0x00E9, UnicodeTables.Compose('e', 0x0301));
        Assert.Equal(0, UnicodeTables.Compose('x', 0x0301));
        Assert.True(UnicodeTables.Decompose(0x00E9, out var first, out var second));
        Assert.Equal(('e', 0x0301), (first, second));
        Assert.False(UnicodeTables.Decompose('e', out _, out _));
        Assert.Equal(230, UnicodeTables.GetCombiningClass(0x0301));
        Assert.Equal(220, UnicodeTables.GetCombiningClass(0x0323));
        Assert.Equal(0, UnicodeTables.GetCombiningClass('a'));

        Assert.True(UnicodeTables.IsMark(0x0301));
        Assert.True(UnicodeTables.IsMark(0x093F)); // spacing mark
        Assert.False(UnicodeTables.IsNonSpacingMark(0x093F));
        Assert.True(UnicodeTables.IsDefaultIgnorable(0x200D));
        Assert.True(UnicodeTables.IsDefaultIgnorable(0x00AD));
        Assert.False(UnicodeTables.IsDefaultIgnorable('a'));
    }
}
