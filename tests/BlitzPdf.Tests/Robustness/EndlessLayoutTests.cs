using System.Text;
using BlitzPdf.Layout;
using BlitzPdf.Pdf;
using BlitzPdf.Tests.Infrastructure;
using BlitzPdf.Text;

namespace BlitzPdf.Tests.Robustness;

/// <summary>Every document ends: nested layouts neither add pages forever nor lose text.</summary>
[Collection(nameof(SoloTests))]
public sealed class EndlessLayoutTests
{
    /// <summary>A document that has not ended after this time is one that adds pages forever.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static byte[] Render(Action<Box> compose, List<TextTrace>? trace = null, double height = 100, double width = 100)
    {
        var document = new PdfDocument { TextStyle = TextStyle.Default.WithSize(10) };
        document.AddPage(new PageSize(width, height), 0, page => compose(page.Content));
        using var limit = new CancellationTokenSource(Limit);
        using var output = new MemoryStream();
        document.WriteTo(output, trace, limit.Token);
        return output.ToArray();
    }

    private static void Blocks(Box box, params int[] heights) => box.Column(c =>
    {
        foreach (var height in heights)
            c.Item().Height(height).Background("#336699").Empty();
    });

    [Fact]
    public void Ensure_space_in_a_table_with_row_spans_ends()
    {
        var pdf = Render(box => box.Table(table =>
        {
            table.Columns("*", "*");
            Blocks(table.Cell(1, 2).EnsureSpace(50), 50, 60);
            table.Cell().Height(70).Empty();
            Blocks(table.Cell().EnsureSpace(80), 70, 50);
        }));
        Assert.Equal(3, PdfRasterizer.PageCount(pdf));
    }

    [Theory]
    [InlineData("column")]
    [InlineData("table")]
    [InlineData("row")]
    [InlineData("table in table")]
    [InlineData("row in table")]
    public void Ensure_space_inside_containers_ends(string container)
    {
        // 70 pt of the content fit on a page of 100 pt: less than the 80 pt that are asked for.
        void Content(Box box) => box.Column(c => Blocks(c.Item().EnsureSpace(80), 70, 50));
        void Table(Box box, Action<Box> cell) => box.Table(t =>
        {
            t.Columns("*", "*");
            cell(t.Cell());
            t.Cell().Height(20).Empty();
        });
        void Row(Box box) => box.Row(r =>
        {
            Content(r.Relative());
            r.Relative().Height(20).Empty();
        });

        var pdf = Render(box =>
        {
            switch (container)
            {
                case "column": Content(box); break;
                case "table": Table(box, Content); break;
                case "row": Row(box); break;
                case "table in table": Table(box, b => Table(b, Content)); break;
                default: Table(box, Row); break;
            }
        });
        Assert.Equal(2, PdfRasterizer.PageCount(pdf));
        Assert.True(PdfRasterizer.Render(pdf, 0).InkRatio() > 0.14, "The first block is on the first page.");
        Assert.True(PdfRasterizer.Render(pdf, 1).InkRatio() > 0.1, "The second block is on the second page.");
    }

    /// <summary>An element with an error: it always says that a part of it fits, and never ends.</summary>
    private sealed class NeverEnds : Element
    {
        public override SpacePlan Measure(PageContext page, double width, double height) =>
            double.IsInfinity(height) ? SpacePlan.Full(width, 1000) : SpacePlan.Partial(width, 10);
        public override void Draw(DrawContext context, double x, double y, double width, double height) { }
        public override bool IsComplete => false;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pages_without_progress_are_an_error(bool inTable)
    {
        Element content = new NeverEnds();
        if (inTable)
            content = new TableElement([TableColumn.Relative()], [], [new TableCell(new RowElement([RowItem.Relative(1, content)], 0), RowSpan: 2), new TableCell(new NeverEnds())]);
        using var limit = new CancellationTokenSource(Limit);
        using var writer = new PdfDocumentWriter(Stream.Null);
        var error = Assert.Throws<LayoutException>(() => DocumentRenderer.Render(writer,
            [new PageTemplate { Size = new PageSize(100, 100), Content = content }], cancellationToken: limit.Token));
        Assert.Contains("never end", error.Message, StringComparison.Ordinal);
    }

    private sealed class Counting : IDynamicComponent<int>
    {
        public int State { get; set; }

        /// <summary>Decides by the page number alone: the state never changes.</summary>
        public DynamicContent Compose(DynamicContext context)
        {
            var number = context.PageNumber;
            return new DynamicContent { Content = context.CreateElement(b => b.Text($"p{number}")), HasMoreContent = number < 120 };
        }
    }

    [Fact]
    public void Many_pages_that_look_alike_are_not_an_error()
    {
        // Pages of a dynamic component without state, empty pages, and one long table cell.
        Assert.Equal(120, PdfRasterizer.PageCount(Render(b => b.Dynamic(new Counting()))));
        Assert.Equal(150, PdfRasterizer.PageCount(Render(b => b.Column(c =>
        {
            for (var i = 0; i < 149; i++)
                c.Item().PageBreak();
            c.Item().Text("end");
        }))));
        Assert.Equal(200, PdfRasterizer.PageCount(Render(b => b.Table(t =>
        {
            t.Columns("*", "*");
            Blocks(t.Cell(1, 2), [.. Enumerable.Repeat(100, 200)]);
            t.Cell().Text("a");
            t.Cell().Text("b");
        }))));
    }

    // ---- Random layouts -------------------------------------------------------------------------------

    private sealed class Layouts(Random random)
    {
        private int _word;
        public StringBuilder Description { get; } = new();
        public StringBuilder Text { get; } = new();

        private string Words(int max)
        {
            var words = string.Join(' ', Enumerable.Range(0, random.Next(1, max)).Select(_ => $"w{_word++}"));
            Text.Append(words);
            return words;
        }

        public void Compose(Box box, int depth)
        {
            if (random.Next(5) == 0)
            {
                Description.Append('E');
                box = box.EnsureSpace(random.Next(1, 15) * 10);
            }
            if (random.Next(7) == 0)
            {
                Description.Append('K');
                box = box.KeepTogether();
            }
            var kind = depth == 0 ? 0 : random.Next(depth > 2 ? 7 : 6); // split tables only where they have some room
            Description.Append("TCRtsMS"[kind]);
            switch (kind)
            {
                case 0:
                    box.Text(Words(random.Next(4) == 0 ? 60 : 8));
                    break;
                case 1:
                    box.Column(c =>
                    {
                        c.Spacing = random.Next(4);
                        for (var i = random.Next(1, 5); i > 0; i--)
                            Compose(c.Item(), depth - 1);
                    });
                    break;
                case 2:
                    box.Row(r =>
                    {
                        Compose(r.Relative(), depth - 1);
                        Compose(r.Relative(2), depth - 1);
                    });
                    break;
                case 3:
                    box.Table(t =>
                    {
                        t.Columns("*", "*");
                        for (var i = random.Next(1, 7); i > 0; i--)
                            Compose(t.Cell().Border(0.5).Padding(1), depth - 1);
                    });
                    break;
                case 4:
                    box.Table(t =>
                    {
                        t.Columns("*", "2*");
                        var span = random.Next(2, 4);
                        Compose(t.Cell(1, span).Padding(1), depth - 1);
                        for (var i = span + random.Next(0, 4); i > 0; i--)
                            Compose(t.Cell().Border(0.5), depth - 1);
                    });
                    break;
                case 6:
                    // Two or three parts, one after the other; nothing is repeated, so all text appears once.
                    box.Table(t =>
                    {
                        t.Columns("70", "*", "2*", "*", "90", "2*").SplitColumns(repeatedColumns: 0, spacing: random.Next(3) * 5);
                        for (var i = random.Next(1, 12); i > 0; i--)
                            Compose(t.Cell().Border(0.5), random.Next(2));
                    });
                    break;
                default:
                    box.MultiColumn(m =>
                    {
                        m.Columns = 2;
                        Compose(m.Content, depth - 1);
                    });
                    break;
            }
        }
    }

    private static string Characters(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)).Order());

    /// <summary>More documents for a manual, longer run: BLITZPDF_FUZZ_SCALE=20 dotnet test …</summary>
    private static readonly int Scale = int.TryParse(Environment.GetEnvironmentVariable("BLITZPDF_FUZZ_SCALE"), out var scale) && scale > 0 ? scale : 1;

    [Fact]
    public void Random_nested_layouts_end_and_keep_all_text()
    {
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
        var tooNarrow = 0;
        Parallel.For(0, 1500 * Scale, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, seed =>
        {
            var random = new Random(seed);
            var layouts = new Layouts(random);
            var trace = new List<TextTrace>();
            try
            {
                Render(b => layouts.Compose(b, 4), trace, height: random.Next(6, 30) * 10, width: 500);
                if (Characters(string.Concat(trace.Select(t => t.Text))) != Characters(layouts.Text.ToString()))
                    failures.Add($"#{seed} {layouts.Description}: text was lost or repeated");
            }
            catch (OperationCanceledException)
            {
                failures.Add($"#{seed} {layouts.Description}: does not end");
            }
            catch (LayoutException e) when (e.Message.Contains("width", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref tooNarrow); // tables in tables in tables: nothing is left for the innermost columns
            }
            catch (LayoutException e)
            {
                failures.Add($"#{seed} {layouts.Description}: {e.Message}");
            }
        });
        Assert.True(tooNarrow < 1500 * Scale / 20, $"{tooNarrow} layouts are too narrow to test anything.");
        Assert.True(failures.IsEmpty, $"{failures.Count} failures:\n{string.Join('\n', failures.OrderBy(f => f.Length).Take(8))}");
    }
}
