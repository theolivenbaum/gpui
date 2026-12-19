using System.Runtime.CompilerServices;

namespace Gpui.Layout;

/// <summary>Whether a layout call must place children or only report a size. Port of <c>taffy::RunMode</c>.</summary>
internal enum RunMode : byte
{
    PerformLayout,
    ComputeSize,
    PerformHiddenLayout,
}

/// <summary>Whether a node's own size styles apply. Port of <c>taffy::SizingMode</c>.</summary>
internal enum SizingMode : byte
{
    /// <summary>Only the content contributes (the parent already applied the node's size styles).</summary>
    ContentSize,
    /// <summary>The node's size, min-size and max-size styles apply.</summary>
    InherentSize,
}

/// <summary>Which axis a size request is for. Port of <c>taffy::RequestedAxis</c>.</summary>
internal enum RequestedAxis : byte
{
    Horizontal,
    Vertical,
    Both,
}

/// <summary>A set of adjoining margins, collapsed. Port of <c>taffy::CollapsibleMarginSet</c>.</summary>
internal readonly record struct CollapsibleMarginSet(float Positive, float Negative)
{
    public static CollapsibleMarginSet Zero => default;

    public static CollapsibleMarginSet FromMargin(float margin) =>
        margin >= 0f ? new(margin, 0f) : new(0f, margin);

    public CollapsibleMarginSet CollapseWithMargin(float margin) =>
        margin >= 0f
            ? this with { Positive = LayoutMath.Max(Positive, margin) }
            : this with { Negative = LayoutMath.Min(Negative, margin) };

    public CollapsibleMarginSet CollapseWithSet(CollapsibleMarginSet other) =>
        new(LayoutMath.Max(Positive, other.Positive), LayoutMath.Min(Negative, other.Negative));

    public float Resolve() => Positive + Negative;
}

/// <summary>The inputs of one layout call. Port of <c>taffy::LayoutInput</c>.</summary>
internal readonly record struct LayoutInput(
    RunMode RunMode,
    SizingMode SizingMode,
    RequestedAxis Axis,
    Size<float?> KnownDimensions,
    Size<float?> ParentSize,
    Size<AvailableSpace> AvailableSpace,
    Line<bool> VerticalMarginsAreCollapsible)
{
    public static LayoutInput Hidden => new(
        RunMode.PerformHiddenLayout,
        SizingMode.InherentSize,
        RequestedAxis.Both,
        default,
        default,
        LayoutSize.MaxContent,
        default);
}

/// <summary>The result of one layout call. Port of <c>taffy::LayoutOutput</c>.</summary>
internal readonly record struct LayoutOutput(
    Size<float> Size,
    Size<float> ContentSize,
    Point<float?> FirstBaselines,
    CollapsibleMarginSet TopMargin,
    CollapsibleMarginSet BottomMargin,
    bool MarginsCanCollapseThrough)
{
    public static LayoutOutput Hidden => default;

    public static LayoutOutput FromSizesAndBaselines(Size<float> size, Size<float> contentSize, Point<float?> firstBaselines) =>
        new(size, contentSize, firstBaselines, default, default, false);

    public static LayoutOutput FromOuterSize(Size<float> size) => new(size, default, default, default, default, false);
}

/// <summary>
/// The exact inputs of a cache entry, packed as Taffy 0.16's <c>CacheKey</c> (GPUI's Taffy): known dimensions or
/// available space per axis, and the parent size with the requested axis in its sign bits. Unlike 0.16, which
/// only compares the parent's width for measurements, the whole parent size is compared: the 0.9.2 algorithms
/// ported here also resolve percentage heights against it while measuring.
/// </summary>
internal readonly record struct LayoutCacheKey(ulong KnownOrAvailable, ulong ParentSize)
{
    private const uint InfinityBits = 0x7F800000u;
    private const uint NegativeInfinityBits = 0xFF800000u;
    private const ulong SignBit1 = 1ul << 63;
    private const ulong SignBit2 = 1ul << 31;
    private const ulong BothSignBits = SignBit1 | SignBit2;
    private const ulong NonSignBits = ~BothSignBits;

    public static LayoutCacheKey From(in LayoutInput input)
    {
        var axisBits = input.Axis switch
        {
            RequestedAxis.Horizontal => SignBit1,
            RequestedAxis.Vertical => SignBit2,
            RequestedAxis.Both => BothSignBits,
        };
        var mixed = ((ulong)Mixed(input.KnownDimensions.Width, input.AvailableSpace.Width) << 32) | Mixed(input.KnownDimensions.Height, input.AvailableSpace.Height);
        var parent = ((ulong)OptionBits(input.ParentSize.Width) << 32) | OptionBits(input.ParentSize.Height);
        return new LayoutCacheKey(mixed, (parent & NonSignBits) | axisBits);
    }

    /// <summary>The parent size without the requested-axis bits.</summary>
    public const ulong ParentSizeBits = NonSignBits;

    /// <summary>
    /// Whether an entry with this key holds a valid size for the axis <paramref name="other"/> requests: a size
    /// computed for one axis may hold garbage in the other.
    /// </summary>
    public bool SizeIsValidFor(in LayoutCacheKey other)
    {
        var axis = ParentSize & BothSignBits;
        return axis == BothSignBits || axis == (other.ParentSize & BothSignBits);
    }

    private static uint OptionBits(float? value) => value is { } v ? BitConverter.SingleToUInt32Bits(v) : InfinityBits;

    private static uint Mixed(float? known, AvailableSpace available) => known is { } k
        ? BitConverter.SingleToUInt32Bits(k)
        : available.Kind switch
        {
            AvailableSpaceKind.Definite => BitConverter.SingleToUInt32Bits(-available.Value),
            AvailableSpaceKind.MinContent => NegativeInfinityBits,
            AvailableSpaceKind.MaxContent => InfinityBits,
        };
}

/// <summary>One cached result.</summary>
internal struct CacheEntry<T>
{
    public bool HasValue;
    public LayoutCacheKey Key;
    public T Content;
}

[InlineArray(LayoutCache.MeasureSlots)]
internal struct MeasureEntries
{
    private CacheEntry<Size<float>> _element;
}

/// <summary>
/// Per-node cache of layout results within and, while the node lives, across layout passes. Port of Taffy 0.16's
/// <c>Cache</c>, the version GPUI ships: one final-layout entry and nine size-only entries with exact keys, all
/// computed with one <see cref="SizingMode"/> and margin collapsibility (the cache's mode), replaced in
/// second-chance order. Taffy 0.9.2's cache, which the algorithms here come from, matched entries approximately
/// (a result also applied when told the size it computed, or roughly the same available space): consistent
/// enough within one pass, but a tree kept across frames then lays out differently from a fresh one.
/// </summary>
internal struct LayoutCache
{
    public const int MeasureSlots = 9;

    private CacheEntry<LayoutOutput> _finalLayout;
    private MeasureEntries _measures;
    private ushort _recentlyUsed;
    private byte _nextMeasure;
    private byte _mode;
    private bool _isEmpty;

    public LayoutCache()
    {
        _isEmpty = true;
    }

    /// <summary>The inputs that are not part of the key: they only change with the parent's algorithm or the node's style.</summary>
    private static byte ModeOf(in LayoutInput input) => (byte)(
        (input.SizingMode == SizingMode.InherentSize ? 1 : 0)
        | (input.VerticalMarginsAreCollapsible.Start ? 2 : 0)
        | (input.VerticalMarginsAreCollapsible.End ? 4 : 0));

    public bool TryGet(in LayoutInput input, out LayoutOutput output)
    {
        output = default;
        if (_mode != ModeOf(input))
        {
            return false;
        }

        var key = LayoutCacheKey.From(input);
        switch (input.RunMode)
        {
            case RunMode.PerformLayout:
                if (_finalLayout.HasValue && _finalLayout.Key == key)
                {
                    output = _finalLayout.Content;
                    return true;
                }

                return false;
            case RunMode.ComputeSize:
                for (var i = 0; i < MeasureSlots; i++)
                {
                    ref readonly var entry = ref _measures[i];
                    // Taffy 0.16 compares only the parent's width here; see LayoutCacheKey.
                    if (entry.HasValue
                        && entry.Key.KnownOrAvailable == key.KnownOrAvailable
                        && (entry.Key.ParentSize & LayoutCacheKey.ParentSizeBits) == (key.ParentSize & LayoutCacheKey.ParentSizeBits)
                        && entry.Key.SizeIsValidFor(key))
                    {
                        _recentlyUsed |= (ushort)(1 << i);
                        output = LayoutOutput.FromOuterSize(entry.Content);
                        return true;
                    }
                }

                return false;
            case RunMode.PerformHiddenLayout:
                return false;
            default:
                throw new ArgumentOutOfRangeException(nameof(input));
        }
    }

    public void Store(in LayoutInput input, in LayoutOutput output)
    {
        if (input.RunMode == RunMode.PerformHiddenLayout)
        {
            return;
        }

        var mode = ModeOf(input);
        if (_mode != mode)
        {
            Clear();
            _mode = mode;
        }

        var key = LayoutCacheKey.From(input);
        switch (input.RunMode)
        {
            case RunMode.PerformLayout:
                _isEmpty = false;
                _finalLayout = new CacheEntry<LayoutOutput> { HasValue = true, Key = key, Content = output };
                break;
            case RunMode.ComputeSize:
                // A measure entry keeps only the size, and a hit is rebuilt without margin-collapse metadata, so
                // results that carry it are not cached.
                if (output.MarginsCanCollapseThrough || output.TopMargin != CollapsibleMarginSet.Zero || output.BottomMargin != CollapsibleMarginSet.Zero)
                {
                    return;
                }

                _isEmpty = false;
                for (var i = 0; i < MeasureSlots; i++)
                {
                    ref var entry = ref _measures[i];
                    if (entry.HasValue && entry.Key == key)
                    {
                        entry.Content = output.Size;
                        _recentlyUsed |= (ushort)(1 << i);
                        return;
                    }
                }

                while ((_recentlyUsed & (1 << _nextMeasure)) != 0)
                {
                    _recentlyUsed &= (ushort)~(1 << _nextMeasure);
                    _nextMeasure = (byte)((_nextMeasure + 1) % MeasureSlots);
                }

                int index = _nextMeasure;
                _measures[index] = new CacheEntry<Size<float>> { HasValue = true, Key = key, Content = output.Size };
                _recentlyUsed |= (ushort)(1 << index);
                _nextMeasure = (byte)((_nextMeasure + 1) % MeasureSlots);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(input));
        }
    }

    /// <summary>
    /// Drops the final-layout entry, keeping the measurements. The cache still counts as non-empty, so
    /// invalidating the node keeps walking up to its ancestors.
    /// </summary>
    public void ClearFinalLayout() => _finalLayout = default;

    /// <summary>Drops every entry. Returns false when the cache was already empty.</summary>
    public bool Clear()
    {
        if (_isEmpty)
        {
            return false;
        }

        _isEmpty = true;
        _finalLayout = default;
        _measures = default;
        _recentlyUsed = 0;
        _nextMeasure = 0;
        return true;
    }
}
