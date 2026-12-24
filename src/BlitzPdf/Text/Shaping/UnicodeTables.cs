using System.Globalization;

namespace BlitzPdf.Text.Shaping;

/// <summary>Bidi_Class (UAX #9). The order matches the generated table.</summary>
internal enum BidiClass : byte
{
    L, R, AL, EN, ES, ET, AN, CS, NSM, BN, B, S, WS, ON,
    LRE, LRO, RLE, RLO, PDF, LRI, RLI, FSI, PDI,
}

/// <summary>Unicode Script property, for the scripts the text engine distinguishes. The order matches the generated table.</summary>
internal enum UnicodeScript : byte
{
    Common, Inherited, Unknown, Latin, Greek, Cyrillic, Armenian, Hebrew, Arabic, Syriac,
    Thaana, Nko, Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada,
    Malayalam, Sinhala, Thai, Lao, Tibetan, Myanmar, Georgian, Hangul, Ethiopic, Khmer,
    Mongolian, Hiragana, Katakana, Bopomofo, Han, Cherokee, Mandaic, Adlam, HanifiRohingya,
    Samaritan, Tifinagh, Coptic, CanadianAboriginal,
}

/// <summary>Joining_Type (Arabic-family cursive joining). The order matches the generated table.</summary>
internal enum JoiningType : byte
{
    NonJoining, Left, Right, Dual, JoinCausing, Transparent,
}

/// <summary>Category of a character for the Indic syllable machine. The order matches the generated table.</summary>
internal enum IndicCategory : byte
{
    Other, Consonant, Vowel, Nukta, Halant, Matra, SyllableModifier, Vedic, Placeholder, Repha, ConsonantMedial, Symbol,
    // Assigned in code, not in the table:
    Ra, Zwj, Zwnj,
}

/// <summary>
/// Lookups in the compact Unicode property tables (generated from the Unicode Character Database, see
/// <c>UnicodeTables.Generated.cs</c>). All lookups are allocation free.
/// </summary>
internal static partial class UnicodeTables
{
    /// <summary>Index of the range that contains <paramref name="codePoint"/> in a (start &lt;&lt; 8 | value) table.</summary>
    private static byte RangeValue(ReadOnlySpan<uint> ranges, int codePoint)
    {
        var key = ((uint)codePoint << 8) | 0xFF;
        int lo = 0, hi = ranges.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >>> 1;
            if (ranges[mid] <= key)
                lo = mid;
            else
                hi = mid - 1;
        }
        return (byte)ranges[lo];
    }

    private static int FindKey(ReadOnlySpan<uint> keys, uint key)
    {
        int lo = 0, hi = keys.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            var k = keys[mid];
            if (k == key)
                return mid;
            if (k < key)
                lo = mid + 1;
            else
                hi = mid - 1;
        }
        return -1;
    }

    public static BidiClass GetBidiClass(int codePoint)
    {
        if ((uint)codePoint < 256)
            return (BidiClass)BidiClassLatin1[codePoint];
        if ((uint)codePoint > 0x10FFFF)
            return BidiClass.L;
        return (BidiClass)RangeValue(BidiClassRanges, codePoint);
    }

    /// <summary>
    /// Bidi_Paired_Bracket: returns 0 (none), 1 (opening) or 2 (closing) and the paired bracket. Both are reduced to
    /// their canonical equivalents (U+2329/U+232A ≡ U+3008/U+3009), as rule N0 requires.
    /// </summary>
    public static int GetBracket(int codePoint, out int paired)
    {
        paired = 0;
        if (codePoint < 0x28)
            return 0;
        var i = FindKey(BracketKeys, (uint)codePoint);
        if (i < 0)
            return 0;
        var v = BracketValues[i];
        paired = CanonicalBracket((int)(v & 0xFFFFFF));
        return (int)(v >> 24);
    }

    public static int CanonicalBracket(int codePoint) => codePoint switch
    {
        0x2329 => 0x3008,
        0x232A => 0x3009,
        _ => codePoint,
    };

    /// <summary>Bidi_Mirroring_Glyph: the mirrored character, or the same code point when there is none.</summary>
    public static int GetMirror(int codePoint)
    {
        if (codePoint < 0x28)
            return codePoint;
        var i = FindKey(MirrorKeys, (uint)codePoint);
        return i < 0 ? codePoint : (int)MirrorValues[i];
    }

    public static UnicodeScript GetScript(int codePoint)
    {
        if ((uint)codePoint < 0x80)
        {
            var c = codePoint | 0x20;
            return c is >= 'a' and <= 'z' ? UnicodeScript.Latin : UnicodeScript.Common;
        }
        if ((uint)codePoint > 0x10FFFF)
            return UnicodeScript.Unknown;
        return (UnicodeScript)RangeValue(ScriptRanges, codePoint);
    }

    public static JoiningType GetJoiningType(int codePoint)
    {
        if ((uint)codePoint < 0xAD || (uint)codePoint > 0x10FFFF)
            return JoiningType.NonJoining;
        return (JoiningType)RangeValue(JoiningTypeRanges, codePoint);
    }

    /// <summary>Indic category and matra position (0 none, 1 left, 2 top, 3 bottom, 4 right, 5 split with a left part).</summary>
    public static IndicCategory GetIndicCategory(int codePoint, out int matraPosition)
    {
        matraPosition = 0;
        if (codePoint is >= 0x900 and < 0xD80)
        {
            var v = IndicProperties[codePoint - 0x900];
            matraPosition = v >> 4;
            return (IndicCategory)(v & 0xF);
        }
        return codePoint switch
        {
            0x200D => IndicCategory.Zwj,
            0x200C => IndicCategory.Zwnj,
            0x00A0 or 0x25CC or 0x2010 or 0x2011 or 0x2012 or 0x2013 or 0x2014 => IndicCategory.Placeholder,
            _ => IndicCategory.Other,
        };
    }

    /// <summary>Canonical composition of two BMP code points (0 when they do not compose).</summary>
    public static int Compose(int first, int second)
    {
        if ((uint)first > 0xFFFF || (uint)second > 0xFFFF || second < 0x300)
            return 0;
        var i = FindKey(CompositionKeys, (uint)first << 16 | (uint)second);
        return i < 0 ? 0 : CompositionValues[i];
    }

    /// <summary>Canonical decomposition into two code points (one step); false when there is none.</summary>
    public static bool Decompose(int codePoint, out int first, out int second)
    {
        first = second = 0;
        if (codePoint is < 0xC0 or > 0xFFFF)
            return false;
        var i = DecompositionKeys.BinarySearch((ushort)codePoint);
        if (i < 0)
            return false;
        var v = DecompositionValues[i];
        first = (int)(v >> 16);
        second = (int)(v & 0xFFFF);
        return true;
    }

    /// <summary>Canonical_Combining_Class (0 for starters).</summary>
    public static int GetCombiningClass(int codePoint)
    {
        if (codePoint is < 0x300 or > 0x10FFFF)
            return 0;
        return RangeValue(CombiningClassRanges, codePoint);
    }

    /// <summary>
    /// The combining class used to order the marks on a base before shaping. Differs from the canonical class where
    /// fonts expect another order: Hebrew points (dagesh and shin dot first), Arabic (shadda before the vowel marks),
    /// Telugu length marks and Thai below vowels (before the virama).
    /// </summary>
    public static int GetModifiedCombiningClass(int codePoint)
    {
        var ccc = GetCombiningClass(codePoint);
        if (ccc is < 10 or > 132)
            return ccc;
        ReadOnlySpan<byte> hebrewAndArabic =
        [
            22, 15, 16, 17, 23, 18, 19, 20, 21, 14, 24, 12, 25, 13, 10, 11, 26, // 10–26: Hebrew
            28, 29, 30, 31, 32, 33, 27, 34, 35,                                 // 27–35: Arabic (shadda first)
        ];
        if (ccc <= 35)
            return hebrewAndArabic[ccc - 10];
        return ccc switch
        {
            84 => 4,
            91 => 5,
            103 => 3,
            130 => 132,
            132 => 131,
            _ => ccc,
        };
    }

    /// <summary>
    /// Hebrew letter + point as an Alphabetic Presentation Form (U+FB1D–U+FB4E), which Unicode excludes from
    /// normal composition; used for fonts that have these glyphs but no mark positioning. 0 when there is none.
    /// </summary>
    public static int ComposeHebrew(int first, int second)
    {
        if (second is < 0x05B4 or > 0x05C2)
            return 0;
        var keys = DecompositionKeys;
        var start = keys.BinarySearch((ushort)0xFB1D);
        if (start < 0)
            start = ~start;
        var value = (uint)first << 16 | (uint)second;
        for (var i = start; i < keys.Length && keys[i] <= 0xFB4E; i++)
        {
            if (DecompositionValues[i] == value)
                return keys[i];
        }
        return 0;
    }

    /// <summary>Nonspacing, enclosing or spacing combining mark.</summary>
    public static bool IsMark(int codePoint)
    {
        if (codePoint < 0x300)
            return false;
        return CharUnicodeInfo.GetUnicodeCategory(codePoint) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark;
    }

    /// <summary>Nonspacing or enclosing mark (never has an advance of its own).</summary>
    public static bool IsNonSpacingMark(int codePoint)
    {
        if (codePoint < 0x300)
            return false;
        return CharUnicodeInfo.GetUnicodeCategory(codePoint) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark;
    }

    /// <summary>Default_Ignorable_Code_Point: invisible unless a font feature gives it a meaning.</summary>
    public static bool IsDefaultIgnorable(int cp)
    {
        if (cp < 0xAD)
            return false;
        if (cp <= 0xFFFF)
        {
            return cp is 0x00AD or 0x034F or 0x061C or 0x115F or 0x1160 or 0x17B4 or 0x17B5
                or (>= 0x180B and <= 0x180F) or (>= 0x200B and <= 0x200F) or (>= 0x202A and <= 0x202E)
                or (>= 0x2060 and <= 0x206F) or 0x3164 or (>= 0xFE00 and <= 0xFE0F) or 0xFEFF or 0xFFA0
                or (>= 0xFFF0 and <= 0xFFF8);
        }
        return cp is (>= 0x1BCA0 and <= 0x1BCA3) or (>= 0x1D173 and <= 0x1D17A) or (>= 0xE0000 and <= 0xE0FFF);
    }
}
