namespace BlitzPdf;

/// <summary>
/// The registered OpenType feature tags, for enabling or disabling typographic features of a font
/// (for example <see cref="StandardLigatures"/>, <see cref="SmallCapitals"/> or <see cref="TabularFigures"/>).
/// </summary>
/// <remarks>
/// Each constant is the four-letter tag as it appears in the font. Whether a feature has any effect depends on the font:
/// a feature that the font does not implement is ignored.
/// </remarks>
public static class FontFeatures
{
    /// <summary>OpenType feature "aalt": access all alternates.</summary>
    public const string AccessAllAlternates = "aalt";

    /// <summary>OpenType feature "abvf": above base forms.</summary>
    public const string AboveBaseForms = "abvf";

    /// <summary>OpenType feature "abvm": above base mark positioning.</summary>
    public const string AboveBaseMarkPositioning = "abvm";

    /// <summary>OpenType feature "abvs": above base substitutions.</summary>
    public const string AboveBaseSubstitutions = "abvs";

    /// <summary>OpenType feature "afrc": alternative fractions.</summary>
    public const string AlternativeFractions = "afrc";

    /// <summary>OpenType feature "akhn": akhand.</summary>
    public const string Akhand = "akhn";

    /// <summary>OpenType feature "blwf": below base forms.</summary>
    public const string BelowBaseForms = "blwf";

    /// <summary>OpenType feature "blwm": below base mark positioning.</summary>
    public const string BelowBaseMarkPositioning = "blwm";

    /// <summary>OpenType feature "blws": below base substitutions.</summary>
    public const string BelowBaseSubstitutions = "blws";

    /// <summary>OpenType feature "calt": contextual alternates.</summary>
    public const string ContextualAlternates = "calt";

    /// <summary>OpenType feature "case": case sensitive forms.</summary>
    public const string CaseSensitiveForms = "case";

    /// <summary>OpenType feature "ccmp": glyph composition decomposition.</summary>
    public const string GlyphCompositionDecomposition = "ccmp";

    /// <summary>OpenType feature "cfar": conjunct form after ro.</summary>
    public const string ConjunctFormAfterRo = "cfar";

    /// <summary>OpenType feature "chws": contextual half width spacing.</summary>
    public const string ContextualHalfWidthSpacing = "chws";

    /// <summary>OpenType feature "cjct": conjunct forms.</summary>
    public const string ConjunctForms = "cjct";

    /// <summary>OpenType feature "clig": contextual ligatures.</summary>
    public const string ContextualLigatures = "clig";

    /// <summary>OpenType feature "cpct": centered cjk punctuation.</summary>
    public const string CenteredCjkPunctuation = "cpct";

    /// <summary>OpenType feature "cpsp": capital spacing.</summary>
    public const string CapitalSpacing = "cpsp";

    /// <summary>OpenType feature "cswh": contextual swash.</summary>
    public const string ContextualSwash = "cswh";

    /// <summary>OpenType feature "curs": cursive positioning.</summary>
    public const string CursivePositioning = "curs";

    /// <summary>OpenType feature "c2pc": petite capitals from capitals.</summary>
    public const string PetiteCapitalsFromCapitals = "c2pc";

    /// <summary>OpenType feature "c2sc": small capitals from capitals.</summary>
    public const string SmallCapitalsFromCapitals = "c2sc";

    /// <summary>OpenType feature "dist": distances.</summary>
    public const string Distances = "dist";

    /// <summary>OpenType feature "dlig": discretionary ligatures.</summary>
    public const string DiscretionaryLigatures = "dlig";

    /// <summary>OpenType feature "dnom": denominators.</summary>
    public const string Denominators = "dnom";

    /// <summary>OpenType feature "dtls": dotless forms.</summary>
    public const string DotlessForms = "dtls";

    /// <summary>OpenType feature "expt": expert forms.</summary>
    public const string ExpertForms = "expt";

    /// <summary>OpenType feature "falt": final glyph on line alternates.</summary>
    public const string FinalGlyphOnLineAlternates = "falt";

    /// <summary>OpenType feature "fin2": terminal forms 2.</summary>
    public const string TerminalForms2 = "fin2";

    /// <summary>OpenType feature "fin3": terminal forms 3.</summary>
    public const string TerminalForms3 = "fin3";

    /// <summary>OpenType feature "fina": terminal forms.</summary>
    public const string TerminalForms = "fina";

    /// <summary>OpenType feature "flac": flattened accent forms.</summary>
    public const string FlattenedAccentForms = "flac";

    /// <summary>OpenType feature "frac": fractions.</summary>
    public const string Fractions = "frac";

    /// <summary>OpenType feature "fwid": full widths.</summary>
    public const string FullWidths = "fwid";

    /// <summary>OpenType feature "half": half forms.</summary>
    public const string HalfForms = "half";

    /// <summary>OpenType feature "haln": halant forms.</summary>
    public const string HalantForms = "haln";

    /// <summary>OpenType feature "halt": alternate half widths.</summary>
    public const string AlternateHalfWidths = "halt";

    /// <summary>OpenType feature "hist": historical forms.</summary>
    public const string HistoricalForms = "hist";

    /// <summary>OpenType feature "hkna": horizontal kana alternates.</summary>
    public const string HorizontalKanaAlternates = "hkna";

    /// <summary>OpenType feature "hlig": historical ligatures.</summary>
    public const string HistoricalLigatures = "hlig";

    /// <summary>OpenType feature "hngl": hangul.</summary>
    public const string Hangul = "hngl";

    /// <summary>OpenType feature "hojo": hojo kanji forms.</summary>
    public const string HojoKanjiForms = "hojo";

    /// <summary>OpenType feature "hwid": half widths.</summary>
    public const string HalfWidths = "hwid";

    /// <summary>OpenType feature "init": initial forms.</summary>
    public const string InitialForms = "init";

    /// <summary>OpenType feature "isol": isolated forms.</summary>
    public const string IsolatedForms = "isol";

    /// <summary>OpenType feature "ital": italics.</summary>
    public const string Italics = "ital";

    /// <summary>OpenType feature "jalt": justification alternates.</summary>
    public const string JustificationAlternates = "jalt";

    /// <summary>OpenType feature "jp78": jis 78 forms.</summary>
    public const string Jis78Forms = "jp78";

    /// <summary>OpenType feature "jp83": jis 83 forms.</summary>
    public const string Jis83Forms = "jp83";

    /// <summary>OpenType feature "jp90": jis 90 forms.</summary>
    public const string Jis90Forms = "jp90";

    /// <summary>OpenType feature "jp04": jis 2004 forms.</summary>
    public const string Jis2004Forms = "jp04";

    /// <summary>OpenType feature "kern": kerning.</summary>
    public const string Kerning = "kern";

    /// <summary>OpenType feature "lfbd": left bounds.</summary>
    public const string LeftBounds = "lfbd";

    /// <summary>OpenType feature "liga": standard ligatures.</summary>
    public const string StandardLigatures = "liga";

    /// <summary>OpenType feature "ljmo": leading jamo forms.</summary>
    public const string LeadingJamoForms = "ljmo";

    /// <summary>OpenType feature "lnum": lining figures.</summary>
    public const string LiningFigures = "lnum";

    /// <summary>OpenType feature "locl": localized forms.</summary>
    public const string LocalizedForms = "locl";

    /// <summary>OpenType feature "ltra": left to right alternates.</summary>
    public const string LeftToRightAlternates = "ltra";

    /// <summary>OpenType feature "ltrm": left to right mirrored forms.</summary>
    public const string LeftToRightMirroredForms = "ltrm";

    /// <summary>OpenType feature "mark": mark positioning.</summary>
    public const string MarkPositioning = "mark";

    /// <summary>OpenType feature "med2": medial forms 2.</summary>
    public const string MedialForms2 = "med2";

    /// <summary>OpenType feature "medi": medial forms.</summary>
    public const string MedialForms = "medi";

    /// <summary>OpenType feature "mgrk": mathematical greek.</summary>
    public const string MathematicalGreek = "mgrk";

    /// <summary>OpenType feature "mkmk": mark to mark positioning.</summary>
    public const string MarkToMarkPositioning = "mkmk";

    /// <summary>OpenType feature "mset": mark positioning via substitution.</summary>
    public const string MarkPositioningViaSubstitution = "mset";

    /// <summary>OpenType feature "nalt": alternate annotation forms.</summary>
    public const string AlternateAnnotationForms = "nalt";

    /// <summary>OpenType feature "nlck": nlc kanji forms.</summary>
    public const string NlcKanjiForms = "nlck";

    /// <summary>OpenType feature "nukt": nukta forms.</summary>
    public const string NuktaForms = "nukt";

    /// <summary>OpenType feature "numr": numerators.</summary>
    public const string Numerators = "numr";

    /// <summary>OpenType feature "onum": oldstyle figures.</summary>
    public const string OldstyleFigures = "onum";

    /// <summary>OpenType feature "opbd": optical bounds.</summary>
    public const string OpticalBounds = "opbd";

    /// <summary>OpenType feature "ordn": ordinals.</summary>
    public const string Ordinals = "ordn";

    /// <summary>OpenType feature "ornm": ornaments.</summary>
    public const string Ornaments = "ornm";

    /// <summary>OpenType feature "palt": proportional alternate widths.</summary>
    public const string ProportionalAlternateWidths = "palt";

    /// <summary>OpenType feature "pcap": petite capitals.</summary>
    public const string PetiteCapitals = "pcap";

    /// <summary>OpenType feature "pkna": proportional kana.</summary>
    public const string ProportionalKana = "pkna";

    /// <summary>OpenType feature "pnum": proportional figures.</summary>
    public const string ProportionalFigures = "pnum";

    /// <summary>OpenType feature "pref": pre base forms.</summary>
    public const string PreBaseForms = "pref";

    /// <summary>OpenType feature "pres": pre base substitutions.</summary>
    public const string PreBaseSubstitutions = "pres";

    /// <summary>OpenType feature "pstf": post base forms.</summary>
    public const string PostBaseForms = "pstf";

    /// <summary>OpenType feature "psts": post base substitutions.</summary>
    public const string PostBaseSubstitutions = "psts";

    /// <summary>OpenType feature "pwid": proportional widths.</summary>
    public const string ProportionalWidths = "pwid";

    /// <summary>OpenType feature "qwid": quarter widths.</summary>
    public const string QuarterWidths = "qwid";

    /// <summary>OpenType feature "rand": randomize.</summary>
    public const string Randomize = "rand";

    /// <summary>OpenType feature "rclt": required contextual alternates.</summary>
    public const string RequiredContextualAlternates = "rclt";

    /// <summary>OpenType feature "rkrf": rakar forms.</summary>
    public const string RakarForms = "rkrf";

    /// <summary>OpenType feature "rlig": required ligatures.</summary>
    public const string RequiredLigatures = "rlig";

    /// <summary>OpenType feature "rphf": reph forms.</summary>
    public const string RephForms = "rphf";

    /// <summary>OpenType feature "rtbd": right bounds.</summary>
    public const string RightBounds = "rtbd";

    /// <summary>OpenType feature "rtla": right to left alternates.</summary>
    public const string RightToLeftAlternates = "rtla";

    /// <summary>OpenType feature "rtlm": right to left mirrored forms.</summary>
    public const string RightToLeftMirroredForms = "rtlm";

    /// <summary>OpenType feature "ruby": ruby notation forms.</summary>
    public const string RubyNotationForms = "ruby";

    /// <summary>OpenType feature "rvrn": required variation alternates.</summary>
    public const string RequiredVariationAlternates = "rvrn";

    /// <summary>OpenType feature "salt": stylistic alternates.</summary>
    public const string StylisticAlternates = "salt";

    /// <summary>OpenType feature "sinf": scientific inferiors.</summary>
    public const string ScientificInferiors = "sinf";

    /// <summary>OpenType feature "size": optical size.</summary>
    public const string OpticalSize = "size";

    /// <summary>OpenType feature "smcp": small capitals.</summary>
    public const string SmallCapitals = "smcp";

    /// <summary>OpenType feature "smpl": simplified forms.</summary>
    public const string SimplifiedForms = "smpl";

    /// <summary>OpenType feature "ssty": math script style alternates.</summary>
    public const string MathScriptStyleAlternates = "ssty";

    /// <summary>OpenType feature "stch": stretching glyph decomposition.</summary>
    public const string StretchingGlyphDecomposition = "stch";

    /// <summary>OpenType feature "subs": subscript.</summary>
    public const string Subscript = "subs";

    /// <summary>OpenType feature "sups": superscript.</summary>
    public const string Superscript = "sups";

    /// <summary>OpenType feature "swsh": swash.</summary>
    public const string Swash = "swsh";

    /// <summary>OpenType feature "titl": titling.</summary>
    public const string Titling = "titl";

    /// <summary>OpenType feature "tjmo": trailing jamo forms.</summary>
    public const string TrailingJamoForms = "tjmo";

    /// <summary>OpenType feature "tnam": traditional name forms.</summary>
    public const string TraditionalNameForms = "tnam";

    /// <summary>OpenType feature "tnum": tabular figures.</summary>
    public const string TabularFigures = "tnum";

    /// <summary>OpenType feature "trad": traditional forms.</summary>
    public const string TraditionalForms = "trad";

    /// <summary>OpenType feature "twid": third widths.</summary>
    public const string ThirdWidths = "twid";

    /// <summary>OpenType feature "unic": unicase.</summary>
    public const string Unicase = "unic";

    /// <summary>OpenType feature "valt": alternate vertical metrics.</summary>
    public const string AlternateVerticalMetrics = "valt";

    /// <summary>OpenType feature "vatu": vattu variants.</summary>
    public const string VattuVariants = "vatu";

    /// <summary>OpenType feature "vchw": vertical contextual half width spacing.</summary>
    public const string VerticalContextualHalfWidthSpacing = "vchw";

    /// <summary>OpenType feature "vert": vertical alternates.</summary>
    public const string VerticalAlternates = "vert";

    /// <summary>OpenType feature "vhal": alternate vertical half metrics.</summary>
    public const string AlternateVerticalHalfMetrics = "vhal";

    /// <summary>OpenType feature "vjmo": vowel jamo forms.</summary>
    public const string VowelJamoForms = "vjmo";

    /// <summary>OpenType feature "vkna": vertical kana alternates.</summary>
    public const string VerticalKanaAlternates = "vkna";

    /// <summary>OpenType feature "vkrn": vertical kerning.</summary>
    public const string VerticalKerning = "vkrn";

    /// <summary>OpenType feature "vpal": proportional alternate vertical metrics.</summary>
    public const string ProportionalAlternateVerticalMetrics = "vpal";

    /// <summary>OpenType feature "vrt2": vertical alternates and rotation.</summary>
    public const string VerticalAlternatesAndRotation = "vrt2";

    /// <summary>OpenType feature "vrtr": vertical alternates for rotation.</summary>
    public const string VerticalAlternatesForRotation = "vrtr";

    /// <summary>OpenType feature "zero": slashed zero.</summary>
    public const string SlashedZero = "zero";

    /// <summary>OpenType feature "ss01": stylistic set 1.</summary>
    public const string StylisticSet1 = "ss01";

    /// <summary>OpenType feature "ss02": stylistic set 2.</summary>
    public const string StylisticSet2 = "ss02";

    /// <summary>OpenType feature "ss03": stylistic set 3.</summary>
    public const string StylisticSet3 = "ss03";

    /// <summary>OpenType feature "ss04": stylistic set 4.</summary>
    public const string StylisticSet4 = "ss04";

    /// <summary>OpenType feature "ss05": stylistic set 5.</summary>
    public const string StylisticSet5 = "ss05";

    /// <summary>OpenType feature "ss06": stylistic set 6.</summary>
    public const string StylisticSet6 = "ss06";

    /// <summary>OpenType feature "ss07": stylistic set 7.</summary>
    public const string StylisticSet7 = "ss07";

    /// <summary>OpenType feature "ss08": stylistic set 8.</summary>
    public const string StylisticSet8 = "ss08";

    /// <summary>OpenType feature "ss09": stylistic set 9.</summary>
    public const string StylisticSet9 = "ss09";

    /// <summary>OpenType feature "ss10": stylistic set 10.</summary>
    public const string StylisticSet10 = "ss10";

    /// <summary>OpenType feature "ss11": stylistic set 11.</summary>
    public const string StylisticSet11 = "ss11";

    /// <summary>OpenType feature "ss12": stylistic set 12.</summary>
    public const string StylisticSet12 = "ss12";

    /// <summary>OpenType feature "ss13": stylistic set 13.</summary>
    public const string StylisticSet13 = "ss13";

    /// <summary>OpenType feature "ss14": stylistic set 14.</summary>
    public const string StylisticSet14 = "ss14";

    /// <summary>OpenType feature "ss15": stylistic set 15.</summary>
    public const string StylisticSet15 = "ss15";

    /// <summary>OpenType feature "ss16": stylistic set 16.</summary>
    public const string StylisticSet16 = "ss16";

    /// <summary>OpenType feature "ss17": stylistic set 17.</summary>
    public const string StylisticSet17 = "ss17";

    /// <summary>OpenType feature "ss18": stylistic set 18.</summary>
    public const string StylisticSet18 = "ss18";

    /// <summary>OpenType feature "ss19": stylistic set 19.</summary>
    public const string StylisticSet19 = "ss19";

    /// <summary>OpenType feature "ss20": stylistic set 20.</summary>
    public const string StylisticSet20 = "ss20";

    /// <summary>The tag of a character variant feature: "cv01" to "cv99".</summary>
    /// <param name="number">1 to 99.</param>
    public static string CharacterVariant(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, 99);
        return string.Create(4, number, static (span, n) =>
        {
            span[0] = 'c';
            span[1] = 'v';
            span[2] = (char)('0' + n / 10);
            span[3] = (char)('0' + n % 10);
        });
    }
}
