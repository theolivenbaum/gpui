using System.Buffers;

namespace Gpui.Layout;

// Port of taffy/src/compute/grid/track_sizing.rs and the size-contribution parts of grid/types/grid_item.rs
// (Taffy 0.16.1): the CSS Grid track sizing algorithm (https://www.w3.org/TR/css-grid-1/#algo-track-sizing). The
// closures Taffy passes to its distribution helpers are TrackPredicate/TrackLimit/... values here, so nothing is
// allocated. GPUI's styles have no sizing keywords, replaced elements or calc(), so those paths are left out.
public sealed partial class LayoutTree
{
    /// <summary>How track sizes are estimated in the axis not being sized (Taffy's get_track_size_estimate).</summary>
    private enum TrackEstimate : byte
    {
        /// <summary>The definite value of the max track sizing function (columns are sized before rows).</summary>
        MaxDefiniteValue,
        /// <summary>The base size (rows, or a re-run of column sizing).</summary>
        BaseSize,
    }

    private static float? TrackSizeEstimate(in GridTrack track, float? parentSize, TrackEstimate estimate) => estimate switch
    {
        TrackEstimate.MaxDefiniteValue => track.MaxTrackSizingFunction.DefiniteValue(parentSize),
        TrackEstimate.BaseSize => track.BaseSize,
        _ => throw new ArgumentOutOfRangeException(nameof(estimate)),
    };

    // ---- Grid item contributions (grid_item.rs) ----

    private static float? SpannedTrackLimit(in GridItem item, AbstractAxis axis, ReadOnlySpan<GridTrack> axisTracks, float? axisParentSize, bool fixedOnly)
    {
        var (start, length) = item.TrackRangeExcludingLines(axis);
        var limit = 0f;
        foreach (ref readonly var track in axisTracks.Slice(start, length))
        {
            var value = fixedOnly ? track.MaxTrackSizingFunction.DefiniteValue(axisParentSize) : track.MaxTrackSizingFunction.DefiniteLimit(axisParentSize);
            if (value is not { } v)
            {
                return null;
            }

            limit += v;
        }

        return limit;
    }

    private static bool IsStretchAligned(AlignItemsKeyword alignment) =>
        alignment is AlignItemsKeyword.Stretch or AlignItemsKeyword.Normal;

    private static Size<float> MarginsAxisSumsWithBaselineShims(in GridItem item, float? innerNodeWidth) => new(
        item.Margin.Left.ResolveOrZero(0f) + item.Margin.Right.ResolveOrZero(0f),
        item.Margin.Top.ResolveOrZero(innerNodeWidth) + item.BaselineShim + item.Margin.Bottom.ResolveOrZero(innerNodeWidth));

    private static Size<float?> GridItemKnownDimensions(in GridItem item, Size<float?> gridAreaSize)
    {
        var margins = MarginsAxisSumsWithBaselineShims(item, gridAreaSize.Width);
        var aspectRatio = item.AspectRatio;
        // Percentage padding and border resolve against the grid area's width (the item's containing block) when it
        // is definite.
        var padding = item.Padding.ResolveOrZero(gridAreaSize.Width);
        var border = item.Border.ResolveOrZero(gridAreaSize.Width);
        var paddingBorderSize = padding.Add(border).SumAxes();
        var boxSizingAdjustment = item.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;
        var inherentSize = item.Size.MaybeResolve(gridAreaSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var minSize = item.MinSize.MaybeResolve(gridAreaSize)
            .MaybeApplyAspectRatio(aspectRatio)
            .MaybeAdd(boxSizingAdjustment)
            // The size of the item is floored by its padding and border.
            .Or(paddingBorderSize.ToOptions())
            .MaybeMax(paddingBorderSize);
        var maxSize = item.MaxSize.MaybeResolve(gridAreaSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var gridAreaMinusItemMarginsSize = gridAreaSize.MaybeSub(margins).MaybeMax(default(Size<float>));

        // Apply the width from stretch alignment ("normal" is treated as stretch here, regardless of whether the item
        // has a preferred size or aspect ratio in this axis) when the item has no auto margins in this axis.
        var width = inherentSize.Width
            ?? (!item.Margin.Left.IsAuto && !item.Margin.Right.IsAuto && IsStretchAligned(item.JustifySelf)
                ? gridAreaMinusItemMarginsSize.Width
                : null);

        // Reapply the aspect ratio after the stretch adjustments.
        var size = new Size<float?>(width, inherentSize.Height).MaybeApplyAspectRatio(aspectRatio);
        var height = size.Height
            ?? (!item.Margin.Top.IsAuto && !item.Margin.Bottom.IsAuto && IsStretchAligned(item.AlignSelf)
                ? gridAreaMinusItemMarginsSize.Height
                : null);
        size = new Size<float?>(size.Width, height).MaybeApplyAspectRatio(aspectRatio);

        // Clamp size by min and max width/height.
        return size.MaybeClamp(minSize, maxSize);
    }

    private static Size<float?> GridItemKnownDimensionsCached(ref GridItem item, Size<float?> gridAreaSize)
    {
        if (item.HasKnownDimensionsCache && item.KnownDimensionsCacheGridArea == gridAreaSize)
        {
            return item.KnownDimensionsCacheValue;
        }

        var knownDimensions = GridItemKnownDimensions(item, gridAreaSize);
        item.HasKnownDimensionsCache = true;
        item.KnownDimensionsCacheGridArea = gridAreaSize;
        item.KnownDimensionsCacheValue = knownDimensions;
        return knownDimensions;
    }

    /// <summary>
    /// The size of the item's grid area: in the axis being sized, the sum of the spanned tracks whose min and max
    /// sizing functions are the same definite size; in the other axis, the estimated track sizes.
    /// </summary>
    private static Size<float?> GridAreaSize(
        in GridItem item,
        AbstractAxis axis,
        ReadOnlySpan<GridTrack> axisTracks,
        ReadOnlySpan<GridTrack> otherAxisTracks,
        Size<float?> availableSpace,
        TrackEstimate estimate)
    {
        float? axisSize = 0f;
        var (start, length) = item.TrackRangeExcludingLines(axis);
        foreach (ref readonly var track in axisTracks.Slice(start, length))
        {
            var basis = availableSpace.Get(axis);
            if (track.MinTrackSizingFunction.DefiniteValue(basis) is { } min
                && track.MaxTrackSizingFunction.DefiniteValue(basis) is { } max
                && min == max)
            {
                axisSize += track.BaseSize;
            }
            else
            {
                axisSize = null;
                break;
            }
        }

        var otherAxis = axis.Other();
        float? otherSize = 0f;
        var (otherStart, otherLength) = item.TrackRangeExcludingLines(otherAxis);
        foreach (ref readonly var track in otherAxisTracks.Slice(otherStart, otherLength))
        {
            if (TrackSizeEstimate(track, availableSpace.Get(otherAxis), estimate) is { } size)
            {
                otherSize += size + track.ContentAlignmentAdjustment;
            }
            else
            {
                otherSize = null;
                break;
            }
        }

        return default(Size<float?>).With(axis, axisSize).With(otherAxis, otherSize);
    }

    private static Size<float?> GridAreaSizeCached(
        ref GridItem item,
        AbstractAxis axis,
        ReadOnlySpan<GridTrack> axisTracks,
        ReadOnlySpan<GridTrack> otherAxisTracks,
        Size<float?> availableSpace,
        TrackEstimate estimate)
    {
        if (item.HasGridAreaSizeCache)
        {
            return item.GridAreaSizeCache;
        }

        var size = GridAreaSize(item, axis, axisTracks, otherAxisTracks, availableSpace, estimate);
        item.HasGridAreaSizeCache = true;
        item.GridAreaSizeCache = size;
        return size;
    }

    private static Size<float?> AvailableSpaceMinusMargins(in GridItem item, Size<float?> gridAreaSize, Size<float?> availableSpace)
    {
        if (availableSpace.Width is null && availableSpace.Height is null)
        {
            return availableSpace;
        }

        var margin = item.Margin.ResolveOrZero(gridAreaSize.Width);
        return new Size<float?>(
            availableSpace.Width is { } w ? LayoutMath.Max(w - margin.HorizontalSum(), 0f) : null,
            availableSpace.Height is { } h ? LayoutMath.Max(h - margin.VerticalSum() - item.BaselineShim, 0f) : null);
    }

    private float GridItemContentContribution(ref GridItem item, AbstractAxis axis, Size<float?> gridAreaSize, Size<float?> availableSpace, AvailableSpace indefinite)
    {
        var knownDimensions = GridItemKnownDimensionsCached(ref item, gridAreaSize);
        // If the item's size in the axis being measured is already known then that size is its contribution.
        if (knownDimensions.Get(axis) is { } size)
        {
            return size;
        }

        // The child sees the grid area as its containing block during intrinsic measurement, so percentage box
        // properties resolve against the grid area when that size is definite.
        var space = AvailableSpaceMinusMargins(item, gridAreaSize, availableSpace);
        return MeasureChildSize(
            item.Node,
            knownDimensions,
            gridAreaSize,
            new Size<AvailableSpace>(
                space.Width is { } w ? AvailableSpace.Definite(w) : indefinite,
                space.Height is { } h ? AvailableSpace.Definite(h) : indefinite),
            SizingMode.InherentSize,
            axis.ToAbsolute(),
            default);
    }

    private float MinContentContributionCached(ref GridItem item, AbstractAxis axis, Size<float?> gridAreaSize, Size<float?> availableSpace)
    {
        if (item.MinContentContributionCache.Get(axis) is { } cached)
        {
            return cached;
        }

        var size = GridItemContentContribution(ref item, axis, gridAreaSize, availableSpace, AvailableSpace.MinContent);
        item.MinContentContributionCache = item.MinContentContributionCache.With(axis, size);
        return size;
    }

    private float MaxContentContributionCached(ref GridItem item, AbstractAxis axis, Size<float?> gridAreaSize, Size<float?> availableSpace)
    {
        if (item.MaxContentContributionCache.Get(axis) is { } cached)
        {
            return cached;
        }

        var size = GridItemContentContribution(ref item, axis, gridAreaSize, availableSpace, AvailableSpace.MaxContent);
        item.MaxContentContributionCache = item.MaxContentContributionCache.With(axis, size);
        return size;
    }

    private float MinimumContribution(ref GridItem item, AbstractAxis axis, ReadOnlySpan<GridTrack> axisTracks, Size<float?> gridAreaSize, Size<float?> innerNodeSize)
    {
        var padding = item.Padding.ResolveOrZero(gridAreaSize.Width);
        var border = item.Border.ResolveOrZero(gridAreaSize.Width);
        var paddingBorderSize = padding.Add(border).SumAxes();
        var boxSizingAdjustment = item.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;

        var preferred = item.Size.MaybeResolve(gridAreaSize).MaybeApplyAspectRatio(item.AspectRatio).MaybeAdd(boxSizingAdjustment).Get(axis);
        if (preferred is { } size)
        {
            // A definite preferred size is clamped by the minimum and maximum sizes.
            var minStyle = item.MinSize.Get(axis);
            var maxStyle = item.MaxSize.Get(axis);
            if (minStyle.IsAuto && maxStyle.IsAuto)
            {
                return size;
            }

            var basis = gridAreaSize.Get(axis);
            var adjustment = boxSizingAdjustment.Get(axis);
            var minSize = minStyle.MaybeResolve(basis);
            var maxSize = maxStyle.MaybeResolve(basis);
            return size.MaybeClamp(minSize.MaybeAdd(adjustment), maxSize.MaybeAdd(adjustment));
        }

        var minContribution = item.MinSize
            .MaybeResolve(new Size<float?>(gridAreaSize.Width ?? 0f, gridAreaSize.Height ?? 0f))
            .MaybeApplyAspectRatio(item.AspectRatio)
            .MaybeAdd(boxSizingAdjustment)
            .Get(axis);
        if (minContribution is { } min)
        {
            return min;
        }

        if (item.Overflow.Get(axis).MaybeIntoAutomaticMinSize() is { } automatic)
        {
            return automatic;
        }

        // Automatic minimum size (https://www.w3.org/TR/css-grid-1/#min-size-auto): the content-based minimum size
        // if the item is not a scroll container (handled above), spans at least one track whose min track sizing
        // function is auto, and, if it spans more than one track, none of them is flexible.
        var (start, length) = item.TrackRangeExcludingLines(axis);
        var itemAxisTracks = axisTracks.Slice(start, length);
        var spansAutoMinTrack = false;
        var spansFlexibleTrack = false;
        foreach (ref readonly var track in itemAxisTracks)
        {
            spansAutoMinTrack |= track.MinTrackSizingFunction.BehavesAsAuto(innerNodeSize.Get(axis));
            spansFlexibleTrack |= track.MaxTrackSizingFunction.IsFr;
        }

        var useContentBasedMinimum = spansAutoMinTrack && (itemAxisTracks.Length == 1 || !spansFlexibleTrack);
        if (!useContentBasedMinimum)
        {
            return 0f;
        }

        var minimumContribution = MinContentContributionCached(ref item, axis, gridAreaSize, gridAreaSize);

        // The content-based minimum size is additionally clamped by the sum of any fixed max track sizing functions of
        // the tracks the item spans, as a stretch fit of the item's margin box (including its baseline shim) into the
        // limit, so it does not shrink the item below its padding and border.
        var limit = SpannedTrackLimit(item, axis, axisTracks, innerNodeSize.Get(axis), fixedOnly: true);
        var margins = MarginsAxisSumsWithBaselineShims(item, gridAreaSize.Width);
        return minimumContribution.MaybeMin(limit is { } l ? LayoutMath.Max(l - margins.Get(axis), paddingBorderSize.Get(axis)) : null);
    }

    private float MinimumContributionCached(ref GridItem item, AbstractAxis axis, ReadOnlySpan<GridTrack> axisTracks, Size<float?> gridAreaSize, Size<float?> innerNodeSize)
    {
        if (item.MinimumContributionCache.Get(axis) is { } cached)
        {
            return cached;
        }

        var size = MinimumContribution(ref item, axis, axisTracks, gridAreaSize, innerNodeSize);
        item.MinimumContributionCache = item.MinimumContributionCache.With(axis, size);
        return size;
    }

    /// <summary>Port of <c>IntrinsicSizeMeasurer</c>: an item's contributions plus its margins in the axis being sized.</summary>
    private ref struct IntrinsicSizeMeasurer(LayoutTree tree, ReadOnlySpan<GridTrack> otherAxisTracks, TrackEstimate estimate, AbstractAxis axis, Size<float?> innerNodeSize)
    {
        private readonly ReadOnlySpan<GridTrack> _otherAxisTracks = otherAxisTracks;

        private readonly Size<float?> GridAreaSizeOf(ref GridItem item, ReadOnlySpan<GridTrack> axisTracks) =>
            GridAreaSizeCached(ref item, axis, axisTracks, _otherAxisTracks, innerNodeSize, estimate);

        public readonly float MinContentContribution(ref GridItem item, ReadOnlySpan<GridTrack> axisTracks)
        {
            var gridAreaSize = GridAreaSizeOf(ref item, axisTracks);
            var availableSpace = gridAreaSize.With(axis, null);
            var marginAxisSums = MarginsAxisSumsWithBaselineShims(item, availableSpace.Width);
            return tree.MinContentContributionCached(ref item, axis, gridAreaSize, availableSpace) + marginAxisSums.Get(axis);
        }

        public readonly float MaxContentContribution(ref GridItem item, ReadOnlySpan<GridTrack> axisTracks)
        {
            var gridAreaSize = GridAreaSizeOf(ref item, axisTracks);
            var availableSpace = gridAreaSize.With(axis, null);
            var marginAxisSums = MarginsAxisSumsWithBaselineShims(item, availableSpace.Width);
            return tree.MaxContentContributionCached(ref item, axis, gridAreaSize, availableSpace) + marginAxisSums.Get(axis);
        }

        public readonly float MinimumContribution(ref GridItem item, ReadOnlySpan<GridTrack> axisTracks)
        {
            var gridAreaSize = GridAreaSizeOf(ref item, axisTracks);
            var availableSpace = gridAreaSize.With(axis, null);
            var marginAxisSums = MarginsAxisSumsWithBaselineShims(item, availableSpace.Width);
            return tree.MinimumContributionCached(ref item, axis, axisTracks, gridAreaSize, innerNodeSize) + marginAxisSums.Get(axis);
        }
    }

    // ---- Track sizing (track_sizing.rs) ----

    private static float ComputeAlignmentGutterAdjustment(
        AlignContentKeyword alignment,
        float? axisInnerNodeSize,
        TrackEstimate estimate,
        ReadOnlySpan<GridTrack> tracks)
    {
        if (tracks.Length <= 1)
        {
            return 0f;
        }

        // As items never cross the outermost gutters in a grid, Start and End can be treated the same.
        var outerGutterWeight = alignment switch
        {
            AlignContentKeyword.Start or AlignContentKeyword.FlexStart or AlignContentKeyword.End
                or AlignContentKeyword.FlexEnd or AlignContentKeyword.Center => 1,
            // Normal is resolved to stretch in ComputeGridLayout.
            AlignContentKeyword.Normal or AlignContentKeyword.Stretch => 0,
            AlignContentKeyword.SpaceBetween => 0,
            AlignContentKeyword.SpaceAround => 1,
            AlignContentKeyword.SpaceEvenly => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(alignment)),
        };
        var innerGutterWeight = alignment switch
        {
            AlignContentKeyword.FlexStart or AlignContentKeyword.Start or AlignContentKeyword.FlexEnd
                or AlignContentKeyword.End or AlignContentKeyword.Center or AlignContentKeyword.Normal
                or AlignContentKeyword.Stretch => 0,
            AlignContentKeyword.SpaceBetween => 1,
            AlignContentKeyword.SpaceAround => 2,
            AlignContentKeyword.SpaceEvenly => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(alignment)),
        };

        if (innerGutterWeight == 0 || axisInnerNodeSize is not { } innerSize)
        {
            return 0f;
        }

        float? trackSizeSum = 0f;
        foreach (ref readonly var track in tracks)
        {
            if (TrackSizeEstimate(track, innerSize, estimate) is { } size)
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
        var weightedTrackCount = ((tracks.Length - 3) / 2 * innerGutterWeight) + (2 * outerGutterWeight);
        return freeSpace / weightedTrackCount * innerGutterWeight;
    }

    private static void ResolveItemTrackIndexes(Span<GridItem> items, TrackCounts columnCounts, TrackCounts rowCounts)
    {
        foreach (ref var item in items)
        {
            item.ColumnIndexes = new Line<int>(item.Column.Start.IntoTrackVecIndex(columnCounts), item.Column.End.IntoTrackVecIndex(columnCounts));
            item.RowIndexes = new Line<int>(item.Row.Start.IntoTrackVecIndex(rowCounts), item.Row.End.IntoTrackVecIndex(rowCounts));
        }
    }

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

    private void TrackSizingAlgorithm(
        AbstractAxis axis,
        float? axisMinSize,
        float? axisMaxSize,
        AlignContentKeyword axisAlignment,
        AlignContentKeyword otherAxisAlignment,
        Size<AvailableSpace> availableGridSpace,
        Size<float?> innerNodeSize,
        Span<GridTrack> axisTracks,
        Span<GridTrack> otherAxisTracks,
        Span<GridItem> items,
        TrackEstimate estimate,
        bool hasBaselineAlignedItem)
    {
        // 11.4 Initialise Track sizes: initialize each track's base size and growth limit.
        var percentageBasis = innerNodeSize.Get(axis) ?? axisMinSize;
        InitializeTrackSizes(axisTracks, percentageBasis);

        // Resolve fit-content() limits against the container's inner size (fixed for the rest of this pass).
        var axisInnerNodeSize = innerNodeSize.Get(axis);
        foreach (ref var track in axisTracks)
        {
            track.ResolveFitContentLimit(axisInnerNodeSize);
        }

        // 11.5.1 Shim item baselines.
        if (hasBaselineAlignedItem)
        {
            ResolveItemBaselines(axis, items, innerNodeSize);
        }

        // If all tracks have a fixed min track sizing function and base_size = growth_limit, then the track sizes are
        // already final. Tracks with an intrinsic min track sizing function can still grow beyond a fixed growth limit
        // (e.g. minmax(auto, 0px)), so they cannot be skipped.
        var allFinal = true;
        foreach (ref readonly var track in axisTracks)
        {
            if (track.BaseSize != track.GrowthLimit || track.MinTrackSizingFunction.DefiniteValue(percentageBasis) is null)
            {
                allFinal = false;
                break;
            }
        }

        if (allFinal)
        {
            return;
        }

        // Pre-computations for 11.5 Resolve Intrinsic Track Sizes: an additional amount to add to each spanned
        // gutter when computing an item's estimated size in the opposite axis, based on the alignment, container size
        // and estimated track sizes in that axis.
        var gutterAlignmentAdjustment = ComputeAlignmentGutterAdjustment(
            otherAxisAlignment,
            innerNodeSize.Get(axis.Other()),
            estimate,
            otherAxisTracks);
        if (otherAxisTracks.Length > 3)
        {
            for (var i = 2; i < otherAxisTracks.Length; i += 2)
            {
                otherAxisTracks[i].ContentAlignmentAdjustment = gutterAlignmentAdjustment;
            }
        }

        // 11.5 Resolve Intrinsic Track Sizes
        ResolveIntrinsicTrackSizes(axis, axisTracks, otherAxisTracks, items, availableGridSpace.Get(axis), innerNodeSize, estimate);

        // 11.6. Maximise Tracks: distribute free space (if any) to tracks with finite growth limits, up to their limits.
        MaximiseTracks(axisTracks, availableGridSpace.Get(axis));

        // The final two expansion steps only expand into space generated by the grid container's size (from its
        // preferred size or its parent), not just any available space: definite available space maps to max-content
        // when the inner size is unknown. A min-content constraint in the block axis also maps to max-content, as the
        // min-content block size of a grid container is its max-content block size.
        AvailableSpace axisAvailableSpaceForExpansion;
        if (innerNodeSize.Get(axis) is { } innerAxisSize)
        {
            axisAvailableSpaceForExpansion = AvailableSpace.Definite(innerAxisSize);
        }
        else
        {
            axisAvailableSpaceForExpansion = availableGridSpace.Get(axis).Kind == AvailableSpaceKind.MinContent && axis == AbstractAxis.Inline
                ? AvailableSpace.MinContent
                : AvailableSpace.MaxContent;
        }

        // 11.7. Expand Flexible Tracks: size flexible tracks using the largest value it can assign to an fr without
        // exceeding the available space.
        ExpandFlexibleTracks(axis, axisTracks, otherAxisTracks, items, axisMinSize, axisMaxSize, axisAvailableSpaceForExpansion, innerNodeSize, estimate);

        // 11.8. Stretch auto Tracks: expand tracks that have an auto max track sizing function by dividing any
        // remaining positive, definite free space equally amongst them.
        if (axisAlignment == AlignContentKeyword.Stretch)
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
                track.GrowthLimit = track.GrowthLimit == float.PositiveInfinity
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

    private static void InitializeTrackSizes(Span<GridTrack> axisTracks, float? axisInnerNodeSize)
    {
        foreach (ref var track in axisTracks)
        {
            // A fixed min track sizing function is the track's initial base size; an intrinsic one starts at zero.
            track.BaseSize = track.MinTrackSizingFunction.DefiniteValue(axisInnerNodeSize) ?? 0f;

            // A fixed max track sizing function is the track's initial growth limit; intrinsic and flexible ones
            // start at infinity.
            track.GrowthLimit = track.MaxTrackSizingFunction.DefiniteValue(axisInnerNodeSize) ?? float.PositiveInfinity;

            // In all cases, if the growth limit is less than the base size, increase the growth limit to match.
            if (track.GrowthLimit < track.BaseSize)
            {
                track.GrowthLimit = track.BaseSize;
            }
        }
    }

    private void ResolveItemBaselines(AbstractAxis axis, Span<GridItem> items, Size<float?> innerNodeSize)
    {
        // Sort items by their start line in the other axis (row) so that items in the same row are iterated together.
        var otherAxis = axis.Other();
        var order = ArrayPool<int>.Shared.Rent(Math.Max(items.Length, 1));
        try
        {
            for (var i = 0; i < items.Length; i++)
            {
                order[i] = i;
            }

            var sorted = order.AsSpan(0, items.Length);
            StableSortBy(sorted, items, static (in GridItem item, AbstractAxis a) => item.Placement(a).Start.Value, otherAxis);

            var index = 0;
            while (index < sorted.Length)
            {
                var currentRow = items[sorted[index]].Placement(otherAxis).Start;
                var end = index + 1;
                while (end < sorted.Length && items[sorted[end]].Placement(otherAxis).Start == currentRow)
                {
                    end++;
                }

                var rowItems = sorted[index..end];
                index = end;

                // A row with one or zero items participating in baseline alignment needs no shims.
                var rowBaselineItemCount = 0;
                foreach (var i in rowItems)
                {
                    if (items[i].ParticipatesInBaselineAlignment)
                    {
                        rowBaselineItemCount++;
                    }
                }

                if (rowBaselineItemCount <= 1)
                {
                    continue;
                }

                // Compute the baselines of all items in the row participating in baseline alignment.
                foreach (var i in rowItems)
                {
                    ref var item = ref items[i];
                    if (!item.ParticipatesInBaselineAlignment)
                    {
                        continue;
                    }

                    var measured = PerformChildLayout(item.Node, default, innerNodeSize, LayoutSize.MinContent, SizingMode.InherentSize, default);
                    var height = measured.Size.Height;
                    item.Baseline = AlignmentMath.ChildFirstBaseline(measured.Baselines.First, height, item.Overflow.Y) ?? height;
                }

                // Items are aligned by the distance from the top of their margin box to their baseline.
                float? rowMaxBaseline = null;
                foreach (var i in rowItems)
                {
                    if (items[i].ParticipatesInBaselineAlignment)
                    {
                        var baseline = MarginBoxBaseline(items[i], innerNodeSize.Width);
                        if (rowMaxBaseline is not { } current || TotalCmp(baseline, current) >= 0)
                        {
                            rowMaxBaseline = baseline;
                        }
                    }
                }

                // Compute the baseline shim for each item in the row participating in baseline alignment.
                foreach (var i in rowItems)
                {
                    ref var item = ref items[i];
                    if (item.ParticipatesInBaselineAlignment)
                    {
                        item.BaselineShim = rowMaxBaseline!.Value - MarginBoxBaseline(item, innerNodeSize.Width);
                        item.HasKnownDimensionsCache = false;
                    }
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(order);
        }

        static float MarginBoxBaseline(in GridItem item, float? width) => (item.Baseline ?? 0f) + item.Margin.Top.ResolveOrZero(width);
    }

    private delegate int GridItemKey(in GridItem item, AbstractAxis axis);

    /// <summary>A stable insertion sort of item indexes by key (Rust's <c>sort_by_key</c> is stable).</summary>
    private static void StableSortBy(Span<int> order, ReadOnlySpan<GridItem> items, GridItemKey key, AbstractAxis axis)
    {
        for (var i = 1; i < order.Length; i++)
        {
            var value = order[i];
            var valueKey = key(items[value], axis);
            var j = i - 1;
            while (j >= 0 && key(items[order[j]], axis) > valueKey)
            {
                order[j + 1] = order[j];
                j--;
            }

            order[j + 1] = value;
        }
    }

    private void ResolveIntrinsicTrackSizes(
        AbstractAxis axis,
        Span<GridTrack> axisTracks,
        ReadOnlySpan<GridTrack> otherAxisTracks,
        Span<GridItem> items,
        AvailableSpace axisAvailableGridSpace,
        Size<float?> innerNodeSize,
        TrackEstimate estimate)
    {
        // Step 1. Shim baseline-aligned items: done by ResolveItemBaselines.

        // Step 2. Items are processed in ascending order of the number of tracks they span. Items that cross a
        // flexible track are processed together in a single batch, so they are only moved to the end of the list (in
        // reverse, as Taffy's FrontBackVecBuilder pushes them from the back); the rest only need sorting if any of
        // them spans more than one track.
        var orderArray = ArrayPool<int>.Shared.Rent(Math.Max(items.Length, 1));
        try
        {
            var order = orderArray.AsSpan(0, items.Length);
            var front = 0;
            var back = items.Length;
            var needsSort = false;
            for (var i = 0; i < items.Length; i++)
            {
                if (items[i].CrossesFlexibleTrack(axis))
                {
                    order[--back] = i;
                }
                else
                {
                    needsSort |= items[i].Span(axis) > 1;
                    order[front++] = i;
                }
            }

            if (needsSort)
            {
                StableSortBy(order[..front], items, static (in GridItem item, AbstractAxis a) => item.Span(a), axis);
            }

            var axisInnerNodeSize = innerNodeSize.Get(axis);
            var itemSizer = new IntrinsicSizeMeasurer(this, otherAxisTracks, estimate, axis, innerNodeSize);

            // ItemBatcher: batches of items with the same span, then one batch of all items crossing flexible tracks.
            var batchStart = 0;
            while (batchStart < order.Length)
            {
                ref readonly var first = ref items[order[batchStart]];
                var currentSpan = first.Span(axis);
                var isFlex = first.CrossesFlexibleTrack(axis);
                var batchEnd = order.Length;
                if (!isFlex)
                {
                    for (var i = batchStart; i < order.Length; i++)
                    {
                        if (items[order[i]].CrossesFlexibleTrack(axis) || items[order[i]].Span(axis) > currentSpan)
                        {
                            batchEnd = i;
                            break;
                        }
                    }
                }

                var batch = order[batchStart..batchEnd];
                batchStart = batchEnd;
                ResolveIntrinsicTrackSizesForBatch(ref itemSizer, axis, axisTracks, items, batch, isFlex, axisAvailableGridSpace, axisInnerNodeSize);
                if (isFlex)
                {
                    break;
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(orderArray);
        }

        // Step 5. If any track still has an infinite growth limit (because, for example, it had no items placed in it
        // or it is a flexible track), set its growth limit to its base size. This ensures that "Maximise Tracks" doesn't
        // affect flexible tracks.
        foreach (ref var track in axisTracks)
        {
            if (track.GrowthLimit == float.PositiveInfinity)
            {
                track.GrowthLimit = track.BaseSize;
            }
        }
    }

    private void ResolveIntrinsicTrackSizesForBatch(
        ref IntrinsicSizeMeasurer itemSizer,
        AbstractAxis axis,
        Span<GridTrack> axisTracks,
        Span<GridItem> items,
        ReadOnlySpan<int> batch,
        bool isFlex,
        AvailableSpace axisAvailableGridSpace,
        float? axisInnerNodeSize)
    {
        var batchSpan = items[batch[0]].Placement(axis).Span();
        var underIntrinsicConstraint = axisAvailableGridSpace.Kind is AvailableSpaceKind.MinContent or AvailableSpaceKind.MaxContent;

        // 2. Size tracks to fit non-spanning items: for each track with an intrinsic track sizing function and not a
        // flexible sizing function, consider the items in it with a span of 1.
        if (!isFlex && batchSpan == 1)
        {
            foreach (var index in batch)
            {
                ref var item = ref items[index];
                var trackIndex = item.PlacementIndexes(axis).Start + 1;
                ref var track = ref axisTracks[trackIndex];

                // Handle base sizes.
                float newBaseSize;
                if (track.MinTrackSizingFunction.IsMinContent)
                {
                    newBaseSize = LayoutMath.Max(track.BaseSize, itemSizer.MinContentContribution(ref item, axisTracks));
                }
                else if (track.MinTrackSizingFunction.IsMaxContent)
                {
                    newBaseSize = LayoutMath.Max(track.BaseSize, itemSizer.MaxContentContribution(ref item, axisTracks));
                }
                else if (track.MinTrackSizingFunction.BehavesAsAuto(axisInnerNodeSize))
                {
                    // An indefinite container size treats percentage tracks as auto. QUIRK: under a min- or
                    // max-content constraint the spec uses the items' limited min-content contributions, but browsers
                    // only do so for items that are not scroll containers (overflow: hidden counts), whose automatic
                    // minimum size (zero) takes precedence.
                    float space;
                    if (underIntrinsicConstraint && !item.Overflow.Get(axis).IsScrollContainer())
                    {
                        var axisMinimumSize = itemSizer.MinimumContribution(ref item, axisTracks);
                        var axisMinContentSize = itemSizer.MinContentContribution(ref item, axisTracks);
                        var limit = axisTracks[trackIndex].MaxTrackSizingFunction.DefiniteLimit(axisInnerNodeSize);
                        space = LayoutMath.Max(axisMinContentSize.MaybeMin(limit), axisMinimumSize);
                    }
                    else
                    {
                        space = itemSizer.MinimumContribution(ref item, axisTracks);
                    }

                    newBaseSize = LayoutMath.Max(axisTracks[trackIndex].BaseSize, space);
                }
                else
                {
                    // Not an intrinsic track sizing function.
                    newBaseSize = track.BaseSize;
                }

                axisTracks[trackIndex].BaseSize = newBaseSize;

                // Handle growth limits. The min-content contribution is computed for every item in an intrinsic track
                // (even where only the max-content contribution determines the growth limit), as the check for whether
                // track sizing needs to be re-run compares it against the one cached here.
                var maxTrackSizingFunction = axisTracks[trackIndex].MaxTrackSizingFunction;
                var fitContentLimit = axisTracks[trackIndex].FitContentLimit;
                float? minContentContribution = axisTracks[trackIndex].HasIntrinsicSizingFunction
                    ? itemSizer.MinContentContribution(ref item, axisTracks)
                    : null;
                float? plannedIncrease;
                if (maxTrackSizingFunction.IsFitContent)
                {
                    // Always increase the growth limit to at least the fit-content limited max-content contribution,
                    // and, if the item is not a scroll container, to at least its min-content contribution.
                    var maxContentContribution = LayoutMath.Min(itemSizer.MaxContentContribution(ref item, axisTracks), fitContentLimit);
                    plannedIncrease = minContentContribution is { } minContent && !item.Overflow.Get(axis).IsScrollContainer()
                        ? LayoutMath.Max(minContent, maxContentContribution)
                        : maxContentContribution;
                }
                else if (maxTrackSizingFunction.IsMaxContentAlike || (maxTrackSizingFunction.UsesPercentage && axisInnerNodeSize is null))
                {
                    // An indefinite container size treats percentage tracks as auto (matching Chrome).
                    plannedIncrease = itemSizer.MaxContentContribution(ref item, axisTracks);
                }
                else if (maxTrackSizingFunction.IsIntrinsic)
                {
                    plannedIncrease = minContentContribution;
                }
                else
                {
                    plannedIncrease = null;
                }

                if (plannedIncrease is { } increase)
                {
                    ref var t = ref axisTracks[trackIndex];
                    t.GrowthLimitPlannedIncrease = LayoutMath.Max(t.GrowthLimitPlannedIncrease, increase);
                }
            }

            foreach (ref var track in axisTracks)
            {
                if (track.GrowthLimitPlannedIncrease > 0f)
                {
                    track.GrowthLimit = track.GrowthLimit == float.PositiveInfinity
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

            return;
        }

        // 1. For intrinsic minimums: first increase the base size of tracks with an intrinsic min track sizing function
        // by distributing extra space as needed to accommodate these items' minimum contributions (see the QUIRK above).
        var hasIntrinsicMin = new TrackPredicate(TrackAffected.IntrinsicMin, axisInnerNodeSize);
        foreach (var index in batch)
        {
            ref var item = ref items[index];
            if (!item.CrossesIntrinsicTrack(axis))
            {
                continue;
            }

            float space;
            if (underIntrinsicConstraint && !item.Overflow.Get(axis).IsScrollContainer())
            {
                var axisMinimumSize = itemSizer.MinimumContribution(ref item, axisTracks);
                var axisMinContentSize = itemSizer.MinContentContribution(ref item, axisTracks);
                var limit = SpannedTrackLimit(item, axis, axisTracks, axisInnerNodeSize, fixedOnly: false);
                var limitedMinContent = LayoutMath.Max(axisMinContentSize.MaybeMin(limit), axisMinimumSize);
                // For items crossing flexible tracks, browsers hand the content-derived contribution to the flexible
                // tracks only in proportion to the crossed flex factor sum, clamped at one (CSS Grid 2, 12.5), after
                // covering the spanned inflexible tracks, floored by the item's minimum contribution. This lets a 0fr
                // track holding a min-height: 0 item collapse to zero.
                if (isFlex)
                {
                    var (start, length) = item.TrackRangeExcludingLines(axis);
                    var spanned = axisTracks.Slice(start, length);
                    var inflexibleSizes = InflexibleBaseSizes(spanned);
                    var scale = LayoutMath.Min(CrossedFlexFactorSum(spanned), 1f);
                    var excess = LayoutMath.Max(limitedMinContent - inflexibleSizes, 0f);
                    space = LayoutMath.Max(axisMinimumSize, inflexibleSizes + excess * scale);
                }
                else
                {
                    space = limitedMinContent;
                }
            }
            else
            {
                space = itemSizer.MinimumContribution(ref item, axisTracks);
            }

            var (rangeStart, rangeLength) = item.TrackRangeExcludingLines(axis);
            var tracks = axisTracks.Slice(rangeStart, rangeLength);
            if (space > 0f)
            {
                var limit = item.Overflow.Get(axis).IsScrollContainer() ? TrackLimit.FitContentLimitedGrowthLimit : TrackLimit.GrowthLimit;
                DistributeItemSpaceToBaseSize(isFlex, space, tracks, hasIntrinsicMin, limit, IntrinsicContributionType.Minimum);
            }
        }

        FlushPlannedBaseSizeIncreases(axisTracks);

        // 2. For content-based minimums: continue to increase the base size of tracks with a min track sizing function
        // of min-content or max-content by distributing extra space as needed to account for these items' min-content
        // contributions.
        var hasMinOrMaxContentMin = new TrackPredicate(TrackAffected.MinOrMaxContentMin, null);
        foreach (var index in batch)
        {
            ref var item = ref items[index];
            if (!SpansTrackMatching(item, axis, axisTracks, hasMinOrMaxContentMin))
            {
                continue;
            }

            var space = itemSizer.MinContentContribution(ref item, axisTracks);
            var (rangeStart, rangeLength) = item.TrackRangeExcludingLines(axis);
            var tracks = axisTracks.Slice(rangeStart, rangeLength);
            if (space > 0f)
            {
                var limit = item.Overflow.Get(axis).IsScrollContainer() ? TrackLimit.FitContentLimitedGrowthLimit : TrackLimit.GrowthLimit;
                DistributeItemSpaceToBaseSize(isFlex, space, tracks, hasMinOrMaxContentMin, limit, IntrinsicContributionType.Minimum);
            }
        }

        FlushPlannedBaseSizeIncreases(axisTracks);

        // 3. For max-content minimums: if the grid container is being sized under a max-content constraint, continue to
        // increase the base size of tracks with a min track sizing function of auto or max-content by distributing extra
        // space as needed to account for these items' limited max-content contributions.
        var hasMaxContentMin = new TrackPredicate(TrackAffected.MaxContentMin, null);
        if (axisAvailableGridSpace.Kind == AvailableSpaceKind.MaxContent)
        {
            var hasAutoOrMaxContentMin = new TrackPredicate(TrackAffected.AutoOrMaxContentMin, null);
            var hasAutoMin = new TrackPredicate(TrackAffected.AutoMin, null);
            foreach (var index in batch)
            {
                ref var item = ref items[index];
                if (!SpansTrackMatching(item, axis, axisTracks, hasAutoOrMaxContentMin))
                {
                    continue;
                }

                var axisMaxContentSize = itemSizer.MaxContentContribution(ref item, axisTracks);
                var limit = SpannedTrackLimit(item, axis, axisTracks, axisInnerNodeSize, fixedOnly: false);
                var space = axisMaxContentSize.MaybeMin(limit);
                var (rangeStart, rangeLength) = item.TrackRangeExcludingLines(axis);
                var tracks = axisTracks.Slice(rangeStart, rangeLength);

                // As for the intrinsic minimums above, scale the space beyond the spanned inflexible tracks by the
                // crossed flex factor sum, clamped at one.
                if (isFlex)
                {
                    var inflexibleSizes = InflexibleBaseSizes(tracks);
                    var scale = LayoutMath.Min(CrossedFlexFactorSum(tracks), 1f);
                    space = inflexibleSizes + LayoutMath.Max(space - inflexibleSizes, 0f) * scale;
                }

                if (space > 0f)
                {
                    // If any spanned track has a max-content min track sizing function then distribute space only to
                    // those tracks, otherwise to tracks with an auto min track sizing function (this prioritisation is
                    // not in the spec, but Chrome and Firefox do it).
                    var anyMaxContentMin = false;
                    foreach (ref readonly var track in tracks)
                    {
                        anyMaxContentMin |= hasMaxContentMin.Matches(track);
                    }

                    if (anyMaxContentMin)
                    {
                        DistributeItemSpaceToBaseSize(isFlex, space, tracks, hasMaxContentMin, TrackLimit.Infinity, IntrinsicContributionType.Maximum);
                    }
                    else
                    {
                        DistributeItemSpaceToBaseSize(isFlex, space, tracks, hasAutoMin, TrackLimit.FitContentLimitedGrowthLimit, IntrinsicContributionType.Maximum);
                    }
                }
            }

            FlushPlannedBaseSizeIncreases(axisTracks);
        }

        // In all cases, continue to increase the base size of tracks with a min track sizing function of max-content by
        // distributing extra space as needed to account for these items' max-content contributions.
        foreach (var index in batch)
        {
            ref var item = ref items[index];
            if (!SpansTrackMatching(item, axis, axisTracks, hasMaxContentMin))
            {
                continue;
            }

            var space = itemSizer.MaxContentContribution(ref item, axisTracks);
            var (rangeStart, rangeLength) = item.TrackRangeExcludingLines(axis);
            if (space > 0f)
            {
                DistributeItemSpaceToBaseSize(isFlex, space, axisTracks.Slice(rangeStart, rangeLength), hasMaxContentMin, TrackLimit.GrowthLimit, IntrinsicContributionType.Maximum);
            }
        }

        FlushPlannedBaseSizeIncreases(axisTracks);

        // 4. If at this point any track's growth limit is now less than its base size, increase its growth limit to
        // match its base size.
        foreach (ref var track in axisTracks)
        {
            if (track.GrowthLimit < track.BaseSize)
            {
                track.GrowthLimit = track.BaseSize;
            }
        }

        // A flexible track cannot also have an intrinsic max track sizing function, so these steps do not apply to it.
        if (isFlex)
        {
            return;
        }

        // 5. For intrinsic maximums: increase the growth limit of tracks with an intrinsic max track sizing function by
        // distributing extra space as needed to account for these items' min-content contributions.
        var hasIntrinsicMax = new TrackPredicate(TrackAffected.IntrinsicMax, axisInnerNodeSize);
        foreach (var index in batch)
        {
            ref var item = ref items[index];
            if (!SpansTrackMatching(item, axis, axisTracks, hasIntrinsicMax))
            {
                continue;
            }

            var space = itemSizer.MinContentContribution(ref item, axisTracks);
            var (rangeStart, rangeLength) = item.TrackRangeExcludingLines(axis);
            if (space > 0f)
            {
                DistributeItemSpaceToGrowthLimit(space, axisTracks.Slice(rangeStart, rangeLength), hasIntrinsicMax);
            }
        }

        // Mark any tracks whose growth limit changed from infinite to finite in this step as infinitely growable for the
        // next step.
        FlushPlannedGrowthLimitIncreases(axisTracks, true);

        // 6. For max-content maximums: lastly increase the growth limit of tracks with a max-content max track sizing
        // function by distributing extra space as needed to account for these items' max-content contributions, limiting
        // the growth of fit-content() tracks by their argument.
        var hasMaxContentMax = new TrackPredicate(TrackAffected.MaxContentMax, axisInnerNodeSize);
        foreach (var index in batch)
        {
            ref var item = ref items[index];
            if (!SpansTrackMatching(item, axis, axisTracks, hasMaxContentMax))
            {
                continue;
            }

            var space = itemSizer.MaxContentContribution(ref item, axisTracks);
            var (rangeStart, rangeLength) = item.TrackRangeExcludingLines(axis);
            if (space > 0f)
            {
                DistributeItemSpaceToGrowthLimit(space, axisTracks.Slice(rangeStart, rangeLength), hasMaxContentMax);
            }
        }

        FlushPlannedGrowthLimitIncreases(axisTracks, false);
    }

    private static bool SpansTrackMatching(in GridItem item, AbstractAxis axis, ReadOnlySpan<GridTrack> axisTracks, TrackPredicate predicate)
    {
        var (start, length) = item.TrackRangeExcludingLines(axis);
        foreach (ref readonly var track in axisTracks.Slice(start, length))
        {
            if (predicate.Matches(track))
            {
                return true;
            }
        }

        return false;
    }

    private static float InflexibleBaseSizes(ReadOnlySpan<GridTrack> tracks)
    {
        var sum = 0f;
        foreach (ref readonly var track in tracks)
        {
            if (!track.IsFlexible)
            {
                sum += track.BaseSize;
            }
        }

        return sum;
    }

    private static float CrossedFlexFactorSum(ReadOnlySpan<GridTrack> tracks)
    {
        var sum = 0f;
        foreach (ref readonly var track in tracks)
        {
            if (track.IsFlexible)
            {
                sum += track.FlexFactor;
            }
        }

        return sum;
    }

    private enum IntrinsicContributionType : byte
    {
        Minimum,
        Maximum,
    }

    /// <summary>Which tracks a distribution step affects (the closures of track_sizing.rs).</summary>
    private enum TrackAffected : byte
    {
        All,
        /// <summary>The min track sizing function has no definite value (it is intrinsic).</summary>
        IntrinsicMin,
        MinOrMaxContentMin,
        MaxContentMin,
        /// <summary>An auto min track sizing function, unless the max is min-content.</summary>
        AutoMin,
        AutoOrMaxContentMin,
        /// <summary>The max track sizing function has no definite value.</summary>
        IntrinsicMax,
        /// <summary>A max-content-like max (or a percentage one while the container size is indefinite).</summary>
        MaxContentMax,
    }

    /// <summary>A further filter of the tracks receiving space beyond their limits.</summary>
    private enum TrackExtraFilter : byte
    {
        None,
        IntrinsicMax,
        MaxOrFitContentMax,
    }

    private readonly record struct TrackPredicate(
        TrackAffected Kind,
        float? AxisInnerNodeSize,
        bool RequireFlexible = false,
        bool RequireGrowable = false,
        TrackExtraFilter Extra = TrackExtraFilter.None)
    {
        public bool Matches(in GridTrack track)
        {
            var matches = Kind switch
            {
                TrackAffected.All => true,
                TrackAffected.IntrinsicMin => track.MinTrackSizingFunction.DefiniteValue(AxisInnerNodeSize) is null,
                TrackAffected.MinOrMaxContentMin => track.MinTrackSizingFunction.IsMinOrMaxContent,
                TrackAffected.MaxContentMin => track.MinTrackSizingFunction.IsMaxContent,
                TrackAffected.AutoMin => track.MinTrackSizingFunction.IsAuto && !track.MaxTrackSizingFunction.IsMinContent,
                TrackAffected.AutoOrMaxContentMin => (track.MinTrackSizingFunction.IsAuto && !track.MaxTrackSizingFunction.IsMinContent)
                    || track.MinTrackSizingFunction.IsMaxContent,
                TrackAffected.IntrinsicMax => !track.MaxTrackSizingFunction.HasDefiniteValue(AxisInnerNodeSize),
                TrackAffected.MaxContentMax => track.MaxTrackSizingFunction.IsMaxContentAlike
                    || (track.MaxTrackSizingFunction.UsesPercentage && AxisInnerNodeSize is null),
                _ => throw new InvalidOperationException("invalid track predicate"),
            };
            if (RequireFlexible)
            {
                matches = track.IsFlexible && matches;
            }

            if (RequireGrowable)
            {
                matches &= track.InfinitelyGrowable || track.GrowthLimit == float.PositiveInfinity;
            }

            return Extra switch
            {
                TrackExtraFilter.None => matches,
                TrackExtraFilter.IntrinsicMax => matches && track.MaxTrackSizingFunction.IsIntrinsic,
                TrackExtraFilter.MaxOrFitContentMax => matches && track.MaxTrackSizingFunction.IsMaxOrFitContent,
                _ => throw new InvalidOperationException("invalid track filter"),
            };
        }
    }

    private enum TrackLimit : byte
    {
        GrowthLimit,
        FitContentLimitedGrowthLimit,
        Infinity,
        FitContentLimit,
    }

    private static float LimitOf(in GridTrack track, TrackLimit limit) => limit switch
    {
        TrackLimit.GrowthLimit => track.GrowthLimit,
        TrackLimit.FitContentLimitedGrowthLimit => track.FitContentLimitedGrowthLimit,
        TrackLimit.Infinity => float.PositiveInfinity,
        TrackLimit.FitContentLimit => track.FitContentLimit,
        _ => throw new ArgumentOutOfRangeException(nameof(limit)),
    };

    private enum TrackProperty : byte
    {
        BaseSize,
        GrowthLimitOrBaseSize,
    }

    private static float PropertyOf(in GridTrack track, TrackProperty property) => property switch
    {
        TrackProperty.BaseSize => track.BaseSize,
        TrackProperty.GrowthLimitOrBaseSize => track.GrowthLimit == float.PositiveInfinity ? track.BaseSize : track.GrowthLimit,
        _ => throw new ArgumentOutOfRangeException(nameof(property)),
    };

    private static float ProportionOf(in GridTrack track, bool byFlexFactor) => byFlexFactor ? track.FlexFactor : 1f;

    private static void DistributeItemSpaceToBaseSize(
        bool isFlex,
        float space,
        Span<GridTrack> tracks,
        TrackPredicate trackIsAffected,
        TrackLimit trackLimit,
        IntrinsicContributionType intrinsicContributionType)
    {
        if (isFlex)
        {
            var filter = trackIsAffected with { RequireFlexible = true };
            // If the sum of the flex factors of the affected tracks is greater than zero, distribute space according to
            // the ratios of the tracks' flex factors, otherwise equally (as Chrome does: the sum is over the affected
            // tracks only, with no blending below one).
            var flexFactorSum = 0f;
            foreach (ref readonly var track in tracks)
            {
                if (filter.Matches(track))
                {
                    flexFactorSum += track.FlexFactor;
                }
            }

            DistributeItemSpaceToBaseSizeInner(space, tracks, filter, flexFactorSum > 0f, trackLimit, intrinsicContributionType);
        }
        else
        {
            DistributeItemSpaceToBaseSizeInner(space, tracks, trackIsAffected, false, trackLimit, intrinsicContributionType);
        }
    }

    private static void DistributeItemSpaceToBaseSizeInner(
        float space,
        Span<GridTrack> tracks,
        TrackPredicate trackIsAffected,
        bool byFlexFactor,
        TrackLimit trackLimit,
        IntrinsicContributionType intrinsicContributionType)
    {
        // Skip this distribution if there is either no space to distribute or no affected tracks to distribute it to.
        var anyAffected = false;
        foreach (ref readonly var track in tracks)
        {
            if (trackIsAffected.Matches(track))
            {
                anyAffected = true;
                break;
            }
        }

        if (space == 0f || !anyAffected)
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

        // 2. Distribute space up to limits (until the space runs out or no growable track remains).
        const float Threshold = 0.000001f;
        extraSpace = DistributeSpaceUpToLimits(extraSpace, tracks, trackIsAffected, byFlexFactor, TrackProperty.BaseSize, trackLimit);

        // 3. Distribute remaining span beyond limits (if any): to affected tracks that also have an intrinsic max track
        //    sizing function (minimum and min-content contributions) or a max-content one (max-content contributions),
        //    or to all affected tracks if there are none. Growth limits are then ignored, but fit-content() arguments
        //    still cap growth.
        if (extraSpace > Threshold)
        {
            var filter = trackIsAffected with
            {
                Extra = intrinsicContributionType switch
                {
                    IntrinsicContributionType.Minimum => TrackExtraFilter.IntrinsicMax,
                    IntrinsicContributionType.Maximum => TrackExtraFilter.MaxOrFitContentMax,
                    _ => throw new ArgumentOutOfRangeException(nameof(intrinsicContributionType)),
                },
            };
            var numberOfTracks = 0;
            foreach (ref readonly var track in tracks)
            {
                if (filter.Matches(track))
                {
                    numberOfTracks++;
                }
            }

            if (numberOfTracks == 0)
            {
                filter = trackIsAffected;
            }

            DistributeSpaceUpToLimits(extraSpace, tracks, filter, byFlexFactor, TrackProperty.BaseSize, TrackLimit.FitContentLimit);
        }

        // 4. For each affected track, if the track's item-incurred increase is larger than its planned increase, set the
        //    planned increase to that value.
        foreach (ref var track in tracks)
        {
            if (track.ItemIncurredIncrease > track.BaseSizePlannedIncrease)
            {
                track.BaseSizePlannedIncrease = track.ItemIncurredIncrease;
            }

            track.ItemIncurredIncrease = 0f;
        }
    }

    private static void DistributeItemSpaceToGrowthLimit(float space, Span<GridTrack> tracks, TrackPredicate trackIsAffected)
    {
        // Skip this distribution if there is either no space to distribute or no affected tracks to distribute it to.
        var anyAffected = false;
        foreach (ref readonly var track in tracks)
        {
            if (trackIsAffected.Matches(track))
            {
                anyAffected = true;
                break;
            }
        }

        if (space == 0f || !anyAffected)
        {
            return;
        }

        // 1. Find the space to distribute.
        var trackSizes = 0f;
        foreach (ref readonly var track in tracks)
        {
            trackSizes += track.GrowthLimit == float.PositiveInfinity ? track.BaseSize : track.GrowthLimit;
        }

        var extraSpace = LayoutMath.Max(0f, space - trackSizes);

        // 2. Distribute space up to limits: the limit is the growth limit itself unless the track is infinitely
        //    growable (or its growth limit is still infinite), in which case it is the fit-content() argument or
        //    infinity. Tracks that aren't growable therefore receive no space here.
        extraSpace = DistributeSpaceUpToLimits(
            extraSpace,
            tracks,
            trackIsAffected with { RequireGrowable = true },
            false,
            TrackProperty.GrowthLimitOrBaseSize,
            TrackLimit.FitContentLimit);

        // 3. Distribute space beyond limits to all affected tracks.
        if (extraSpace > 0f)
        {
            DistributeSpaceUpToLimits(extraSpace, tracks, trackIsAffected, false, TrackProperty.GrowthLimitOrBaseSize, TrackLimit.FitContentLimit);
        }

        // 4. For each affected track, if the track's item-incurred increase is larger than its planned increase, set the
        //    planned increase to that value.
        foreach (ref var track in tracks)
        {
            if (track.ItemIncurredIncrease > track.GrowthLimitPlannedIncrease)
            {
                track.GrowthLimitPlannedIncrease = track.ItemIncurredIncrease;
            }

            track.ItemIncurredIncrease = 0f;
        }
    }

    private static void MaximiseTracks(Span<GridTrack> axisTracks, AvailableSpace axisAvailableGridSpace)
    {
        var usedSpace = 0f;
        foreach (ref readonly var track in axisTracks)
        {
            usedSpace += track.BaseSize;
        }

        var freeSpace = ComputeFreeSpace(axisAvailableGridSpace, usedSpace);
        if (freeSpace == float.PositiveInfinity)
        {
            foreach (ref var track in axisTracks)
            {
                track.BaseSize = track.GrowthLimit;
            }
        }
        else if (freeSpace > 0f)
        {
            DistributeSpaceUpToLimits(freeSpace, axisTracks, new TrackPredicate(TrackAffected.All, null), false, TrackProperty.BaseSize, TrackLimit.FitContentLimitedGrowthLimit);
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
        _ => throw new ArgumentOutOfRangeException(nameof(space)),
    };

    private void ExpandFlexibleTracks(
        AbstractAxis axis,
        Span<GridTrack> axisTracks,
        ReadOnlySpan<GridTrack> otherAxisTracks,
        Span<GridItem> items,
        float? axisMinSize,
        float? axisMaxSize,
        AvailableSpace axisAvailableSpaceForExpansion,
        Size<float?> innerNodeSize,
        TrackEstimate estimate)
    {
        var itemSizer = new IntrinsicSizeMeasurer(this, otherAxisTracks, estimate, axis, innerNodeSize);

        // First, find the grid's used flex fraction.
        float flexFraction;
        switch (axisAvailableSpaceForExpansion.Kind)
        {
            // If the free space is zero the used flex fraction is zero; if it is a definite length, it is the size of an
            // fr using all of the grid tracks and a space to fill of the available grid space.
            case AvailableSpaceKind.Definite:
            {
                var availableSpace = axisAvailableSpaceForExpansion.Value;
                var usedSpace = 0f;
                foreach (ref readonly var track in axisTracks)
                {
                    usedSpace += track.BaseSize;
                }

                flexFraction = availableSpace - usedSpace <= 0f ? 0f : FindSizeOfFr(axisTracks, availableSpace);
                break;
            }

            // Under a min-content constraint the used flex fraction is zero.
            case AvailableSpaceKind.MinContent:
                flexFraction = 0f;
                break;

            // Otherwise, if the free space is an indefinite length, the used flex fraction is the maximum of:
            case AvailableSpaceKind.MaxContent:
            {
                // For each flexible track, if the flexible track's flex factor is greater than one, the result of
                // dividing the track's base size by its flex factor; otherwise, the track's base size.
                float? trackMax = null;
                foreach (ref readonly var track in axisTracks)
                {
                    if (track.MaxTrackSizingFunction.IsFr)
                    {
                        var flexFactor = track.FlexFactor;
                        var value = flexFactor > 1f ? track.BaseSize / flexFactor : track.BaseSize;
                        if (trackMax is not { } m || TotalCmp(value, m) >= 0)
                        {
                            trackMax = value;
                        }
                    }
                }

                // For each grid item that crosses a flexible track, the result of finding the size of an fr using all the
                // grid tracks that the item crosses and a space to fill of the item's max-content contribution.
                float? itemMax = null;
                for (var i = 0; i < items.Length; i++)
                {
                    ref var item = ref items[i];
                    if (!item.CrossesFlexibleTrack(axis))
                    {
                        continue;
                    }

                    var maxContentContribution = itemSizer.MaxContentContribution(ref item, axisTracks);
                    var (start, length) = item.TrackRangeExcludingLines(axis);
                    var value = FindSizeOfFr(axisTracks.Slice(start, length), maxContentContribution);
                    if (itemMax is not { } m || TotalCmp(value, m) >= 0)
                    {
                        itemMax = value;
                    }
                }

                flexFraction = LayoutMath.Max(trackMax ?? 0f, itemMax ?? 0f);

                // If using this flex fraction would cause the grid to be smaller than the grid container's min size (or
                // larger than its max size), redo this step with the free space definite and equal to the inner size at
                // that min (max) size. The min size takes precedence over the max size.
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

        // For each flexible track, if the product of the used flex fraction and the track's flex factor is greater
        // than the track's base size, set its base size to that product.
        foreach (ref var track in axisTracks)
        {
            if (track.MaxTrackSizingFunction.IsFr)
            {
                track.BaseSize = LayoutMath.Max(track.BaseSize, track.MaxTrackSizingFunction.Value * flexFraction);
            }
        }
    }

    private static float FindSizeOfFr(ReadOnlySpan<GridTrack> tracks, float spaceToFill)
    {
        // Handle the trivial case where there is no space to fill (otherwise the loop below would not terminate).
        if (spaceToFill == 0f)
        {
            return 0f;
        }

        // If the product of the hypothetical fr size and any flexible track's flex factor is less than the track's base
        // size, restart treating all such tracks as inflexible. Every restart treats at least one more track as
        // inflexible, so a valid size is found within tracks.Length + 1 iterations (bounded for non-finite inputs).
        var hypotheticalFrSize = float.PositiveInfinity;
        var maxIterations = tracks.Length + 1;
        for (var iteration = 0; iteration < maxIterations; iteration++)
        {
            // Leftover space is the space to fill minus the base sizes of the non-flexible grid tracks; the flex
            // factor sum is that of the flexible tracks, floored at 1.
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

            var valid = true;
            foreach (ref readonly var track in tracks)
            {
                if (track.MaxTrackSizingFunction.IsFr)
                {
                    var trackFlexFactor = track.MaxTrackSizingFunction.Value;
                    if (!(trackFlexFactor * hypotheticalFrSize >= track.BaseSize || trackFlexFactor * previousIterHypotheticalFrSize < track.BaseSize))
                    {
                        valid = false;
                        break;
                    }
                }
            }

            if (valid)
            {
                break;
            }
        }

        return hypotheticalFrSize;
    }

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

        // If the free space is indefinite but the grid container has a definite min size, use it instead.
        var freeSpace = axisAvailableSpaceForExpansion.IsDefinite
            ? ComputeFreeSpace(axisAvailableSpaceForExpansion, usedSpace)
            : axisMinSize is { } minSize ? minSize - usedSpace : 0f;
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

    private static float DistributeSpaceUpToLimits(
        float spaceToDistribute,
        Span<GridTrack> tracks,
        TrackPredicate trackIsAffected,
        bool byFlexFactor,
        TrackProperty trackAffectedProperty,
        TrackLimit trackLimit)
    {
        const float Threshold = 0.01f;

        // Each iteration freezes at least one track at its limit, so the loop completes within tracks.Length + 1
        // iterations (bounded for non-finite inputs).
        var maxIterations = tracks.Length + 1;
        for (var iteration = 0; iteration < maxIterations; iteration++)
        {
            if (spaceToDistribute <= Threshold)
            {
                break;
            }

            var proportionSum = 0f;
            float? minIncreaseLimit = null;
            foreach (ref readonly var track in tracks)
            {
                var limit = LimitOf(track, trackLimit);
                var property = PropertyOf(track, trackAffectedProperty);
                if (property + track.ItemIncurredIncrease < limit && trackIsAffected.Matches(track))
                {
                    var proportion = ProportionOf(track, byFlexFactor);
                    proportionSum += proportion;
                    var increaseLimit = (limit - property - track.ItemIncurredIncrease) / proportion;
                    if (minIncreaseLimit is not { } m || TotalCmp(increaseLimit, m) < 0)
                    {
                        minIncreaseLimit = increaseLimit;
                    }
                }
            }

            if (proportionSum == 0f)
            {
                break;
            }

            // Compute the item-incurred increase for this iteration.
            var iterationItemIncurredIncrease = LayoutMath.Min(minIncreaseLimit!.Value, spaceToDistribute / proportionSum);
            foreach (ref var track in tracks)
            {
                if (!trackIsAffected.Matches(track))
                {
                    continue;
                }

                var increase = iterationItemIncurredIncrease * ProportionOf(track, byFlexFactor);
                if (increase > 0f
                    && PropertyOf(track, trackAffectedProperty) + track.ItemIncurredIncrease + increase <= LimitOf(track, trackLimit) + Threshold)
                {
                    track.ItemIncurredIncrease += increase;
                    spaceToDistribute -= increase;
                }
            }
        }

        return spaceToDistribute;
    }
}
