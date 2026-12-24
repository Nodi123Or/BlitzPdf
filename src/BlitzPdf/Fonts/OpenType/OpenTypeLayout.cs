using System.Collections.Concurrent;
using BlitzPdf.Text.Shaping;

namespace BlitzPdf.Fonts.OpenType;

/// <summary>
/// The OpenType Layout tables of one font ('GSUB', 'GPOS', 'GDEF') and the cache of compiled shape plans.
/// Created on first use (<see cref="FontFace.Layout"/>): fonts that are only measured never parse these tables.
/// Thread-safe.
/// </summary>
internal sealed class OpenTypeLayout
{
    private readonly FontFace _face;
    private readonly ConcurrentDictionary<PlanKey, ShapePlan> _plans = new();

    internal OpenTypeLayout(FontFace face)
    {
        _face = face;
        Gdef = face.TryTableMemory("GDEF", out var gdef) ? GdefTable.Load(gdef, face.NumGlyphs) : GdefTable.Empty;
        Gsub = face.TryTableMemory("GSUB", out var gsub) ? LayoutTable.TryLoad(gsub, isGpos: false, face.NumGlyphs) : null;
        Gpos = face.TryTableMemory("GPOS", out var gpos) ? LayoutTable.TryLoad(gpos, isGpos: true, face.NumGlyphs) : null;
    }

    /// <summary>Glyph substitution (null when the font has none).</summary>
    public LayoutTable? Gsub { get; }

    /// <summary>Glyph positioning (null when the font has none).</summary>
    public LayoutTable? Gpos { get; }

    /// <summary>Glyph classes; <see cref="GdefTable.Empty"/> when the font has none.</summary>
    public GdefTable Gdef { get; }

    /// <summary>GPOS has a 'kern' feature for some script (then <see cref="FontFace.GetKerning"/> reads GPOS, not the legacy table).</summary>
    public bool GposHasKerning => _gposHasKerning ??= Gpos is not null && HasFeature("kern", gposOnly: true);

    private bool? _gposHasKerning;

    /// <summary>The font has substitution features at all (for any script).</summary>
    public bool HasSubstitutions => Gsub is not null;

    /// <summary>The font has the feature in GSUB or GPOS, for any script (e.g. to offer small capitals only when they exist).</summary>
    public bool HasFeature(string tag) => HasFeature(tag, gposOnly: false);

    private bool HasFeature(string tag, bool gposOnly)
    {
        var value = FontFace.Tag(tag);
        try
        {
            return (!gposOnly && (Gsub?.HasFeature(value) ?? false)) || (Gpos?.HasFeature(value) ?? false);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>The compiled plan for a script, direction and feature set (compiled once, then cached).</summary>
    public ShapePlan GetPlan(ScriptTag script, bool rightToLeft, FontFeatureSet? features = null, uint language = 0)
    {
        features ??= FontFeatureSet.Default;
        var key = new PlanKey(script.Value, rightToLeft, language, features);
        if (_plans.TryGetValue(key, out var plan))
            return plan;
        // Unbounded user feature combinations must not grow the cache without limit.
        if (_plans.Count > 256)
            _plans.Clear();
        return _plans.GetOrAdd(key, ShapePlanBuilder.Build(_face, script, rightToLeft, features, language));
    }

    private readonly record struct PlanKey(uint Script, bool RightToLeft, uint Language, FontFeatureSet Features);
}
