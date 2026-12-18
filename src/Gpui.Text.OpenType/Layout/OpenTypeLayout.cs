using static Gpui.Text.OpenType.BigEndian;
using static Gpui.Text.OpenType.Layout.LayoutCommon;

namespace Gpui.Text.OpenType.Layout;

/// <summary>Which layout table a lookup belongs to.</summary>
internal enum LayoutTableKind : byte
{
    Gsub,
    Gpos,
}

/// <summary>Which features a plan collects.</summary>
internal enum FeatureSelection : byte
{
    /// <summary>The default horizontal features plus the caller's overrides.</summary>
    Default,
    /// <summary>Only <c>kern</c>, for pair queries outside of shaping.</summary>
    KerningOnly,
}

/// <summary>A lookup selected by a plan, with the value of the feature that enabled it.</summary>
internal readonly record struct LookupEntry(ushort Index, uint Value);

/// <summary>The lookups to run, in order, for one script and feature set.</summary>
internal sealed class LookupPlan(LookupEntry[] gsub, LookupEntry[] gpos)
{
    public LookupEntry[] Gsub { get; } = gsub;

    public LookupEntry[] Gpos { get; } = gpos;

    public bool HasMarkPositioning { get; init; }
}

/// <summary>
/// GDEF/GSUB/GPOS support: feature selection, glyph substitution (types 1–7) and glyph
/// positioning (types 1, 2, 4, 5, 6, 7, 8, 9). All offsets are absolute within the font data.
/// </summary>
internal sealed class OpenTypeLayout
{
    private const int MaxNesting = 8;
    private const int MaxContextLength = 64;
    /// <summary>Multiple substitutions may not grow the buffer beyond this many glyphs.</summary>
    private const int MaxBufferLength = 1 << 16;

    private const ushort FlagIgnoreBase = 0x0002;
    private const ushort FlagIgnoreLigatures = 0x0004;
    private const ushort FlagIgnoreMarks = 0x0008;
    private const ushort FlagUseMarkFilteringSet = 0x0010;

    private static readonly Tag[] DefaultGsubFeatures =
        [Tag.Create('r', 'v', 'r', 'n'), Tags.Ccmp, Tags.Locl, Tags.Rlig, Tags.Liga, Tags.Clig, Tags.Calt, Tags.Rclt];

    private static readonly Tag[] DefaultGposFeatures =
        [Tags.KernFeature, Tags.Mark, Tags.Mkmk, Tags.Dist, Tag.Create('a', 'b', 'v', 'm'), Tag.Create('b', 'l', 'w', 'm')];

    private readonly int _gsub;
    private readonly int _gpos;
    private readonly int _glyphClassDef;
    private readonly int _markAttachClassDef;
    private readonly int _markGlyphSets;
    private readonly LookupDigests _gsubDigests;
    private readonly LookupDigests _gposDigests;

    public OpenTypeLayout(ReadOnlySpan<byte> f, int gdef, int gsub, int gpos)
    {
        _gsub = gsub;
        _gpos = gpos;
        if (gdef != 0 && gdef + 12 <= f.Length)
        {
            _glyphClassDef = Offset16(f, gdef, gdef + 4);
            _markAttachClassDef = Offset16(f, gdef, gdef + 10);
            if (U16(f, gdef + 2) >= 2 && gdef + 14 <= f.Length)
            {
                _markGlyphSets = Offset16(f, gdef, gdef + 12);
            }
        }
        _gsubDigests = new LookupDigests(gsub == 0 ? 0 : U16(f, gsub + U16(f, gsub + 8)));
        _gposDigests = new LookupDigests(gpos == 0 ? 0 : U16(f, gpos + U16(f, gpos + 8)));
    }

    /// <summary>Lazily built per-lookup digests of the glyphs each lookup can start at.</summary>
    private sealed class LookupDigests(int count)
    {
        private readonly GlyphDigest[] _digests = new GlyphDigest[count];
        private readonly bool[] _built = new bool[count];

        public GlyphDigest Get(ReadOnlySpan<byte> f, LayoutTableKind kind, int lookupList, int index)
        {
            if ((uint)index >= (uint)_digests.Length)
            {
                return default;
            }
            if (Volatile.Read(ref _built[index]))
            {
                return _digests[index];
            }
            var digest = Build(f, kind, lookupList, index);
            _digests[index] = digest;
            Volatile.Write(ref _built[index], true);
            return digest;
        }

        private static GlyphDigest Build(ReadOnlySpan<byte> f, LayoutTableKind kind, int lookupList, int index)
        {
            var lookup = ReadLookup(f, lookupList, index);
            var digest = new GlyphDigest();
            try
            {
                for (int s = 0; s < lookup.SubtableCount; s++)
                {
                    int sub = lookup.Offset + U16(f, lookup.Offset + 6 + s * 2);
                    int type = lookup.Type;
                    if (kind == LayoutTableKind.Gsub ? type == 7 : type == 9)
                    {
                        type = U16(f, sub + 2);
                        sub += (int)U32(f, sub + 4);
                    }
                    int coverage = FirstCoverage(f, kind, type, sub);
                    if (coverage < 0)
                    {
                        return GlyphDigest.All;
                    }
                    if (coverage > 0)
                    {
                        digest.AddCoverage(f, coverage);
                    }
                }
            }
            catch (ArgumentOutOfRangeException)
            {
                return GlyphDigest.All;
            }
            return digest;
        }

        /// <summary>The coverage of the first glyph a subtable matches; 0 if it never applies, -1 if unknown.</summary>
        private static int FirstCoverage(ReadOnlySpan<byte> f, LayoutTableKind kind, int type, int sub)
        {
            int format = U16(f, sub);
            bool context = kind == LayoutTableKind.Gsub ? type == 5 : type == 7;
            bool chain = kind == LayoutTableKind.Gsub ? type == 6 : type == 8;
            if (context && format == 3)
            {
                return U16(f, sub + 2) == 0 ? 0 : sub + U16(f, sub + 6);
            }
            if (chain && format == 3)
            {
                int backtrack = U16(f, sub + 2);
                int inputAt = sub + 4 + backtrack * 2;
                return U16(f, inputAt) == 0 ? 0 : sub + U16(f, inputAt + 2);
            }
            bool known = kind == LayoutTableKind.Gsub ? type is >= 1 and <= 6 : type is >= 1 and <= 8;
            return known ? sub + U16(f, sub + 2) : -1;
        }
    }

    public bool HasGsub => _gsub != 0;

    public bool HasGpos => _gpos != 0;

    public bool HasGlyphClasses => _glyphClassDef != 0;

    public byte GetGlyphClass(ReadOnlySpan<byte> f, ushort glyph) => (byte)ClassDef(f, _glyphClassDef, glyph);

    // ---------------------------------------------------------------- feature selection

    public LookupPlan CreatePlan(ReadOnlySpan<byte> f, Tag script, ReadOnlySpan<FontFeature> features, FeatureSelection selection)
    {
        var gsub = selection == FeatureSelection.Default
            ? Collect(f, _gsub, script, DefaultGsubFeatures, features, out _)
            : [];
        var gpos = Collect(f, _gpos, script, selection == FeatureSelection.Default ? DefaultGposFeatures : [Tags.KernFeature],
            selection == FeatureSelection.Default ? features : [], out bool hasMark);
        return new LookupPlan(gsub, gpos) { HasMarkPositioning = hasMark };
    }

    private static LookupEntry[] Collect(
        ReadOnlySpan<byte> f, int table, Tag script, ReadOnlySpan<Tag> defaults, ReadOnlySpan<FontFeature> overrides, out bool hasMark)
    {
        hasMark = false;
        if (table == 0)
        {
            return [];
        }
        int scriptList = table + U16(f, table + 4);
        int featureList = table + U16(f, table + 6);
        int lookupCount = U16(f, table + U16(f, table + 8));
        int langSys = FindLangSys(f, scriptList, script);
        if (langSys == 0)
        {
            return [];
        }
        int featureCount = U16(f, featureList);
        var values = new uint[lookupCount];
        int required = U16(f, langSys + 2);
        int count = U16(f, langSys + 4);
        for (int k = -1; k < count; k++)
        {
            int fi = k < 0 ? required : U16(f, langSys + 6 + k * 2);
            if (fi == 0xFFFF || fi >= featureCount)
            {
                continue;
            }
            int rec = featureList + 2 + fi * 6;
            var tag = new Tag(U32(f, rec));
            uint value = k < 0 ? 1 : ResolveValue(tag, defaults, overrides);
            if (value == 0)
            {
                continue;
            }
            if (tag == Tags.Mark || tag == Tags.Mkmk)
            {
                hasMark = true;
            }
            int feature = featureList + U16(f, rec + 4);
            int n = U16(f, feature + 2);
            for (int j = 0; j < n; j++)
            {
                int li = U16(f, feature + 4 + j * 2);
                if (li < lookupCount)
                {
                    values[li] = Math.Max(values[li], value);
                }
            }
        }
        int enabled = 0;
        foreach (uint v in values)
        {
            if (v != 0)
            {
                enabled++;
            }
        }
        var result = new LookupEntry[enabled];
        int w = 0;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] != 0)
            {
                result[w++] = new LookupEntry((ushort)i, values[i]);
            }
        }
        return result;
    }

    private static uint ResolveValue(Tag tag, ReadOnlySpan<Tag> defaults, ReadOnlySpan<FontFeature> overrides)
    {
        for (int i = overrides.Length - 1; i >= 0; i--)
        {
            if (overrides[i].Tag == tag)
            {
                return overrides[i].Value;
            }
        }
        return defaults.Contains(tag) ? 1u : 0u;
    }

    private static int FindLangSys(ReadOnlySpan<byte> f, int scriptList, Tag script)
    {
        int count = U16(f, scriptList);
        if (count == 0)
        {
            return 0;
        }
        int found = FindScript(f, scriptList, count, script);
        if (found < 0)
        {
            found = FindScript(f, scriptList, count, Tags.ScriptDefault);
        }
        if (found < 0)
        {
            found = FindScript(f, scriptList, count, Tag.Create('d', 'f', 'l', 't'));
        }
        if (found < 0)
        {
            found = FindScript(f, scriptList, count, Tags.ScriptLatin);
        }
        if (found < 0)
        {
            found = 0;
        }
        int scriptTable = scriptList + U16(f, scriptList + 2 + found * 6 + 4);
        // Without a default LangSys the script enables no features (as in HarfBuzz); language
        // systems apply only when a language is requested, which this shaper does not do.
        int defaultLangSys = U16(f, scriptTable);
        return defaultLangSys != 0 ? scriptTable + defaultLangSys : 0;
    }

    private static int FindScript(ReadOnlySpan<byte> f, int scriptList, int count, Tag script)
    {
        for (int i = 0; i < count; i++)
        {
            if (U32(f, scriptList + 2 + i * 6) == script.Value)
            {
                return i;
            }
        }
        return -1;
    }

    // ---------------------------------------------------------------- application

    private ref struct Context
    {
        public ReadOnlySpan<byte> F;
        public GlyphBuffer Buffer;
        public LayoutTableKind Kind;
        public int LookupList;
        /// <summary>A superset of the glyphs in the buffer.</summary>
        public GlyphDigest Digest;
    }

    internal readonly record struct Lookup(int Offset, int Type, ushort Flag, int MarkSet, int SubtableCount);

    private static Lookup ReadLookup(ReadOnlySpan<byte> f, int lookupList, int index)
    {
        int count = U16(f, lookupList);
        if (index >= count)
        {
            return default;
        }
        int lookup = lookupList + U16(f, lookupList + 2 + index * 2);
        int type = U16(f, lookup);
        ushort flag = U16(f, lookup + 2);
        int subCount = U16(f, lookup + 4);
        int markSet = (flag & FlagUseMarkFilteringSet) != 0 ? U16(f, lookup + 6 + subCount * 2) : -1;
        return new Lookup(lookup, type, flag, markSet, subCount);
    }

    public void ApplyGsub(ReadOnlySpan<byte> f, LookupPlan plan, GlyphBuffer buffer)
    {
        if (_gsub == 0)
        {
            return;
        }
        var ctx = new Context { F = f, Buffer = buffer, Kind = LayoutTableKind.Gsub, LookupList = _gsub + U16(f, _gsub + 8) };
        ctx.Digest = BufferDigest(buffer);
        foreach (var entry in plan.Gsub)
        {
            ApplyLookup(ref ctx, entry, _gsubDigests);
        }
    }

    public void ApplyGpos(ReadOnlySpan<byte> f, LookupPlan plan, GlyphBuffer buffer)
    {
        if (_gpos == 0)
        {
            return;
        }
        var ctx = new Context { F = f, Buffer = buffer, Kind = LayoutTableKind.Gpos, LookupList = _gpos + U16(f, _gpos + 8) };
        ctx.Digest = BufferDigest(buffer);
        foreach (var entry in plan.Gpos)
        {
            ApplyLookup(ref ctx, entry, _gposDigests);
        }
    }

    private static GlyphDigest BufferDigest(GlyphBuffer buffer)
    {
        var digest = new GlyphDigest();
        foreach (ref readonly var info in buffer.Info)
        {
            digest.Add(info.Glyph);
        }
        return digest;
    }

    private void ApplyLookup(ref Context ctx, LookupEntry entry, LookupDigests digests)
    {
        var digest = digests.Get(ctx.F, ctx.Kind, ctx.LookupList, entry.Index);
        if (!digest.MayIntersect(ctx.Digest))
        {
            return;
        }
        var lookup = ReadLookup(ctx.F, ctx.LookupList, entry.Index);
        if (lookup.Offset == 0)
        {
            return;
        }
        int i = 0;
        while (i < ctx.Buffer.Count)
        {
            if (digest.MayHave(ctx.Buffer[i].Glyph) && !Skip(ref ctx, lookup, i))
            {
                int next = ApplySubtables(ref ctx, lookup, entry.Value, i, 0);
                if (next > i)
                {
                    i = next;
                    continue;
                }
                if (next == i)
                {
                    // A deletion left a different glyph at i (the buffer shrank); process it next.
                    continue;
                }
            }
            i++;
        }
    }

    /// <summary>Applies the first matching subtable at <paramref name="i"/>. Returns the next index or -1.</summary>
    private int ApplySubtables(ref Context ctx, in Lookup lookup, uint value, int i, int depth)
    {
        var f = ctx.F;
        for (int s = 0; s < lookup.SubtableCount; s++)
        {
            int sub = lookup.Offset + U16(f, lookup.Offset + 6 + s * 2);
            int type = lookup.Type;
            bool isExtension = ctx.Kind == LayoutTableKind.Gsub ? type == 7 : type == 9;
            if (isExtension)
            {
                type = U16(f, sub + 2);
                sub += (int)U32(f, sub + 4);
            }
            int next = ctx.Kind == LayoutTableKind.Gsub
                ? ApplyGsubSubtable(ref ctx, lookup, type, sub, value, i, depth)
                : ApplyGposSubtable(ref ctx, lookup, type, sub, i, depth);
            if (next >= 0)
            {
                return next;
            }
        }
        return -1;
    }

    private bool Skip(ref Context ctx, in Lookup lookup, int index)
    {
        ref var info = ref ctx.Buffer[index];
        ushort flag = lookup.Flag;
        switch (info.GlyphClass)
        {
            case 1:
                return (flag & FlagIgnoreBase) != 0;
            case 2:
                return (flag & FlagIgnoreLigatures) != 0;
            case 3:
                if ((flag & FlagIgnoreMarks) != 0)
                {
                    return true;
                }
                if (lookup.MarkSet >= 0 && !InMarkSet(ctx.F, lookup.MarkSet, info.Glyph))
                {
                    return true;
                }
                int attachType = flag >> 8;
                return attachType != 0 && ClassDef(ctx.F, _markAttachClassDef, info.Glyph) != attachType;
            default:
                return false;
        }
    }

    private bool InMarkSet(ReadOnlySpan<byte> f, int set, ushort glyph)
    {
        if (_markGlyphSets == 0 || set >= U16(f, _markGlyphSets + 2))
        {
            return false;
        }
        int coverage = _markGlyphSets + (int)U32(f, _markGlyphSets + 4 + set * 4);
        return Coverage(f, coverage, glyph) >= 0;
    }

    private int NextIndex(ref Context ctx, in Lookup lookup, int from)
    {
        for (int j = from + 1; j < ctx.Buffer.Count; j++)
        {
            if (!Skip(ref ctx, lookup, j) && (ctx.Buffer[j].Flags & GlyphInfo.FlagIgnorable) == 0)
            {
                return j;
            }
        }
        return -1;
    }

    private int PrevIndex(ref Context ctx, in Lookup lookup, int from)
    {
        for (int j = from - 1; j >= 0; j--)
        {
            if (!Skip(ref ctx, lookup, j) && (ctx.Buffer[j].Flags & GlyphInfo.FlagIgnorable) == 0)
            {
                return j;
            }
        }
        return -1;
    }

    private void SetGlyph(ref Context ctx, int index, ushort glyph)
    {
        ctx.Digest.Add(glyph);
        ref var info = ref ctx.Buffer[index];
        info.Glyph = glyph;
        info.Flags |= GlyphInfo.FlagSubstituted;
        if (_glyphClassDef != 0)
        {
            info.GlyphClass = (byte)ClassDef(ctx.F, _glyphClassDef, glyph);
        }
    }

    // ---------------------------------------------------------------- GSUB

    private int ApplyGsubSubtable(ref Context ctx, in Lookup lookup, int type, int sub, uint value, int i, int depth)
    {
        var f = ctx.F;
        ushort glyph = ctx.Buffer[i].Glyph;
        int format = U16(f, sub);
        switch (type)
        {
            case 1: // Single
            {
                int cov = Coverage(f, sub + U16(f, sub + 2), glyph);
                if (cov < 0)
                {
                    return -1;
                }
                ushort replacement = format == 1
                    ? (ushort)(glyph + I16(f, sub + 4))
                    : cov < U16(f, sub + 4) ? U16(f, sub + 6 + cov * 2) : glyph;
                SetGlyph(ref ctx, i, replacement);
                return i + 1;
            }
            case 2: // Multiple
            {
                int cov = Coverage(f, sub + U16(f, sub + 2), glyph);
                if (cov < 0 || cov >= U16(f, sub + 4))
                {
                    return -1;
                }
                int seq = sub + U16(f, sub + 6 + cov * 2);
                int n = U16(f, seq);
                if (ctx.Buffer.Count + n > MaxBufferLength)
                {
                    return -1;
                }
                if (n == 0)
                {
                    ctx.Buffer.RemoveAt(i);
                    return i;
                }
                ctx.Buffer.Expand(i, n - 1);
                for (int k = 0; k < n; k++)
                {
                    SetGlyph(ref ctx, i + k, U16(f, seq + 2 + k * 2));
                }
                return i + n;
            }
            case 3: // Alternate
            {
                int cov = Coverage(f, sub + U16(f, sub + 2), glyph);
                if (cov < 0 || cov >= U16(f, sub + 4))
                {
                    return -1;
                }
                int set = sub + U16(f, sub + 6 + cov * 2);
                int n = U16(f, set);
                if (n == 0)
                {
                    return -1;
                }
                int choice = (int)Math.Min(value, (uint)n) - 1;
                SetGlyph(ref ctx, i, U16(f, set + 2 + choice * 2));
                return i + 1;
            }
            case 4: // Ligature
            {
                int cov = Coverage(f, sub + U16(f, sub + 2), glyph);
                if (cov < 0 || cov >= U16(f, sub + 4))
                {
                    return -1;
                }
                int set = sub + U16(f, sub + 6 + cov * 2);
                int count = U16(f, set);
                Span<int> positions = stackalloc int[MaxContextLength];
                for (int l = 0; l < count; l++)
                {
                    int lig = set + U16(f, set + 2 + l * 2);
                    int components = U16(f, lig + 2);
                    if (components == 0 || components > MaxContextLength)
                    {
                        continue;
                    }
                    if (!MatchInput(ref ctx, lookup, i, components - 1, MatchKind.Glyph, lig + 4, 0, positions))
                    {
                        continue;
                    }
                    int cluster = ctx.Buffer[i].Cluster;
                    for (int k = components - 1; k >= 1; k--)
                    {
                        cluster = Math.Min(cluster, ctx.Buffer[positions[k]].Cluster);
                        ctx.Buffer.RemoveAt(positions[k]);
                    }
                    SetGlyph(ref ctx, i, U16(f, lig));
                    ctx.Buffer[i].Flags |= GlyphInfo.FlagLigated;
                    ctx.Buffer[i].Cluster = cluster;
                    return i + 1;
                }
                return -1;
            }
            case 5:
                return ApplyContext(ref ctx, lookup, sub, i, depth);
            case 6:
                return ApplyChainContext(ref ctx, lookup, sub, i, depth);
            default:
                // Type 8 (reverse chaining single substitution) is not supported.
                return -1;
        }
    }

    // ---------------------------------------------------------------- contextual matching

    private enum MatchKind : byte
    {
        Glyph,
        Class,
        Coverage,
    }

    private static bool MatchValue(ReadOnlySpan<byte> f, MatchKind kind, ushort value, int baseOffset, ushort glyph) => kind switch
    {
        MatchKind.Glyph => glyph == value,
        MatchKind.Class => ClassDef(f, baseOffset, glyph) == value,
        MatchKind.Coverage => Coverage(f, baseOffset + value, glyph) >= 0,
    };

    /// <summary>
    /// Matches <paramref name="count"/> glyphs after <paramref name="start"/> against the 16-bit
    /// values at <paramref name="array"/>. Fills <paramref name="positions"/> (start included).
    /// </summary>
    private bool MatchInput(ref Context ctx, in Lookup lookup, int start, int count, MatchKind kind, int array, int baseOffset, scoped Span<int> positions)
    {
        if (count + 1 > positions.Length)
        {
            return false;
        }
        positions[0] = start;
        int j = start;
        for (int k = 0; k < count; k++)
        {
            j = NextIndex(ref ctx, lookup, j);
            if (j < 0 || !MatchValue(ctx.F, kind, U16(ctx.F, array + k * 2), baseOffset, ctx.Buffer[j].Glyph))
            {
                return false;
            }
            positions[k + 1] = j;
        }
        return true;
    }

    private bool MatchBacktrack(ref Context ctx, in Lookup lookup, int start, int count, MatchKind kind, int array, int baseOffset)
    {
        int j = start;
        for (int k = 0; k < count; k++)
        {
            j = PrevIndex(ref ctx, lookup, j);
            if (j < 0 || !MatchValue(ctx.F, kind, U16(ctx.F, array + k * 2), baseOffset, ctx.Buffer[j].Glyph))
            {
                return false;
            }
        }
        return true;
    }

    private bool MatchLookahead(ref Context ctx, in Lookup lookup, int last, int count, MatchKind kind, int array, int baseOffset)
    {
        int j = last;
        for (int k = 0; k < count; k++)
        {
            j = NextIndex(ref ctx, lookup, j);
            if (j < 0 || !MatchValue(ctx.F, kind, U16(ctx.F, array + k * 2), baseOffset, ctx.Buffer[j].Glyph))
            {
                return false;
            }
        }
        return true;
    }

    private int ApplyContext(ref Context ctx, in Lookup lookup, int sub, int i, int depth)
    {
        var f = ctx.F;
        ushort glyph = ctx.Buffer[i].Glyph;
        int format = U16(f, sub);
        Span<int> positions = stackalloc int[MaxContextLength];
        switch (format)
        {
            case 1:
            case 2:
            {
                int cov = Coverage(f, sub + U16(f, sub + 2), glyph);
                if (cov < 0)
                {
                    return -1;
                }
                int classDef = format == 2 ? Offset16(f, sub, sub + 4) : 0;
                int setsAt = format == 2 ? sub + 6 : sub + 4;
                int setIndex = format == 2 ? ClassDef(f, classDef, glyph) : cov;
                if (setIndex >= U16(f, setsAt))
                {
                    return -1;
                }
                int set = Offset16(f, sub, setsAt + 2 + setIndex * 2);
                if (set == 0)
                {
                    return -1;
                }
                var kind = format == 2 ? MatchKind.Class : MatchKind.Glyph;
                int rules = U16(f, set);
                for (int r = 0; r < rules; r++)
                {
                    int rule = set + U16(f, set + 2 + r * 2);
                    int glyphCount = U16(f, rule);
                    int lookupCount = U16(f, rule + 2);
                    if (glyphCount == 0 || !MatchInput(ref ctx, lookup, i, glyphCount - 1, kind, rule + 4, classDef, positions))
                    {
                        continue;
                    }
                    return ApplySequenceLookups(ref ctx, positions, glyphCount, rule + 4 + (glyphCount - 1) * 2, lookupCount, depth);
                }
                return -1;
            }
            case 3:
            {
                int glyphCount = U16(f, sub + 2);
                int lookupCount = U16(f, sub + 4);
                if (glyphCount == 0 || Coverage(f, sub + U16(f, sub + 6), glyph) < 0)
                {
                    return -1;
                }
                if (!MatchInput(ref ctx, lookup, i, glyphCount - 1, MatchKind.Coverage, sub + 8, sub, positions))
                {
                    return -1;
                }
                return ApplySequenceLookups(ref ctx, positions, glyphCount, sub + 6 + glyphCount * 2, lookupCount, depth);
            }
            default:
                return -1;
        }
    }

    private int ApplyChainContext(ref Context ctx, in Lookup lookup, int sub, int i, int depth)
    {
        var f = ctx.F;
        ushort glyph = ctx.Buffer[i].Glyph;
        int format = U16(f, sub);
        Span<int> positions = stackalloc int[MaxContextLength];
        switch (format)
        {
            case 1:
            case 2:
            {
                int cov = Coverage(f, sub + U16(f, sub + 2), glyph);
                if (cov < 0)
                {
                    return -1;
                }
                int backtrackDef = 0, inputDef = 0, lookaheadDef = 0;
                int setsAt = sub + 4;
                int setIndex = cov;
                var kind = MatchKind.Glyph;
                if (format == 2)
                {
                    backtrackDef = Offset16(f, sub, sub + 4);
                    inputDef = Offset16(f, sub, sub + 6);
                    lookaheadDef = Offset16(f, sub, sub + 8);
                    setsAt = sub + 10;
                    setIndex = ClassDef(f, inputDef, glyph);
                    kind = MatchKind.Class;
                }
                if (setIndex >= U16(f, setsAt))
                {
                    return -1;
                }
                int set = Offset16(f, sub, setsAt + 2 + setIndex * 2);
                if (set == 0)
                {
                    return -1;
                }
                int rules = U16(f, set);
                for (int r = 0; r < rules; r++)
                {
                    int p = set + U16(f, set + 2 + r * 2);
                    int backtrackCount = U16(f, p);
                    int backtrack = p + 2;
                    p = backtrack + backtrackCount * 2;
                    int inputCount = U16(f, p);
                    int input = p + 2;
                    p = input + Math.Max(0, inputCount - 1) * 2;
                    int lookaheadCount = U16(f, p);
                    int lookahead = p + 2;
                    p = lookahead + lookaheadCount * 2;
                    int lookupCount = U16(f, p);
                    if (inputCount == 0
                        || !MatchInput(ref ctx, lookup, i, inputCount - 1, kind, input, inputDef, positions)
                        || !MatchBacktrack(ref ctx, lookup, i, backtrackCount, kind, backtrack, backtrackDef)
                        || !MatchLookahead(ref ctx, lookup, positions[inputCount - 1], lookaheadCount, kind, lookahead, lookaheadDef))
                    {
                        continue;
                    }
                    return ApplySequenceLookups(ref ctx, positions, inputCount, p + 2, lookupCount, depth);
                }
                return -1;
            }
            case 3:
            {
                int p = sub + 2;
                int backtrackCount = U16(f, p);
                int backtrack = p + 2;
                p = backtrack + backtrackCount * 2;
                int inputCount = U16(f, p);
                int input = p + 2;
                p = input + inputCount * 2;
                int lookaheadCount = U16(f, p);
                int lookahead = p + 2;
                p = lookahead + lookaheadCount * 2;
                int lookupCount = U16(f, p);
                if (inputCount == 0 || Coverage(f, sub + U16(f, input), glyph) < 0)
                {
                    return -1;
                }
                if (!MatchInput(ref ctx, lookup, i, inputCount - 1, MatchKind.Coverage, input + 2, sub, positions)
                    || !MatchBacktrack(ref ctx, lookup, i, backtrackCount, MatchKind.Coverage, backtrack, sub)
                    || !MatchLookahead(ref ctx, lookup, positions[inputCount - 1], lookaheadCount, MatchKind.Coverage, lookahead, sub))
                {
                    return -1;
                }
                return ApplySequenceLookups(ref ctx, positions, inputCount, p + 2, lookupCount, depth);
            }
            default:
                return -1;
        }
    }

    private int ApplySequenceLookups(ref Context ctx, scoped Span<int> positions, int inputCount, int records, int recordCount, int depth)
    {
        var f = ctx.F;
        int end = positions[inputCount - 1] + 1;
        if (depth >= MaxNesting)
        {
            return end;
        }
        for (int r = 0; r < recordCount; r++)
        {
            int seqIndex = U16(f, records + r * 4);
            int lookupIndex = U16(f, records + r * 4 + 2);
            if (seqIndex >= inputCount)
            {
                continue;
            }
            int at = positions[seqIndex];
            if (at >= ctx.Buffer.Count)
            {
                continue;
            }
            var nested = ReadLookup(f, ctx.LookupList, lookupIndex);
            if (nested.Offset == 0 || Skip(ref ctx, nested, at))
            {
                continue;
            }
            int before = ctx.Buffer.Count;
            ApplySubtables(ref ctx, nested, 1, at, depth + 1);
            int delta = ctx.Buffer.Count - before;
            if (delta != 0)
            {
                for (int k = seqIndex + 1; k < inputCount; k++)
                {
                    positions[k] = Math.Max(at, positions[k] + delta);
                }
                end += delta;
            }
        }
        return Math.Max(end, positions[0] + 1);
    }

    // ---------------------------------------------------------------- GPOS

    private static void ApplyValue(ReadOnlySpan<byte> f, int at, int format, ref GlyphPos pos)
    {
        if ((format & 1) != 0)
        {
            pos.XOffset += I16(f, at);
            at += 2;
        }
        if ((format & 2) != 0)
        {
            pos.YOffset += I16(f, at);
            at += 2;
        }
        if ((format & 4) != 0)
        {
            pos.XAdvance += I16(f, at);
            at += 2;
        }
        if ((format & 8) != 0)
        {
            pos.YAdvance += I16(f, at);
        }
    }

    private static int XAdvanceOf(ReadOnlySpan<byte> f, int at, int format)
    {
        if ((format & 4) == 0)
        {
            return 0;
        }
        int skip = System.Numerics.BitOperations.PopCount((uint)(format & 3)) * 2;
        return I16(f, at + skip);
    }

    private int ApplyGposSubtable(ref Context ctx, in Lookup lookup, int type, int sub, int i, int depth)
    {
        var f = ctx.F;
        var buffer = ctx.Buffer;
        ushort glyph = buffer[i].Glyph;
        int format = U16(f, sub);
        switch (type)
        {
            case 1: // Single adjustment
            {
                int cov = Coverage(f, sub + U16(f, sub + 2), glyph);
                if (cov < 0)
                {
                    return -1;
                }
                int vf = U16(f, sub + 4);
                int at = format == 1 ? sub + 6 : sub + 8 + cov * ValueRecordSize(vf);
                if (format == 2 && cov >= U16(f, sub + 6))
                {
                    return -1;
                }
                ApplyValue(f, at, vf, ref buffer.Pos[i]);
                return i + 1;
            }
            case 2: // Pair adjustment
            {
                int j = NextIndex(ref ctx, lookup, i);
                if (j < 0)
                {
                    return -1;
                }
                if (!FindPair(f, sub, glyph, buffer[j].Glyph, out int v1, out int vf1, out int v2, out int vf2))
                {
                    return -1;
                }
                ApplyValue(f, v1, vf1, ref buffer.Pos[i]);
                ApplyValue(f, v2, vf2, ref buffer.Pos[j]);
                return vf2 != 0 ? j + 1 : j;
            }
            case 4: // Mark-to-base
            case 5: // Mark-to-ligature (anchored to the last component)
            case 6: // Mark-to-mark
            {
                if (format != 1)
                {
                    return -1;
                }
                int markCov = Coverage(f, sub + U16(f, sub + 2), glyph);
                if (markCov < 0)
                {
                    return -1;
                }
                int j = type == 6 ? PrevIndex(ref ctx, lookup, i) : FindBase(ref ctx, i);
                if (j < 0)
                {
                    return -1;
                }
                if (type == 6)
                {
                    // Mark-to-mark only attaches marks of the same base: the previous mark must be
                    // a mark, with no base or ligature between it and this one (even if skipped).
                    for (int k = j; k < i; k++)
                    {
                        if (buffer[k].GlyphClass != 3)
                        {
                            return -1;
                        }
                    }
                }
                int baseCov = Coverage(f, sub + U16(f, sub + 4), buffer[j].Glyph);
                if (baseCov < 0)
                {
                    return -1;
                }
                int classCount = U16(f, sub + 6);
                int markArray = sub + U16(f, sub + 8);
                int baseArray = sub + U16(f, sub + 10);
                if (markCov >= U16(f, markArray))
                {
                    return -1;
                }
                int markRecord = markArray + 2 + markCov * 4;
                int markClass = U16(f, markRecord);
                int markAnchor = markArray + U16(f, markRecord + 2);
                if (markClass >= classCount || baseCov >= U16(f, baseArray))
                {
                    return -1;
                }
                int baseAnchor;
                if (type == 5)
                {
                    int attach = baseArray + U16(f, baseArray + 2 + baseCov * 2);
                    int components = U16(f, attach);
                    if (components == 0)
                    {
                        return -1;
                    }
                    baseAnchor = Offset16(f, attach, attach + 2 + ((components - 1) * classCount + markClass) * 2);
                }
                else
                {
                    baseAnchor = Offset16(f, baseArray, baseArray + 2 + (baseCov * classCount + markClass) * 2);
                }
                if (baseAnchor == 0)
                {
                    return -1;
                }
                // Offsets relative to the attachment glyph; PropagateAttachments resolves them
                // once advances are final (marks are zeroed after positioning, as in HarfBuzz).
                ref var pos = ref buffer.Pos[i];
                pos.XOffset = I16(f, baseAnchor + 2) - I16(f, markAnchor + 2);
                pos.YOffset = I16(f, baseAnchor + 4) - I16(f, markAnchor + 4);
                pos.AttachTo = j - i;
                return i + 1;
            }
            case 7:
                return ApplyContext(ref ctx, lookup, sub, i, depth);
            case 8:
                return ApplyChainContext(ref ctx, lookup, sub, i, depth);
            default:
                // Type 3 (cursive attachment) is not supported.
                return -1;
        }
    }

    /// <summary>
    /// Converts attachment-relative mark offsets into offsets from each mark's own pen position:
    /// adds the attachment glyph's offset and subtracts the advances in between.
    /// </summary>
    public static void PropagateAttachments(GlyphBuffer buffer)
    {
        var pos = buffer.Pos;
        for (int i = 0; i < pos.Length; i++)
        {
            int delta = pos[i].AttachTo;
            if (delta == 0)
            {
                continue;
            }
            int j = i + delta;
            if (j < 0)
            {
                continue;
            }
            pos[i].XOffset += pos[j].XOffset;
            pos[i].YOffset += pos[j].YOffset;
            for (int k = j; k < i; k++)
            {
                pos[i].XOffset -= pos[k].XAdvance;
            }
        }
    }

    private static int FindBase(ref Context ctx, int i)
    {
        for (int j = i - 1; j >= 0; j--)
        {
            if (ctx.Buffer[j].GlyphClass != 3)
            {
                return j;
            }
        }
        return -1;
    }

    /// <summary>Finds the value records of a pair in a PairPos subtable. Returns absolute record offsets.</summary>
    private static bool FindPair(ReadOnlySpan<byte> f, int sub, ushort first, ushort second, out int value1, out int format1, out int value2, out int format2)
    {
        value1 = value2 = 0;
        int format = U16(f, sub);
        format1 = U16(f, sub + 4);
        format2 = U16(f, sub + 6);
        int cov = Coverage(f, sub + U16(f, sub + 2), first);
        if (cov < 0)
        {
            return false;
        }
        int size1 = ValueRecordSize(format1);
        int size2 = ValueRecordSize(format2);
        if (format == 1)
        {
            if (cov >= U16(f, sub + 8))
            {
                return false;
            }
            int set = sub + U16(f, sub + 10 + cov * 2);
            int count = U16(f, set);
            int recordSize = 2 + size1 + size2;
            int lo = 0, hi = count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >>> 1;
                int rec = set + 2 + mid * recordSize;
                ushort g = U16(f, rec);
                if (g < second)
                {
                    lo = mid + 1;
                }
                else if (g > second)
                {
                    hi = mid - 1;
                }
                else
                {
                    value1 = rec + 2;
                    value2 = rec + 2 + size1;
                    return true;
                }
            }
            return false;
        }
        if (format == 2)
        {
            int class1 = ClassDef(f, Offset16(f, sub, sub + 8), first);
            int class2 = ClassDef(f, Offset16(f, sub, sub + 10), second);
            int class1Count = U16(f, sub + 12);
            int class2Count = U16(f, sub + 14);
            if (class1 >= class1Count || class2 >= class2Count)
            {
                return false;
            }
            int rec = sub + 16 + (class1 * class2Count + class2) * (size1 + size2);
            value1 = rec;
            value2 = rec + size1;
            return true;
        }
        return false;
    }

    /// <summary>Returns the GPOS pair adjustment of the first glyph's advance, summed over <paramref name="lookups"/>.</summary>
    public int GetPairKerning(ReadOnlySpan<byte> f, LookupEntry[] lookups, ushort left, ushort right)
    {
        if (_gpos == 0)
        {
            return 0;
        }
        int lookupList = _gpos + U16(f, _gpos + 8);
        int total = 0;
        foreach (var entry in lookups)
        {
            var lookup = ReadLookup(f, lookupList, entry.Index);
            for (int s = 0; s < lookup.SubtableCount; s++)
            {
                int sub = lookup.Offset + U16(f, lookup.Offset + 6 + s * 2);
                int type = lookup.Type;
                if (type == 9)
                {
                    type = U16(f, sub + 2);
                    sub += (int)U32(f, sub + 4);
                }
                if (type == 2 && FindPair(f, sub, left, right, out int v1, out int vf1, out _, out _))
                {
                    total += XAdvanceOf(f, v1, vf1);
                    break;
                }
            }
        }
        return total;
    }
}
