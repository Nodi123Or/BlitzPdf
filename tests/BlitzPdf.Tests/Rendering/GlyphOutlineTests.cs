using BlitzPdf.Fonts;
using BlitzPdf.Tests.Infrastructure;

namespace BlitzPdf.Tests.Rendering;

/// <summary>Glyph outlines from TrueType ('glyf', simple and composite glyphs) and CFF (Type 2 charstrings).</summary>
public sealed class GlyphOutlineTests
{
    private static FontFace Lato => FontLibrary.Default.Get("Lato");

    private static readonly Lazy<FontFace> SourceSans = new(() => FontFace.Load(TestFiles.TestFont("SourceSans3-Regular.otf")));

    private static int Contours(GlyphOutline outline) => outline.Verbs.Count(v => v == GlyphOutline.Move);

    private static (float XMin, float YMin, float XMax, float YMax) ControlBox(GlyphOutline outline)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        for (var i = 0; i < outline.Coords.Length; i += 2)
        {
            x0 = Math.Min(x0, outline.Coords[i]); x1 = Math.Max(x1, outline.Coords[i]);
            y0 = Math.Min(y0, outline.Coords[i + 1]); y1 = Math.Max(y1, outline.Coords[i + 1]);
        }
        return (x0, y0, x1, y1);
    }

    /// <summary>Signed area of the flattened outline (shoelace): the ink of the glyph in square font units.</summary>
    private static double Area(FlatOutline flat)
    {
        double area = 0;
        var start = 0;
        foreach (var end in flat.ContourEnds)
        {
            for (var i = start; i < end; i++)
            {
                var j = i + 1 == end ? start : i + 1;
                area += (double)flat.Points[i * 2] * flat.Points[j * 2 + 1] - (double)flat.Points[j * 2] * flat.Points[i * 2 + 1];
            }
            start = end;
        }
        return area / 2;
    }

    [Theory]
    [InlineData('H', 1)]
    [InlineData('O', 2)]
    [InlineData('i', 2)]
    [InlineData('8', 3)]
    [InlineData('B', 3)]
    [InlineData('%', 5)]
    public void TrueType_outline_has_the_glyphs_contours_and_bounding_box(char c, int contours)
    {
        var face = Lato;
        var glyph = face.GetGlyphId(c);
        var outline = GlyphOutlineCache.For(face).Get(glyph);
        Assert.Equal(contours, Contours(outline));
        Assert.Equal(contours, outline.Verbs.Count(v => v == GlyphOutline.Close));

        // The glyph header records the bounding box of its points.
        var data = face.GlyphData(glyph);
        var box = ControlBox(outline);
        Assert.Equal(FontFace.ReadS16(data, 2), box.XMin, 0.01f);
        Assert.Equal(FontFace.ReadS16(data, 4), box.YMin, 0.01f);
        Assert.Equal(FontFace.ReadS16(data, 6), box.XMax, 0.01f);
        Assert.Equal(FontFace.ReadS16(data, 8), box.YMax, 0.01f);
    }

    [Fact]
    public void TrueType_straight_glyph_is_exact_and_curves_are_quadratic()
    {
        var face = Lato;
        var cache = GlyphOutlineCache.For(face);
        var h = cache.Get(face.GetGlyphId('H'));
        Assert.Equal(12, h.Verbs.Count(v => v is GlyphOutline.Move or GlyphOutline.Line)); // 12 corners
        Assert.DoesNotContain(GlyphOutline.Quad, h.Verbs);
        Assert.DoesNotContain(GlyphOutline.Cubic, h.Verbs);
        // Two stems and a bar: the area is close to stems × cap height (well under the bounding box).
        var box = ControlBox(h);
        var area = Math.Abs(Area(h.Flatten(48)));
        Assert.InRange(area / ((box.XMax - box.XMin) * (box.YMax - box.YMin)), 0.25, 0.5);

        var o = cache.Get(face.GetGlyphId('O'));
        Assert.Contains(GlyphOutline.Quad, o.Verbs);
        Assert.DoesNotContain(GlyphOutline.Cubic, o.Verbs);
        // A ring: the outer contour minus the counter. Area of an ellipse ring from the stem thickness, roughly.
        var oBox = ControlBox(o);
        var oArea = Math.Abs(Area(o.Flatten(48)));
        var ellipse = Math.PI * (oBox.XMax - oBox.XMin) * (oBox.YMax - oBox.YMin) / 4;
        Assert.InRange(oArea / ellipse, 0.3, 0.6);
    }

    [Fact]
    public void TrueType_composite_glyph_is_its_components_moved_into_place()
    {
        var face = Lato;
        var cache = GlyphOutlineCache.For(face);
        var composites = 0;
        foreach (var (letter, baseLetter) in new[] { ('é', 'e'), ('Ä', 'A'), ('ñ', 'n'), ('Ö', 'O'), ('š', 's') })
        {
            var glyph = face.GetGlyphId(letter);
            Assert.NotEqual(0, glyph);
            var outline = cache.Get(glyph);
            var plain = cache.Get(face.GetGlyphId(baseLetter));
            Assert.True(Contours(outline) > Contours(plain), $"{letter} has the contours of {baseLetter} and an accent.");
            if (FontFace.ReadS16(face.GlyphData(glyph), 0) >= 0)
                continue;
            composites++;
            // The base letter's points are part of the composite, unchanged (it sits at the origin).
            Assert.True(outline.Coords.AsSpan().IndexOf(plain.Coords) >= 0, $"{letter} contains the outline of {baseLetter}.");
            // The accent lies above the base letter.
            var top = ControlBox(plain).YMax;
            Assert.True(ControlBox(outline).YMax > top + 100);
            var data = face.GlyphData(glyph);
            Assert.Equal(FontFace.ReadS16(data, 8), ControlBox(outline).YMax, 1.5f);
        }
        Assert.True(composites >= 3, "Lato builds its accented letters as composite glyphs.");
    }

    [Theory]
    [InlineData('H', 1)]
    [InlineData('O', 2)]
    [InlineData('i', 2)]
    [InlineData('8', 3)]
    [InlineData('B', 3)]
    [InlineData('é', 3)]
    [InlineData('%', 5)]
    public void Cff_outline_has_the_glyphs_contours(char c, int contours)
    {
        var face = SourceSans.Value;
        Assert.True(face.IsCff);
        var outline = GlyphOutlineCache.For(face).Get(face.GetGlyphId(c));
        Assert.Equal(contours, Contours(outline));
        Assert.DoesNotContain(GlyphOutline.Quad, outline.Verbs);

        // Inside the font's bounding box, starting at or right of the origin, about as wide as its advance.
        var box = ControlBox(outline);
        var font = face.BoundingBox;
        Assert.True(box.XMin >= font.XMin && box.YMin >= font.YMin && box.XMax <= font.XMax && box.YMax <= font.YMax);
        Assert.InRange(box.XMax, face.GetAdvance(face.GetGlyphId(c)) * 0.5f, face.GetAdvance(face.GetGlyphId(c)) * 1.05f);
        Assert.InRange(box.XMin, -20, 120);
    }

    [Fact]
    public void Cff_glyph_shapes_are_right()
    {
        var face = SourceSans.Value;
        var cache = GlyphOutlineCache.For(face);

        // 'H': only straight lines, 12 corners, cap height tall, standing on the baseline.
        var h = cache.Get(face.GetGlyphId('H'));
        Assert.DoesNotContain(GlyphOutline.Cubic, h.Verbs);
        Assert.Equal(12, h.Verbs.Count(v => v is GlyphOutline.Move or GlyphOutline.Line));
        var box = ControlBox(h);
        Assert.Equal(0, box.YMin, 0.5f);
        Assert.Equal(face.CapHeight, box.YMax, 12f);

        // 'O': curves; a ring whose area is the outer ellipse minus the counter.
        var o = cache.Get(face.GetGlyphId('O'));
        Assert.Contains(GlyphOutline.Cubic, o.Verbs);
        var oBox = ControlBox(o);
        var ellipse = Math.PI * (oBox.XMax - oBox.XMin) * (oBox.YMax - oBox.YMin) / 4;
        Assert.InRange(Math.Abs(Area(o.Flatten(48))) / ellipse, 0.2, 0.6);

        // Every glyph of the Latin alphabet and the digits reads without error and closes its contours.
        foreach (var c in "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789&@§ßæøfiﬂ€")
        {
            var glyph = face.GetGlyphId(c);
            if (glyph == 0)
                continue;
            var outline = cache.Get(glyph);
            Assert.False(outline.IsEmpty, $"'{c}' has an outline.");
            Assert.Equal(Contours(outline), outline.Verbs.Count(v => v == GlyphOutline.Close));
            Assert.True(Math.Abs(Area(outline.Flatten(48))) > 1000, $"'{c}' has ink.");
        }
        Assert.True(cache.Get(face.GetGlyphId(' ')).IsEmpty);
    }

    [Fact]
    public void Outlines_are_cached_and_flattened_to_the_size()
    {
        var face = Lato;
        var cache = GlyphOutlineCache.For(face);
        Assert.Same(cache, GlyphOutlineCache.For(face));
        var glyph = face.GetGlyphId('S');
        var outline = cache.Get(glyph);
        Assert.Same(outline, cache.Get(glyph));
        Assert.Same(outline.Flatten(20), outline.Flatten(40));    // one polygon for small sizes
        Assert.Same(outline.Flatten(100), outline.Flatten(400));  // a finer one for large sizes
        Assert.True(outline.Flatten(400).Points.Length > outline.Flatten(20).Points.Length);
        Assert.True(outline.Flatten(4000).Points.Length > outline.Flatten(400).Points.Length);
        // Finer polygons converge: the areas agree to within a percent.
        var coarse = Math.Abs(Area(outline.Flatten(20)));
        var fine = Math.Abs(Area(outline.Flatten(4000)));
        Assert.InRange(coarse / fine, 0.99, 1.01);

        Assert.True(cache.Get(face.GetGlyphId(' ')).IsEmpty);
        Assert.True(cache.Get(ushort.MaxValue).IsEmpty);
        Assert.StartsWith("M", outline.SvgPath);
        Assert.EndsWith("Z", outline.SvgPath);
    }

    [Fact]
    public void All_glyphs_of_the_bundled_fonts_read_without_error()
    {
        foreach (var face in new[] { Lato, SourceSans.Value, FontFace.Load(TestFiles.TestFont("NotoSans-Regular.ttf")) })
        {
            var cache = GlyphOutlineCache.For(face);
            var withOutline = 0;
            for (var g = 0; g < face.NumGlyphs; g++)
            {
                var outline = cache.Get((ushort)g);
                if (outline.IsEmpty)
                    continue;
                withOutline++;
                var box = ControlBox(outline);
                Assert.True(box.XMax - box.XMin < face.UnitsPerEm * 4 && box.YMax - box.YMin < face.UnitsPerEm * 4, $"{face.PostScriptName} glyph {g}");
            }
            Assert.True(withOutline > face.NumGlyphs * 0.9, $"{face.PostScriptName}: {withOutline} of {face.NumGlyphs} glyphs have outlines.");
        }
    }
}
