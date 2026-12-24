namespace BlitzPdf.Barcodes;

/// <summary>A linear barcode as an array of modules (true = dark bar) with the quiet zones required by the standard.</summary>
public sealed class LinearBarcode
{
    internal LinearBarcode(bool[] modules, int quietLeft, int quietRight, string text)
    {
        Modules = modules;
        QuietZoneLeft = quietLeft;
        QuietZoneRight = quietRight;
        Text = text;
    }

    /// <summary>Symbol modules without quiet zones.</summary>
    public IReadOnlyList<bool> Modules { get; }

    /// <summary>Light modules to the left of the symbol.</summary>
    public int QuietZoneLeft { get; }

    /// <summary>Light modules to the right of the symbol.</summary>
    public int QuietZoneRight { get; }

    /// <summary>Human-readable text below the barcode (for EAN-13 including the check digit).</summary>
    public string Text { get; }

    /// <summary>Total width in modules (including quiet zones).</summary>
    public int TotalModules => QuietZoneLeft + Modules.Count + QuietZoneRight;
}

/// <summary>Code 128 (ISO/IEC 15417): ASCII 0–127; long digit runs are encoded two at a time (set C).</summary>
public static class Code128
{
    // Bar/space widths (6 elements, 11 modules); 106 = STOP (7 elements, 13 modules).
    private static readonly string[] Patterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    ];

    private const int StartA = 103, StartB = 104, StartC = 105, Stop = 106;
    private const int CodeA = 101, CodeB = 100, CodeC = 99;

    internal static IReadOnlyList<string> PatternTable => Patterns;

    /// <exception cref="ArgumentException">Empty text or a character outside ASCII 0–127.</exception>
    public static LinearBarcode Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
            throw new ArgumentException("Code 128: the text is empty.", nameof(text));
        var bad = text.FirstOrDefault(c => c > 127);
        if (bad != default)
            throw new ArgumentException($"Code 128 supports only ASCII characters (0–127), but the text contains '{bad}'.", nameof(text));

        var values = Values(text);
        var checksum = values[0];
        for (var i = 1; i < values.Count; i++)
            checksum += values[i] * i;
        values.Add(checksum % 103);
        values.Add(Stop);

        var modules = new List<bool>(values.Count * 11 + 2);
        foreach (var value in values)
        {
            var dark = true;
            foreach (var width in Patterns[value])
            {
                for (var k = 0; k < width - '0'; k++)
                    modules.Add(dark);
                dark = !dark;
            }
        }
        return new LinearBarcode([.. modules], 10, 10, text);
    }

    /// <summary>Symbols (without check and STOP): set C for 4+ digits (at the start/end) or 6+ in the middle, A for control characters, otherwise B.</summary>
    private static List<int> Values(string text)
    {
        var result = new List<int>();
        char set = '\0';
        var i = 0;
        while (i < text.Length)
        {
            var digits = DigitRun(text, i);
            var useC = digits >= 2 && (digits == text.Length - i && digits % 2 == 0 && (i == 0 || digits >= 4)
                                       || i == 0 && digits >= 4
                                       || digits >= 6);
            if (useC)
            {
                Switch('C');
                // Odd run: the last digit goes into A/B.
                var pairs = digits / 2;
                for (var p = 0; p < pairs; p++, i += 2)
                    result.Add((text[i] - '0') * 10 + (text[i + 1] - '0'));
                continue;
            }

            var c = text[i];
            if (c < 32)
                Switch('A');
            else if (c >= 96 || set != 'A')
                Switch(set == 'A' && c < 96 ? 'A' : 'B');
            result.Add(set == 'A' ? (c < 32 ? c + 64 : c - 32) : c - 32);
            i++;
        }
        return result;

        void Switch(char target)
        {
            if (set == target)
                return;
            result.Add(set == '\0'
                ? target switch { 'A' => StartA, 'B' => StartB, _ => StartC }
                : target switch { 'A' => CodeA, 'B' => CodeB, _ => CodeC });
            set = target;
        }
    }

    private static int DigitRun(string text, int start)
    {
        var i = start;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
            i++;
        return i - start;
    }
}

/// <summary>EAN-13 (GTIN-13): 12 digits (the check digit is computed) or 13 digits (the check digit is verified).</summary>
public static class Ean13
{
    private static readonly string[] L = ["0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011"];
    private static readonly string[] G = ["0100111", "0110011", "0011011", "0100001", "0011101", "0111001", "0000101", "0010001", "0001001", "0010111"];
    private static readonly string[] R = ["1110010", "1100110", "1101100", "1000010", "1011100", "1001110", "1010000", "1000100", "1001000", "1110100"];
    private static readonly string[] Parity = ["LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL"];

    /// <summary>Check digit for the first 12 digits.</summary>
    public static int CheckDigit(ReadOnlySpan<char> twelveDigits)
    {
        if (twelveDigits.Length != 12 || twelveDigits.ContainsAnyExceptInRange('0', '9'))
            throw new ArgumentException("EAN-13: the check digit is computed from exactly 12 digits.");
        var sum = 0;
        for (var i = 0; i < 12; i++)
            sum += (twelveDigits[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return (10 - sum % 10) % 10;
    }

    /// <exception cref="ArgumentException">Not 12/13 digits, or the check digit is incorrect.</exception>
    public static LinearBarcode Encode(string digits)
    {
        ArgumentNullException.ThrowIfNull(digits);
        var s = digits.Trim();
        if (s.Length is not (12 or 13) || s.AsSpan().ContainsAnyExceptInRange('0', '9'))
            throw new ArgumentException($"EAN-13 requires 12 or 13 digits, but '{digits}' was given.", nameof(digits));
        var check = CheckDigit(s.AsSpan(0, 12));
        if (s.Length == 13 && s[12] - '0' != check)
            throw new ArgumentException($"EAN-13 '{s}': wrong check digit (expected {check}).", nameof(digits));
        if (s.Length == 12)
            s += (char)('0' + check);

        var pattern = new System.Text.StringBuilder("101", 95);
        var parity = Parity[s[0] - '0'];
        for (var i = 1; i <= 6; i++)
            pattern.Append(parity[i - 1] == 'L' ? L[s[i] - '0'] : G[s[i] - '0']);
        pattern.Append("01010");
        for (var i = 7; i <= 12; i++)
            pattern.Append(R[s[i] - '0']);
        pattern.Append("101");

        return new LinearBarcode([.. pattern.ToString().Select(c => c == '1')], 11, 7, s);
    }
}
