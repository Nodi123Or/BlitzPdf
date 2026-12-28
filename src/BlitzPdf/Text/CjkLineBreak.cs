using System.Globalization;
using System.Runtime.CompilerServices;

namespace BlitzPdf.Text;

/// <summary>
/// Line breaks in Chinese and Japanese text, which has no spaces: a line may break between two characters, but not before
/// closing punctuation, small kana and other signs that must not start a line, nor after opening punctuation (the rules
/// of UAX #14, with the strict Japanese set of characters). Words in Latin letters and numbers stay whole. Korean uses
/// spaces and breaks at them.
/// </summary>
internal static class CjkLineBreak
{
    /// <summary>One of the two may be a Chinese or Japanese character (a quick check for the inner loop).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool MayApply(int before, int after) => (before | after) >= 0x2E80;

    /// <summary>Whether a line may break between the two characters; null = these rules say nothing about them.</summary>
    public static bool? Between(int before, int after)
    {
        if (EmojiSequence.IsPicture(before) && EmojiSequence.IsPicture(after))
            return true;
        if (!IsWide(before) && !IsWide(after) || IsHangul(before) || IsHangul(after))
            return null;
        if (before == 0x200B)
            return true;
        return !CannotStartLine(after) && !CannotEndLine(before);
    }

    /// <summary>Ideographs, kana, their punctuation and full-width forms.</summary>
    private static bool IsWide(int cp) => cp is
        >= 0x2E80 and <= 0x312F            // radicals, CJK punctuation, kana, Bopomofo
        or >= 0x3190 and <= 0x4DBF         // annotations, strokes, enclosed characters, extension A
        or >= 0x4E00 and <= 0xA4CF         // unified ideographs, Yi
        or >= 0xF900 and <= 0xFAFF         // compatibility ideographs
        or >= 0xFE30 and <= 0xFE4F         // vertical forms
        or >= 0xFF01 and <= 0xFF9F         // full-width and half-width forms
        or >= 0xFFE0 and <= 0xFFE6
        or >= 0x1B000 and <= 0x1B16F       // historic kana
        or >= 0x1F200 and <= 0x1F2FF       // enclosed ideographs
        or >= 0x20000 and <= 0x3FFFD;      // extensions B and later

    private static bool IsHangul(int cp) => cp is >= 0xAC00 and <= 0xD7FF or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F or >= 0xA960 and <= 0xA97F;

    private static bool CannotStartLine(int cp)
    {
        switch (cp)
        {
            // Latin punctuation, also after an ideograph
            case ' ' or '\n' or '!' or '"' or '%' or '\'' or ')' or ',' or '-' or '.' or '/' or ':' or ';' or '?' or ']' or '}':
            case 0xA0 or 0xAD or 0xB0 or 0xB7 or 0xBB:
            case >= 0x2010 and <= 0x2013 or 0x2019 or 0x201D or >= 0x2024 and <= 0x2027 or 0x202F or 0x2030 or 0x2032 or 0x2033 or 0x203A or 0x203C or >= 0x2047 and <= 0x2049:
            case 0x200B or 0x200D or 0x2060 or 0xFEFF or 0x2103 or 0x2109:
            // 、 。 々 〉 》 」 』 】 〕 〗 〙 〛 〜 〞 〟 〻 〼
            case 0x3001 or 0x3002 or 0x3005 or 0x3009 or 0x300B or 0x300D or 0x300F or 0x3011 or 0x3015 or 0x3017 or 0x3019 or >= 0x301B and <= 0x301C or 0x301E or 0x301F or 0x303B or 0x303C:
            // small hiragana and katakana, voicing and iteration marks, ・ ー
            case 0x3041 or 0x3043 or 0x3045 or 0x3047 or 0x3049 or 0x3063 or 0x3083 or 0x3085 or 0x3087 or 0x308E or 0x3095 or 0x3096 or >= 0x3099 and <= 0x309E or 0x30A0:
            case 0x30A1 or 0x30A3 or 0x30A5 or 0x30A7 or 0x30A9 or 0x30C3 or 0x30E3 or 0x30E5 or 0x30E7 or 0x30EE or 0x30F5 or 0x30F6 or >= 0x30FB and <= 0x30FE:
            case >= 0x31F0 and <= 0x31FF:
            // ！ ％ ） ， ． ／ ： ； ？ ］ ｝ ～ ｠ ｡ ｣ ､ ･ and half-width small kana, ￠
            case 0xFF01 or 0xFF05 or 0xFF09 or 0xFF0C or 0xFF0E or 0xFF0F or 0xFF1A or 0xFF1B or 0xFF1F or 0xFF3D or 0xFF5D or 0xFF5E or >= 0xFF60 and <= 0xFF61 or >= 0xFF63 and <= 0xFF65:
            case >= 0xFF67 and <= 0xFF70 or 0xFF9E or 0xFF9F or 0xFFE0:
            // variation selectors and skin tones belong to the character before them
            case >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF or >= 0x1F3FB and <= 0x1F3FF:
                return true;
        }
        return cp is >= 0x0300 and < 0x20000 && Category(cp) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
    }

    private static bool CannotEndLine(int cp) => cp is
        '"' or '#' or '$' or '\'' or '(' or '+' or '[' or '{' or '\\' or 0xA0 or 0xA3 or 0xA5 or 0xAB or 0xB1
        or 0x2018 or 0x201A or 0x201C or 0x201E or 0x202F or 0x2039 or 0x200D or 0x2060 or 0xFEFF or 0x20AC or 0x2116
        or 0x3008 or 0x300A or 0x300C or 0x300E or 0x3010 or 0x3014 or 0x3016 or 0x3018 or 0x301A or 0x301D // 〈 《 「 『 【 〔 〖 〘 〚 〝
        or 0xFF04 or 0xFF08 or 0xFF3B or 0xFF5B or 0xFF5F or 0xFF62 or 0xFFE1 or 0xFFE5 or 0xFFE6; // ＄ （ ［ ｛ ｟ ｢ ￡ ￥ ￦

    private static UnicodeCategory Category(int cp) => CharUnicodeInfo.GetUnicodeCategory(cp);
}
