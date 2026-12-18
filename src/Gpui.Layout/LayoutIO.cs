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

/// <summary>One cached measurement.</summary>
internal struct CacheEntry<T>
{
    public bool HasValue;
    public Size<float?> KnownDimensions;
    public Size<AvailableSpace> AvailableSpace;
    public T Content;
}

[InlineArray(LayoutCache.MeasureSlots)]
internal struct MeasureEntries
{
    private CacheEntry<Size<float>> _element;
}

/// <summary>
/// Per-node cache of layout results within (and, while the node lives, across) layout passes.
/// Port of <c>taffy::Cache</c>: one final-layout entry and nine size-only entries keyed by constraint kind.
/// </summary>
internal struct LayoutCache
{
    public const int MeasureSlots = 9;

    private CacheEntry<LayoutOutput> _finalLayout;
    private MeasureEntries _measures;
    private bool _isEmpty;

    public LayoutCache()
    {
        _isEmpty = true;
    }

    private static int ComputeSlot(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace)
    {
        var hasWidth = knownDimensions.Width.HasValue;
        var hasHeight = knownDimensions.Height.HasValue;
        if (hasWidth && hasHeight)
        {
            return 0;
        }

        if (hasWidth)
        {
            return 1 + (availableSpace.Height.Kind == AvailableSpaceKind.MinContent ? 1 : 0);
        }

        if (hasHeight)
        {
            return 3 + (availableSpace.Width.Kind == AvailableSpaceKind.MinContent ? 1 : 0);
        }

        var widthMin = availableSpace.Width.Kind == AvailableSpaceKind.MinContent;
        var heightMin = availableSpace.Height.Kind == AvailableSpaceKind.MinContent;
        return (widthMin, heightMin) switch
        {
            (false, false) => 5,
            (false, true) => 6,
            (true, false) => 7,
            (true, true) => 8,
        };
    }

    private static bool Matches(
        Size<float?> known,
        Size<AvailableSpace> available,
        Size<float?> entryKnown,
        Size<AvailableSpace> entryAvailable,
        Size<float> cachedSize)
    {
        return (known.Width == entryKnown.Width || known.Width == cachedSize.Width)
            && (known.Height == entryKnown.Height || known.Height == cachedSize.Height)
            && (known.Width.HasValue || entryAvailable.Width.IsRoughlyEqual(available.Width))
            && (known.Height.HasValue || entryAvailable.Height.IsRoughlyEqual(available.Height));
    }

    public readonly bool TryGet(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace, RunMode runMode, out LayoutOutput output)
    {
        switch (runMode)
        {
            case RunMode.PerformLayout:
                if (_finalLayout.HasValue
                    && Matches(knownDimensions, availableSpace, _finalLayout.KnownDimensions, _finalLayout.AvailableSpace, _finalLayout.Content.Size))
                {
                    output = _finalLayout.Content;
                    return true;
                }

                break;
            case RunMode.ComputeSize:
                for (var i = 0; i < MeasureSlots; i++)
                {
                    ref readonly var entry = ref _measures[i];
                    if (entry.HasValue && Matches(knownDimensions, availableSpace, entry.KnownDimensions, entry.AvailableSpace, entry.Content))
                    {
                        output = LayoutOutput.FromOuterSize(entry.Content);
                        return true;
                    }
                }

                break;
            case RunMode.PerformHiddenLayout:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(runMode));
        }

        output = default;
        return false;
    }

    public void Store(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace, RunMode runMode, in LayoutOutput output)
    {
        switch (runMode)
        {
            case RunMode.PerformLayout:
                _isEmpty = false;
                _finalLayout = new CacheEntry<LayoutOutput>
                {
                    HasValue = true,
                    KnownDimensions = knownDimensions,
                    AvailableSpace = availableSpace,
                    Content = output,
                };
                break;
            case RunMode.ComputeSize:
                _isEmpty = false;
                _measures[ComputeSlot(knownDimensions, availableSpace)] = new CacheEntry<Size<float>>
                {
                    HasValue = true,
                    KnownDimensions = knownDimensions,
                    AvailableSpace = availableSpace,
                    Content = output.Size,
                };
                break;
            case RunMode.PerformHiddenLayout:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(runMode));
        }
    }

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
        return true;
    }
}
