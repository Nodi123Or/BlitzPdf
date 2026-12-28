using BlitzPdf.Fonts;

namespace BlitzPdf.Text;

/// <summary>
/// Emoji of several characters (UTS #51): with a skin tone, joined ones (families, professions), flags, keycaps, and
/// signs that a variation selector asks to be in color. They must come from one font, which makes one glyph of them.
/// </summary>
internal static class EmojiSequence
{
    private const int Joiner = 0x200D, Keycap = 0x20E3, TextStyle = 0xFE0E, EmojiStyle = 0xFE0F, LastTag = 0xE007F;

    /// <summary>A character that only appears in a sequence: the paragraph needs the full shaping engine.</summary>
    public static bool IsPart(int cp) => cp is EmojiStyle or Keycap or >= 0x1F3FB and <= 0x1F3FF or >= 0x1F1E6 and <= 0x1F1FF or >= 0xE0020 and <= LastTag;

    /// <summary>Signs that a line may break between: pictures, not their parts.</summary>
    public static bool IsPicture(int cp) => cp is >= 0x1F300 and <= 0x1FAFF and not (>= 0x1F3FB and <= 0x1F3FF);

    /// <summary>The end of the sequence that starts at <paramref name="start"/>, or -1 if no sequence does.</summary>
    public static int End(ReadOnlySpan<char> text, int start, int limit)
    {
        var first = At(text, start, limit, out var i);
        if (first is >= 0x1F1E6 and <= 0x1F1FF)
        {
            var second = At(text, i, limit, out var end);
            return second is >= 0x1F1E6 and <= 0x1F1FF ? end : -1;
        }
        if (first is (>= '0' and <= '9') or '#' or '*')
        {
            var next = At(text, i, limit, out var after);
            if (next == EmojiStyle)
            {
                i = after;
                next = At(text, i, limit, out after);
            }
            return next == Keycap ? after : -1;
        }
        if (first < 0xA9)
            return -1;

        var sequence = false;
        while (true)
        {
            var next = At(text, i, limit, out var after);
            if (next == TextStyle)
                return -1;
            if (next is EmojiStyle or (>= 0x1F3FB and <= 0x1F3FF))
            {
                sequence = true;
                i = after;
                next = At(text, i, limit, out after);
            }
            if (next is >= 0xE0020 and < LastTag)
            {
                // A flag of a region: its letters as invisible characters.
                while (next is >= 0xE0020 and <= LastTag)
                {
                    i = after;
                    if (next == LastTag)
                    {
                        sequence = true;
                        break;
                    }
                    next = At(text, i, limit, out after);
                }
                next = At(text, i, limit, out after);
            }
            if (next != Joiner || first < 0x2190)
                return sequence ? i : -1;
            var joined = At(text, after, limit, out var end);
            if (joined < 0x2190 || IsPart(joined))
                return sequence ? i : -1;
            sequence = true;
            i = end;
        }
    }

    /// <summary>The font for a sequence: the first one with colors that has its first character; null = whichever font has it.</summary>
    public static FontFace? Font(FontLibrary library, Text.TextStyle style, FontFace primary, int cp)
    {
        if (IsColor(primary))
            return primary;
        if (style.FontFallbacks is { } own)
            foreach (var family in own)
                if (library.Get(family, style.FontWeight, style.Italic) is var face && IsColor(face))
                    return face;
        foreach (var family in library.FallbackFamilies)
            if (library.Get(family, style.FontWeight, style.Italic) is var face && IsColor(face))
                return face;
        return null;

        bool IsColor(FontFace face) => face.Colors is not null && face.HasGlyph(cp);
    }

    private static int At(ReadOnlySpan<char> text, int index, int limit, out int end)
    {
        end = index;
        if (index >= limit)
            return -1;
        end = index + 1;
        var c = text[index];
        if (!char.IsHighSurrogate(c) || end >= limit || !char.IsLowSurrogate(text[end]))
            return c;
        return char.ConvertToUtf32(c, text[end++]);
    }
}
