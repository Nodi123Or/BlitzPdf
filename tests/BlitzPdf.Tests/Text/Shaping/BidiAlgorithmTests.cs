using System.IO.Compression;
using BlitzPdf.Text.Shaping;

namespace BlitzPdf.Tests.Text.Shaping;

public class BidiAlgorithmTests
{
    private const string Alef = "\u05D0", Bet = "\u05D1", Gimel = "\u05D2", Dalet = "\u05D3";

    private static int[] Order(BidiParagraph p, int start, int end)
    {
        var order = new int[end - start];
        p.ReorderLine(start, end, order);
        return order;
    }

    private static int[] Order(string text, BidiDirection direction)
    {
        var p = BidiAlgorithm.Resolve(text.AsSpan(), direction);
        return Order(p, 0, text.Length);
    }

    [Fact]
    public void Plain_left_to_right_text_needs_no_bidi()
    {
        Assert.False(BidiAlgorithm.NeedsBidi("Hello, world! 123 (x) éß"));
        Assert.True(BidiAlgorithm.NeedsBidi("abc " + Alef));
        Assert.True(BidiAlgorithm.NeedsBidi("abc \u0628"));
        Assert.True(BidiAlgorithm.NeedsBidi("abc\u202Edef"));
        Assert.True(BidiAlgorithm.NeedsBidi("a\u2067b"));
        Assert.True(BidiAlgorithm.NeedsBidi("\uD83A\uDD00")); // Adlam, outside the BMP
        Assert.False(BidiAlgorithm.NeedsBidi([0x61, 0x1F600]));
        Assert.True(BidiAlgorithm.NeedsBidi([0x61, 0x1E900]));

        var p = BidiAlgorithm.Resolve("Hello".AsSpan(), BidiDirection.Auto);
        Assert.Equal(0, p.ParagraphLevel);
        Assert.False(p.HasRightToLeft);
        Assert.Equal([0, 1, 2, 3, 4], Order(p, 0, 5));
    }

    [Fact]
    public void Right_to_left_word_inside_left_to_right_text_is_reversed()
    {
        var text = "abc " + Alef + Bet + Gimel + " def";
        var p = BidiAlgorithm.Resolve(text.AsSpan(), BidiDirection.LeftToRight);
        Assert.Equal(0, p.ParagraphLevel);
        Assert.True(p.HasRightToLeft);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 1, 1, 1, 0, 0, 0, 0 }, p.Levels.ToArray());
        Assert.Equal([0, 1, 2, 3, 6, 5, 4, 7, 8, 9, 10], Order(p, 0, text.Length));
    }

    [Fact]
    public void Left_to_right_word_inside_right_to_left_paragraph_keeps_its_order()
    {
        var text = "abc " + Alef + Bet + Gimel;
        var p = BidiAlgorithm.Resolve(text.AsSpan(), BidiDirection.RightToLeft);
        Assert.Equal(1, p.ParagraphLevel);
        Assert.Equal(new byte[] { 2, 2, 2, 1, 1, 1, 1 }, p.Levels.ToArray());
        Assert.Equal([6, 5, 4, 3, 0, 1, 2], Order(p, 0, text.Length));
    }

    [Fact]
    public void Auto_direction_uses_the_first_strong_character()
    {
        Assert.Equal(1, BidiAlgorithm.Resolve((Alef + " abc").AsSpan(), BidiDirection.Auto).ParagraphLevel);
        Assert.Equal(0, BidiAlgorithm.Resolve(("abc " + Alef).AsSpan(), BidiDirection.Auto).ParagraphLevel);
        Assert.Equal(1, BidiAlgorithm.Resolve(("123 (" + Alef).AsSpan(), BidiDirection.Auto).ParagraphLevel);
        Assert.Equal(0, BidiAlgorithm.Resolve("123".AsSpan(), BidiDirection.Auto).ParagraphLevel);
        // P2: characters inside an isolate do not count.
        Assert.Equal(0, BidiAlgorithm.Resolve(("\u2067" + Alef + "\u2069 a").AsSpan(), BidiDirection.Auto).ParagraphLevel);
        Assert.Equal(1, BidiAlgorithm.Resolve("\u0628a".AsSpan(), BidiDirection.Auto).ParagraphLevel); // Arabic letter (AL)
    }

    [Fact]
    public void Numbers_run_left_to_right_inside_right_to_left_text()
    {
        var text = Alef + Bet + Gimel + " 123";
        var p = BidiAlgorithm.Resolve(text.AsSpan(), BidiDirection.Auto);
        Assert.Equal(new byte[] { 1, 1, 1, 1, 2, 2, 2 }, p.Levels.ToArray());
        Assert.Equal([4, 5, 6, 3, 2, 1, 0], Order(p, 0, text.Length));

        // A European number after an Arabic letter becomes an Arabic number (W2); separators between numbers join them (W4).
        p = BidiAlgorithm.Resolve("\u0628 1,5".AsSpan(), BidiDirection.Auto);
        Assert.Equal(new byte[] { 1, 1, 2, 2, 2 }, p.Levels.ToArray());

        // European terminators next to a number belong to it (W5): "$10" stays together.
        p = BidiAlgorithm.Resolve((Alef + " $10").AsSpan(), BidiDirection.Auto);
        Assert.Equal(new byte[] { 1, 1, 2, 2, 2 }, p.Levels.ToArray());
    }

    [Fact]
    public void Paired_brackets_take_the_direction_of_their_content()
    {
        // Brackets around right-to-left text inside right-to-left text: everything is level 1.
        Assert.Equal([4, 3, 2, 1, 0], Order(Alef + "(" + Bet + ")" + Gimel, BidiDirection.LeftToRight));

        // N0 b: a bracket pair containing a strong character of the embedding direction takes that direction, so the
        // closing bracket does not stick to the Hebrew word before it.
        var text = "a(b " + Alef + ")" + Bet;
        var p = BidiAlgorithm.Resolve(text.AsSpan(), BidiDirection.LeftToRight);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 1, 0, 1 }, p.Levels.ToArray());

        // Without the bracket rule the ")" between two Hebrew letters would be level 1 (N1).
        p = BidiAlgorithm.Resolve(("a b " + Alef + ")" + Bet).AsSpan(), BidiDirection.LeftToRight);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 1, 1, 1 }, p.Levels.ToArray());

        // N0 c: only opposite-direction content; the context before the pair decides.
        p = BidiAlgorithm.Resolve((Alef + " (a) b").AsSpan(), BidiDirection.RightToLeft);
        Assert.Equal(new byte[] { 1, 1, 1, 2, 1, 1, 2 }, p.Levels.ToArray());
    }

    [Fact]
    public void Mirrored_characters()
    {
        Assert.Equal(')', BidiAlgorithm.GetMirror('('));
        Assert.Equal('(', BidiAlgorithm.GetMirror(')'));
        Assert.Equal('>', BidiAlgorithm.GetMirror('<'));
        Assert.Equal('[', BidiAlgorithm.GetMirror(']'));
        Assert.Equal(0x00BB, BidiAlgorithm.GetMirror(0x00AB));
        Assert.Equal(0x2265, BidiAlgorithm.GetMirror(0x2264));
        Assert.Equal('a', BidiAlgorithm.GetMirror('a'));
        Assert.Equal(0x05D0, BidiAlgorithm.GetMirror(0x05D0));
    }

    [Fact]
    public void Explicit_embeddings_overrides_and_isolates()
    {
        // RLO forces left-to-right letters to run right to left; the controls themselves are removed (X9).
        var text = "ab\u202Ecd\u202Cef";
        var p = BidiAlgorithm.Resolve(text.AsSpan(), BidiDirection.LeftToRight);
        Assert.True(p.IsRemoved(2));
        Assert.True(p.IsRemoved(5));
        Assert.False(p.IsRemoved(3));
        Assert.Equal(1, p.Levels[3]);
        Assert.Equal(1, p.Levels[4]);
        Assert.Equal(0, p.Levels[6]);
        var visible = Order(p, 0, text.Length).Where(i => !p.IsRemoved(i)).ToArray();
        Assert.Equal([0, 1, 4, 3, 6, 7], visible);

        // An isolate is a neutral towards its surroundings: "a [RLI] b [PDI] c" keeps a, b, c in order even though
        // the isolate has a right-to-left level inside.
        text = "a\u2067b" + Alef + "\u2069c";
        p = BidiAlgorithm.Resolve(text.AsSpan(), BidiDirection.LeftToRight);
        Assert.Equal(new byte[] { 0, 0, 2, 1, 0, 0 }, p.Levels.ToArray());
        Assert.False(p.IsRemoved(1)); // isolate controls stay
    }

    [Fact]
    public void Lines_are_reordered_independently_and_trailing_whitespace_gets_the_paragraph_level()
    {
        //          0123    45     6   78     9
        var text = "ab " + Alef + Bet + " " + Gimel + Dalet + " cd";
        var p = BidiAlgorithm.Resolve(text.AsSpan(), BidiDirection.LeftToRight);
        Assert.Equal(new byte[] { 0, 0, 0, 1, 1, 1, 1, 1, 0, 0, 0 }, p.Levels.ToArray());

        // One line: the whole Hebrew phrase is reversed.
        Assert.Equal([0, 1, 2, 7, 6, 5, 4, 3, 8, 9, 10], Order(p, 0, 11));

        // Broken inside the phrase: each line reverses only its own part (L2 applies per line) and the space at the
        // end of the first line stays at the end (L1), instead of jumping in front of the Hebrew word.
        Assert.Equal([0, 1, 2, 4, 3, 5], Order(p, 0, 6));
        Assert.Equal([7, 6, 8, 9, 10], Order(p, 6, 11));

        var levels = new byte[6];
        p.GetLineLevels(0, 6, levels);
        Assert.Equal(new byte[] { 0, 0, 0, 1, 1, 0 }, levels);

        // Tabs (segment separators) and the whitespace before them also get the paragraph level.
        p = BidiAlgorithm.Resolve((Alef + " \t" + Bet).AsSpan(), BidiDirection.LeftToRight);
        levels = new byte[4];
        p.GetLineLevels(0, 4, levels);
        Assert.Equal(new byte[] { 1, 0, 0, 1 }, levels);
    }

    [Fact]
    public void Utf16_input_reports_levels_per_char()
    {
        var text = "a\uD83A\uDD00\uD83A\uDD01b"; // two Adlam letters (right to left, supplementary plane)
        var p = BidiAlgorithm.Resolve(text.AsSpan(), BidiDirection.LeftToRight);
        Assert.Equal(6, p.Length);
        Assert.Equal(new byte[] { 0, 1, 1, 1, 1, 0 }, p.Levels.ToArray());

        var q = BidiAlgorithm.Resolve([0x61, 0x1E900, 0x1E901, 0x62], BidiDirection.LeftToRight);
        Assert.Equal(new byte[] { 0, 1, 1, 0 }, q.Levels.ToArray());
        Assert.Equal([0, 2, 1, 3], Order(q, 0, 4));
    }

    [Fact]
    public void Reorder_visual_reverses_nested_levels()
    {
        var order = new int[6];
        BidiAlgorithm.ReorderVisual([0, 1, 2, 2, 1, 0], order);
        Assert.Equal([0, 4, 2, 3, 1, 5], order);
        BidiAlgorithm.ReorderVisual([1, 1, 1], order.AsSpan(0, 3));
        Assert.Equal([2, 1, 0], order[..3]);
    }

    [Fact]
    public void Empty_text()
    {
        var p = BidiAlgorithm.Resolve(ReadOnlySpan<char>.Empty, BidiDirection.Auto);
        Assert.Equal(0, p.Length);
        Assert.Equal(0, p.ParagraphLevel);
        Assert.Equal(1, BidiAlgorithm.Resolve(ReadOnlySpan<char>.Empty, BidiDirection.RightToLeft).ParagraphLevel);
    }

    // ----- Unicode conformance files ------------------------------------------------------------------------------
    // TestData/Bidi holds a sample of the official files (Unicode 18.0): every 101st case of BidiTest.txt and every
    // 23rd line of BidiCharacterTest.txt. Set BLITZPDF_UCD_DIR to a directory with the complete files to run them all.

    private static IEnumerable<string> Lines(string name)
    {
        var full = Environment.GetEnvironmentVariable("BLITZPDF_UCD_DIR");
        if (!string.IsNullOrEmpty(full) && File.Exists(Path.Combine(full, name + ".txt")))
        {
            foreach (var line in File.ReadLines(Path.Combine(full, name + ".txt")))
                yield return line;
            yield break;
        }

        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "Bidi", name + ".subset.txt.gz");
        using var reader = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        while (reader.ReadLine() is { } line)
            yield return line;
    }

    private static bool Matches(BidiParagraph p, int length, string[] expectedLevels, int[] expectedOrder)
    {
        var levels = new byte[length];
        p.GetLineLevels(0, length, levels);
        for (var i = 0; i < length; i++)
            if (expectedLevels[i] != "x" && int.Parse(expectedLevels[i]) != levels[i])
                return false;
        var order = new int[length];
        p.ReorderLine(0, length, order);
        return order.Where(i => expectedLevels[i] != "x").SequenceEqual(expectedOrder);
    }

    [Fact]
    public void Conformance_BidiTest()
    {
        int total = 0, failed = 0;
        string? firstFailure = null;
        string[] expectedLevels = [];
        int[] expectedOrder = [];
        foreach (var line in Lines("BidiTest"))
        {
            if (line.Length == 0 || line[0] == '#')
                continue;
            if (line.StartsWith("@Levels:", StringComparison.Ordinal))
            {
                expectedLevels = line[8..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                continue;
            }
            if (line.StartsWith("@Reorder:", StringComparison.Ordinal))
            {
                expectedOrder = line[9..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(int.Parse).ToArray();
                continue;
            }
            if (line[0] == '@')
                continue;

            var parts = line.Split(';');
            var classes = parts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<BidiClass>).ToArray();
            var directions = int.Parse(parts[1]);
            for (var d = 0; d < 3; d++) // bit 0: auto, bit 1: LTR, bit 2: RTL
            {
                if ((directions & 1 << d) == 0)
                    continue;
                total++;
                var p = BidiAlgorithm.ResolveClasses(classes, default, (BidiDirection)d);
                if (!Matches(p, classes.Length, expectedLevels, expectedOrder))
                {
                    failed++;
                    firstFailure ??= $"{line} (direction {(BidiDirection)d})";
                }
            }
        }

        Assert.True(total > 5_000, $"only {total} cases found");
        Assert.True(failed == 0, $"{failed} of {total} cases failed; first: {firstFailure}");
    }

    [Fact]
    public void Conformance_BidiCharacterTest()
    {
        int total = 0, failed = 0;
        string? firstFailure = null;
        foreach (var line in Lines("BidiCharacterTest"))
        {
            if (line.Length == 0 || line[0] == '#')
                continue;
            var parts = line.Split(';');
            var codePoints = parts[0].Split(' ').Select(x => Convert.ToInt32(x, 16)).ToArray();
            var direction = parts[1] switch
            {
                "0" => BidiDirection.LeftToRight,
                "1" => BidiDirection.RightToLeft,
                _ => BidiDirection.Auto,
            };
            total++;
            var p = BidiAlgorithm.Resolve(codePoints, direction);
            var ok = p.ParagraphLevel == int.Parse(parts[2])
                     && Matches(p, codePoints.Length, parts[3].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                         parts[4].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray());
            if (!ok)
            {
                failed++;
                firstFailure ??= line;
            }
        }

        Assert.True(total > 3_000, $"only {total} cases found");
        Assert.True(failed == 0, $"{failed} of {total} cases failed; first: {firstFailure}");
    }
}
