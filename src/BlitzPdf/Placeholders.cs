using System.Text;

namespace BlitzPdf;

/// <summary>
/// Made-up content for designing a document before the real data exists: texts, names, numbers, colors.
/// Values are random; call <see cref="Seed"/> for the same values on every run (e.g. in tests).
/// </summary>
public static class Placeholders
{
    private static readonly string[] Words =
    [
        "lorem", "ipsum", "dolor", "sit", "amet", "consectetur", "adipiscing", "elit", "sed", "do", "eiusmod", "tempor",
        "incididunt", "ut", "labore", "et", "dolore", "magna", "aliqua", "enim", "ad", "minim", "veniam", "quis", "nostrud",
        "exercitation", "ullamco", "laboris", "nisi", "aliquip", "ex", "ea", "commodo", "consequat", "duis", "aute", "irure",
        "in", "reprehenderit", "voluptate", "velit", "esse", "cillum", "fugiat", "nulla", "pariatur", "excepteur", "sint",
        "occaecat", "cupidatat", "non", "proident", "sunt", "culpa", "qui", "officia", "deserunt", "mollit", "anim", "id", "est",
    ];

    private static readonly string[] FirstNames =
        ["Amina", "Emir", "Lejla", "Tarik", "Sara", "Adnan", "Maja", "Ivan", "Ana", "Marko", "Elena", "Luka", "Nina", "Filip", "Hana", "David"];

    private static readonly string[] LastNames =
        ["Hadžić", "Kovač", "Begić", "Novak", "Horvat", "Babić", "Marić", "Petrović", "Jurić", "Delić", "Knežević", "Vuković"];

    private static readonly string[] Domains = ["example.com", "example.org", "example.net"];

    private static readonly Color[] Palette =
    [
        Colors.Red.Medium, Colors.Pink.Medium, Colors.Purple.Medium, Colors.DeepPurple.Medium, Colors.Indigo.Medium,
        Colors.Blue.Medium, Colors.LightBlue.Medium, Colors.Cyan.Medium, Colors.Teal.Medium, Colors.Green.Medium,
        Colors.LightGreen.Medium, Colors.Lime.Medium, Colors.Yellow.Medium, Colors.Amber.Medium, Colors.Orange.Medium,
        Colors.DeepOrange.Medium, Colors.Brown.Medium, Colors.Grey.Medium, Colors.BlueGrey.Medium,
    ];

    private static readonly Color[] LightPalette =
    [
        Colors.Red.Lighten3, Colors.Pink.Lighten3, Colors.Purple.Lighten3, Colors.DeepPurple.Lighten3, Colors.Indigo.Lighten3,
        Colors.Blue.Lighten3, Colors.LightBlue.Lighten3, Colors.Cyan.Lighten3, Colors.Teal.Lighten3, Colors.Green.Lighten3,
        Colors.LightGreen.Lighten3, Colors.Lime.Lighten3, Colors.Yellow.Lighten3, Colors.Amber.Lighten3, Colors.Orange.Lighten3,
        Colors.DeepOrange.Lighten3, Colors.Brown.Lighten3, Colors.Grey.Lighten3, Colors.BlueGrey.Lighten3,
    ];

    private static readonly Lock Sync = new();
    private static Random s_random = new();

    /// <summary>Restarts the generator, so the values that follow are the same for the same seed.</summary>
    public static void Seed(int seed)
    {
        lock (Sync)
            s_random = new Random(seed);
    }

    private static int Next(int min, int max)
    {
        lock (Sync)
            return s_random.Next(min, max);
    }

    private static T Pick<T>(T[] values) => values[Next(0, values.Length)];

    /// <summary>The classic "Lorem ipsum" paragraph.</summary>
    public static string LoremIpsum() =>
        "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. " +
        "Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat. " +
        "Duis aute irure dolor in reprehenderit in voluptate velit esse cillum dolore eu fugiat nulla pariatur. " +
        "Excepteur sint occaecat cupidatat non proident, sunt in culpa qui officia deserunt mollit anim id est laborum.";

    /// <summary>One to three words, capitalized: a title, a column heading, a product name.</summary>
    public static string Label() => Capitalize(WordsText(Next(1, 4)));

    /// <summary>A sentence of 6 to 14 words.</summary>
    public static string Sentence() => Capitalize(WordsText(Next(6, 15))) + ".";

    /// <summary>A question of 4 to 8 words.</summary>
    public static string Question() => Capitalize(WordsText(Next(4, 9))) + "?";

    /// <summary>A paragraph of 3 to 6 sentences.</summary>
    public static string Paragraph() => string.Join(" ", Enumerable.Range(0, Next(3, 7)).Select(_ => Sentence()));

    /// <summary>Two to four paragraphs, separated by line breaks.</summary>
    public static string Paragraphs() => string.Join("\n", Enumerable.Range(0, Next(2, 5)).Select(_ => Paragraph()));

    /// <summary>First and last name.</summary>
    public static string Name() => $"{Pick(FirstNames)} {Pick(LastNames)}";

    /// <summary>An e-mail address at a reserved example domain.</summary>
    public static string Email() => $"{Pick(Words)}.{Pick(Words)}{Next(1, 100)}@{Pick(Domains)}";

    /// <summary>A made-up phone number in international form, e.g. "+12 34 567 890".</summary>
    public static string PhoneNumber() => $"+{Next(1, 99)} {Next(10, 99)} {Next(100, 999)} {Next(100, 999)}";

    /// <summary>A web address at a reserved example domain.</summary>
    public static string WebpageUrl() => $"https://www.{Pick(Domains)}/{Pick(Words)}-{Pick(Words)}";

    /// <summary>A whole number as text (0–9999).</summary>
    public static string Integer() => Next(0, 10_000).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A number with two decimals as text (0.00–999.99).</summary>
    public static string Decimal() => (Next(0, 100_000) / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A whole percentage as text (0%–100%).</summary>
    public static string Percent() => $"{Next(0, 101)}%";

    /// <summary>An amount with two decimals and a currency sign.</summary>
    public static string Price() => $"{Decimal()} €";

    /// <summary>A date within the last ten years, as <c>yyyy-MM-dd</c>.</summary>
    public static string ShortDate() => DateTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A time of day, as <c>HH:mm</c>.</summary>
    public static string Time() => $"{Next(0, 24):00}:{Next(0, 60):00}";

    /// <summary>A date and time within the ten years before 2026.</summary>
    public static DateTime DateTime() => new DateTime(2026, 1, 1).AddMinutes(-Next(0, 10 * 365 * 24 * 60));

    /// <summary>A saturated color of the Material palette.</summary>
    public static Color Color() => Pick(Palette);

    /// <summary>A light color of the Material palette, suitable behind dark text.</summary>
    public static Color BackgroundColor() => Pick(LightPalette);

    private static string WordsText(int count)
    {
        var sb = new StringBuilder(count * 7);
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
                sb.Append(' ');
            sb.Append(Pick(Words));
        }
        return sb.ToString();
    }

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
