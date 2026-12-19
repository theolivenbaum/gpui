namespace Gpui.Layout;

// Port of taffy/src/compute/grid/track_sizing.rs and the size-contribution methods of
// taffy/src/compute/grid/types/grid_item.rs (Taffy 0.9.2). https://www.w3.org/TR/css-grid-1/#layout-algorithm
public sealed partial class LayoutTree
{
    /// <summary>How the size of a track in the other axis is estimated when measuring items.</summary>
    private enum TrackSizeEstimate : byte
    {
        /// <summary>The track's max track sizing function, if it is definite.</summary>
        MaxTrackDefiniteValue,
        /// <summary>The track's (provisional) base size.</summary>
        BaseSize,
    }

    private static float? EstimateTrackSize(in GridTrack track, float? parentSize, TrackSizeEstimate estimate) => estimate switch
    {
        TrackSizeEstimate.MaxTrackDefiniteValue => track.MaxTrackSizingFunction.DefiniteValue(parentSize),
        TrackSizeEstimate.BaseSize => track.BaseSize,
        _ => throw new ArgumentOutOfRangeException(nameof(estimate)),
    };

    /// <summary>Whether a minimum or a maximum contribution is being distributed (see "distributing space beyond limits").</summary>
    private enum IntrinsicContributionType : byte
    {
        Minimum,
        Maximum,
    }

    /// <summary>Which tracks a space distribution affects.</summary>
    private enum TrackFilter : byte
    {
        All,
        /// <summary>The min track sizing function has no definite value.</summary>
        IntrinsicMin,
        MinOrMaxContentMin,
        MaxContentMin,
        /// <summary>An auto min track sizing function without a min-content max (Chrome's behavior).</summary>
        AutoMinNotMinContentMax,
        /// <summary>The max track sizing function has no definite value.</summary>
        IntrinsicMax,
        /// <summary>A max-content-like max, or a percentage max while the container size is unresolved.</summary>
        MaxContentMax,
        /// <summary>Beyond limits for minimum contributions: an intrinsic max track sizing function.</summary>
        BeyondLimitsMinimum,
        /// <summary>Beyond limits for maximum contributions: a max-content min or a max-/fit-content max.</summary>
        BeyondLimitsMaximum,
    }

    private static bool TrackMatches(in GridTrack track, TrackFilter filter, float? axisInnerNodeSize) => filter switch
    {
        TrackFilter.All => true,
        TrackFilter.IntrinsicMin => track.MinTrackSizingFunction.DefiniteValue(axisInnerNodeSize) is null,
        TrackFilter.MinOrMaxContentMin => track.MinTrackSizingFunction.IsMinOrMaxContent,
        TrackFilter.MaxContentMin => track.MinTrackSizingFunction.IsMaxContent,
        TrackFilter.AutoMinNotMinContentMax => track.MinTrackSizingFunction.IsAuto && !track.MaxTrackSizingFunction.IsMinContent,
        TrackFilter.IntrinsicMax => !track.MaxTrackSizingFunction.HasDefiniteValue(axisInnerNodeSize),
        TrackFilter.MaxContentMax => track.MaxTrackSizingFunction.IsMaxContentAlike
            || (track.MaxTrackSizingFunction.UsesPercentage && axisInnerNodeSize is null),
        TrackFilter.BeyondLimitsMinimum => track.MaxTrackSizingFunction.IsIntrinsic,
        TrackFilter.BeyondLimitsMaximum => track.MinTrackSizingFunction.IsMaxContent || track.MaxTrackSizingFunction.IsMaxOrFitContent,
        _ => throw new ArgumentOutOfRangeException(nameof(filter)),
    };

    /// <summary>The upper limit a distribution grows a track's affected property to.</summary>
    private enum TrackLimit : byte
    {
        GrowthLimit,
        FitContentLimitedGrowthLimit,
        FitContentLimit,
        Infinity,
    }

    private static float TrackLimitOf(in GridTrack track, TrackLimit limit, float? axisInnerNodeSize) => limit switch
    {
        TrackLimit.GrowthLimit => track.GrowthLimit,
        TrackLimit.FitContentLimitedGrowthLimit => track.FitContentLimitedGrowthLimit(axisInnerNodeSize),
        TrackLimit.FitContentLimit => track.FitContentLimit(axisInnerNodeSize),
        TrackLimit.Infinity => float.PositiveInfinity,
        _ => throw new ArgumentOutOfRangeException(nameof(limit)),
    };

    /// <summary>The track property a distribution grows.</summary>
    private enum TrackProperty : byte
    {
        BaseSize,
        /// <summary>The growth limit, or the base size while the growth limit is infinite.</summary>
        GrowthLimitOrBaseSize,
    }

    private static float TrackPropertyOf(in GridTrack track, TrackProperty property) => property switch
    {
        TrackProperty.BaseSize => track.BaseSize,
        TrackProperty.GrowthLimitOrBaseSize => float.IsPositiveInfinity(track.GrowthLimit) ? track.BaseSize : track.GrowthLimit,
        _ => throw new ArgumentOutOfRangeException(nameof(property)),
    };

    /// <summary>The share of distributed space a track receives.</summary>
    private enum TrackProportion : byte
    {
        One,
        FlexFactor,
    }

    private static float TrackProportionOf(in GridTrack track, TrackProportion proportion) => proportion switch
    {
        TrackProportion.One => 1f,
        TrackProportion.FlexFactor => track.FlexFactor,
        _ => throw new ArgumentOutOfRangeException(nameof(proportion)),
    };

    /// <summary>
    /// Measures items' size contributions for the axis being sized, estimating their size in the other axis from
    /// that axis' tracks. Port of <c>IntrinsicSizeMeasurer</c>.
    /// </summary>
    private ref struct IntrinsicSizeMeasurer
    {
        public LayoutTree Tree;
        public ReadOnlySpan<GridTrack> OtherAxisTracks;
        public TrackSizeEstimate Estimate;
        public AbstractAxis Axis;
        public Size<float?> InnerNodeSize;

        private readonly Size<float?> AvailableSpace(ref GridItem item) =>
            ItemAvailableSpaceCached(ref item, Axis, OtherAxisTracks, InnerNodeSize.Get(Axis.Other()), Estimate);

        private readonly float MarginAxisSum(in GridItem item) =>
            ItemMarginsAxisSumsWithBaselineShims(item, InnerNodeSize.Width).Get(Axis);

        public readonly float MinContentContribution(ref GridItem item)
        {
            var availableSpace = AvailableSpace(ref item);
            var marginAxisSum = MarginAxisSum(item);
            return Tree.ItemMinContentContributionCached(ref item, Axis, availableSpace, InnerNodeSize) + marginAxisSum;
        }

        public readonly float MaxContentContribution(ref GridItem item)
        {
            var availableSpace = AvailableSpace(ref item);
            var marginAxisSum = MarginAxisSum(item);
            return Tree.ItemMaxContentContributionCached(ref item, Axis, availableSpace, InnerNodeSize) + marginAxisSum;
        }

        public readonly float MinimumContribution(ref GridItem item, ReadOnlySpan<GridTrack> axisTracks)
        {
            var availableSpace = AvailableSpace(ref item);
            var marginAxisSum = MarginAxisSum(item);
            return Tree.ItemMinimumContributionCached(ref item, Axis, axisTracks, availableSpace, InnerNodeSize) + marginAxisSum;
        }
    }

    // ---- GridItem size contributions ----

    private static Size<float?> ItemAvailableSpace(
        in GridItem item, AbstractAxis axis, ReadOnlySpan<GridTrack> otherAxisTracks, float? otherAxisAvailableSpace, TrackSizeEstimate estimate)
    {
        var (start, length) = item.TrackRangeExcludingLines(axis.Other());
        float? itemOtherAxisSize = 0f;
        foreach (ref readonly var track in otherAxisTracks.Slice(start, length))
        {
            if (EstimateTrackSize(track, otherAxisAvailableSpace, estimate) is { } size)
            {
                itemOtherAxisSize += size + track.ContentAlignmentAdjustment;
            }
            else
            {
                itemOtherAxisSize = null;
                break;
            }
        }

        return default(Size<float?>).With(axis.Other(), itemOtherAxisSize);
    }

    private static Size<float?> ItemAvailableSpaceCached(
        ref GridItem item, AbstractAxis axis, ReadOnlySpan<GridTrack> otherAxisTracks, float? otherAxisAvailableSpace, TrackSizeEstimate estimate)
    {
        if (item.AvailableSpaceCache is { } cached)
        {
            return cached;
        }

        var availableSpace = ItemAvailableSpace(item, axis, otherAxisTracks, otherAxisAvailableSpace, estimate);
        item.AvailableSpaceCache = availableSpace;
        return availableSpace;
    }

    /// <summary>
    /// The item's margins summed per axis, for size contributions. Horizontal percentage margins resolve to zero
    /// to avoid a cyclic dependency on the container size.
    /// </summary>
    private static Size<float> ItemMarginsAxisSumsWithBaselineShims(in GridItem item, float? innerNodeWidth) => new(
        item.Margin.Left.ResolveOrZero(0f) + item.Margin.Right.ResolveOrZero(0f),
        item.Margin.Top.ResolveOrZero(innerNodeWidth) + item.BaselineShim + item.Margin.Bottom.ResolveOrZero(innerNodeWidth));

    /// <summary>The item's size where it is known from its styles or from stretch alignment. Port of <c>GridItem::known_dimensions</c>.</summary>
    private static Size<float?> ItemKnownDimensions(in GridItem item, Size<float?> innerNodeSize, Size<float?> gridAreaSize)
    {
        var margins = ItemMarginsAxisSumsWithBaselineShims(item, innerNodeSize.Width);

        var aspectRatio = item.AspectRatio;
        var padding = item.Padding.ResolveOrZero(gridAreaSize.Width);
        var border = item.Border.ResolveOrZero(gridAreaSize.Width);
        var paddingBorderSize = padding.Add(border).SumAxes();
        var boxSizingAdjustment = item.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;
        var inherentSize = item.Size.MaybeResolve(gridAreaSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var minSize = item.MinSize.MaybeResolve(gridAreaSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var maxSize = item.MaxSize.MaybeResolve(gridAreaSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);

        var gridAreaMinusItemMarginsSize = gridAreaSize.MaybeSub(margins);

        // Stretch when the alignment is stretch and the item has no auto margins in that axis.
        var width = inherentSize.Width
            ?? (!item.Margin.Left.IsAuto && !item.Margin.Right.IsAuto && item.JustifySelf == AlignSelf.Stretch
                ? gridAreaMinusItemMarginsSize.Width
                : null);
        var size = new Size<float?>(width, inherentSize.Height).MaybeApplyAspectRatio(aspectRatio);

        var height = size.Height
            ?? (!item.Margin.Top.IsAuto && !item.Margin.Bottom.IsAuto && item.AlignSelf == AlignSelf.Stretch
                ? gridAreaMinusItemMarginsSize.Height
                : null);
        size = new Size<float?>(size.Width, height).MaybeApplyAspectRatio(aspectRatio);

        return size.MaybeClamp(minSize, maxSize);
    }

    private float ItemContentContribution(in GridItem item, AbstractAxis axis, Size<float?> availableSpace, Size<float?> innerNodeSize, AvailableSpace indefinite)
    {
        var knownDimensions = ItemKnownDimensions(item, innerNodeSize, availableSpace);
        var space = new Size<AvailableSpace>(
            availableSpace.Width is { } w ? Layout.AvailableSpace.Definite(w) : indefinite,
            availableSpace.Height is { } h ? Layout.AvailableSpace.Definite(h) : indefinite);
        return MeasureChildSize(item.Node, knownDimensions, innerNodeSize, space, SizingMode.InherentSize, axis.ToAbsolute(), default);
    }

    private float ItemMinContentContribution(in GridItem item, AbstractAxis axis, Size<float?> availableSpace, Size<float?> innerNodeSize) =>
        ItemContentContribution(item, axis, availableSpace, innerNodeSize, Layout.AvailableSpace.MinContent);

    private float ItemMinContentContributionCached(ref GridItem item, AbstractAxis axis, Size<float?> availableSpace, Size<float?> innerNodeSize)
    {
        if (item.MinContentContributionCache.Get(axis) is { } cached)
        {
            return cached;
        }

        var size = ItemMinContentContribution(item, axis, availableSpace, innerNodeSize);
        item.MinContentContributionCache = item.MinContentContributionCache.With(axis, size);
        return size;
    }

    private float ItemMaxContentContributionCached(ref GridItem item, AbstractAxis axis, Size<float?> availableSpace, Size<float?> innerNodeSize)
    {
        if (item.MaxContentContributionCache.Get(axis) is { } cached)
        {
            return cached;
        }

        var size = ItemContentContribution(item, axis, availableSpace, innerNodeSize, Layout.AvailableSpace.MaxContent);
        item.MaxContentContributionCache = item.MaxContentContributionCache.With(axis, size);
        return size;
    }

    /// <summary>The sum of the spanned tracks' definite limits (fit-content arguments included), or null.</summary>
    private static float? ItemSpannedTrackLimit(in GridItem item, AbstractAxis axis, ReadOnlySpan<GridTrack> axisTracks, float? axisParentSize)
    {
        var (start, length) = item.TrackRangeExcludingLines(axis);
        var limit = 0f;
        foreach (ref readonly var track in axisTracks.Slice(start, length))
        {
            if (track.MaxTrackSizingFunction.DefiniteLimit(axisParentSize) is not { } trackLimit)
            {
                return null;
            }

            limit += trackLimit;
        }

        return limit;
    }

    /// <summary>The sum of the spanned tracks' definite max track sizing functions, or null.</summary>
    private static float? ItemSpannedFixedTrackLimit(in GridItem item, AbstractAxis axis, ReadOnlySpan<GridTrack> axisTracks, float? axisParentSize)
    {
        var (start, length) = item.TrackRangeExcludingLines(axis);
        var limit = 0f;
        foreach (ref readonly var track in axisTracks.Slice(start, length))
        {
            if (track.MaxTrackSizingFunction.DefiniteValue(axisParentSize) is not { } trackLimit)
            {
                return null;
            }

            limit += trackLimit;
        }

        return limit;
    }

    /// <summary>
    /// The smallest outer size the item can have: its used minimum size where its preferred size is auto, else its
    /// automatic minimum size. Port of <c>GridItem::minimum_contribution</c>.
    /// </summary>
    private float ItemMinimumContribution(ref GridItem item, AbstractAxis axis, ReadOnlySpan<GridTrack> axisTracks, Size<float?> knownDimensions, Size<float?> innerNodeSize)
    {
        var padding = item.Padding.ResolveOrZero(innerNodeSize.Width);
        var border = item.Border.ResolveOrZero(innerNodeSize.Width);
        var paddingBorderSize = padding.Add(border).SumAxes();
        var boxSizingAdjustment = item.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;

        var size = item.Size.MaybeResolve(innerNodeSize).MaybeApplyAspectRatio(item.AspectRatio).MaybeAdd(boxSizingAdjustment).Get(axis)
            ?? item.MinSize.MaybeResolve(innerNodeSize).MaybeApplyAspectRatio(item.AspectRatio).MaybeAdd(boxSizingAdjustment).Get(axis)
            ?? item.Overflow.Get(axis).MaybeIntoAutomaticMinSize();

        float resolved;
        if (size is { } s)
        {
            resolved = s;
        }
        else
        {
            // Automatic minimum size (https://www.w3.org/TR/css-grid-1/#min-size-auto): the content-based minimum
            // when the item spans an auto min track and, if it spans several tracks, none of them is flexible.
            // QUIRK (as Taffy): both checks look at every track in the axis, not only the spanned ones.
            var spansAutoMinTrack = false;
            var spansAFlexibleTrack = false;
            foreach (ref readonly var track in axisTracks)
            {
                spansAutoMinTrack |= track.MinTrackSizingFunction.IsAuto;
                spansAFlexibleTrack |= track.MaxTrackSizingFunction.IsFr;
            }

            var onlySpanOneTrack = item.TrackRangeExcludingLines(axis).Length == 1;
            var useContentBasedMinimum = spansAutoMinTrack && (onlySpanOneTrack || !spansAFlexibleTrack);
            resolved = useContentBasedMinimum
                ? ItemMinContentContributionCached(ref item, axis, knownDimensions, innerNodeSize)
                : 0f;
        }

        // The size suggestion is clamped by a definite maximum size. fit-content() arguments don't clamp it.
        var limit = ItemSpannedFixedTrackLimit(item, axis, axisTracks, innerNodeSize.Get(axis));
        return resolved.MaybeMin(limit);
    }

    private float ItemMinimumContributionCached(ref GridItem item, AbstractAxis axis, ReadOnlySpan<GridTrack> axisTracks, Size<float?> knownDimensions, Size<float?> innerNodeSize)
    {
        if (item.MinimumContributionCache.Get(axis) is { } cached)
        {
            return cached;
        }

        var size = ItemMinimumContribution(ref item, axis, axisTracks, knownDimensions, innerNodeSize);
        item.MinimumContributionCache = item.MinimumContributionCache.With(axis, size);
        return size;
    }

    // ---- Track sizing ----

    /// <summary>
    /// Orders items by whether they cross a flexible track (those that don't first), then by span, then by start line.
    /// </summary>
    private readonly struct CrossFlexThenSpanThenStart(AbstractAxis axis) : IGridItemComparer
    {
        public int Compare(in GridItem a, in GridItem b)
        {
            var aFlex = a.CrossesFlexibleTrack(axis);
            var bFlex = b.CrossesFlexibleTrack(axis);
            if (aFlex != bFlex)
            {
                return aFlex ? 1 : -1;
            }

            var placementA = a.Placement(axis);
            var placementB = b.Placement(axis);
            var bySpan = placementA.Span().CompareTo(placementB.Span());
            return bySpan != 0 ? bySpan : placementA.Start.CompareTo(placementB.Start);
        }
    }

    private readonly struct ByPlacementStart(AbstractAxis axis) : IGridItemComparer
    {
        public int Compare(in GridItem a, in GridItem b) => a.Placement(axis).Start.CompareTo(b.Placement(axis).Start);
    }

    private readonly struct BySourceOrder : IGridItemComparer
    {
        public int Compare(in GridItem a, in GridItem b) => a.SourceOrder.CompareTo(b.SourceOrder);
    }

    private readonly struct ByRowIndexStart : IGridItemComparer
    {
        public int Compare(in GridItem a, in GridItem b) => a.RowIndexes.Start.CompareTo(b.RowIndexes.Start);
    }

    /// <summary>
    /// The extra size to give each inner gutter of the other axis when estimating items' sizes there, from that
    /// axis' content alignment. Port of <c>compute_alignment_gutter_adjustment</c>.
    /// </summary>
    private static float ComputeAlignmentGutterAdjustment(
        AlignContent alignment, float? axisInnerNodeSize, TrackSizeEstimate estimate, ReadOnlySpan<GridTrack> tracks)
    {
        if (tracks.Length <= 1)
        {
            return 0f;
        }

        // Items never cross the outermost gutters, so start and end alignment behave the same.
        var outerGutterWeight = alignment switch
        {
            AlignContent.Start or AlignContent.FlexStart or AlignContent.End or AlignContent.FlexEnd or AlignContent.Center => 1,
            AlignContent.Stretch or AlignContent.SpaceBetween => 0,
            AlignContent.SpaceAround or AlignContent.SpaceEvenly => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(alignment)),
        };

        var innerGutterWeight = alignment switch
        {
            AlignContent.Start or AlignContent.FlexStart or AlignContent.End or AlignContent.FlexEnd
                or AlignContent.Center or AlignContent.Stretch => 0,
            AlignContent.SpaceBetween => 1,
            AlignContent.SpaceAround => 2,
            AlignContent.SpaceEvenly => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(alignment)),
        };

        if (innerGutterWeight == 0)
        {
            return 0f;
        }

        if (axisInnerNodeSize is not { } innerSize)
        {
            return 0f;
        }

        float? trackSizeSum = 0f;
        foreach (ref readonly var track in tracks)
        {
            if (EstimateTrackSize(track, innerSize, estimate) is { } size)
            {
                trackSizeSum += size;
            }
            else
            {
                trackSizeSum = null;
                break;
            }
        }

        var freeSpace = trackSizeSum is { } sum ? LayoutMath.Max(0f, innerSize - sum) : 0f;
        var weightedTrackCount = (((tracks.Length - 3) / 2) * innerGutterWeight) + (2 * outerGutterWeight);
        return freeSpace / weightedTrackCount * innerGutterWeight;
    }

    /// <summary>Converts items' origin-zero placements into indexes into the track vectors.</summary>
    private static void ResolveItemTrackIndexes(Span<GridItem> items, TrackCounts columnCounts, TrackCounts rowCounts)
    {
        foreach (ref var item in items)
        {
            item.ColumnIndexes = new Line<int>(item.Column.Start.IntoTrackVecIndex(columnCounts), item.Column.End.IntoTrackVecIndex(columnCounts));
            item.RowIndexes = new Line<int>(item.Row.Start.IntoTrackVecIndex(rowCounts), item.Row.End.IntoTrackVecIndex(rowCounts));
        }
    }

    /// <summary>Records, per axis, whether each item crosses a flexible or an intrinsically sized track.</summary>
    private static void DetermineIfItemCrossesFlexibleOrIntrinsicTracks(Span<GridItem> items, ReadOnlySpan<GridTrack> columns, ReadOnlySpan<GridTrack> rows)
    {
        foreach (ref var item in items)
        {
            var (colStart, colLength) = item.TrackRangeExcludingLines(AbstractAxis.Inline);
            item.CrossesFlexibleColumn = false;
            item.CrossesIntrinsicColumn = false;
            foreach (ref readonly var track in columns.Slice(colStart, colLength))
            {
                item.CrossesFlexibleColumn |= track.IsFlexible;
                item.CrossesIntrinsicColumn |= track.HasIntrinsicSizingFunction;
            }

            var (rowStart, rowLength) = item.TrackRangeExcludingLines(AbstractAxis.Block);
            item.CrossesFlexibleRow = false;
            item.CrossesIntrinsicRow = false;
            foreach (ref readonly var track in rows.Slice(rowStart, rowLength))
            {
                item.CrossesFlexibleRow |= track.IsFlexible;
                item.CrossesIntrinsicRow |= track.HasIntrinsicSizingFunction;
            }
        }
    }

    /// <summary>
    /// The track sizing algorithm for one axis. Gutters are treated as empty fixed-size tracks.
    /// Port of <c>track_sizing_algorithm</c>.
    /// </summary>
    private void TrackSizingAlgorithm(
        AbstractAxis axis,
        float? axisMinSize,
        float? axisMaxSize,
        AlignContent axisAlignment,
        AlignContent otherAxisAlignment,
        Size<AvailableSpace> availableGridSpace,
        Size<float?> innerNodeSize,
        Span<GridTrack> axisTracks,
        Span<GridTrack> otherAxisTracks,
        Span<GridItem> items,
        TrackSizeEstimate estimate,
        bool hasBaselineAlignedItem)
    {
        // 11.4 Initialise Track sizes.
        var percentageBasis = innerNodeSize.Get(axis) ?? axisMinSize;
        InitializeTrackSizes(axisTracks, percentageBasis);

        // 11.5.1 Shim item baselines.
        if (hasBaselineAlignedItem)
        {
            ResolveItemBaselines(axis, items, innerNodeSize);
        }

        // Skip the rest when every track already has base size == growth limit (fixed tracks only).
        var allFixed = true;
        foreach (ref readonly var track in axisTracks)
        {
            if (track.BaseSize != track.GrowthLimit)
            {
                allFixed = false;
                break;
            }
        }

        if (allFixed)
        {
            return;
        }

        // Content alignment in the other axis adds space to the inner gutters an item spans there.
        var gutterAlignmentAdjustment = ComputeAlignmentGutterAdjustment(otherAxisAlignment, innerNodeSize.Get(axis.Other()), estimate, otherAxisTracks);
        if (otherAxisTracks.Length > 3)
        {
            for (var i = 2; i < otherAxisTracks.Length; i += 2)
            {
                otherAxisTracks[i].ContentAlignmentAdjustment = gutterAlignmentAdjustment;
            }
        }

        // 11.5 Resolve Intrinsic Track Sizes.
        ResolveIntrinsicTrackSizes(axis, axisTracks, otherAxisTracks, items, availableGridSpace.Get(axis), innerNodeSize, estimate);

        // 11.6. Maximise Tracks.
        MaximiseTracks(axisTracks, innerNodeSize.Get(axis), availableGridSpace.Get(axis));

        // The last two expansion steps only expand into space that comes from the container's own size, so definite
        // available space counts as max-content when the inner size is unknown.
        var axisAvailableSpaceForExpansion = innerNodeSize.Get(axis) is { } available
            ? Layout.AvailableSpace.Definite(available)
            : availableGridSpace.Get(axis).Kind switch
            {
                AvailableSpaceKind.MinContent => Layout.AvailableSpace.MinContent,
                AvailableSpaceKind.MaxContent or AvailableSpaceKind.Definite => Layout.AvailableSpace.MaxContent,
                _ => throw new InvalidOperationException("invalid available space"),
            };

        // 11.7. Expand Flexible Tracks.
        ExpandFlexibleTracks(axis, axisTracks, items, axisMinSize, axisMaxSize, axisAvailableSpaceForExpansion, innerNodeSize);

        // 11.8. Stretch auto Tracks.
        if (axisAlignment == AlignContent.Stretch)
        {
            StretchAutoTracks(axisTracks, axisMinSize, axisAvailableSpaceForExpansion);
        }
    }

    private static void FlushPlannedBaseSizeIncreases(Span<GridTrack> tracks)
    {
        foreach (ref var track in tracks)
        {
            track.BaseSize += track.BaseSizePlannedIncrease;
            track.BaseSizePlannedIncrease = 0f;
        }
    }

    private static void FlushPlannedGrowthLimitIncreases(Span<GridTrack> tracks, bool setInfinitelyGrowable)
    {
        foreach (ref var track in tracks)
        {
            if (track.GrowthLimitPlannedIncrease > 0f)
            {
                track.GrowthLimit = float.IsPositiveInfinity(track.GrowthLimit)
                    ? track.BaseSize + track.GrowthLimitPlannedIncrease
                    : track.GrowthLimit + track.GrowthLimitPlannedIncrease;
                track.InfinitelyGrowable = setInfinitelyGrowable;
            }
            else
            {
                track.InfinitelyGrowable = false;
            }

            track.GrowthLimitPlannedIncrease = 0f;
        }
    }

    /// <summary>11.4 Initialise Track sizes: base sizes from fixed min functions, growth limits from fixed max functions.</summary>
    private static void InitializeTrackSizes(Span<GridTrack> axisTracks, float? axisInnerNodeSize)
    {
        foreach (ref var track in axisTracks)
        {
            track.BaseSize = track.MinTrackSizingFunction.DefiniteValue(axisInnerNodeSize) ?? 0f;
            track.GrowthLimit = track.MaxTrackSizingFunction.DefiniteValue(axisInnerNodeSize) ?? float.PositiveInfinity;
            if (track.GrowthLimit < track.BaseSize)
            {
                track.GrowthLimit = track.BaseSize;
            }
        }
    }

    /// <summary>11.5.1 Shims baseline-aligned items so their size contributions reflect their baseline alignment.</summary>
    private void ResolveItemBaselines(AbstractAxis axis, Span<GridItem> items, Size<float?> innerNodeSize)
    {
        // Group items by their start track in the other axis (row).
        var otherAxis = axis.Other();
        StableSort(items, new ByPlacementStart(otherAxis));

        var remaining = items;
        while (!remaining.IsEmpty)
        {
            var currentRow = remaining[0].Placement(otherAxis).Start;
            var rowLength = 1;
            while (rowLength < remaining.Length && remaining[rowLength].Placement(otherAxis).Start == currentRow)
            {
                rowLength++;
            }

            var rowItems = remaining[..rowLength];
            remaining = remaining[rowLength..];

            // Baseline alignment of one item (or none) in a row is a no-op.
            var rowBaselineItemCount = 0;
            foreach (ref readonly var item in rowItems)
            {
                if (item.AlignSelf == AlignSelf.Baseline)
                {
                    rowBaselineItemCount++;
                }
            }

            if (rowBaselineItemCount <= 1)
            {
                continue;
            }

            foreach (ref var item in rowItems)
            {
                var measured = PerformChildLayout(item.Node, default, innerNodeSize, LayoutSize.MinContent, SizingMode.InherentSize, default);
                var baseline = measured.FirstBaselines.Y;
                var height = measured.Size.Height;
                item.Baseline = (baseline ?? height) + item.Margin.Top.ResolveOrZero(innerNodeSize.Width);
            }

            var rowMaxBaseline = float.NegativeInfinity;
            foreach (ref readonly var item in rowItems)
            {
                rowMaxBaseline = MathF.Max(rowMaxBaseline, item.Baseline ?? 0f);
            }

            foreach (ref var item in rowItems)
            {
                item.BaselineShim = rowMaxBaseline - (item.Baseline ?? 0f);
            }
        }
    }

    /// <summary>11.5 Resolve Intrinsic Track Sizes. Port of <c>resolve_intrinsic_track_sizes</c>.</summary>
    private void ResolveIntrinsicTrackSizes(
        AbstractAxis axis,
        Span<GridTrack> axisTracks,
        ReadOnlySpan<GridTrack> otherAxisTracks,
        Span<GridItem> items,
        AvailableSpace axisAvailableGridSpace,
        Size<float?> innerNodeSize,
        TrackSizeEstimate estimate)
    {
        // Step 1 (shim baseline-aligned items) is done by ResolveItemBaselines.

        // Step 2: sort items by span (and by whether they cross a flexible track) so they can be processed in batches.
        StableSort(items, new CrossFlexThenSpanThenStart(axis));

        var axisInnerNodeSize = innerNodeSize.Get(axis);
        var flexFactorSum = 0f;
        foreach (ref readonly var track in axisTracks)
        {
            flexFactorSum += track.FlexFactor;
        }

        var sizer = new IntrinsicSizeMeasurer
        {
            Tree = this,
            OtherAxisTracks = otherAxisTracks,
            Estimate = estimate,
            Axis = axis,
            InnerNodeSize = innerNodeSize,
        };

        var indexOffset = 0;
        var currentIsFlex = false;
        while (!currentIsFlex && indexOffset < items.Length)
        {
            // Batch items with the same span, or all items crossing a flexible track together.
            var currentSpan = items[indexOffset].Span(axis);
            currentIsFlex = items[indexOffset].CrossesFlexibleTrack(axis);
            var nextIndexOffset = items.Length;
            if (!currentIsFlex)
            {
                for (var i = indexOffset; i < items.Length; i++)
                {
                    if (items[i].CrossesFlexibleTrack(axis) || items[i].Span(axis) > currentSpan)
                    {
                        nextIndexOffset = i;
                        break;
                    }
                }
            }

            var batch = items[indexOffset..nextIndexOffset];
            indexOffset = nextIndexOffset;
            var isFlex = currentIsFlex;

            // 2. Size tracks to fit non-spanning items.
            var batchSpan = batch[0].Placement(axis).Span();
            if (!isFlex && batchSpan == 1)
            {
                foreach (ref var item in batch)
                {
                    var trackIndex = item.PlacementIndexes(axis).Start + 1;
                    var track = axisTracks[trackIndex];

                    // Base sizes.
                    var newBaseSize = track.MinTrackSizingFunction.Kind switch
                    {
                        MinTrackSizingKind.MinContent => LayoutMath.Max(track.BaseSize, sizer.MinContentContribution(ref item)),
                        // Percentage tracks of a container whose size is still unresolved behave as min-content (as Chrome).
                        MinTrackSizingKind.Percent => axisInnerNodeSize is null
                            ? LayoutMath.Max(track.BaseSize, sizer.MinContentContribution(ref item))
                            : track.BaseSize,
                        MinTrackSizingKind.MaxContent => LayoutMath.Max(track.BaseSize, sizer.MaxContentContribution(ref item)),
                        MinTrackSizingKind.Auto => LayoutMath.Max(track.BaseSize, AutoMinimumSpace(ref sizer, ref item, axisTracks, axisAvailableGridSpace, axis, track.MaxTrackSizingFunction.DefiniteLimit(axisInnerNodeSize))),
                        MinTrackSizingKind.Length => track.BaseSize,
                        _ => throw new InvalidOperationException("invalid min track sizing function"),
                    };

                    ref var trackRef = ref axisTracks[trackIndex];
                    trackRef.BaseSize = newBaseSize;

                    // Growth limits.
                    if (trackRef.MaxTrackSizingFunction.IsFitContent)
                    {
                        // Unless the item is a scroll container, grow the limit to at least its min-content contribution.
                        if (!item.Overflow.Get(axis).IsScrollContainer())
                        {
                            var minContentContribution = sizer.MinContentContribution(ref item);
                            trackRef.GrowthLimitPlannedIncrease = LayoutMath.Max(trackRef.GrowthLimitPlannedIncrease, minContentContribution);
                        }

                        // Always grow it to at least the fit-content limited max-content contribution.
                        var fitContentLimit = trackRef.FitContentLimit(axisInnerNodeSize);
                        var maxContentContribution = LayoutMath.Min(sizer.MaxContentContribution(ref item), fitContentLimit);
                        trackRef.GrowthLimitPlannedIncrease = LayoutMath.Max(trackRef.GrowthLimitPlannedIncrease, maxContentContribution);
                    }
                    else if (trackRef.MaxTrackSizingFunction.IsMaxContentAlike
                        || (trackRef.MaxTrackSizingFunction.UsesPercentage && axisInnerNodeSize is null))
                    {
                        // Percentage tracks of a container whose size is unresolved behave as auto (as Chrome).
                        trackRef.GrowthLimitPlannedIncrease = LayoutMath.Max(trackRef.GrowthLimitPlannedIncrease, sizer.MaxContentContribution(ref item));
                    }
                    else if (trackRef.MaxTrackSizingFunction.IsIntrinsic)
                    {
                        trackRef.GrowthLimitPlannedIncrease = LayoutMath.Max(trackRef.GrowthLimitPlannedIncrease, sizer.MinContentContribution(ref item));
                    }
                }

                foreach (ref var track in axisTracks)
                {
                    if (track.GrowthLimitPlannedIncrease > 0f)
                    {
                        track.GrowthLimit = float.IsPositiveInfinity(track.GrowthLimit)
                            ? track.GrowthLimitPlannedIncrease
                            : LayoutMath.Max(track.GrowthLimit, track.GrowthLimitPlannedIncrease);
                    }

                    track.InfinitelyGrowable = false;
                    track.GrowthLimitPlannedIncrease = 0f;
                    if (track.GrowthLimit < track.BaseSize)
                    {
                        track.GrowthLimit = track.BaseSize;
                    }
                }

                continue;
            }

            var useFlexFactorForDistribution = isFlex && flexFactorSum != 0f;

            // 1. For intrinsic minimums: increase the base size of tracks with an intrinsic min track sizing function
            // by distributing extra space as needed to accommodate the items' minimum contributions.
            foreach (ref var item in batch)
            {
                if (!item.CrossesIntrinsicTrack(axis))
                {
                    continue;
                }

                var space = AutoMinimumSpace(ref sizer, ref item, axisTracks, axisAvailableGridSpace, axis, ItemSpannedTrackLimit(item, axis, axisTracks, axisInnerNodeSize));
                var (start, length) = item.TrackRangeExcludingLines(axis);
                var tracks = axisTracks.Slice(start, length);
                if (space > 0f)
                {
                    var limit = item.Overflow.Get(axis).IsScrollContainer() ? TrackLimit.FitContentLimitedGrowthLimit : TrackLimit.GrowthLimit;
                    DistributeItemSpaceToBaseSize(isFlex, useFlexFactorForDistribution, space, tracks, TrackFilter.IntrinsicMin, limit, IntrinsicContributionType.Minimum, axisInnerNodeSize);
                }
            }

            FlushPlannedBaseSizeIncreases(axisTracks);

            // 2. For content-based minimums: grow tracks with a min-content or max-content min track sizing function
            // to fit the items' min-content contributions.
            foreach (ref var item in batch)
            {
                var space = sizer.MinContentContribution(ref item);
                var (start, length) = item.TrackRangeExcludingLines(axis);
                var tracks = axisTracks.Slice(start, length);
                if (space > 0f)
                {
                    var limit = item.Overflow.Get(axis).IsScrollContainer() ? TrackLimit.FitContentLimitedGrowthLimit : TrackLimit.GrowthLimit;
                    DistributeItemSpaceToBaseSize(isFlex, useFlexFactorForDistribution, space, tracks, TrackFilter.MinOrMaxContentMin, limit, IntrinsicContributionType.Minimum, axisInnerNodeSize);
                }
            }

            FlushPlannedBaseSizeIncreases(axisTracks);

            // 3. For max-content minimums: under a max-content constraint, grow tracks with an auto or max-content min
            // track sizing function to fit the items' limited max-content contributions. Max-content min tracks take
            // precedence over auto ones, as in Chrome and Firefox.
            if (axisAvailableGridSpace.Kind == AvailableSpaceKind.MaxContent)
            {
                foreach (ref var item in batch)
                {
                    var axisMaxContentSize = sizer.MaxContentContribution(ref item);
                    var limit = ItemSpannedTrackLimit(item, axis, axisTracks, axisInnerNodeSize);
                    var space = axisMaxContentSize.MaybeMin(limit);
                    var (start, length) = item.TrackRangeExcludingLines(axis);
                    var tracks = axisTracks.Slice(start, length);
                    if (space > 0f)
                    {
                        var anyMaxContentMin = false;
                        foreach (ref readonly var track in tracks)
                        {
                            anyMaxContentMin |= track.MinTrackSizingFunction.IsMaxContent;
                        }

                        if (anyMaxContentMin)
                        {
                            DistributeItemSpaceToBaseSize(isFlex, useFlexFactorForDistribution, space, tracks, TrackFilter.MaxContentMin, TrackLimit.Infinity, IntrinsicContributionType.Maximum, axisInnerNodeSize);
                        }
                        else
                        {
                            DistributeItemSpaceToBaseSize(isFlex, useFlexFactorForDistribution, space, tracks, TrackFilter.AutoMinNotMinContentMax, TrackLimit.FitContentLimitedGrowthLimit, IntrinsicContributionType.Maximum, axisInnerNodeSize);
                        }
                    }
                }

                FlushPlannedBaseSizeIncreases(axisTracks);
            }

            // In all cases, grow tracks with a max-content min track sizing function to fit the max-content contributions.
            foreach (ref var item in batch)
            {
                var space = sizer.MaxContentContribution(ref item);
                var (start, length) = item.TrackRangeExcludingLines(axis);
                var tracks = axisTracks.Slice(start, length);
                if (space > 0f)
                {
                    DistributeItemSpaceToBaseSize(isFlex, useFlexFactorForDistribution, space, tracks, TrackFilter.MaxContentMin, TrackLimit.GrowthLimit, IntrinsicContributionType.Maximum, axisInnerNodeSize);
                }
            }

            FlushPlannedBaseSizeIncreases(axisTracks);

            // 4. Growth limits are at least the base sizes.
            foreach (ref var track in axisTracks)
            {
                if (track.GrowthLimit < track.BaseSize)
                {
                    track.GrowthLimit = track.BaseSize;
                }
            }

            // Flexible tracks have a flexible max track sizing function, so the remaining steps don't apply to them.
            if (!isFlex)
            {
                // 5. For intrinsic maximums: grow the growth limits of tracks with an intrinsic max track sizing
                // function to fit the items' min-content contributions.
                foreach (ref var item in batch)
                {
                    var space = sizer.MinContentContribution(ref item);
                    var (start, length) = item.TrackRangeExcludingLines(axis);
                    var tracks = axisTracks.Slice(start, length);
                    if (space > 0f)
                    {
                        DistributeItemSpaceToGrowthLimit(space, tracks, TrackFilter.IntrinsicMax, innerNodeSize.Get(axis));
                    }
                }

                // Tracks whose growth limit became finite in this step are infinitely growable in the next.
                FlushPlannedGrowthLimitIncreases(axisTracks, true);

                // 6. For max-content maximums: grow the growth limits of tracks with a max-content max track sizing
                // function to fit the items' max-content contributions, fit-content() tracks up to their argument.
                foreach (ref var item in batch)
                {
                    var space = sizer.MaxContentContribution(ref item);
                    var (start, length) = item.TrackRangeExcludingLines(axis);
                    var tracks = axisTracks.Slice(start, length);
                    if (space > 0f)
                    {
                        DistributeItemSpaceToGrowthLimit(space, tracks, TrackFilter.MaxContentMax, innerNodeSize.Get(axis));
                    }
                }

                FlushPlannedGrowthLimitIncreases(axisTracks, false);
            }
        }

        // Step 5. Tracks whose growth limit is still infinite (no items, or flexible) get their base size as limit, so
        // that "Maximise Tracks" doesn't affect flexible tracks.
        foreach (ref var track in axisTracks)
        {
            if (float.IsPositiveInfinity(track.GrowthLimit))
            {
                track.GrowthLimit = track.BaseSize;
            }
        }
    }

    /// <summary>
    /// The space an item's minimum contribution needs. QUIRK (as Taffy, matching browsers): under a min- or
    /// max-content constraint the limited min-content contribution is used instead, unless the item is a scroll
    /// container.
    /// </summary>
    private static float AutoMinimumSpace(
        ref IntrinsicSizeMeasurer sizer, ref GridItem item, ReadOnlySpan<GridTrack> axisTracks, AvailableSpace axisAvailableGridSpace, AbstractAxis axis, float? limit)
    {
        if (axisAvailableGridSpace.Kind is AvailableSpaceKind.MinContent or AvailableSpaceKind.MaxContent
            && !item.Overflow.Get(axis).IsScrollContainer())
        {
            var axisMinimumSize = sizer.MinimumContribution(ref item, axisTracks);
            var axisMinContentSize = sizer.MinContentContribution(ref item);
            return LayoutMath.Max(axisMinContentSize.MaybeMin(limit), axisMinimumSize);
        }

        return sizer.MinimumContribution(ref item, axisTracks);
    }

    /// <summary>11.5.1. Distributing Extra Space Across Spanned Tracks, for base sizes.</summary>
    private static void DistributeItemSpaceToBaseSize(
        bool isFlex,
        bool useFlexFactorForDistribution,
        float space,
        Span<GridTrack> tracks,
        TrackFilter trackIsAffected,
        TrackLimit trackLimit,
        IntrinsicContributionType intrinsicContributionType,
        float? axisInnerNodeSize)
    {
        // Distributing to flexible tracks only affects flexible tracks, by flex factor when the factors sum to non-zero.
        var flexOnly = isFlex;
        var proportion = isFlex && useFlexFactorForDistribution ? TrackProportion.FlexFactor : TrackProportion.One;

        // Skip when there is no space or no affected track.
        if (space == 0f || !AnyTrackAffected(tracks, trackIsAffected, flexOnly, axisInnerNodeSize))
        {
            return;
        }

        // 1. Find the space to distribute.
        var trackSizes = 0f;
        foreach (ref readonly var track in tracks)
        {
            trackSizes += track.BaseSize;
        }

        var extraSpace = LayoutMath.Max(0f, space - trackSizes);

        // 2. Distribute space up to limits.
        const float Threshold = 0.000001f;
        extraSpace = DistributeSpaceUpToLimits(extraSpace, tracks, trackIsAffected, flexOnly, proportion, TrackProperty.BaseSize, trackLimit, axisInnerNodeSize);

        // 3. Distribute remaining space beyond limits: to affected tracks with an intrinsic max (minimum
        // contributions) or a max-content-like function (maximum contributions), or to all affected tracks if none.
        // QUIRK (as Taffy): the second pass filters by that condition alone, not combined with the affected filter.
        if (extraSpace > Threshold)
        {
            var filter = intrinsicContributionType switch
            {
                IntrinsicContributionType.Minimum => TrackFilter.BeyondLimitsMinimum,
                IntrinsicContributionType.Maximum => TrackFilter.BeyondLimitsMaximum,
                _ => throw new ArgumentOutOfRangeException(nameof(intrinsicContributionType)),
            };

            var numberOfTracks = 0;
            foreach (ref readonly var track in tracks)
            {
                if (IsAffected(track, trackIsAffected, flexOnly, axisInnerNodeSize) && TrackMatches(track, filter, axisInnerNodeSize))
                {
                    numberOfTracks++;
                }
            }

            if (numberOfTracks == 0)
            {
                filter = TrackFilter.All;
            }

            DistributeSpaceUpToLimits(extraSpace, tracks, filter, false, proportion, TrackProperty.BaseSize, trackLimit, axisInnerNodeSize);
        }

        // 4. Each track's planned increase is the largest item-incurred increase.
        foreach (ref var track in tracks)
        {
            if (track.ItemIncurredIncrease > track.BaseSizePlannedIncrease)
            {
                track.BaseSizePlannedIncrease = track.ItemIncurredIncrease;
            }

            track.ItemIncurredIncrease = 0f;
        }
    }

    private static bool IsAffected(in GridTrack track, TrackFilter filter, bool flexOnly, float? axisInnerNodeSize) =>
        (!flexOnly || track.IsFlexible) && TrackMatches(track, filter, axisInnerNodeSize);

    private static bool AnyTrackAffected(ReadOnlySpan<GridTrack> tracks, TrackFilter filter, bool flexOnly, float? axisInnerNodeSize)
    {
        foreach (ref readonly var track in tracks)
        {
            if (IsAffected(track, filter, flexOnly, axisInnerNodeSize))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>11.5.1. Distributing Extra Space Across Spanned Tracks, simplified for growth limits.</summary>
    private static void DistributeItemSpaceToGrowthLimit(float space, Span<GridTrack> tracks, TrackFilter trackIsAffected, float? axisInnerNodeSize)
    {
        if (space == 0f || !AnyTrackAffected(tracks, trackIsAffected, false, axisInnerNodeSize))
        {
            return;
        }

        // 1. Find the space to distribute.
        var trackSizes = 0f;
        foreach (ref readonly var track in tracks)
        {
            trackSizes += TrackPropertyOf(track, TrackProperty.GrowthLimitOrBaseSize);
        }

        var extraSpace = LayoutMath.Max(0f, space - trackSizes);

        // 2. Distribute space up to limits: growth limits are either infinite or the limit itself, so all the space
        // goes to infinitely growable tracks, if there are any.
        var numberOfGrowableTracks = 0;
        foreach (ref readonly var track in tracks)
        {
            if (TrackMatches(track, trackIsAffected, axisInnerNodeSize)
                && (track.InfinitelyGrowable || float.IsPositiveInfinity(track.FitContentLimitedGrowthLimit(axisInnerNodeSize))))
            {
                numberOfGrowableTracks++;
            }
        }

        if (numberOfGrowableTracks > 0)
        {
            var itemIncurredIncrease = extraSpace / numberOfGrowableTracks;
            foreach (ref var track in tracks)
            {
                if (TrackMatches(track, trackIsAffected, axisInnerNodeSize)
                    && (track.InfinitelyGrowable || float.IsPositiveInfinity(track.FitContentLimitedGrowthLimit(axisInnerNodeSize))))
                {
                    track.ItemIncurredIncrease = itemIncurredIncrease;
                }
            }
        }
        else
        {
            // 3. Distribute space beyond limits to all affected tracks.
            DistributeSpaceUpToLimits(extraSpace, tracks, trackIsAffected, false, TrackProportion.One, TrackProperty.GrowthLimitOrBaseSize, TrackLimit.FitContentLimit, axisInnerNodeSize);
        }

        // 4. Each track's planned increase is the largest item-incurred increase.
        foreach (ref var track in tracks)
        {
            if (track.ItemIncurredIncrease > track.GrowthLimitPlannedIncrease)
            {
                track.GrowthLimitPlannedIncrease = track.ItemIncurredIncrease;
            }

            track.ItemIncurredIncrease = 0f;
        }
    }

    /// <summary>11.6 Maximise Tracks: distributes free space to tracks up to their (finite) growth limits.</summary>
    private static void MaximiseTracks(Span<GridTrack> axisTracks, float? axisInnerNodeSize, AvailableSpace axisAvailableGridSpace)
    {
        var usedSpace = 0f;
        foreach (ref readonly var track in axisTracks)
        {
            usedSpace += track.BaseSize;
        }

        var freeSpace = ComputeFreeSpace(axisAvailableGridSpace, usedSpace);
        if (float.IsPositiveInfinity(freeSpace))
        {
            foreach (ref var track in axisTracks)
            {
                track.BaseSize = track.GrowthLimit;
            }
        }
        else if (freeSpace > 0f)
        {
            DistributeSpaceUpToLimits(freeSpace, axisTracks, TrackFilter.All, false, TrackProportion.One, TrackProperty.BaseSize, TrackLimit.FitContentLimitedGrowthLimit, axisInnerNodeSize);
            foreach (ref var track in axisTracks)
            {
                track.BaseSize += track.ItemIncurredIncrease;
                track.ItemIncurredIncrease = 0f;
            }
        }
    }

    private static float ComputeFreeSpace(AvailableSpace space, float usedSpace) => space.Kind switch
    {
        AvailableSpaceKind.MaxContent => float.PositiveInfinity,
        AvailableSpaceKind.MinContent => 0f,
        AvailableSpaceKind.Definite => space.Value - usedSpace,
        _ => throw new InvalidOperationException("invalid available space"),
    };

    /// <summary>11.7. Expand Flexible Tracks: the largest fr size that doesn't exceed the available space.</summary>
    private void ExpandFlexibleTracks(
        AbstractAxis axis,
        Span<GridTrack> axisTracks,
        Span<GridItem> items,
        float? axisMinSize,
        float? axisMaxSize,
        AvailableSpace axisAvailableSpaceForExpansion,
        Size<float?> innerNodeSize)
    {
        float flexFraction;
        switch (axisAvailableSpaceForExpansion.Kind)
        {
            case AvailableSpaceKind.Definite:
            {
                // Zero free space means a zero flex fraction; otherwise find the fr size over all tracks.
                var availableSpace = axisAvailableSpaceForExpansion.Value;
                var usedSpace = 0f;
                foreach (ref readonly var track in axisTracks)
                {
                    usedSpace += track.BaseSize;
                }

                flexFraction = availableSpace - usedSpace <= 0f ? 0f : FindSizeOfFr(axisTracks, availableSpace);
                break;
            }

            case AvailableSpaceKind.MinContent:
                flexFraction = 0f;
                break;
            case AvailableSpaceKind.MaxContent:
            {
                // The maximum of each flexible track's base size per flex factor (when above one)...
                var trackFraction = 0f;
                var anyTrack = false;
                foreach (ref readonly var track in axisTracks)
                {
                    if (!track.MaxTrackSizingFunction.IsFr)
                    {
                        continue;
                    }

                    var flexFactor = track.FlexFactor;
                    var value = flexFactor > 1f ? track.BaseSize / flexFactor : track.BaseSize;
                    trackFraction = anyTrack ? MathF.Max(trackFraction, value) : value;
                    anyTrack = true;
                }

                // ...and of the fr size that fits each item crossing a flexible track into its max-content contribution.
                var itemFraction = 0f;
                var anyItem = false;
                foreach (ref var item in items)
                {
                    if (!item.CrossesFlexibleTrack(axis))
                    {
                        continue;
                    }

                    var (start, length) = item.TrackRangeExcludingLines(axis);
                    var maxContentContribution = ItemMaxContentContributionCached(ref item, axis, default, innerNodeSize);
                    var value = FindSizeOfFr(axisTracks.Slice(start, length), maxContentContribution);
                    itemFraction = anyItem ? MathF.Max(itemFraction, value) : value;
                    anyItem = true;
                }

                flexFraction = LayoutMath.Max(trackFraction, itemFraction);

                // Redo with the container's min (or max) size as definite space when the grid would violate it.
                var hypotheticalGridSize = 0f;
                foreach (ref readonly var track in axisTracks)
                {
                    hypotheticalGridSize += track.MaxTrackSizingFunction.IsFr
                        ? LayoutMath.Max(track.BaseSize, track.MaxTrackSizingFunction.Value * flexFraction)
                        : track.BaseSize;
                }

                var minSize = axisMinSize ?? 0f;
                var maxSize = axisMaxSize ?? float.PositiveInfinity;
                if (hypotheticalGridSize < minSize)
                {
                    flexFraction = FindSizeOfFr(axisTracks, minSize);
                }
                else if (hypotheticalGridSize > maxSize)
                {
                    flexFraction = FindSizeOfFr(axisTracks, maxSize);
                }

                break;
            }

            default:
                throw new InvalidOperationException("invalid available space");
        }

        foreach (ref var track in axisTracks)
        {
            if (track.MaxTrackSizingFunction.IsFr)
            {
                track.BaseSize = LayoutMath.Max(track.BaseSize, track.MaxTrackSizingFunction.Value * flexFraction);
            }
        }
    }

    /// <summary>11.7.1. Find the Size of an fr: the largest fr size whose tracks don't exceed <paramref name="spaceToFill"/>.</summary>
    private static float FindSizeOfFr(ReadOnlySpan<GridTrack> tracks, float spaceToFill)
    {
        // Without this the loop below never ends.
        if (spaceToFill == 0f)
        {
            return 0f;
        }

        // Tracks whose fr share would be below their base size are treated as inflexible and the algorithm restarts.
        // Starting from an infinite size makes the first iteration treat every flexible track as flexible.
        var hypotheticalFrSize = float.PositiveInfinity;
        while (true)
        {
            var usedSpace = 0f;
            var naiveFlexFactorSum = 0f;
            foreach (ref readonly var track in tracks)
            {
                if (track.MaxTrackSizingFunction.IsFr && track.MaxTrackSizingFunction.Value * hypotheticalFrSize >= track.BaseSize)
                {
                    naiveFlexFactorSum += track.MaxTrackSizingFunction.Value;
                }
                else
                {
                    usedSpace += track.BaseSize;
                }
            }

            var leftoverSpace = spaceToFill - usedSpace;
            var flexFactor = LayoutMath.Max(naiveFlexFactorSum, 1f);

            var previousIterHypotheticalFrSize = hypotheticalFrSize;
            hypotheticalFrSize = leftoverSpace / flexFactor;

            var isValid = true;
            foreach (ref readonly var track in tracks)
            {
                if (!track.MaxTrackSizingFunction.IsFr)
                {
                    continue;
                }

                var factor = track.MaxTrackSizingFunction.Value;
                if (!(factor * hypotheticalFrSize >= track.BaseSize || factor * previousIterHypotheticalFrSize < track.BaseSize))
                {
                    isValid = false;
                    break;
                }
            }

            if (isValid)
            {
                return hypotheticalFrSize;
            }
        }
    }

    /// <summary>11.8. Stretch auto Tracks: shares positive definite free space equally among auto-max tracks.</summary>
    private static void StretchAutoTracks(Span<GridTrack> axisTracks, float? axisMinSize, AvailableSpace axisAvailableSpaceForExpansion)
    {
        var numAutoTracks = 0;
        var usedSpace = 0f;
        foreach (ref readonly var track in axisTracks)
        {
            if (track.MaxTrackSizingFunction.IsAuto)
            {
                numAutoTracks++;
            }

            usedSpace += track.BaseSize;
        }

        if (numAutoTracks == 0)
        {
            return;
        }

        // With indefinite free space, a definite min size gives the free space instead.
        var freeSpace = axisAvailableSpaceForExpansion.IsDefinite
            ? ComputeFreeSpace(axisAvailableSpaceForExpansion, usedSpace)
            : axisMinSize is { } size ? size - usedSpace : 0f;
        if (freeSpace > 0f)
        {
            var extraSpacePerAutoTrack = freeSpace / numAutoTracks;
            foreach (ref var track in axisTracks)
            {
                if (track.MaxTrackSizingFunction.IsAuto)
                {
                    track.BaseSize += extraSpacePerAutoTrack;
                }
            }
        }
    }

    /// <summary>
    /// Distributes space evenly (by proportion) to the affected tracks' item-incurred increases, up to each track's
    /// limit. Returns the space left over. Port of <c>distribute_space_up_to_limits</c>.
    /// </summary>
    private static float DistributeSpaceUpToLimits(
        float spaceToDistribute,
        Span<GridTrack> tracks,
        TrackFilter trackIsAffected,
        bool flexOnly,
        TrackProportion proportion,
        TrackProperty affectedProperty,
        TrackLimit trackLimit,
        float? axisInnerNodeSize)
    {
        // Stop below this amount rather than at zero, to avoid looping forever on rounding errors.
        const float Threshold = 0.01f;

        while (spaceToDistribute > Threshold)
        {
            var proportionSum = 0f;
            var minIncreaseLimit = float.PositiveInfinity;
            var anyGrowable = false;
            foreach (ref readonly var track in tracks)
            {
                var limit = TrackLimitOf(track, trackLimit, axisInnerNodeSize);
                var property = TrackPropertyOf(track, affectedProperty);
                if (property + track.ItemIncurredIncrease < limit && IsAffected(track, trackIsAffected, flexOnly, axisInnerNodeSize))
                {
                    var share = TrackProportionOf(track, proportion);
                    proportionSum += share;
                    var increaseLimit = (limit - property) / share;
                    minIncreaseLimit = anyGrowable ? MathF.Min(minIncreaseLimit, increaseLimit) : increaseLimit;
                    anyGrowable = true;
                }
            }

            if (proportionSum == 0f)
            {
                break;
            }

            // The item-incurred increase of this iteration.
            var iterationItemIncurredIncrease = LayoutMath.Min(minIncreaseLimit, spaceToDistribute / proportionSum);

            foreach (ref var track in tracks)
            {
                if (!IsAffected(track, trackIsAffected, flexOnly, axisInnerNodeSize))
                {
                    continue;
                }

                var increase = iterationItemIncurredIncrease * TrackProportionOf(track, proportion);
                if (increase > 0f && TrackPropertyOf(track, affectedProperty) + increase <= TrackLimitOf(track, trackLimit, axisInnerNodeSize) + Threshold)
                {
                    track.ItemIncurredIncrease += increase;
                    spaceToDistribute -= increase;
                }
            }
        }

        return spaceToDistribute;
    }

    /// <summary>Compares grid items without copying them.</summary>
    private interface IGridItemComparer
    {
        int Compare(in GridItem a, in GridItem b);
    }

    /// <summary>
    /// Sorts <paramref name="items"/> stably (as Rust's <c>sort_by</c>), with insertion sort for small inputs and a
    /// pooled merge buffer otherwise, so it never allocates.
    /// </summary>
    private static void StableSort<TComparer>(Span<GridItem> items, TComparer comparer)
        where TComparer : struct, IGridItemComparer
    {
        if (items.Length <= 16)
        {
            InsertionSort(items, comparer);
            return;
        }

        var buffer = System.Buffers.ArrayPool<GridItem>.Shared.Rent(items.Length);
        try
        {
            MergeSort(items, buffer.AsSpan(0, items.Length), comparer);
        }
        finally
        {
            System.Buffers.ArrayPool<GridItem>.Shared.Return(buffer);
        }
    }

    private static void InsertionSort<TComparer>(Span<GridItem> items, TComparer comparer)
        where TComparer : struct, IGridItemComparer
    {
        for (var i = 1; i < items.Length; i++)
        {
            var current = items[i];
            var j = i - 1;
            while (j >= 0 && comparer.Compare(items[j], current) > 0)
            {
                items[j + 1] = items[j];
                j--;
            }

            items[j + 1] = current;
        }
    }

    private static void MergeSort<TComparer>(Span<GridItem> items, Span<GridItem> buffer, TComparer comparer)
        where TComparer : struct, IGridItemComparer
    {
        if (items.Length <= 16)
        {
            InsertionSort(items, comparer);
            return;
        }

        var mid = items.Length / 2;
        MergeSort(items[..mid], buffer[..mid], comparer);
        MergeSort(items[mid..], buffer[mid..], comparer);
        if (comparer.Compare(items[mid - 1], items[mid]) <= 0)
        {
            return;
        }

        items.CopyTo(buffer);
        var left = buffer[..mid];
        var right = buffer[mid..];
        int l = 0, r = 0, k = 0;
        while (l < left.Length && r < right.Length)
        {
            // Take from the left on ties to keep the sort stable.
            items[k++] = comparer.Compare(right[r], left[l]) < 0 ? right[r++] : left[l++];
        }

        while (l < left.Length)
        {
            items[k++] = left[l++];
        }

        while (r < right.Length)
        {
            items[k++] = right[r++];
        }
    }
}
