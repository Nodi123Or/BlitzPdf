using System.Runtime.CompilerServices;
using System.Xml.Linq;
using BlitzPdf.Images;

namespace BlitzPdf.Svg;

/// <summary>
/// The work one SVG may cause (<see cref="ResourceLimits.MaxSvgElements"/>). References multiply the content: a few
/// lines with &lt;use&gt; in &lt;use&gt; stand for billions of elements. Everything that is gone through is counted, once
/// while the file is read and once while it is drawn.
/// </summary>
internal sealed class SvgBudget
{
    /// <summary>What one element counts; attributes count 1 for every 16 characters.</summary>
    public const int Element = 16;

    private readonly long _limit = ResourceLimits.MaxSvgElements;
    private long _left;

    public SvgBudget() => _left = _limit > long.MaxValue / Element ? long.MaxValue : _limit * Element;

    /// <summary>The work left; the difference between two values is what the part between them costs.</summary>
    public long Left => _left;

    public void Charge(long units)
    {
        _left -= units;
        if (_left < 0)
            throw new ImageFormatException(
                $"The SVG has more than {_limit} elements when its references are followed (ResourceLimits.MaxSvgElements).");
    }

    public void Charge(XElement element)
    {
        long text = 0;
        for (var a = element.FirstAttribute; a is not null; a = a.NextAttribute)
            text += a.Value.Length;
        Charge(Element + text / 16);
    }

    /// <summary>Groups in groups: a level is a call deeper, and a stack overflow could not be caught.</summary>
    public static void CheckStack()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new ImageFormatException($"The SVG is {StackGuard.TooDeep}.");
    }
}
