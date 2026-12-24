using System.IO.Compression;

namespace BlitzPdf.Docs;

/// <summary>Receives the document created by a documentation snippet.</summary>
public static class DocCapture
{
    [ThreadStatic]
    private static PdfDocument? t_document;

    public static PdfDocument? Document
    {
        get => t_document;
        set => t_document = value;
    }
}

/// <summary>
/// Images and data used by documentation examples. The same files are written to <see cref="Directory"/>, so
/// complete programs in the docs can load them the way a user would (<c>Image.FromFile("logo.png")</c>).
/// </summary>
public static class DocAssets
{
    private static readonly Lazy<string> s_directory = new(CreateDirectory);
    private static readonly Lazy<byte[]> s_logoPng = new(() => DrawLogo(256));
    private static readonly Lazy<byte[]> s_photoPng = new(() => DrawPhoto(640, 400));

    public static readonly DateTime FixedDate = new(2026, 3, 14, 10, 30, 0);

    /// <summary>A square logo with transparency (PNG, 256 × 256).</summary>
    public static Images.Image Logo => Images.Image.FromBytes(s_logoPng.Value);

    /// <summary>A landscape picture (PNG, 640 × 400).</summary>
    public static Images.Image Photo => Images.Image.FromBytes(s_photoPng.Value);

    public static byte[] LogoPng => s_logoPng.Value;

    /// <summary>The logo as SVG markup: a rounded square with a gradient and a page.</summary>
    public const string LogoSvgMarkup = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" width="64" height="64">
          <defs>
            <linearGradient id="bg" x1="0" y1="0" x2="1" y2="1">
              <stop offset="0" stop-color="#1F4E79" />
              <stop offset="1" stop-color="#2E86C1" />
            </linearGradient>
          </defs>
          <rect x="2" y="2" width="60" height="60" rx="14" fill="url(#bg)" />
          <path d="M20 14 H38 L46 22 V50 H20 Z" fill="#fff" />
          <path d="M38 14 V22 H46" fill="#D6E6F5" />
          <g stroke="#2E86C1" stroke-width="2.5" stroke-linecap="round">
            <line x1="25" y1="30" x2="41" y2="30" />
            <line x1="25" y1="36" x2="41" y2="36" />
            <line x1="25" y1="42" x2="35" y2="42" />
          </g>
        </svg>
        """;

    /// <summary>The logo as an <see cref="Images.SvgImage"/>.</summary>
    public static Images.SvgImage LogoSvg { get; } = Images.SvgImage.Parse(LogoSvgMarkup);

    public static byte[] PhotoPng => s_photoPng.Value;

    /// <summary>Folder with <c>logo.png</c>, <c>logo.svg</c>, <c>photo.png</c> and the sample data files.</summary>
    public static string Directory => s_directory.Value;

    public static IReadOnlyDictionary<string, object?> TemplateVariables { get; } = new Dictionary<string, object?>
    {
        ["logo"] = Logo,
        ["logoSvg"] = LogoSvg,
        ["now"] = FixedDate,
    };

    /// <summary>The order used across the documentation (getting started, templates).</summary>
    public static Order SampleOrder { get; } = new(
        "2026-0042",
        new DateTime(2026, 3, 14),
        new DateTime(2026, 3, 28),
        new Party("Northwind Supplies Ltd.", ["14 Harbour Street", "Bristol BS1 4QA", "United Kingdom"], "GB123456789"),
        new Party("Contoso Design Studio", ["221 Market Avenue", "Leeds LS1 6AB", "United Kingdom"], "GB987654321"),
        [
            new OrderItem("Ergonomic office chair", 4, 189.00m),
            new OrderItem("Standing desk, 160 × 80 cm", 2, 459.90m),
            new OrderItem("Monitor arm, dual", 4, 74.50m),
            new OrderItem("Cable management kit", 6, 18.25m),
            new OrderItem("Desk lamp, LED", 4, 39.99m),
            new OrderItem("Installation and assembly", 1, 120.00m),
        ],
        0.20m,
        "Payment within 14 days. Thank you for your business!");

    /// <summary>Revenue, target and costs per month (chart examples).</summary>
    public static IReadOnlyList<MonthTotal> Months { get; } =
    [
        new("Jan", 42_300m, 40_000m, 31_200m),
        new("Feb", 39_800m, 41_000m, 30_100m),
        new("Mar", 47_500m, 43_000m, 33_900m),
        new("Apr", 51_200m, 45_000m, 35_400m),
        new("May", 49_900m, 47_000m, 36_800m),
        new("Jun", 56_700m, 49_000m, 38_100m),
    ];

    /// <summary>Revenue per month and region (one record per pair).</summary>
    public static IReadOnlyList<Sale> Sales { get; } =
    [
        .. new[] { ("Jan", 18.2m, 14.1m, 10.0m), ("Feb", 16.9m, 13.5m, 9.4m), ("Mar", 20.3m, 15.8m, 11.4m),
                   ("Apr", 21.7m, 17.2m, 12.3m), ("May", 20.8m, 16.9m, 12.2m), ("Jun", 23.9m, 19.1m, 13.7m) }
            .SelectMany(m => new[] { new Sale(m.Item1, "North", m.Item2), new Sale(m.Item1, "South", m.Item3), new Sale(m.Item1, "West", m.Item4) }),
    ];

    /// <summary>Costs by category (pie examples).</summary>
    public static IReadOnlyList<Expense> Expenses { get; } =
    [
        new("Salaries", 118_400m),
        new("Rent", 36_000m),
        new("Marketing", 24_900m),
        new("Software", 15_300m),
        new("Travel", 9_800m),
        new("Other", 6_100m),
    ];

    /// <summary>Products with their sales of the last twelve weeks (sparkline examples).</summary>
    public static IReadOnlyList<ProductTrend> Products { get; } =
    [
        new("Office chair", 18_420m, [31, 34, 29, 36, 38, 35, 41, 44, 40, 47, 49, 52]),
        new("Standing desk", 22_910m, [22, 21, 25, 24, 20, 19, 23, 18, 17, 19, 16, 15]),
        new("Monitor arm", 6_380m, [12, 14, 13, 15, 14, 16, 15, 17, 16, 18, 17, 19]),
        new("Desk lamp", 3_150m, [9, 8, 11, 7, 10, 12, 6, 9, 11, 8, 10, 9]),
    ];

    /// <summary>Delivery distance and time for two couriers (scatter examples).</summary>
    public static IReadOnlyList<Delivery> Deliveries { get; } = CreateDeliveries();

    private static Delivery[] CreateDeliveries()
    {
        var random = new Random(7);
        return
        [
            .. Enumerable.Range(0, 40).Select(i =>
            {
                var express = i % 2 == 0;
                var km = Math.Round(2 + random.NextDouble() * 38, 1);
                var minutes = Math.Round((express ? 12 : 20) + km * (express ? 1.6 : 2.3) + (random.NextDouble() - 0.5) * 18, 0);
                return new Delivery(express ? "Express" : "Standard", km, minutes);
            }),
        ];
    }

    public static object TemplateData(string name) => name switch
    {
        "sales" => new { months = Months, sales = Sales, expenses = Expenses, deliveries = Deliveries },
        "order" => new { order = SampleOrder },
        "products" => new { products = Products },
        "people" => new
        {
            people = new[]
            {
                new { Name = "Ada Lovelace", Role = "Mathematician", Born = 1815 },
                new { Name = "Grace Hopper", Role = "Computer scientist", Born = 1906 },
                new { Name = "Alan Turing", Role = "Mathematician", Born = 1912 },
                new { Name = "Margaret Hamilton", Role = "Software engineer", Born = 1936 },
            },
        },
        _ => throw new ArgumentException($"Unknown sample data set '{name}'.", nameof(name)),
    };

    private static string CreateDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "blitzpdf-docs-assets");
        System.IO.Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "logo.png"), LogoPng);
        File.WriteAllBytes(Path.Combine(directory, "photo.png"), PhotoPng);
        File.WriteAllText(Path.Combine(directory, "logo.svg"), LogoSvgMarkup);
        return directory;
    }

    // ---- Procedural pictures -----------------------------------------------------------------

    private static byte[] DrawLogo(int size)
    {
        var rgba = new byte[size * size * 4];
        double s = size;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                // Rounded square with a diagonal blue gradient.
                var inside = RoundedRect(x + 0.5, y + 0.5, 8, 8, s - 16, s - 16, s * 0.22);
                if (inside <= 0)
                    continue;
                var t = (x + y) / (2 * s);
                var (r, g, b) = Mix((31, 78, 121), (46, 134, 193), t);

                // A white "page" with a folded corner in the middle.
                var px = (x - s * 0.30) / (s * 0.40);
                var py = (y - s * 0.22) / (s * 0.56);
                var fold = 0.28;
                if (px is >= 0 and <= 1 && py is >= 0 and <= 1 && !(px > 1 - fold * 0.7 && py < fold * 0.7 && (1 - px) + py < fold * 0.7))
                {
                    (r, g, b) = (255, 255, 255);
                    // Three text lines on the page.
                    foreach (var line in new[] { 0.45, 0.60, 0.75 })
                        if (Math.Abs(py - line) < 0.035 && px > 0.15 && px < 0.85 - (line > 0.7 ? 0.25 : 0))
                            (r, g, b) = Mix((31, 78, 121), (46, 134, 193), t);
                }
                Set(rgba, size, x, y, r, g, b, (byte)Math.Round(255 * Math.Min(1, inside)));
            }
        }
        return PngWriter.Encode(size, size, rgba, alpha: true);
    }

    private static byte[] DrawPhoto(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                double fx = x / (double)width, fy = y / (double)height;
                var (r, g, b) = Mix((120, 180, 230), (255, 214, 170), fy * 1.4); // sky
                var sun = Math.Sqrt(Math.Pow(fx - 0.72, 2) + Math.Pow((fy - 0.32) * height / width, 2));
                if (sun < 0.07)
                    (r, g, b) = (255, 236, 179);
                var far = 0.58 + 0.08 * Math.Sin(fx * 9) + 0.04 * Math.Sin(fx * 23 + 1);
                var near = 0.72 + 0.07 * Math.Sin(fx * 5 + 2) + 0.03 * Math.Sin(fx * 17);
                if (fy > far)
                    (r, g, b) = Mix((88, 129, 87), (52, 97, 71), (fy - far) * 3);
                if (fy > near)
                    (r, g, b) = Mix((58, 90, 64), (35, 61, 45), (fy - near) * 3);
                Set(rgba, width, x, y, r, g, b, 255);
            }
        }
        return PngWriter.Encode(width, height, rgba, alpha: false);
    }

    /// <summary>Coverage (0–1) of a pixel by a rounded rectangle, with one pixel of anti-aliasing.</summary>
    private static double RoundedRect(double x, double y, double left, double top, double width, double height, double radius)
    {
        var cx = Math.Clamp(x, left + radius, left + width - radius);
        var cy = Math.Clamp(y, top + radius, top + height - radius);
        var distance = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - radius;
        return Math.Clamp(0.5 - distance, 0, 1);
    }

    private static (byte R, byte G, byte B) Mix((int R, int G, int B) a, (int R, int G, int B) b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return ((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    private static void Set(byte[] rgba, int width, int x, int y, byte r, byte g, byte b, byte a)
    {
        var i = (y * width + x) * 4;
        rgba[i] = r;
        rgba[i + 1] = g;
        rgba[i + 2] = b;
        rgba[i + 3] = a;
    }
}

public sealed record Party(string Name, string[] AddressLines, string TaxId);

public sealed record MonthTotal(string Month, decimal Revenue, decimal Target, decimal Costs);

public sealed record Sale(string Month, string Region, decimal Revenue);

public sealed record Expense(string Category, decimal Amount);

public sealed record ProductTrend(string Name, decimal Revenue, int[] Weekly);

public sealed record Delivery(string Courier, double Distance, double Minutes);

public sealed record OrderItem(string Description, int Quantity, decimal UnitPrice)
{
    public decimal Total => Quantity * UnitPrice;
}

public sealed record Order(
    string Number, DateTime IssueDate, DateTime DueDate, Party Seller, Party Buyer,
    IReadOnlyList<OrderItem> Items, decimal VatRate, string Note)
{
    public decimal Subtotal => Items.Sum(i => i.Total);

    public decimal Vat => Math.Round(Subtotal * VatRate, 2);

    public decimal Total => Subtotal + Vat;
}

/// <summary>Minimal PNG encoder (8-bit RGB or RGBA, no filtering) for generated documentation images.</summary>
public static class PngWriter
{
    private static readonly uint[] s_crcTable = BuildCrcTable();

    public static byte[] Encode(int width, int height, byte[] rgba, bool alpha)
    {
        var channels = alpha ? 4 : 3;
        var raw = new byte[height * (width * channels + 1)];
        var o = 0;
        for (var y = 0; y < height; y++)
        {
            raw[o++] = 0; // filter: none
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                raw[o++] = rgba[i];
                raw[o++] = rgba[i + 1];
                raw[o++] = rgba[i + 2];
                if (alpha)
                    raw[o++] = rgba[i + 3];
            }
        }

        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
            z.Write(raw);

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        WriteBigEndian(header, 0, (uint)width);
        WriteBigEndian(header, 4, (uint)height);
        header[8] = 8; // bit depth
        header[9] = (byte)(alpha ? 6 : 2); // color type: RGBA or RGB
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        var buffer = new byte[12 + data.Length];
        WriteBigEndian(buffer, 0, (uint)data.Length);
        for (var i = 0; i < 4; i++)
            buffer[4 + i] = (byte)type[i];
        data.CopyTo(buffer, 8);
        var crc = 0xFFFFFFFFu;
        for (var i = 4; i < 8 + data.Length; i++)
            crc = s_crcTable[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
        WriteBigEndian(buffer, 8 + data.Length, crc ^ 0xFFFFFFFFu);
        output.Write(buffer);
    }

    private static void WriteBigEndian(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
