using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using BlitzPdf.Fonts;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Samples;
using BlitzPdf.Templates;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Performance;

/// <summary>
/// Guards for the performance optimizations: the byte-identity tests ensure the output
/// stays the same, while these check that the savings do not silently disappear (and broke nothing along the way).
/// </summary>
[Collection(nameof(SoloTests))]
public sealed class PerformanceTests
{
    private static List<SampleShop> Shops() =>
        JsonSerializer.Deserialize<List<ShopRow>>(File.ReadAllText(TestFiles.Data("shops.json")))!
            .Select(s => new SampleShop(s.Name, s.Website, s.Category, s.Products, s.Note)).ToList();

    private static long Allocated(Action action)
    {
        // Only the current thread is measured: lazy building of large lists and background compression would move
        // some allocations to worker threads (depending on how busy the thread pool is), so here everything runs on
        // the current thread.
        ElementSource.ForceEager = true;
        PdfWriter.ForceSequential = true;
        try
        {
            action(); // JIT, fonts, caches
            var before = GC.GetAllocatedBytesForCurrentThread();
            action();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        finally
        {
            ElementSource.ForceEager = false;
            PdfWriter.ForceSequential = false;
        }
    }

    [Fact]
    public void Shaped_glyph_stays_8_bytes()
    {
        // The largest share of allocations for long paragraphs: the width is computed from runs, not stored per character.
        Assert.Equal(8, Unsafe.SizeOf<ShapedGlyph>());
    }

    [Fact]
    public void Shops_document_allocates_less_than_2_mb()
    {
        // Description + layout + PDF in memory, 6 pages.
        var shops = Shops();
        var bytes = Allocated(() => ShopsDocument.Create(shops, "x.xlsx", SampleData.FixedDate).ToArray());
        Assert.True(bytes < 2 * 1024 * 1024, $"Allocated {bytes / 1024} KB");
    }

    [Fact]
    public void ToArray_allocates_only_the_result_beyond_writing()
    {
        var document = ShopsDocument.Create(Shops(), "x.xlsx", SampleData.FixedDate);
        // Minimum of many measurements, taken in turns: parallel tests share the ArrayPool, so a measurement may miss the pool.
        var (toArray, toNull) = (long.MaxValue, long.MaxValue);
        for (var i = 0; i < 40; i++)
        {
            toArray = Math.Min(toArray, Allocated(() => document.ToArray()));
            toNull = Math.Min(toNull, Allocated(() => document.WriteTo(Stream.Null)));
        }
        var size = document.ToArray().Length;
        // Without a MemoryStream the difference is the final array (+ a little); MemoryStream used to cost ~3× the PDF size.
        Assert.InRange(toArray - toNull, size, size * 3 / 2);
    }

    [Fact]
    public void Embedded_fonts_are_read_in_place()
    {
        var face = FontLibrary.Default.Get(FontLibrary.DefaultFamily);
        Assert.False(MemoryMarshal.TryGetArray(face.Data, out _), "The embedded font was copied into a managed array.");
        Assert.True(face.NumGlyphs > 0);
    }

    [Fact]
    public void Glyph_unicode_map_keeps_first_code_point_and_allocates_pages_lazily()
    {
        var map = new GlyphUnicodeMap(3000);
        Assert.Equal(0, map[2999]);
        map.SetIfEmpty(5, 'a');
        map.SetIfEmpty(5, 'b');
        map.SetIfEmpty(2999, 0x1F600);
        Assert.Equal('a', map[5]);
        Assert.Equal(0x1F600, map[2999]);
        Assert.Equal(0, map[6]);
        Assert.Equal(0, map[1000]);

        var pages = (Array)typeof(GlyphUnicodeMap).GetField("_pages", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(map)!;
        Assert.Equal(2, pages.Cast<object?>().Count(p => p is not null));
    }

    [Fact]
    public void Box_patch_copy_includes_every_field()
    {
        var fields = typeof(BoxPatch).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        var source = new BoxPatch();
        foreach (var field in fields)
            field.SetValue(source, SampleValue(Nullable.GetUnderlyingType(field.FieldType) ?? field.FieldType));

        var copy = new BoxPatch();
        copy.CopyFrom(source);
        foreach (var field in fields)
            Assert.True(Equals(field.GetValue(source), field.GetValue(copy)), $"CopyFrom does not copy '{field.Name}'.");

        static object SampleValue(Type type) => type switch
        {
            _ when type == typeof(double) => 7.5,
            _ when type == typeof(int) => 3,
            _ when type == typeof(bool) => true,
            _ when type == typeof(string) => "x",
            _ when type == typeof(Color) => Color.FromHex("#123456"),
            _ when type.IsEnum => Enum.GetValues(type).GetValue(1)!,
            _ when type == typeof(PatchExtras) => new PatchExtras { Rotate = 12, Section = "s", MaxLines = 2 },
            _ => throw new InvalidOperationException($"Add a sample value for {type}."),
        };
    }

    [Fact]
    public void Dynamic_box_attributes_match_constant_ones_and_do_not_leak()
    {
        // Per-thread buffer: dynamic attributes produce the same as constants, and the values of one box
        // (background, text color) must not leak into the next one.
        const string dynamicXml = """
            <document>
              <page>
                <content>
                  <column>
                    <foreach item="r" in="rows">
                      <text background="{r.bg}" padding="2">{r.name}</text>
                    </foreach>
                    <text color="{color}" padding="{pad}">colored</text>
                    <text padding="{pad}">plain</text>
                  </column>
                </content>
              </page>
            </document>
            """;
        const string constantXml = """
            <document>
              <page>
                <content>
                  <column>
                    <text background="#FF0000" padding="2">a</text>
                    <text background="#0000FF" padding="2">b</text>
                    <text color="#00FF00" padding="4">colored</text>
                    <text padding="4">plain</text>
                  </column>
                </content>
              </page>
            </document>
            """;
        var data = new Dictionary<string, object?>
        {
            ["rows"] = new[] { new { name = "a", bg = "#FF0000" }, new { name = "b", bg = "#0000FF" } },
            ["color"] = "#00FF00",
            ["pad"] = "4",
        };

        var expected = PdfTemplate.Parse(constantXml).CreateDocument(new Dictionary<string, object?>()).ToArray();
        Assert.Equal(expected, PdfTemplate.Parse(dynamicXml).CreateDocument(data).ToArray());
    }
}
