using BlitzPdf.Fonts;

namespace BlitzPdf.Text.Shaping;

/// <summary>An OpenType script tag (e.g. 'latn', 'arab', 'deva'): selects the script-specific rules of a font and the shaper.</summary>
internal readonly record struct ScriptTag(uint Value)
{
    /// <summary>'DFLT': no particular script.</summary>
    public static readonly ScriptTag Default = new(FontFace.Tag("DFLT"));
    public static readonly ScriptTag Latin = new(FontFace.Tag("latn"));
    public static readonly ScriptTag Greek = new(FontFace.Tag("grek"));
    public static readonly ScriptTag Cyrillic = new(FontFace.Tag("cyrl"));
    public static readonly ScriptTag Hebrew = new(FontFace.Tag("hebr"));
    public static readonly ScriptTag Arabic = new(FontFace.Tag("arab"));
    public static readonly ScriptTag Syriac = new(FontFace.Tag("syrc"));
    public static readonly ScriptTag Nko = new(FontFace.Tag("nko "));
    public static readonly ScriptTag Mongolian = new(FontFace.Tag("mong"));
    public static readonly ScriptTag Devanagari = new(FontFace.Tag("deva"));
    public static readonly ScriptTag Bengali = new(FontFace.Tag("beng"));
    public static readonly ScriptTag Gurmukhi = new(FontFace.Tag("guru"));
    public static readonly ScriptTag Gujarati = new(FontFace.Tag("gujr"));
    public static readonly ScriptTag Oriya = new(FontFace.Tag("orya"));
    public static readonly ScriptTag Tamil = new(FontFace.Tag("taml"));
    public static readonly ScriptTag Telugu = new(FontFace.Tag("telu"));
    public static readonly ScriptTag Kannada = new(FontFace.Tag("knda"));
    public static readonly ScriptTag Malayalam = new(FontFace.Tag("mlym"));
    public static readonly ScriptTag Thai = new(FontFace.Tag("thai"));
    public static readonly ScriptTag Lao = new(FontFace.Tag("lao "));

    /// <summary>A tag from its four characters, e.g. "arab".</summary>
    public static ScriptTag Parse(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (tag.Length != 4)
            throw new ArgumentException("A script tag has four characters.", nameof(tag));
        return new ScriptTag(FontFace.Tag(tag));
    }

    /// <summary>The OpenType script tag of a Unicode script (the classic tag; "version 2" Indic tags are chosen by the shaper).</summary>
    public static ScriptTag FromScript(UnicodeScript script) => new(FontFace.Tag(script switch
    {
        UnicodeScript.Latin => "latn",
        UnicodeScript.Greek => "grek",
        UnicodeScript.Cyrillic => "cyrl",
        UnicodeScript.Armenian => "armn",
        UnicodeScript.Hebrew => "hebr",
        UnicodeScript.Arabic => "arab",
        UnicodeScript.Syriac => "syrc",
        UnicodeScript.Thaana => "thaa",
        UnicodeScript.Nko => "nko ",
        UnicodeScript.Devanagari => "deva",
        UnicodeScript.Bengali => "beng",
        UnicodeScript.Gurmukhi => "guru",
        UnicodeScript.Gujarati => "gujr",
        UnicodeScript.Oriya => "orya",
        UnicodeScript.Tamil => "taml",
        UnicodeScript.Telugu => "telu",
        UnicodeScript.Kannada => "knda",
        UnicodeScript.Malayalam => "mlym",
        UnicodeScript.Sinhala => "sinh",
        UnicodeScript.Thai => "thai",
        UnicodeScript.Lao => "lao ",
        UnicodeScript.Tibetan => "tibt",
        UnicodeScript.Myanmar => "mymr",
        UnicodeScript.Georgian => "geor",
        UnicodeScript.Hangul => "hang",
        UnicodeScript.Ethiopic => "ethi",
        UnicodeScript.Khmer => "khmr",
        UnicodeScript.Mongolian => "mong",
        UnicodeScript.Hiragana or UnicodeScript.Katakana => "kana",
        UnicodeScript.Bopomofo => "bopo",
        UnicodeScript.Han => "hani",
        UnicodeScript.Cherokee => "cher",
        UnicodeScript.Mandaic => "mand",
        UnicodeScript.Adlam => "adlm",
        UnicodeScript.HanifiRohingya => "rohg",
        UnicodeScript.Samaritan => "samr",
        UnicodeScript.Tifinagh => "tfng",
        UnicodeScript.Coptic => "copt",
        UnicodeScript.CanadianAboriginal => "cans",
        _ => "DFLT",
    }));

    /// <summary>
    /// False for scripts where one character is one glyph apart from optional font features (Latin, Greek, Cyrillic,
    /// Armenian, Georgian, CJK, ...); true for scripts that cannot be drawn correctly without the shaping engine
    /// (cursive joining, reordering, mandatory mark positioning).
    /// </summary>
    public bool IsComplex
    {
        get
        {
            if (Kind != ShaperKind.Default)
                return true;
            var v = Value;
            return v == Hebrew.Value || v == Thai.Value || v == Lao.Value || v == FontFace.Tag("thaa") || v == FontFace.Tag("sinh")
                || v == FontFace.Tag("tibt") || v == FontFace.Tag("mymr") || v == FontFace.Tag("khmr") || v == FontFace.Tag("samr");
        }
    }

    internal ShaperKind Kind
    {
        get
        {
            var v = Value;
            if (v == Arabic.Value || v == Syriac.Value || v == Nko.Value || v == Mongolian.Value
                || v == FontFace.Tag("mand") || v == FontFace.Tag("adlm") || v == FontFace.Tag("rohg"))
                return ShaperKind.Arabic;
            if (v == Devanagari.Value || v == Bengali.Value || v == Gurmukhi.Value || v == Gujarati.Value || v == Oriya.Value
                || v == Tamil.Value || v == Telugu.Value || v == Kannada.Value || v == Malayalam.Value)
                return ShaperKind.Indic;
            return ShaperKind.Default;
        }
    }

    public override string ToString() =>
        new([(char)(Value >> 24), (char)(Value >> 16 & 0xFF), (char)(Value >> 8 & 0xFF), (char)(Value & 0xFF)]);
}

/// <summary>Which script-specific shaper handles a run.</summary>
internal enum ShaperKind : byte
{
    /// <summary>Font features only (plus Thai/Lao SARA AM handling).</summary>
    Default,
    /// <summary>Cursive joining: Arabic, Syriac, N'Ko, Mongolian, Mandaic, Adlam, Hanifi Rohingya.</summary>
    Arabic,
    /// <summary>Syllable reordering: Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada, Malayalam.</summary>
    Indic,
}

/// <summary>A run of text in one script: [Start, End).</summary>
internal readonly record struct ScriptRun(int Start, int End, UnicodeScript Script)
{
    public int Length => End - Start;

    /// <summary>The OpenType script tag for the shaper.</summary>
    public ScriptTag Tag => ScriptTag.FromScript(Script);
}

/// <summary>
/// Splits text into runs of the same script (Unicode Script property). Characters that belong to no script in
/// particular (Common: spaces, digits, punctuation; Inherited: combining marks) join the surrounding run: they
/// continue the preceding script, and at the start of the text they take the script of the first real letter.
/// </summary>
internal static class ScriptItemizer
{
    /// <summary>The script of a code point.</summary>
    public static UnicodeScript GetScript(int codePoint) => UnicodeTables.GetScript(codePoint);

    /// <summary>Appends the script runs of <paramref name="text"/> (indices are UTF-16 code units).</summary>
    public static void Itemize(ReadOnlySpan<char> text, List<ScriptRun> runs)
    {
        var runStart = 0;
        var runScript = UnicodeScript.Common;
        for (var i = 0; i < text.Length; i++)
        {
            var start = i;
            int cp = text[i];
            if (cp < 0x250)
            {
                // Latin-1 and Latin Extended: letters are Latin, everything else Common (no table lookup).
                if (cp < 0x80 ? (uint)((cp | 0x20) - 'a') > 25 : UnicodeTables.GetScript(cp) != UnicodeScript.Latin)
                    continue;
                if (runScript == UnicodeScript.Latin)
                    continue;
            }
            else if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                cp = char.ConvertToUtf32(text[i], text[++i]);
            }

            var script = UnicodeTables.GetScript(cp);
            if (script is UnicodeScript.Common or UnicodeScript.Inherited || script == runScript)
                continue;
            if (runScript is UnicodeScript.Common or UnicodeScript.Inherited)
            {
                runScript = script;
                continue;
            }
            runs.Add(new ScriptRun(runStart, start, runScript));
            runStart = start;
            runScript = script;
        }
        if (text.Length > runStart)
            runs.Add(new ScriptRun(runStart, text.Length, runScript));
    }

    /// <summary>Appends the script runs of <paramref name="codePoints"/> (indices are code point indices).</summary>
    public static void Itemize(ReadOnlySpan<int> codePoints, List<ScriptRun> runs)
    {
        var runStart = 0;
        var runScript = UnicodeScript.Common;
        for (var i = 0; i < codePoints.Length; i++)
        {
            var script = UnicodeTables.GetScript(codePoints[i]);
            if (script is UnicodeScript.Common or UnicodeScript.Inherited || script == runScript)
                continue;
            if (runScript is UnicodeScript.Common or UnicodeScript.Inherited)
            {
                runScript = script;
                continue;
            }
            runs.Add(new ScriptRun(runStart, i, runScript));
            runStart = i;
            runScript = script;
        }
        if (codePoints.Length > runStart)
            runs.Add(new ScriptRun(runStart, codePoints.Length, runScript));
    }
}
