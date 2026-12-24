using System.Buffers.Binary;
using System.IO.Compression;

namespace BlitzPdf.Benchmarks;

public sealed record Product(string Name, string Category, int Quantity, decimal Price);

public sealed record Month(string Name, double Revenue, double Costs, double Target);

public sealed record Store(string Name, string Summary, IReadOnlyList<Product> Products, IReadOnlyList<Month> Months);

/// <summary>Deterministic input: the same stores and photos in every run and on every machine.</summary>
public static class BenchmarkData
{
    /// <summary>Different photos in one document; longer documents repeat them.</summary>
    public const int PhotoCount = 10;

    private static readonly string[] Cities = ["Lisbon", "Oslo", "Ljubljana", "Tallinn", "Graz", "Porto", "Bergen", "Zagreb", "Ghent", "Malmö", "Cork", "Brno"];
    private static readonly string[] Adjectives = ["Compact", "Classic", "Wireless", "Foldable", "Ergonomic", "Recycled", "Premium", "Everyday"];
    private static readonly string[] Nouns = ["desk lamp", "office chair", "notebook set", "monitor arm", "keyboard", "bookshelf", "backpack", "headphones", "water bottle"];
    private static readonly string[] Categories = ["Lighting", "Furniture", "Stationery", "Electronics", "Accessories"];
    private static readonly string[] MonthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    private static readonly string[] Words =
    [
        "sales", "customers", "store", "season", "delivery", "stock", "prices", "growth", "orders", "returns", "quality", "market",
        "increased", "remained", "improved", "declined", "steadily", "slightly", "and", "while", "because", "with", "during", "after",
        "the", "new", "local", "online", "larger", "smaller", "weekly", "campaign", "assortment", "demand", "supply", "average",
    ];

    public static IReadOnlyList<Store> Stores(int count)
    {
        var random = new Random(2026);
        return [.. Enumerable.Range(1, count).Select(number => CreateStore(random, number))];
    }

    /// <summary>PNG files, 640 × 400 pixels, RGB without transparency, a little over 100 KB each.</summary>
    public static IReadOnlyList<byte[]> Photos() => [.. Enumerable.Range(0, PhotoCount).Select(i => CreatePhoto(640, 400, i))];

    private static Store CreateStore(Random random, int number)
    {
        var products = Enumerable.Range(0, 14).Select(_ => new Product(
            $"{Pick(random, Adjectives)} {Pick(random, Nouns)}", Pick(random, Categories),
            random.Next(1, 240), random.Next(290, 48_900) / 100m)).ToArray();
        var months = MonthNames.Select(name =>
        {
            var revenue = random.Next(20_000, 90_000);
            return new Month(name, revenue, revenue * (0.5 + random.NextDouble() * 0.3), 55_000);
        }).ToArray();
        return new Store($"{number}. {Pick(random, Cities)} store", Paragraph(random, 80), products, months);
    }

    private static string Paragraph(Random random, int words)
    {
        var text = new List<string>(words);
        for (var i = 0; i < words; i++)
        {
            var word = Pick(random, Words);
            text.Add(i % 13 == 0 ? char.ToUpperInvariant(word[0]) + word[1..] : i % 13 == 12 || i == words - 1 ? word + "." : word);
        }
        return string.Join(' ', text);
    }

    private static string Pick(Random random, string[] values) => values[random.Next(values.Length)];

    /// <summary>A landscape with a gradient sky, hills and a little noise (so that it compresses like a photo, not like a drawing).</summary>
    private static byte[] CreatePhoto(int width, int height, int seed)
    {
        var random = new Random(seed);
        var rows = new byte[height * (1 + width * 3)];
        var position = 0;
        for (var y = 0; y < height; y++)
        {
            rows[position++] = 0; // PNG filter of the row: none
            for (var x = 0; x < width; x++)
            {
                double u = x / (double)width, v = y / (double)height;
                var hill = 0.62 + 0.1 * Math.Sin(u * 7 + seed) + 0.04 * Math.Sin(u * 19 + seed * 2);
                var (r, g, b) = v > hill ? (70 - v * 30, 120 - v * 50 + seed * 4, 70.0) : (110 + v * 130, 170 + v * 50, 235 - v * 60 - seed * 3);
                var noise = random.Next(4);
                rows[position++] = (byte)(r + noise);
                rows[position++] = (byte)(g + noise);
                rows[position++] = (byte)(b + noise);
            }
        }

        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(rows);
        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bits per channel
        header[9] = 2; // RGB
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, data.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        output.Write(type);
        output.Write(data);
        var crc = Crc(Crc(0xFFFFFFFF, type), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(number, crc);
        output.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return crc;
    }
}
