using BlitzPdf.Fonts;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Tests.Fonts;

namespace BlitzPdf.Tests.Text;

public class KerningTests
{
    [Fact]
    public void Lato_and_other_fonts_have_gpos_kerning()
    {
        var lato = FontFaceTests.Lato("Regular");
        Assert.True(lato.HasKerning);
        Assert.True(lato.GetKerning(lato.GetGlyphId('T'), lato.GetGlyphId('o')) < 0, "T-o should be kerned");
        Assert.Equal(0, lato.GetKerning(lato.GetGlyphId('l'), lato.GetGlyphId('l')));

        foreach (var file in new[] { "NotoSans-Regular.ttf", "SourceSans3-Regular.otf" })
        {
            var face = FontFace.Load(TestFiles.TestFont(file));
            Assert.True(face.HasKerning, file);
            Assert.True(face.GetKerning(face.GetGlyphId('A'), face.GetGlyphId('V')) < 0, $"A-V should be kerned in {file}");
        }
    }

    [Fact]
    public void Font_without_kerning_returns_zero()
    {
        var subsetWithoutGpos = FontFace.Load(
            BlitzPdf.Fonts.FontSubsetter.Subset(FontFaceTests.Lato("Regular"), Enumerable.Repeat(true, 100).ToArray()));
        Assert.False(subsetWithoutGpos.HasKerning);
        Assert.Equal(0, subsetWithoutGpos.GetKerning(1, 2));
    }
}
