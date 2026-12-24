using System.Globalization;
using System.Text;

namespace BlitzPdf.Samples;

// Models and deterministic data generation for the Invoice and Report scenarios.
// The C# version and the template version of a document use the same data: same data → same document.

internal sealed record Party(string Name, string[] AddressLines, string TaxId);

internal sealed record InvoiceItem(string Description, decimal Quantity, string Unit, decimal UnitPrice)
{
    public decimal Total => Math.Round(Quantity * UnitPrice, 2);
}

internal sealed record Invoice(string Number, DateTime IssueDate, DateTime DueDate, Party Seller, Party Buyer,
    IReadOnlyList<InvoiceItem> Items, decimal VatRate, string Note)
{
    public decimal Subtotal => Items.Sum(i => i.Total);
    public decimal Vat => Math.Round(Subtotal * VatRate, 2);
    public decimal Total => Subtotal + Vat;
}

internal sealed record ReportParagraph(string Text);

internal sealed record ReportSubsection(string Title, IReadOnlyList<ReportParagraph> Paragraphs, IReadOnlyList<string> Bullets);

internal sealed record ReportSection(string Title, IReadOnlyList<ReportSubsection> Subsections);

internal sealed record Report(string Title, string Subtitle, string Author, DateTime Date, IReadOnlyList<ReportSection> Sections);

internal static class SampleData
{
    public static readonly DateTime FixedDate = new(2026, 1, 1, 12, 0, 0);

    /// <summary>"1,234.56" — independent of the system culture.</summary>
    public static string Format(decimal value) => value.ToString("N2", CultureInfo.InvariantCulture);

    /// <summary>"2026-01-15" (ISO 8601) — independent of the system culture.</summary>
    public static string Format(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static readonly string[] Products =
    [
        "Consulting services – requirements analysis", "Web application development (orders module)", "Server hosting and maintenance",
        "Business software licence", "User training", "User interface design", "Payment gateway integration",
        "Data migration from the legacy system", "Technical support (block of hours)", "Mobile app development",
        "SEO optimisation and analytics", "Security review and testing", "Reports and dashboards",
        "Content translation and localisation", "Product photography for the catalogue", "Social media management",
    ];

    private static readonly string[] Units = ["pcs", "hr", "mo.", "pack"];

    public static Invoice Invoice(int items = 24, int seed = 118)
    {
        var rng = new Rng(seed);
        var list = new List<InvoiceItem>();
        for (var i = 0; i < items; i++)
        {
            var product = Products[rng.Next(Products.Length)];
            var unit = Units[rng.Next(Units.Length)];
            var qty = unit == "hr" ? rng.Next(2, 40) : rng.Next(1, 6);
            var price = Math.Round((decimal)(rng.Next(1500, 250000) / 100.0), 2);
            list.Add(new InvoiceItem(product, qty, unit, price));
        }
        return new Invoice(
            $"2026-{seed:000}",
            new DateTime(2026, 1, 15),
            new DateTime(2026, 2, 14),
            new Party("Digital Workshop Ltd.", ["7 Riverside Avenue", "LS1 4AP Leeds", "United Kingdom"], "4201234560008"),
            new Party("Smith & Carter Trading Ltd.", ["12 King Street", "BS1 4RN Bristol", "United Kingdom"], "4209876540003"),
            list,
            0.17m,
            "Payment is due within 30 days to account 1610000012345678 (Example Bank). Please quote the invoice number " +
            "as the payment reference. For any questions about this invoice, contact us at billing@digitalworkshop.example.");
    }

    private static readonly string[] Words =
    [
        "analysis", "market", "customers", "growth", "sales", "online", "channel", "brand", "quality", "price", "delivery",
        "users", "experience", "offer", "segment", "trend", "category", "spending", "trust", "competition",
        "strategy", "data", "result", "period", "region", "Leeds", "Bristol", "York", "Oxford", "Cardiff",
        "cosmetics", "clothing", "footwear", "jewellery", "perfumes", "products", "order", "payment", "return", "discount",
        "season", "request", "condition", "network", "platform", "promotion", "loyalty", "share", "estimate", "goals",
        "significantly", "steadily", "faster", "mostly", "especially", "generally", "also", "however", "additionally", "regularly",
        "is", "are", "was", "has been", "remains", "shows", "grows", "declines", "affects", "depends", "offers", "seeks",
        "in", "on", "for", "with", "from", "to", "through", "towards", "between", "and", "or", "but", "while", "when", "because",
        "international", "local", "smaller", "larger", "new", "existing", "seasonal", "domestic", "well-known",
    ];

    private static readonly string[] SectionTitles =
    [
        "Introduction and methodology", "Market overview", "Product categories", "Customer behaviour", "Delivery and payment",
        "Competition and prices", "Marketing and social media", "Conclusions and recommendations",
    ];

    public static Report Report(int sections = 8, int seed = 2026)
    {
        var rng = new Rng(seed);
        var list = new List<ReportSection>();
        for (var s = 0; s < sections; s++)
        {
            var subsections = new List<ReportSubsection>();
            var subCount = 2 + rng.Next(2);
            for (var u = 0; u < subCount; u++)
            {
                var paragraphs = Enumerable.Range(0, 2 + rng.Next(3)).Select(_ => new ReportParagraph(Paragraph(rng))).ToList();
                var bullets = u % 2 == 1 ? Enumerable.Range(0, 3 + rng.Next(3)).Select(_ => Sentence(rng, 5, 12)).ToList() : [];
                subsections.Add(new ReportSubsection($"{s + 1}.{u + 1} {Capitalize(Sentence(rng, 2, 4).TrimEnd('.'))}", paragraphs, bullets));
            }
            list.Add(new ReportSection($"{s + 1}. {SectionTitles[s % SectionTitles.Length]}", subsections));
        }
        return new Report("Online shopping in Europe", "Annual report on online shops 2026",
            "Analytics department", FixedDate, list);
    }

    private static string Paragraph(Rng rng)
    {
        var sb = new StringBuilder();
        var sentences = 3 + rng.Next(5);
        for (var i = 0; i < sentences; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(Sentence(rng, 8, 22));
        }
        return sb.ToString();
    }

    private static string Sentence(Rng rng, int min, int max)
    {
        var count = rng.Next(min, max + 1);
        var sb = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            if (i > 0) sb.Append(i % 7 == 6 ? ", " : " ");
            sb.Append(Words[rng.Next(Words.Length)]);
        }
        sb.Append('.');
        return Capitalize(sb.ToString());
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>Small deterministic generator (xorshift), independent of the System.Random implementation.</summary>
    private sealed class Rng(int seed)
    {
        private uint _state = (uint)seed * 2654435761u + 1;

        public int Next(int max) => (int)(NextUInt() % (uint)max);

        public int Next(int min, int max) => min + Next(max - min);

        private uint NextUInt()
        {
            var x = _state;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            return _state = x;
        }
    }
}
