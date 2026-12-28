using System.Runtime.CompilerServices;
using BlitzPdf.Layout;

namespace BlitzPdf;

/// <summary>
/// A stack overflow ends the whole process and cannot be caught. Code that calls itself as deep as its input is nested
/// asks here first: enough stack is left, or the content is refused with an ordinary exception.
/// </summary>
internal static class StackGuard
{
    public const string TooDeep = "nested too deeply for the stack of the current thread";

    /// <summary>For the layout: measuring and drawing go one call deeper for every box inside a box.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Check()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            Throw();
    }

    private static void Throw() => throw new LayoutException($"The content is {TooDeep}.");
}
