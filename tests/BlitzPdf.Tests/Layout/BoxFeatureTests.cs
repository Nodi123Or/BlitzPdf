using BlitzPdf.Layout;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Layout;

/// <summary>Box features beyond the basic box model: transformations, layers, flow rules, decorations.</summary>
public class BoxFeatureTests
{
    private static (byte[] Pdf, List<TextTrace> Trace) Render(PdfDocument doc)
    {
        var trace = new List<TextTrace>();
        using var ms = new MemoryStream();
        doc.WriteTo(ms, trace);
        return (ms.ToArray(), trace);
    }

    /// <summary>A 200 × 200 pt page with a 10 pt margin and 10 pt text.</summary>
    private static PdfDocument Small(Action<Box> compose, double height = 200)
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        doc.AddPage(new PageSize(200, height), 10, page => compose(page.Content));
        return doc;
    }

    private static (int R, int G, int B) Pixel(byte[] pdf, int x, int y, int page = 0) => PdfRasterizer.Render(pdf, page, 1.0).Pixel(x, y);

    private static bool IsRed((int R, int G, int B) p) => p.R > 200 && p.G < 60 && p.B < 60;

    private static bool IsBlue((int R, int G, int B) p) => p.B > 200 && p.R < 60 && p.G < 60;

    private static bool IsWhite((int R, int G, int B) p) => p.R > 245 && p.G > 245 && p.B > 245;

    private static readonly Color Red = new(255, 0, 0);
    private static readonly Color Blue = new(0, 0, 255);

    // ---- Fixes ----------------------------------------------------------------------------------------------

    [Fact]
    public void Fixed_height_with_content_that_does_not_fit_throws_instead_of_looping()
    {
        var ex = Assert.Throws<LayoutException>(() => Render(Small(b => b.Height(30).Text(string.Join("\n", Enumerable.Range(0, 10))))));
        Assert.Contains("fixed height", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Keep_together_moves_to_next_page_and_splits_only_when_it_cannot_fit_on_an_empty_page()
    {
        // Fits on an empty page: moves there as a whole.
        var (pdf, trace) = Render(Small(b => b.Column(c =>
        {
            c.Item().Height(150).Background(Red);
            c.Item().KeepTogether().Text("a\nb\nc\nd");
        })));
        Assert.Equal(2, PdfRasterizer.PageCount(pdf));
        Assert.All(trace, t => Assert.Equal(2, t.Page));

        // Higher than a page: splits as usual instead of failing.
        var (longPdf, longTrace) = Render(Small(b => b.KeepTogether().Text(string.Join("\n", Enumerable.Range(0, 40)))));
        Assert.True(PdfRasterizer.PageCount(longPdf) >= 3);
        Assert.Equal(40, longTrace.Count);
    }

    [Fact]
    public void Row_splits_across_pages_and_finished_items_are_not_repeated()
    {
        var (pdf, trace) = Render(Small(b => b.Row(r =>
        {
            r.Relative().Text("short");
            r.Relative().Text(string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line{i}")));
        })));
        Assert.Equal(2, PdfRasterizer.PageCount(pdf));
        Assert.Single(trace, t => t.Text == "short");
        Assert.Equal(30, trace.Count(t => t.Text.StartsWith("line", StringComparison.Ordinal)));
    }

    // ---- Transformations --------------------------------------------------------------------------------------

    [Fact]
    public void Offset_moves_drawing_but_not_layout()
    {
        var (pdf, _) = Render(Small(b => b.Column(c =>
        {
            c.Item().Offset(50, 20).Width(20).Height(20).Background(Red);
            c.Item().Width(20).Height(20).Background(Blue);
        })));
        Assert.True(IsRed(Pixel(pdf, 70, 40)));
        Assert.True(IsWhite(Pixel(pdf, 20, 20)));
        Assert.True(IsBlue(Pixel(pdf, 20, 40))); // right below the unmoved place of the first item
    }

    [Fact]
    public void Rotate_turns_around_top_left_corner()
    {
        // A 60 × 10 bar at (60, 60) rotated by 90° clockwise points down: it covers (50..60, 60..120).
        var (pdf, _) = Render(Small(b => b.PaddingLeft(50).PaddingTop(50).Nested().Rotate(90).Width(60).Height(10).Background(Red)));
        Assert.True(IsRed(Pixel(pdf, 55, 100)));
        Assert.True(IsWhite(Pixel(pdf, 100, 65)));
    }

    [Fact]
    public void Rotate_right_swaps_width_and_height_in_layout()
    {
        var (pdf, trace) = Render(Small(b => b.Column(c =>
        {
            c.Item().AlignLeft().RotateRight().Width(100).Height(20).Background(Red);
            c.Item().Text("below");
        })));
        // The 100 × 20 box now takes 20 × 100.
        Assert.True(IsRed(Pixel(pdf, 20, 100)));
        Assert.True(IsWhite(Pixel(pdf, 60, 20)));
        Assert.True(trace.Single().Baseline > 110);
    }

    [Fact]
    public void Scale_enlarges_content_and_the_space_it_takes()
    {
        var (pdf, trace) = Render(Small(b => b.Column(c =>
        {
            c.Item().AlignLeft().Scale(2).Width(30).Height(20).Background(Red);
            c.Item().Text("below");
        })));
        Assert.True(IsRed(Pixel(pdf, 65, 45)));
        Assert.True(IsWhite(Pixel(pdf, 75, 20)));
        Assert.True(trace.Single().Baseline > 50);
    }

    [Fact]
    public void Scale_to_fit_shrinks_content_that_would_not_fit()
    {
        var text = string.Join("\n", Enumerable.Range(0, 60).Select(i => $"line {i}"));
        var (pdf, trace) = Render(Small(b => b.ScaleToFit().Text(text)));
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));
        Assert.Equal(60, trace.Count);
    }

    [Fact]
    public void Flip_mirrors_content_inside_its_box()
    {
        var (pdf, _) = Render(Small(b => b.Width(100).Height(20).FlipHorizontal().Row(r =>
        {
            r.Constant(20).Background(Red);
            r.Relative();
        })));
        Assert.True(IsRed(Pixel(pdf, 100, 20)));
        Assert.True(IsWhite(Pixel(pdf, 20, 20)));
    }

    // ---- Size --------------------------------------------------------------------------------------------------

    [Fact]
    public void Aspect_ratio_derives_height_from_width()
    {
        var (pdf, trace) = Render(Small(b => b.Column(c =>
        {
            c.Item().AspectRatio(2).Background(Red);
            c.Item().Text("below");
        })));
        // 180 wide → 90 high.
        Assert.True(IsRed(Pixel(pdf, 100, 95)));
        Assert.True(IsWhite(Pixel(pdf, 100, 125)));
        Assert.InRange(trace.Single().Baseline, 100, 115);
    }

    [Fact]
    public void Extend_takes_all_space_and_shrink_only_what_content_needs()
    {
        var (extended, _) = Render(Small(b => b.Extend().Background(Red).Text("x")));
        Assert.True(IsRed(Pixel(extended, 180, 180)));

        var (shrunk, _) = Render(Small(b => b.Shrink().Background(Red).Text("x")));
        Assert.True(IsWhite(Pixel(shrunk, 100, 15)));
        Assert.True(IsWhite(Pixel(shrunk, 15, 100)));
    }

    [Fact]
    public void Unconstrained_content_may_stick_out_of_its_space()
    {
        var (pdf, _) = Render(Small(b => b.Width(20).Height(20).Nested().Unconstrained().Width(100).Height(50).Background(Red)));
        Assert.True(IsRed(Pixel(pdf, 100, 50)));
    }

    // ---- Layers --------------------------------------------------------------------------------------------------

    [Fact]
    public void Layers_share_the_space_of_the_primary_layer()
    {
        var (pdf, trace) = Render(Small(b => b.Column(c => c.Item().Layers(l =>
        {
            l.Layer().Background(Red);
            l.PrimaryLayer().Height(40).Text("content");
            l.Layer().AlignBottom().AlignRight().Nested().Width(10).Height(10).Background(Blue);
        }))));
        Assert.Single(trace);
        Assert.True(IsRed(Pixel(pdf, 100, 30)));
        Assert.True(IsBlue(Pixel(pdf, 185, 45)));
        Assert.True(IsWhite(Pixel(pdf, 100, 60)));
    }

    [Fact]
    public void Layers_without_primary_layer_are_rejected()
    {
        Assert.Throws<InvalidOperationException>(() => Render(Small(b => b.Layers(l => l.Layer().Text("x")))));
    }

    [Fact]
    public void Z_index_paints_over_content_that_comes_later()
    {
        // Two overlapping squares: the first one is drawn first, but has the higher z-index.
        var (pdf, _) = Render(Small(b => b.Layers(l =>
        {
            l.PrimaryLayer().Height(100);
            l.Layer().ZIndex(1).Width(50).Height(50).Background(Red);
            l.Layer().Width(80).Height(80).Background(Blue);
        })));
        Assert.True(IsRed(Pixel(pdf, 30, 30)));
        Assert.True(IsBlue(Pixel(pdf, 80, 80)));
    }

    // ---- Flow ------------------------------------------------------------------------------------------------------

    [Fact]
    public void Decoration_repeats_before_and_after_on_every_page()
    {
        var (pdf, trace) = Render(Small(b => b.Decoration(d =>
        {
            d.Before.Text("HEAD");
            d.Content.Text(string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line{i}")));
            d.After.Text("FOOT");
        })));
        var pages = PdfRasterizer.PageCount(pdf);
        Assert.True(pages >= 3);
        Assert.Equal(pages, trace.Count(t => t.Text == "HEAD"));
        Assert.Equal(pages, trace.Count(t => t.Text == "FOOT"));
        Assert.Equal(30, trace.Count(t => t.Text.StartsWith("line", StringComparison.Ordinal)));
    }

    [Fact]
    public void Show_once_and_skip_once_in_repeated_content()
    {
        var (pdf, trace) = Render(Small(b => b.Decoration(d =>
        {
            d.Before.Column(c =>
            {
                c.Item().ShowOnce().Text("FIRST");
                c.Item().SkipOnce().Text("CONTINUED");
            });
            d.Content.Text(string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line{i}")));
        })));
        var pages = PdfRasterizer.PageCount(pdf);
        Assert.True(pages >= 3);
        var first = Assert.Single(trace, t => t.Text == "FIRST");
        Assert.Equal(1, first.Page);
        Assert.Equal(pages - 1, trace.Count(t => t.Text == "CONTINUED"));
        Assert.DoesNotContain(trace, t => t.Text == "CONTINUED" && t.Page == 1);
    }

    [Fact]
    public void Repeat_draws_a_row_item_on_every_page_of_the_row()
    {
        var (pdf, trace) = Render(Small(b => b.Row(r =>
        {
            r.Constant(40).Repeat().Text("SIDE");
            r.Relative().Text(string.Join("\n", Enumerable.Range(0, 40).Select(i => $"line{i}")));
        })));
        var pages = PdfRasterizer.PageCount(pdf);
        Assert.True(pages >= 3);
        Assert.Equal(pages, trace.Count(t => t.Text == "SIDE"));
    }

    [Fact]
    public void Stop_paging_drops_what_does_not_fit()
    {
        var (pdf, trace) = Render(Small(b => b.StopPaging().Text(string.Join("\n", Enumerable.Range(0, 60).Select(i => $"line{i}")))));
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));
        Assert.InRange(trace.Count, 5, 20);
    }

    [Fact]
    public void Show_if_with_condition_per_page()
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        doc.AddPage(new PageSize(200, 200), 10, page =>
        {
            page.Header.ShowIf(p => p.PageNumber > 1).Text("HEADER");
            page.Content.Text(string.Join("\n", Enumerable.Range(0, 30).Select(i => $"line{i}")));
        });
        var (pdf, trace) = Render(doc);
        var pages = PdfRasterizer.PageCount(pdf);
        Assert.True(pages >= 2);
        Assert.Equal(pages - 1, trace.Count(t => t.Text == "HEADER"));
        Assert.DoesNotContain(trace, t => t.Text == "HEADER" && t.Page == 1);
    }

    [Fact]
    public void Show_if_false_removes_the_box()
    {
        var (_, trace) = Render(Small(b => b.Column(c =>
        {
            c.Item().ShowIf(false).Height(50).Text("hidden");
            c.Item().Text("shown");
        })));
        var shown = Assert.Single(trace);
        Assert.Equal("shown", shown.Text);
        Assert.True(shown.Baseline < 30);
    }

    [Fact]
    public void Ensure_space_moves_content_to_the_next_page_when_little_room_is_left()
    {
        var text = string.Join("\n", Enumerable.Range(0, 20).Select(i => $"line{i}"));
        var (_, without) = Render(Small(b => b.Column(c =>
        {
            c.Item().Height(140).Background(Red);
            c.Item().Text(text);
        })));
        Assert.Contains(without, t => t.Page == 1);

        var (_, with) = Render(Small(b => b.Column(c =>
        {
            c.Item().Height(140).Background(Red);
            c.Item().EnsureSpace(80).Text(text);
        })));
        Assert.DoesNotContain(with, t => t.Page == 1);
        Assert.Equal(20, with.Count);
    }

    [Fact]
    public void Multi_column_fills_columns_left_to_right_and_then_pages()
    {
        var (pdf, trace) = Render(Small(b => b.MultiColumn(m =>
        {
            m.Columns = 2;
            m.Spacing = 10;
            m.Content.Text(string.Join("\n", Enumerable.Range(0, 40).Select(i => $"n{i}")));
        })));
        Assert.Equal(40, trace.Count);
        var first = trace.Where(t => t.Page == 1).ToList();
        var left = first.Where(t => t.X < 50).ToList();
        var right = first.Where(t => t.X > 90).ToList();
        Assert.NotEmpty(left);
        Assert.NotEmpty(right);
        Assert.Equal("n0", left.OrderBy(t => t.Baseline).First().Text);
        // The right column continues where the left one stopped.
        Assert.Equal($"n{left.Count}", right.OrderBy(t => t.Baseline).First().Text);
        Assert.True(PdfRasterizer.PageCount(pdf) >= 2);
    }

    [Fact]
    public void Multi_column_balances_heights_on_the_last_page()
    {
        var (pdf, trace) = Render(Small(b => b.MultiColumn(m =>
        {
            m.Columns = 2;
            m.BalanceHeight = true;
            m.Content.Text(string.Join("\n", Enumerable.Range(0, 8).Select(i => $"n{i}")));
        })));
        Assert.Equal(1, PdfRasterizer.PageCount(pdf));
        Assert.Equal(4, trace.Count(t => t.X < 50));
        Assert.Equal(4, trace.Count(t => t.X > 90));
    }

    [Fact]
    public void Inlined_wraps_items_to_new_lines()
    {
        var (_, trace) = Render(Small(b => b.Inlined(i =>
        {
            i.Spacing = 5;
            for (var k = 0; k < 6; k++)
                i.Item().Width(50).Height(20).Text($"i{k}");
        })));
        // 180 pt wide: three 50 pt items (with 5 pt gaps) per line.
        Assert.Equal(6, trace.Count);
        var lines = trace.GroupBy(t => Math.Round(t.Baseline)).OrderBy(g => g.Key).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal(["i0", "i1", "i2"], lines[0].OrderBy(t => t.X).Select(t => t.Text));
        Assert.Equal(25, lines[1].Key - lines[0].Key, 1);
    }

    [Fact]
    public void Inlined_alignment_centers_a_line()
    {
        var (pdf, _) = Render(Small(b => b.Inlined(i =>
        {
            i.Alignment = InlinedAlignment.Center;
            i.Item().Width(40).Height(20).Background(Red);
        })));
        Assert.True(IsRed(Pixel(pdf, 100, 20)));
        Assert.True(IsWhite(Pixel(pdf, 30, 20)));
    }

    // ---- Dynamic and lazy content -----------------------------------------------------------------------------------

    private sealed class Counter : IDynamicComponent<int>
    {
        public int State { get; set; }

        public DynamicContent Compose(DynamicContext context)
        {
            // Three "rows" per page, nine in total.
            var from = State;
            var to = Math.Min(9, from + 3);
            var block = context.CreateElement(b => b.Column(c =>
            {
                for (var i = from; i < to; i++)
                    c.Item().Text($"row{i} p{context.PageNumber}");
            }));
            State = to;
            return new DynamicContent { Content = block, HasMoreContent = to < 9 };
        }
    }

    [Fact]
    public void Dynamic_component_composes_every_page_with_its_state()
    {
        var (pdf, trace) = Render(Small(b => b.Dynamic(new Counter())));
        Assert.Equal(3, PdfRasterizer.PageCount(pdf));
        Assert.Equal(9, trace.Count);
        Assert.Contains(trace, t => t.Text == "row0 p1" && t.Page == 1);
        Assert.Contains(trace, t => t.Text == "row4 p2" && t.Page == 2);
        Assert.Contains(trace, t => t.Text == "row8 p3" && t.Page == 3);
    }

    [Fact]
    public void Lazy_content_is_composed_when_reached()
    {
        var composed = 0;
        var doc = Small(b => b.Column(c =>
        {
            for (var i = 0; i < 5; i++)
            {
                var n = i;
                c.Item().Lazy(inner =>
                {
                    composed++;
                    inner.Text($"lazy{n}");
                });
            }
        }));
        Assert.Equal(0, composed);
        var (_, trace) = Render(doc);
        Assert.Equal(5, composed);
        Assert.Equal(5, trace.Count);
    }

    // ---- Appearance ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Corner_radius_leaves_corners_unpainted()
    {
        var (pdf, _) = Render(Small(b => b.Width(100).Height(100).CornerRadius(30).Background(Red)));
        Assert.True(IsWhite(Pixel(pdf, 12, 12)));
        Assert.True(IsRed(Pixel(pdf, 60, 60)));
        Assert.True(IsRed(Pixel(pdf, 60, 12)));
    }

    [Fact]
    public void Background_gradient_goes_from_first_to_last_color()
    {
        var (pdf, _) = Render(Small(b => b.Height(40).BackgroundGradient(0, Red, Blue)));
        var left = Pixel(pdf, 14, 30);
        var right = Pixel(pdf, 186, 30);
        Assert.True(left.R > 200 && left.B < 60, $"left {left}");
        Assert.True(right.B > 200 && right.R < 60, $"right {right}");
    }

    [Fact]
    public void Transparent_color_blends_with_what_is_under_it()
    {
        var (pdf, _) = Render(Small(b => b.Layers(l =>
        {
            l.PrimaryLayer().Height(40).Background(Blue);
            l.Layer().Background(Red.WithAlpha(0.5));
        })));
        var p = Pixel(pdf, 100, 30);
        Assert.InRange(p.R, 100, 155);
        Assert.InRange(p.B, 100, 155);
    }

    [Fact]
    public void Color_parses_alpha_hex_notations()
    {
        Assert.Equal(128, Color.FromHex("#80FF0000").A);
        Assert.Equal(255, Color.FromHex("#FF0000").A);
        Assert.Equal(new Color(0x11, 0x22, 0x33), Color.FromHex("#123"));
        Assert.Equal(0x88, Color.FromHex("#8123").A);
        Assert.True(default(Color).IsOpaque);
        Assert.Equal(0, Color.Transparent.A);
        Assert.Equal("#80FF0000", Color.FromHex("#80ff0000").ToString());
    }

    [Fact]
    public void Shadow_is_drawn_outside_the_box()
    {
        var (pdf, _) = Render(Small(b => b.Padding(30).Nested().Width(60).Height(60).Background(Colors.White)
            .Shadow(new BoxShadow { OffsetX = 10, OffsetY = 10, Blur = 0, Color = Red })));
        // Box at (40..100), shadow at (50..110).
        Assert.True(IsRed(Pixel(pdf, 105, 105)));
        Assert.True(IsWhite(Pixel(pdf, 70, 70)));
    }

    [Fact]
    public void Dashed_line_has_gaps()
    {
        var (pdf, _) = Render(Small(b => b.LineHorizontal(4, Red, [20, 20])));
        Assert.True(IsRed(Pixel(pdf, 20, 12)));
        Assert.True(IsWhite(Pixel(pdf, 40, 12)));
        Assert.True(IsRed(Pixel(pdf, 60, 12)));
    }

    [Fact]
    public void Image_cover_fills_the_box()
    {
        var image = global::BlitzPdf.Images.Image.FromFile(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"));
        var (pdf, _) = Render(Small(b => b.Width(180).Height(40).Image(image, ImageFit.Cover)));
        var page = PdfRasterizer.Render(pdf, 0, 1.0);
        (int, int)[] corners = [(15, 15), (185, 15), (15, 45), (185, 45)];
        Assert.True(corners.Count(c => !IsWhite(page.Pixel(c.Item1, c.Item2))) >= 3);
        Assert.True(IsWhite(page.Pixel(100, 60)));
    }

    [Fact]
    public void Dynamic_image_is_asked_for_the_size_of_its_space()
    {
        ImageSize? asked = null;
        var image = global::BlitzPdf.Images.Image.FromFile(Path.Combine(AppContext.BaseDirectory, "TestImages", "quadrants-64x48.jpg"));
        Render(Small(b => b.Width(120).Height(50).Image(size =>
        {
            asked = size;
            return image;
        })));
        Assert.Equal(new ImageSize(120, 50), asked);
    }

    [Fact]
    public void Placeholder_fills_its_box()
    {
        var (pdf, trace) = Render(Small(b => b.Width(100).Height(60).Placeholder("Logo")));
        Assert.Equal("Logo", trace.Single().Text);
        Assert.False(IsWhite(Pixel(pdf, 15, 15)));
    }

    [Fact]
    public void Debug_area_draws_frame_and_label()
    {
        var (pdf, trace) = Render(Small(b => b.DebugArea("area", Blue).Height(40).Text("x")));
        Assert.Contains(trace, t => t.Text == "area");
        Assert.False(IsWhite(Pixel(pdf, 100, 30)));
    }

    // ---- Sections, links and positions ---------------------------------------------------------------------------------

    [Fact]
    public void Section_page_numbers_are_printed_before_the_section_is_laid_out()
    {
        var doc = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        doc.AddPage(new PageSize(200, 200), 10, page => page.Content.Column(c =>
        {
            c.Item().Text(t =>
            {
                t.Span("B starts on ");
                t.BeginPageNumberOfSection("b");
                t.Span(", ends on ");
                t.EndPageNumberOfSection("b");
                t.Span(", pages ");
                t.TotalPagesWithinSection("b");
            });
            c.Item().Section("a").Text(string.Join("\n", Enumerable.Range(0, 20).Select(i => $"a{i}")));
            c.Item().PageBreak();
            c.Item().Section("b").Text(string.Join("\n", Enumerable.Range(0, 30).Select(i => $"b{i}")));
        }));
        var (pdf, trace) = Render(doc);
        var firstB = trace.First(t => t.Text == "b0").Page;
        var lastB = trace.First(t => t.Text == "b29").Page;
        var text = PdfRasterizer.PageText(pdf, 0);
        Assert.Contains($"B starts on {firstB}, ends on {lastB}, pages {lastB - firstB + 1}", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Section_link_points_to_the_page_of_the_section()
    {
        var doc = Small(b => b.Column(c =>
        {
            c.Item().SectionLink("target").Text("go");
            c.Item().Text(t => t.SectionLink("inline link", "target", s => s.Underlined()));
            c.Item().PageBreak();
            c.Item().Section("target").Text("here");
        }));
        var (pdf, _) = Render(doc);
        var structure = PdfStructure.Parse(pdf);
        var links = structure.FindObjects("/Subtype/Link").Select(structure.DictionaryOf).ToList();
        Assert.Equal(2, links.Count);
        Assert.All(links, l => Assert.Contains("/Dest", l, StringComparison.Ordinal));
        Assert.All(links, l => Assert.DoesNotContain("/URI", l, StringComparison.Ordinal));
    }

    [Fact]
    public void Captured_positions_are_reported_in_page_coordinates()
    {
        var doc = Small(b => b.Padding(20).Column(c =>
        {
            c.Item().Height(30);
            c.Item().CapturePosition("mark").Width(50).Height(25).Background(Red);
        }));
        Render(doc);
        var position = Assert.Single(doc.CapturedPositions["mark"]);
        Assert.Equal(new ContentPosition(1, 30, 60, 50, 25), position);
    }

    // ---- Nesting --------------------------------------------------------------------------------------------------------

    [Fact]
    public void Nested_box_applies_styling_in_the_chosen_order()
    {
        // Padding outside, then a background: the default order would put the padding inside the background.
        var (pdf, _) = Render(Small(b => b.Padding(20).Nested().Background(Red).Height(20)));
        Assert.True(IsWhite(Pixel(pdf, 20, 20)));
        Assert.True(IsRed(Pixel(pdf, 40, 40)));
    }

    [Fact]
    public void Apply_and_apply_if_run_shared_styling()
    {
        static void Card(Box b) => b.Background(new Color(255, 0, 0));
        var (pdf, _) = Render(Small(b => b.Apply(Card).ApplyIf(false, x => x.Background(new Color(0, 0, 255))).Height(20)));
        Assert.True(IsRed(Pixel(pdf, 100, 20)));
    }
}
