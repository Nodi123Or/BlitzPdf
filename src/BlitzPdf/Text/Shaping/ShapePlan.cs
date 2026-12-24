using System.Collections.Concurrent;
using BlitzPdf.Fonts;
using BlitzPdf.Fonts.OpenType;

namespace BlitzPdf.Text.Shaping;

/// <summary>One lookup of a plan, with how it is applied.</summary>
internal readonly record struct PlanLookup(int Index, uint Mask, bool AutoZwj, bool AutoZwnj, bool PerSyllable, int Alternate, bool KernOnly);

/// <summary>What happens between two GSUB stages.</summary>
internal enum PlanPause : byte
{
    None,
    IndicInitialReordering,
    IndicFinalReordering,
}

/// <summary>
/// The compiled recipe for shaping runs of one (font, script, direction, feature set): which GSUB and GPOS lookups
/// run, in which order and on which glyphs. Immutable and thread-safe; cached per font
/// (<see cref="OpenTypeLayout.GetPlan"/>), so compiling happens once.
/// </summary>
internal sealed class ShapePlan
{
    internal const uint GlobalMask = 1;

    private readonly Dictionary<uint, uint> _masks;
    private readonly Dictionary<uint, int[]> _gsubFeatureLookups;
    private ulong[]? _engineGlyphs;

    internal ShapePlan(FontFace face, ScriptTag script, bool rightToLeft, PlanLookup[] gsub, int[] gsubStageEnds, PlanPause[] pauses,
        PlanLookup[] gpos, Dictionary<uint, uint> masks, Dictionary<uint, int[]> gsubFeatureLookups, bool kerningEnabled,
        bool hasGposKerning, uint gsubScript)
    {
        Face = face;
        Script = script;
        RightToLeft = rightToLeft;
        Kind = script.Kind;
        GsubLookups = gsub;
        GsubStageEnds = gsubStageEnds;
        Pauses = pauses;
        GposLookups = gpos;
        _masks = masks;
        _gsubFeatureLookups = gsubFeatureLookups;
        KerningEnabled = kerningEnabled;
        HasGposKerning = hasGposKerning;
        GsubScript = gsubScript;

        var needsGpos = false;
        foreach (var lookup in gpos)
            needsGpos |= !lookup.KernOnly;
        HasNonKerningPositioning = needsGpos;
        if (Kind == ShaperKind.Indic)
            Indic = new IndicPlan(this);
    }

    public FontFace Face { get; }
    public ScriptTag Script { get; }
    public bool RightToLeft { get; }
    internal ShaperKind Kind { get; }

    /// <summary>GSUB lookups in application order; a stage ends at <see cref="GsubStageEnds"/>[stage].</summary>
    internal PlanLookup[] GsubLookups { get; }
    internal int[] GsubStageEnds { get; }
    internal PlanPause[] Pauses { get; }
    internal PlanLookup[] GposLookups { get; }

    /// <summary>The script tag that was found in the font's GSUB table (0 when none), e.g. 'dev2'.</summary>
    internal uint GsubScript { get; }
    internal IndicPlan? Indic { get; }

    /// <summary>False when the user switched 'kern' off.</summary>
    public bool KerningEnabled { get; }

    /// <summary>The font kerns this script through GPOS (otherwise the legacy 'kern' table is used, if any).</summary>
    public bool HasGposKerning { get; }

    /// <summary>The plan substitutes glyphs for at least some input (ligatures, alternates, contextual forms).</summary>
    public bool HasSubstitutions => GsubLookups.Length > 0;

    /// <summary>The plan positions glyphs beyond pair kerning (marks, cursive attachment, contextual positioning).</summary>
    public bool HasNonKerningPositioning { get; }

    /// <summary>
    /// True when the run must go through <see cref="OpenTypeShaper"/>: the script is complex. For simple scripts the
    /// caller may map characters to glyphs itself and only call the shaper for words in which
    /// <see cref="RequiresEngine(ushort)"/> is true for some glyph.
    /// </summary>
    public bool IsComplex => Script.IsComplex || RightToLeft;

    /// <summary>
    /// Whether any substitution, or any positioning other than pair kerning, of this plan can start at the glyph.
    /// If this is false for every glyph of a piece of text in a simple script (see <see cref="IsComplex"/>), shaping
    /// it yields exactly the cmap glyphs with their advances plus pair kerning (<see cref="FontFace.GetKerning"/>).
    /// Text with default-ignorable characters (soft hyphen, zero width space, joiners) is the exception: the shaper
    /// hides them and kerns across them, so send such text through the shaper.
    /// One array read per glyph.
    /// </summary>
    public bool RequiresEngine(ushort glyph)
    {
        var bits = _engineGlyphs ?? BuildEngineGlyphs();
        var word = glyph >> 6;
        return (uint)word < (uint)bits.Length && (bits[word] & (1UL << (glyph & 63))) != 0;
    }

    private ulong[] BuildEngineGlyphs()
    {
        var bits = new ulong[(Face.NumGlyphs + 63) / 64];
        var layout = Face.Layout;
        if (layout.Gsub is { } gsub)
        {
            foreach (var lookup in GsubLookups)
                Or(bits, gsub.GetLookup(lookup.Index).Coverage);
        }
        if (layout.Gpos is { } gpos)
        {
            foreach (var lookup in GposLookups)
            {
                if (!lookup.KernOnly)
                    Or(bits, gpos.GetLookup(lookup.Index).Coverage);
            }
        }
        Volatile.Write(ref _engineGlyphs, bits);
        return bits;

        static void Or(ulong[] target, ulong[] source)
        {
            for (var i = 0; i < source.Length && i < target.Length; i++)
                target[i] |= source[i];
        }
    }

    /// <summary>The mask bit of a selectively applied feature; 0 when the font does not have the feature.</summary>
    internal uint MaskOf(uint tag) => _masks.TryGetValue(tag, out var mask) ? mask : 0;

    internal uint MaskOf(string tag) => MaskOf(FontFace.Tag(tag));

    /// <summary>Whether the GSUB lookups of a feature would substitute exactly this glyph sequence.</summary>
    internal bool WouldSubstitute(uint feature, ReadOnlySpan<ushort> glyphs, bool zeroContext)
    {
        if (Face.Layout.Gsub is not { } gsub || !_gsubFeatureLookups.TryGetValue(feature, out var lookups))
            return false;
        foreach (var lookup in lookups)
        {
            if (LayoutEngine.WouldSubstitute(gsub, lookup, glyphs, zeroContext))
                return true;
        }
        return false;
    }
}

/// <summary>Script-specific data of the Indic shaper, computed once per plan.</summary>
internal sealed class IndicPlan
{
    private readonly ShapePlan _plan;
    private readonly ConcurrentDictionary<ushort, byte> _consonantPositions = new();
    private readonly uint _blwf = FontFace.Tag("blwf");
    private readonly uint _pstf = FontFace.Tag("pstf");
    private readonly uint _pref = FontFace.Tag("pref");
    private readonly uint _vatu = FontFace.Tag("vatu");

    internal IndicPlan(ShapePlan plan)
    {
        _plan = plan;
        var script = plan.Script;
        (ViramaCodePoint, RaCodePoint, RephMode, RephPosition, BlwfPreAndPost) = script switch
        {
            _ when script == ScriptTag.Devanagari => (0x094D, 0x0930, IndicRephMode.Implicit, IndicShaper.PosBeforePost, true),
            _ when script == ScriptTag.Bengali => (0x09CD, 0x09B0, IndicRephMode.Implicit, IndicShaper.PosAfterSub, true),
            _ when script == ScriptTag.Gurmukhi => (0x0A4D, 0x0A30, IndicRephMode.Implicit, IndicShaper.PosBeforeSub, true),
            _ when script == ScriptTag.Gujarati => (0x0ACD, 0x0AB0, IndicRephMode.Implicit, IndicShaper.PosBeforePost, true),
            _ when script == ScriptTag.Oriya => (0x0B4D, 0x0B30, IndicRephMode.Implicit, IndicShaper.PosAfterMain, true),
            _ when script == ScriptTag.Tamil => (0x0BCD, 0x0BB0, IndicRephMode.Implicit, IndicShaper.PosAfterPost, true),
            _ when script == ScriptTag.Telugu => (0x0C4D, 0x0C30, IndicRephMode.Explicit, IndicShaper.PosAfterPost, false),
            _ when script == ScriptTag.Kannada => (0x0CCD, 0x0CB0, IndicRephMode.Implicit, IndicShaper.PosAfterPost, false),
            _ => (0x0D4D, 0x0D30, IndicRephMode.LogicalRepha, IndicShaper.PosAfterMain, true),
        };

        ViramaGlyph = plan.Face.GetGlyphId(ViramaCodePoint);
        var tag = plan.GsubScript;
        var last = (char)(tag & 0xFF);
        IsOldSpec = tag != 0 && last is not ('2' or '3');
        ZeroContext = !IsOldSpec && script != ScriptTag.Malayalam;
        IsMalayalamOrTamil = script == ScriptTag.Malayalam || script == ScriptTag.Tamil;
        IsMalayalam = script == ScriptTag.Malayalam;
        IsKannada = script == ScriptTag.Kannada;
        IsBengali = script == ScriptTag.Bengali;

        RephMask = plan.MaskOf("rphf");
        HalfMask = plan.MaskOf("half");
        BlwfMask = plan.MaskOf("blwf");
        AbvfMask = plan.MaskOf("abvf");
        PstfMask = plan.MaskOf("pstf");
        PrefMask = plan.MaskOf("pref");
        InitMask = plan.MaskOf("init");
    }

    public int ViramaCodePoint { get; }
    public int RaCodePoint { get; }
    public ushort ViramaGlyph { get; }
    public IndicRephMode RephMode { get; }
    public byte RephPosition { get; }
    public bool BlwfPreAndPost { get; }

    /// <summary>The font only has the original script tag ('deva' rather than 'dev2'): halants follow their consonant.</summary>
    public bool IsOldSpec { get; }
    public bool ZeroContext { get; }
    public bool IsMalayalamOrTamil { get; }
    public bool IsMalayalam { get; }
    public bool IsKannada { get; }
    public bool IsBengali { get; }

    public uint RephMask { get; }
    public uint HalfMask { get; }
    public uint BlwfMask { get; }
    public uint AbvfMask { get; }
    public uint PstfMask { get; }
    public uint PrefMask { get; }
    public uint InitMask { get; }

    public bool WouldFormReph(ReadOnlySpan<ushort> glyphs) => _plan.WouldSubstitute(FontFace.Tag("rphf"), glyphs, ZeroContext);

    public bool WouldFormPreBase(ReadOnlySpan<ushort> glyphs) => _plan.WouldSubstitute(_pref, glyphs, ZeroContext);

    /// <summary>
    /// Asks the font where a consonant goes when it follows the base: below (it has a below-base form), after
    /// (post-base form) or nowhere special (it can only be a base). Cached per glyph.
    /// </summary>
    public byte ConsonantPosition(ushort consonant)
    {
        if (_consonantPositions.TryGetValue(consonant, out var cached))
            return cached;

        var position = IndicShaper.PosBaseC;
        if (ViramaGlyph != 0)
        {
            ReadOnlySpan<ushort> viramaFirst = [ViramaGlyph, consonant];
            ReadOnlySpan<ushort> consonantFirst = [consonant, ViramaGlyph];
            if (Would(_blwf, viramaFirst) || Would(_blwf, consonantFirst) || Would(_vatu, viramaFirst) || Would(_vatu, consonantFirst))
                position = IndicShaper.PosBelowC;
            else if (Would(_pstf, viramaFirst) || Would(_pstf, consonantFirst) || Would(_pref, viramaFirst) || Would(_pref, consonantFirst))
                position = IndicShaper.PosPostC;
        }
        _consonantPositions.TryAdd(consonant, position);
        return position;
    }

    private bool Would(uint feature, ReadOnlySpan<ushort> glyphs) => _plan.WouldSubstitute(feature, glyphs, ZeroContext);
}

internal enum IndicRephMode : byte
{
    /// <summary>Ra + Halant at the start of a syllable forms a reph.</summary>
    Implicit,
    /// <summary>Only Ra + Halant + ZWJ forms a reph.</summary>
    Explicit,
    /// <summary>The reph is encoded as its own character (Malayalam dot reph).</summary>
    LogicalRepha,
}

/// <summary>Compiles a <see cref="ShapePlan"/>: collects the features of the script and resolves them against the font.</summary>
internal static class ShapePlanBuilder
{
    [Flags]
    private enum F : byte
    {
        None = 0,
        Global = 1,
        ManualZwj = 2,
        ManualZwnj = 4,
        ManualJoiners = ManualZwj | ManualZwnj,
        PerSyllable = 8,
    }

    private struct Feature
    {
        public uint Tag;
        public int Value;
        public F Flags;
        public int Stage;
        public uint Mask;
    }

    private sealed class State
    {
        public readonly List<Feature> Features = [];
        public readonly List<PlanPause> Pauses = [];
        public int Stage;
        private int _nextBit = 1;

        public void Add(string tag, F flags = F.Global)
        {
            uint mask = ShapePlan.GlobalMask;
            if ((flags & F.Global) == 0)
                mask = _nextBit < 32 ? 1u << _nextBit++ : 0;
            Features.Add(new Feature { Tag = FontFace.Tag(tag), Value = 1, Flags = flags, Stage = Stage, Mask = mask });
        }

        public void Pause(PlanPause action = PlanPause.None)
        {
            Pauses.Add(action);
            Stage++;
        }
    }

    public static ShapePlan Build(FontFace face, ScriptTag script, bool rightToLeft, FontFeatureSet features, uint language)
    {
        var layout = face.Layout;
        var state = new State();
        var kind = script.Kind;

        // Direction-specific forms come first.
        if (rightToLeft)
        {
            state.Add("rtla");
            state.Add("rtlm");
        }
        else
        {
            state.Add("ltra");
            state.Add("ltrm");
        }

        switch (kind)
        {
            case ShaperKind.Arabic:
                state.Add("ccmp");
                state.Add("locl");
                state.Pause();
                foreach (var tag in (ReadOnlySpan<string>)["isol", "fina", "fin2", "fin3", "medi", "med2", "init"])
                {
                    state.Add(tag, F.None);
                    state.Pause();
                }
                state.Add("rlig", F.Global | F.ManualZwj);
                state.Pause();
                state.Add("calt", F.Global | F.ManualZwj);
                state.Add("rclt", F.Global | F.ManualZwj);
                state.Pause();
                state.Add("mset");
                break;

            case ShaperKind.Indic:
                state.Add("locl", F.Global | F.PerSyllable);
                state.Add("ccmp", F.Global | F.PerSyllable);
                state.Pause(PlanPause.IndicInitialReordering);
                const F basic = F.ManualJoiners | F.PerSyllable;
                state.Add("nukt", F.Global | basic);
                state.Pause();
                state.Add("akhn", F.Global | basic);
                state.Pause();
                state.Add("rphf", basic);
                state.Pause();
                state.Add("rkrf", F.Global | basic);
                state.Pause();
                state.Add("pref", basic);
                state.Pause();
                state.Add("blwf", basic);
                state.Pause();
                state.Add("abvf", basic);
                state.Pause();
                state.Add("half", basic);
                state.Pause();
                state.Add("pstf", basic);
                state.Pause();
                state.Add("vatu", F.Global | basic);
                state.Pause();
                state.Add("cjct", F.Global | basic);
                state.Pause(PlanPause.IndicFinalReordering);
                state.Add("init", basic);
                state.Add("pres", F.Global | basic);
                state.Add("abvs", F.Global | basic);
                state.Add("blws", F.Global | basic);
                state.Add("psts", F.Global | basic);
                state.Add("haln", F.Global | basic);
                break;
        }

        // Features every script gets.
        var common = kind == ShaperKind.Indic ? F.Global | F.PerSyllable : F.Global;
        if (kind == ShaperKind.Default)
        {
            state.Add("ccmp");
            state.Add("locl");
            state.Add("rlig");
        }
        state.Add("calt", common);
        state.Add("clig", common);
        if (kind != ShaperKind.Indic)
            state.Add("liga", common);
        state.Add("rclt", common);
        // Positioning.
        state.Add("abvm");
        state.Add("blwm");
        state.Add("mark");
        state.Add("mkmk");
        state.Add("curs");
        state.Add("dist");
        state.Add("kern");

        // User settings: 0 switches a feature off, anything else on (the value selects the alternate).
        var kerningEnabled = true;
        var list = state.Features;
        for (var u = 0; u < features.Count; u++)
        {
            var tag = features.TagAt(u);
            var value = features.ValueAt(u);
            if (tag == FontFace.Tag("kern"))
                kerningEnabled = value != 0;
            var found = false;
            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (list[i].Tag != tag)
                    continue;
                found = true;
                if (value == 0)
                {
                    list.RemoveAt(i);
                }
                else
                {
                    var feature = list[i];
                    feature.Value = value;
                    list[i] = feature;
                }
            }
            if (!found && value != 0)
                list.Add(new Feature { Tag = tag, Value = value, Flags = F.Global, Stage = state.Stage, Mask = ShapePlan.GlobalMask });
        }
        state.Pauses.Add(PlanPause.None); // the last stage

        var masks = new Dictionary<uint, uint>();
        var gsubFeatureLookups = new Dictionary<uint, int[]>();
        var gsub = new List<PlanLookup>();
        var gsubStages = new List<int>();
        var gpos = new List<PlanLookup>();
        uint gsubScript = 0;
        var hasGposKerning = false;

        if (layout.Gsub is { } gsubTable)
        {
            try
            {
                gsubScript = Compile(gsubTable, script, language, list, state.Stage + 1, gsub, gsubStages, masks, gsubFeatureLookups, out _);
            }
            catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                gsub.Clear();
                gsubStages.Clear();
            }
        }
        if (layout.Gpos is { } gposTable)
        {
            try
            {
                Compile(gposTable, script, language, list, state.Stage + 1, gpos, null, masks, null, out hasGposKerning);
            }
            catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                gpos.Clear();
            }
        }

        var stageEnds = new int[state.Stage + 1];
        for (var s = 0; s < stageEnds.Length; s++)
            stageEnds[s] = s < gsubStages.Count ? gsubStages[s] : gsub.Count;

        return new ShapePlan(face, script, rightToLeft, [.. gsub], stageEnds, [.. state.Pauses], [.. gpos], masks, gsubFeatureLookups,
            kerningEnabled, hasGposKerning, gsubScript);
    }

    /// <summary>Resolves the features against one table; returns the script tag that was found (0 = none).</summary>
    private static uint Compile(LayoutTable table, ScriptTag script, uint language, List<Feature> features, int stageCount,
        List<PlanLookup> result, List<int>? stageEnds, Dictionary<uint, uint> masks, Dictionary<uint, int[]>? featureLookups,
        out bool hasKerning)
    {
        hasKerning = false;
        var scriptOffset = FindScript(table, script, out var foundTag);
        if (scriptOffset < 0)
        {
            for (var s = 0; s < stageCount; s++)
                stageEnds?.Add(0);
            return 0;
        }

        var featureIndices = new List<int>();
        var langSys = table.FindLangSys(scriptOffset, language);
        var required = langSys < 0 ? -1 : table.LangSysFeatures(langSys, featureIndices);

        var kern = FontFace.Tag("kern");
        var lookups = new List<int>();
        var stage = new List<(PlanLookup Lookup, bool Kern)>();
        for (var s = 0; s < stageCount; s++)
        {
            stage.Clear();
            if (s == 0 && required >= 0)
            {
                lookups.Clear();
                table.FeatureLookups(required, lookups);
                foreach (var index in lookups)
                    stage.Add((new PlanLookup(index, ShapePlan.GlobalMask, true, true, false, 0, false), false));
            }

            foreach (var feature in features)
            {
                // GPOS has no stages: everything is applied in lookup order.
                if (stageEnds is not null && feature.Stage != s || stageEnds is null && s != 0)
                    continue;
                if (feature.Mask == 0)
                    continue;
                lookups.Clear();
                foreach (var fi in featureIndices)
                {
                    if (table.FeatureTag(fi) == feature.Tag)
                        table.FeatureLookups(fi, lookups);
                }
                if (lookups.Count == 0)
                    continue;

                masks[feature.Tag] = feature.Mask;
                if (featureLookups is not null)
                    featureLookups[feature.Tag] = [.. lookups];
                var isKern = table.IsGpos && feature.Tag == kern;
                hasKerning |= isKern;
                foreach (var index in lookups)
                {
                    stage.Add((new PlanLookup(index, feature.Mask,
                        AutoZwj: (feature.Flags & F.ManualZwj) == 0,
                        AutoZwnj: (feature.Flags & F.ManualZwnj) == 0,
                        PerSyllable: (feature.Flags & F.PerSyllable) != 0,
                        Alternate: Math.Max(feature.Value - 1, 0),
                        KernOnly: isKern), isKern));
                }
            }

            // Lookups run in the order of the font's lookup list; a lookup used by several features runs once.
            stage.Sort(static (a, b) => a.Lookup.Index.CompareTo(b.Lookup.Index));
            for (var i = 0; i < stage.Count; i++)
            {
                var lookup = stage[i].Lookup;
                while (i + 1 < stage.Count && stage[i + 1].Lookup.Index == lookup.Index)
                {
                    var other = stage[++i].Lookup;
                    lookup = lookup with
                    {
                        Mask = lookup.Mask | other.Mask,
                        AutoZwj = lookup.AutoZwj && other.AutoZwj,
                        AutoZwnj = lookup.AutoZwnj && other.AutoZwnj,
                        KernOnly = lookup.KernOnly && other.KernOnly,
                    };
                }
                result.Add(lookup);
            }
            stageEnds?.Add(result.Count);
        }
        return foundTag;
    }

    private static int FindScript(LayoutTable table, ScriptTag script, out uint foundTag)
    {
        Span<uint> candidates = stackalloc uint[6];
        var count = 0;
        var tag = script.Value;
        if (script.Kind == ShaperKind.Indic)
        {
            // "Version 2/3" tags first: dev3, dev2, deva.
            var v2 = IndicV2Tag(tag);
            candidates[count++] = v2 & 0xFFFFFF00 | '3';
            candidates[count++] = v2;
        }
        candidates[count++] = tag;
        candidates[count++] = FontFace.Tag("DFLT");
        candidates[count++] = FontFace.Tag("dflt");
        candidates[count++] = FontFace.Tag("latn");

        for (var i = 0; i < count; i++)
        {
            var offset = table.FindScript(candidates[i]);
            if (offset >= 0)
            {
                foundTag = candidates[i];
                return offset;
            }
        }
        foundTag = 0;
        return -1;
    }

    private static uint IndicV2Tag(uint tag)
    {
        ReadOnlySpan<string> map = ["deva", "dev2", "beng", "bng2", "guru", "gur2", "gujr", "gjr2", "orya", "ory2",
            "taml", "tml2", "telu", "tel2", "knda", "knd2", "mlym", "mlm2"];
        for (var i = 0; i < map.Length; i += 2)
        {
            if (FontFace.Tag(map[i]) == tag)
                return FontFace.Tag(map[i + 1]);
        }
        return tag;
    }
}
