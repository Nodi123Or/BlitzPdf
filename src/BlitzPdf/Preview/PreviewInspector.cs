using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using BlitzPdf.Layout;

namespace BlitzPdf.Preview;

/// <summary>One box as it was drawn on a page (page coordinates in pt, y down).</summary>
internal readonly record struct InspectedBox(int Page, int Depth, string Name, double X, double Y, double Width, double Height, string? Source);

/// <summary>
/// Collects, for the live preview, where every box of a document was drawn and which line of code created it.
/// Nothing of this runs for documents that are not being previewed.
/// </summary>
internal sealed class PreviewInspector
{
    /// <summary>Boxes created on this thread are remembered with the code location that created them.</summary>
    [ThreadStatic]
    internal static bool CaptureSources;

    /// <summary>Set while any preview captures sources (a cheap check in the Box constructor).</summary>
    internal static volatile bool Active;

    /// <summary>More boxes than this are not traced back to their source (a stack trace per box is slow).</summary>
    private const int MaxSources = 20_000;

    private static readonly ConditionalWeakTable<Box, string> Sources = new();
    private static int s_captured;

    private readonly Lock _sync = new();
    private readonly List<InspectedBox> _boxes = [];

    [ThreadStatic]
    private static int t_depth;

    public InspectedBox[] Take()
    {
        lock (_sync)
        {
            var result = _boxes.ToArray();
            _boxes.Clear();
            return result;
        }
    }

    public static void ResetSources() => s_captured = 0;

    /// <summary>Called from the Box constructor while sources are captured.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Diagnostics only: without method metadata the source is simply not shown.")]
    public static void Created(Box box)
    {
        if (!CaptureSources || Interlocked.Increment(ref s_captured) > MaxSources)
            return;
        var own = typeof(PreviewInspector).Assembly;
        var trace = new StackTrace(2, fNeedFileInfo: true);
        for (var i = 0; i < trace.FrameCount; i++)
        {
            var frame = trace.GetFrame(i);
            var file = frame?.GetFileName();
            if (file is null || frame!.GetMethod()?.DeclaringType?.Assembly == own)
                continue;
            Sources.AddOrUpdate(box, $"{file}:{frame.GetFileLineNumber()}");
            return;
        }
    }

    public static string? SourceOf(Box box) => Sources.TryGetValue(box, out var source) ? source : null;

    public Element Wrap(Element element, Box box) => new InspectedElement(element, this, SourceOf(box));

    private void Add(in InspectedBox box)
    {
        lock (_sync)
            _boxes.Add(box);
    }

    private sealed class InspectedElement(Element child, PreviewInspector inspector, string? source) : ContainerElement(child)
    {
        public override void Draw(DrawContext context, double x, double y, double width, double height)
        {
            if (context.IsDryRun)
            {
                Child.Draw(context, x, y, width, height);
                return;
            }
            var depth = t_depth++;
            try
            {
                Child.Draw(context, x, y, width, height);
            }
            finally
            {
                t_depth = depth;
            }
            var (px, py, pw, ph) = context.ToPage(x, y, width, height);
            inspector.Add(new InspectedBox(context.Page.PageIndex, depth, Name(Child), px, py, pw, ph, source));
        }

        public override string Describe() => Child.Describe();

        /// <summary>The name of what the box holds: its own name if it was given one, otherwise its content.</summary>
        private static string Name(Element element)
        {
            while (true)
            {
                if (element is NamedElement || element is not ContainerElement container || element is InspectedElement)
                    return element.Describe();
                element = container.Child;
            }
        }
    }
}
