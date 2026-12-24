using System.IO.Compression;
using BlitzPdf.Fonts;
using BlitzPdf.Samples;

namespace BlitzPdf.Tests.Performance;

/// <summary>The process-wide caches (font subsets, kerning pairs) must never change the output.</summary>
public sealed class CacheTests
{
    private static readonly string[] Texts =
        [.. Enumerable.Range(0, 24).Select(i => $"AV To {(char)('a' + i)}{(char)('B' + i)} {i} čćž")];

    /// <summary>A library with its own copies of the fonts, so its caches start empty.</summary>
    private static FontLibrary FreshFonts()
    {
        var library = new FontLibrary();
        library.Register(FontFace.Load(FontLibrary.Default.Get("Lato").Data.ToArray()), "Lato");
        return library;
    }

    private static byte[] Render(string text, FontLibrary fonts, CompressionLevel level)
    {
        var document = new PdfDocument { Fonts = fonts, Compression = level };
        document.Info.CreationDate = new DateTimeOffset(SampleData.FixedDate, TimeSpan.Zero);
        document.AddPage(page => page.Content.Text(text));
        return document.ToArray();
    }

    [Theory]
    [InlineData(CompressionLevel.Fastest)]
    [InlineData(CompressionLevel.Optimal)]
    [InlineData(CompressionLevel.NoCompression)]
    public void Cached_subsets_match_fresh_ones(CompressionLevel level)
    {
        var expected = Texts.Select(t => Render(t, FreshFonts(), level)).ToList();
        var shared = FreshFonts();
        // More glyph sets than the cache holds, each one twice in a row (a hit) and again after eviction.
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < Texts.Length; i++)
            {
                Assert.Equal(expected[i], Render(Texts[i], shared, level));
                Assert.Equal(expected[i], Render(Texts[i], shared, level));
            }
        }
    }

    [Fact]
    public void Compression_level_is_part_of_the_cache_key()
    {
        var shared = FreshFonts();
        Render(Texts[0], shared, CompressionLevel.Fastest);
        Assert.Equal(Render(Texts[0], FreshFonts(), CompressionLevel.SmallestSize), Render(Texts[0], shared, CompressionLevel.SmallestSize));
    }

    [Fact]
    public void Caches_are_safe_for_parallel_documents()
    {
        var expected = Texts.Select(t => Render(t, FreshFonts(), CompressionLevel.Fastest)).ToList();
        var shared = FreshFonts();
        Parallel.For(0, 480, i => Assert.Equal(expected[i % Texts.Length], Render(Texts[i % Texts.Length], shared, CompressionLevel.Fastest)));
    }

    [Fact]
    public void Kerning_cache_returns_the_table_values()
    {
        var face = FontLibrary.Default.Get("Lato");
        // Far more pairs than slots, so entries are replaced constantly; the second lookup is a hit.
        for (ushort left = 0; left < 300; left++)
        {
            for (ushort right = 0; right < 300; right++)
            {
                var expected = face.Kerning.Get(left, right);
                Assert.Equal(expected, face.GetKerning(left, right));
                Assert.Equal(expected, face.GetKerning(left, right));
            }
        }
    }
}
