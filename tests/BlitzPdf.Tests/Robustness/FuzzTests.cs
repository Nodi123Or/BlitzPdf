using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using BlitzPdf.Data;
using BlitzPdf.Fonts;
using BlitzPdf.Images;
using BlitzPdf.Layout;
using BlitzPdf.Samples;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Robustness;

/// <summary>
/// Corrupted inputs (deterministic fuzzing, fixed seed): the library may throw ONLY the documented exception
/// for that input (never IndexOutOfRange, NullReference, OutOfMemory…) and must not hang.
/// </summary>
/// <remarks>
/// Contract: image → <see cref="ImageFormatException"/>, font → <see cref="FontFormatException"/>,
/// XLSX/CSV → <see cref="FormatException"/>, template → <see cref="TemplateException"/>
/// (or <see cref="LayoutException"/> when a valid input describes content that does not fit, e.g. an image with extreme proportions).
/// </remarks>
public sealed class FuzzTests
{
    private static readonly TimeSpan CaseTimeout = TimeSpan.FromSeconds(10);

    /// <summary>More cases for a manual, longer run: BLITZPDF_FUZZ_SCALE=20 dotnet test …</summary>
    private static readonly int Scale = int.TryParse(Environment.GetEnvironmentVariable("BLITZPDF_FUZZ_SCALE"), out var scale) && scale > 0 ? scale : 1;

    /// <summary>Runs a case; returns null if it passed or threw an allowed exception, otherwise a failure description.</summary>
    private static string? Run(string label, Action action, params Type[] allowed) =>
        Run(label, action, e => allowed.Any(t => t.IsInstanceOfType(e)));

    private static string? Run(string label, Action action, Func<Exception, bool> allowed)
    {
        var task = Task.Run(() =>
        {
            try
            {
                action();
                return null;
            }
            catch (Exception e) when (allowed(e))
            {
                return null;
            }
            catch (Exception e)
            {
                return $"{label}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}";
            }
        });
        return task.Wait(CaseTimeout) ? task.Result : $"{label}: hung (> {CaseTimeout.TotalSeconds} s)";
    }

    private static void AssertNoFailures(List<string> failures) =>
        Assert.True(failures.Count == 0, $"{failures.Count} failures; first:\n{failures.FirstOrDefault()}");

    // ---- Mutations ------------------------------------------------------------------------------------

    private static byte[] Mutate(byte[] source, Random random, int start = 0, int end = -1)
    {
        var data = (byte[])source.Clone();
        if (end < 0 || end > data.Length)
            end = data.Length;
        switch (random.Next(5))
        {
            case 0: // a few random bytes
                for (var i = random.Next(1, 9); i > 0; i--)
                    data[random.Next(start, end)] = (byte)random.Next(256);
                break;
            case 1: // a single bit
                data[random.Next(start, end)] ^= (byte)(1 << random.Next(8));
                break;
            case 2: // truncation
                return data[..random.Next(0, data.Length)];
            case 3: // extreme values (0x00 / 0xFF) in a short run
                var at = random.Next(start, end);
                var value = (byte)(random.Next(2) == 0 ? 0x00 : 0xFF);
                for (var i = at; i < Math.Min(end, at + random.Next(1, 5)); i++)
                    data[i] = value;
                break;
            default: // insert or delete a block
                var pos = random.Next(start, end);
                var length = random.Next(1, 64);
                return random.Next(2) == 0
                    ? [.. data[..pos], .. Enumerable.Range(0, length).Select(_ => (byte)random.Next(256)), .. data[pos..]]
                    : [.. data[..pos], .. data[Math.Min(data.Length, pos + length)..]];
        }
        return data;
    }

    /// <summary>Mutates the content of one PNG chunk and fixes its CRC, so the change reaches the decoder.</summary>
    private static byte[] MutatePngChunk(byte[] png, Random random)
    {
        var chunks = new List<(int Offset, int Length)>();
        for (var pos = 8; pos + 12 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos));
            chunks.Add((pos, length));
            pos += 12 + length;
        }
        var (offset, size) = chunks[random.Next(chunks.Count)];
        var data = (byte[])png.Clone();
        if (size > 0)
        {
            for (var i = random.Next(1, 5); i > 0; i--)
                data[offset + 8 + random.Next(size)] = (byte)(random.Next(3) switch { 0 => 0, 1 => 0xFF, _ => random.Next(256) });
        }
        var crc = Crc32.Compute(data.AsSpan(offset + 4, 4 + size));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset + 8 + size), crc);
        return data;
    }

    private static byte[] Png(int colorType, int bitDepth, bool interlace = false, bool palette = false) =>
        TestPng.Encode(new TestPng.Spec(colorType, bitDepth, interlace, 12)
        {
            Palette = palette ? [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255] : null,
            Pixel = q => colorType switch
            {
                3 => [q],
                0 => [q * ((1 << bitDepth) - 1) / 3],
                4 => [q * ((1 << bitDepth) - 1) / 3, (1 << bitDepth) - 1],
                2 => [q, 3 - q, q / 2],
                _ => [q, 3 - q, q / 2, 3],
            },
        });

    private static void RenderImage(byte[] bytes)
    {
        var image = Image.FromBytes(bytes);
        var document = new PdfDocument();
        document.AddPage(p => p.Content.Image(image));
        document.ToArray();
    }

    // ---- Images ---------------------------------------------------------------------------------------

    [Fact]
    public void Corrupted_png_throws_only_image_format_exception()
    {
        byte[][] sources = [SampleImages.Logo(), SampleImages.Figure(), Png(3, 2, palette: true), Png(0, 16, interlace: true), Png(4, 8), Png(2, 8, interlace: true)];
        var random = new Random(1101);
        var failures = new List<string>();
        for (var i = 0; i < 600 * Scale; i++)
        {
            var source = sources[i % sources.Length];
            var bytes = i % 2 == 0 ? MutatePngChunk(source, random) : Mutate(source, random, 8);
            if (Run($"png #{i}", () => RenderImage(bytes), typeof(ImageFormatException), typeof(LayoutException)) is { } failure)
                failures.Add(failure);
        }
        AssertNoFailures(failures);
    }

    [Fact]
    public void Corrupted_jpeg_throws_only_image_format_exception()
    {
        var source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"));
        var random = new Random(1102);
        var failures = new List<string>();
        for (var i = 0; i < 400 * Scale; i++)
        {
            var bytes = Mutate(source, random, 2, Math.Min(source.Length, 700)); // headers (SOF, DQT, DHT…)
            if (Run($"jpeg #{i}", () => RenderImage(bytes), typeof(ImageFormatException), typeof(LayoutException)) is { } failure)
                failures.Add(failure);
        }
        AssertNoFailures(failures);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(100_000, 100_000)]
    [InlineData(int.MaxValue, 1)]
    public void Png_with_impossible_dimensions_is_rejected(int width, int height)
    {
        var png = SampleImages.Logo();
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc32.Compute(png.AsSpan(12, 17)));
        Assert.Throws<ImageFormatException>(() => RenderImage(png));
    }

    // ---- Fonts ----------------------------------------------------------------------------------------

    private static void RenderWithFont(byte[] bytes)
    {
        var library = new FontLibrary();
        library.Register(bytes);
        var face = library.Get(library.Families[0]);
        var document = new PdfDocument { Fonts = library };
        document.AddPage(p => p.Content.Text("Ab čžš AV To 123 — ﬁ €", s => s.WithFont(face.FamilyName)));
        document.ToArray();
    }

    [Theory]
    [InlineData("Lato-Regular.ttf", 1103)]
    [InlineData("Lato-BoldItalic.ttf", 1104)]
    public void Corrupted_truetype_font_throws_only_font_format_exception(string file, int seed)
    {
        var source = File.ReadAllBytes(TestFiles.Font(file));
        FuzzFont(source, seed, 300);
    }

    [Fact]
    public void Corrupted_opentype_cff_font_throws_only_font_format_exception()
    {
        var source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestFonts", "SourceSans3-Regular.otf"));
        FuzzFont(source, 1105, 200);
    }

    private static void FuzzFont(byte[] source, int seed, int cases)
    {
        var face = FontFace.Load(source);
        var numTables = BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(4));
        var tables = Enumerable.Range(0, numTables)
            .Select(i => (Offset: BinaryPrimitives.ReadInt32BigEndian(source.AsSpan(12 + 16 * i + 8)),
                          Length: BinaryPrimitives.ReadInt32BigEndian(source.AsSpan(12 + 16 * i + 12))))
            .Where(t => t.Length > 0)
            .ToArray();
        Assert.True(face.NumGlyphs > 0);

        var random = new Random(seed);
        var failures = new List<string>();
        for (var i = 0; i < cases * Scale; i++)
        {
            byte[] bytes;
            if (i % 3 == 0)
            {
                bytes = Mutate(source, random, 0, 12 + 16 * numTables); // table directory
            }
            else
            {
                var (offset, length) = tables[random.Next(tables.Length)];
                bytes = Mutate(source, random, offset, offset + Math.Min(length, 4096)); // start of a table (headers, offsets)
            }
            // fsType "Restricted" is an intentional embedding prohibition (license), not corruption.
            if (Run($"font #{i}", () => RenderWithFont(bytes),
                    e => e is FontFormatException || e is InvalidOperationException && e.Message.Contains("embedding", StringComparison.Ordinal)) is { } failure)
                failures.Add(failure);
        }
        AssertNoFailures(failures);
    }

    // ---- Data -----------------------------------------------------------------------------------------

    [Fact]
    public void Corrupted_xlsx_throws_only_format_exception()
    {
        var source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "shops.xlsx"));
        var random = new Random(1106);
        var failures = new List<string>();
        for (var i = 0; i < 200 * Scale; i++)
        {
            var bytes = i % 2 == 0 ? Mutate(source, random) : MutateZipEntry(source, random);
            if (Run($"xlsx #{i}", () => XlsxReader.Read(new MemoryStream(bytes)), typeof(FormatException)) is { } failure)
                failures.Add(failure);
        }
        AssertNoFailures(failures);
    }

    /// <summary>A valid ZIP with corrupted XML in one part (workbook, sheet, shared strings, rels).</summary>
    private static byte[] MutateZipEntry(byte[] xlsx, Random random)
    {
        using var input = new ZipArchive(new MemoryStream(xlsx), ZipArchiveMode.Read);
        var output = new MemoryStream();
        var target = input.Entries[random.Next(input.Entries.Count)].FullName;
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in input.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                var text = reader.ReadToEnd();
                if (entry.FullName == target)
                    text = MutateText(text, random, "<>/\"='&;# 0123456789-.:ABCDEFGHrstvcnx");
                using var writer = new StreamWriter(zip.CreateEntry(entry.FullName).Open());
                writer.Write(text);
            }
        }
        return output.ToArray();
    }

    private static string MutateText(string text, Random random, string alphabet)
    {
        var sb = new StringBuilder(text);
        for (var n = random.Next(1, 6); n > 0 && sb.Length > 0; n--)
        {
            var pos = random.Next(sb.Length);
            switch (random.Next(3))
            {
                case 0: sb[pos] = alphabet[random.Next(alphabet.Length)]; break;
                case 1: sb.Insert(pos, alphabet[random.Next(alphabet.Length)]); break;
                default: sb.Remove(pos, Math.Min(sb.Length - pos, random.Next(1, 20))); break;
            }
        }
        return sb.ToString();
    }

    [Fact]
    public void Arbitrary_csv_throws_only_format_exception()
    {
        var random = new Random(1107);
        var failures = new List<string>();
        for (var i = 0; i < 1000 * Scale; i++)
        {
            var csv = new string(Enumerable.Range(0, random.Next(0, 80)).Select(_ => "ab,;\"\"\n\r\t 1"[random.Next(11)]).ToArray());
            var options = new CsvOptions { Delimiter = random.Next(2) == 0 ? ',' : ';', HasHeader = random.Next(4) != 0 };
            if (Run($"csv #{i} {csv.ReplaceLineEndings("⏎")}", () =>
                {
                    var table = CsvReader.ReadText(csv, options);
                    foreach (var row in table.Rows)
                        for (var c = 0; c < table.Columns.Count; c++)
                            _ = row[c];
                }, typeof(FormatException)) is { } failure)
                failures.Add(failure);
        }
        AssertNoFailures(failures);
    }

    // ---- Templates ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shops", 1108)]
    [InlineData("invoice", 1109)]
    [InlineData("label", 1110)]
    public void Corrupted_template_throws_only_template_exception(string sample, int seed)
    {
        var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", sample, sample + ".blitzpdf.xml"));
        object data = sample switch
        {
            "shops" => new { shops = JsonDocumentShops() },
            "invoice" => new { invoice = SampleData.Invoice() },
            _ => System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", "label", "label.json"))).RootElement,
        };
        var variables = new Dictionary<string, object?>
        {
            ["source"] = "x.xlsx", ["now"] = SampleData.FixedDate, ["generator"] = "BlitzPdf",
            ["logo"] = Image.FromBytes(SampleImages.Logo()),
        };

        var random = new Random(seed);
        var failures = new List<string>();
        for (var i = 0; i < 150 * Scale; i++)
        {
            var mutated = MutateText(xml, random, "<>/\"'={}()[]., -+*?:!&|#0123456789abcdefghijklmnopqrstuvwxyz");
            if (Run($"{sample} #{i}", () =>
                {
                    var template = PdfTemplate.Parse(mutated, AppContext.BaseDirectory, sample);
                    template.CreateDocument(data, variables).ToArray();
                }, typeof(TemplateException), typeof(LayoutException)) is { } failure)
                failures.Add(failure);
        }
        AssertNoFailures(failures);
    }

    private static List<SampleShop> JsonDocumentShops() =>
        System.Text.Json.JsonSerializer.Deserialize<List<ShopRow>>(File.ReadAllText(TestFiles.Data("shops.json")))!
            .Take(30).Select(s => new SampleShop(s.Name, s.Website, s.Category, s.Products, s.Note)).ToList();

    [Fact]
    public void Arbitrary_expressions_throw_only_template_exception()
    {
        string[] tokens = ["a", "b.c", "items", "items[0]", "0", "1.5", "-", "+", "*", "/", "%", "(", ")", "[", "]", ",", ".", "?", ":",
            "==", "!=", "<", ">=", "&&", "||", "!", "\"s\"", "'t'", "null", "true", "count(", "sum(", "format(", "upper(", "url(",
            "join(", "if(", "default(", "round(", "x:N2", ":dd.MM.yyyy", "}", "{"];
        var random = new Random(1111);
        var failures = new List<string>();
        var data = new { a = 3, b = new { c = "text" }, items = new[] { 1, 2, 3 } };
        for (var i = 0; i < 1500 * Scale; i++)
        {
            var expression = string.Join(" ", Enumerable.Range(0, random.Next(1, 8)).Select(_ => tokens[random.Next(tokens.Length)]));
            var xml = $"<document><page><content><text>{{{System.Security.SecurityElement.Escape(expression)}}}</text></content></page></document>";
            if (Run($"expression #{i} {expression}", () => PdfTemplate.Parse(xml).CreateDocument(data).ToArray(), typeof(TemplateException)) is { } failure)
                failures.Add(failure);
        }
        AssertNoFailures(failures);
    }
}
