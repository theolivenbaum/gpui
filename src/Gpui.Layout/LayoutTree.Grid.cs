using System.Buffers;

namespace Gpui.Layout;

// Port of taffy/src/compute/grid/mod.rs and alignment.rs (Taffy 0.9.2): a partial implementation of CSS Grid
// Level 1 (https://www.w3.org/TR/css-grid-1) without named lines, grid areas or subgrid.
public sealed partial class LayoutTree
{
    /// <summary>
    /// Grid layout: resolve the explicit grid, place items (which resolves the implicit grid), size the tracks,
    /// then align the tracks and position the items. Port of <c>compute_grid_layout</c>.
    /// </summary>
    private LayoutOutput ComputeGridLayout(NodeId node, in LayoutInput inputs)
    {
        var knownDimensions = inputs.KnownDimensions;
        var parentSize = inputs.ParentSize;
        var availableSpace = inputs.AvailableSpace;
        var runMode = inputs.RunMode;

        ref readonly var style = ref StyleOf(node);

        // 1. Compute the available grid space (https://www.w3.org/TR/css-grid-1/#available-grid-space).
        var aspectRatio = style.AspectRatio;
        var padding = style.Padding.ResolveOrZero(parentSize.Width);
        var border = style.Border.ResolveOrZero(parentSize.Width);
        var paddingBorder = padding.Add(border);
        var paddingBorderSize = paddingBorder.SumAxes();
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;

        var minSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var maxSize = style.MaxSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var preferredSize = inputs.SizingMode == SizingMode.InherentSize
            ? style.Size.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment)
            : default;

        // Scrollbar gutters are reserved for overflow: scroll. A node that scrolls vertically reserves horizontal space.
        var scrollbarGutter = LayoutMath.ScrollbarGutter(style);
        var contentBoxInset = paddingBorder with
        {
            Right = paddingBorder.Right + scrollbarGutter.X,
            Bottom = paddingBorder.Bottom + scrollbarGutter.Y,
        };

        var alignContent = style.AlignContent ?? AlignContent.Stretch;
        var justifyContent = style.JustifyContent?.ToAlignContent() ?? AlignContent.Stretch;
        var alignItems = style.AlignItems;
        var justifyItems = style.JustifyItems;

        var knownOrPreferred = knownDimensions.Or(preferredSize);
        var constrainedAvailableSpace = new Size<AvailableSpace>(
            (knownOrPreferred.Width is { } kw ? AvailableSpace.Definite(kw) : availableSpace.Width)
                .MaybeClamp(minSize.Width, maxSize.Width)
                .MaybeMax(paddingBorderSize.Width),
            (knownOrPreferred.Height is { } kh ? AvailableSpace.Definite(kh) : availableSpace.Height)
                .MaybeClamp(minSize.Height, maxSize.Height)
                .MaybeMax(paddingBorderSize.Height));

        var availableGridSpace = new Size<AvailableSpace>(
            constrainedAvailableSpace.Width.MaybeSub(contentBoxInset.HorizontalSum()),
            constrainedAvailableSpace.Height.MaybeSub(contentBoxInset.VerticalSum()));

        var outerNodeSize = knownOrPreferred.MaybeClamp(minSize, maxSize).MaybeMax(paddingBorderSize);
        var innerNodeSize = new Size<float?>(
            outerNodeSize.Width - contentBoxInset.HorizontalSum(),
            outerNodeSize.Height - contentBoxInset.VerticalSum());

        if (runMode == RunMode.ComputeSize && outerNodeSize.Width is { } ow && outerNodeSize.Height is { } oh)
        {
            return LayoutOutput.FromOuterSize(new Size<float>(ow, oh));
        }

        // 2. Resolve the explicit grid.

        // Like the inner size, but falling back to a definite max or min size.
        var autoFitContainerSize = outerNodeSize
            .Or(maxSize)
            .Or(minSize)
            .MaybeClamp(minSize, maxSize)
            .MaybeMax(paddingBorderSize)
            .MaybeSub(contentBoxInset.SumAxes());

        // With a definite size or max size, repeat as often as fits; otherwise (min size) as often as needed to fill.
        var outerOrMax = outerNodeSize.Or(maxSize);
        var colStrategy = outerOrMax.Width.HasValue ? AutoRepeatStrategy.MaxRepetitionsThatDoNotOverflow : AutoRepeatStrategy.MinRepetitionsThatDoOverflow;
        var rowStrategy = outerOrMax.Height.HasValue ? AutoRepeatStrategy.MaxRepetitionsThatDoNotOverflow : AutoRepeatStrategy.MinRepetitionsThatDoOverflow;

        var (_, explicitColCount) = ComputeExplicitGridSizeInAxis(style, autoFitContainerSize.Width, colStrategy, AbsoluteAxis.Horizontal);
        var (_, explicitRowCount) = ComputeExplicitGridSizeInAxis(style, autoFitContainerSize.Height, rowStrategy, AbsoluteAxis.Vertical);

        // 3. Implicit grid: estimate the track counts.
        var (estColCounts, estRowCounts) = ComputeGridSizeEstimate(node, explicitColCount, explicitRowCount);

        // 4. Grid item placement.
        var childCount = ChildCountOf(node);
        var itemArray = ArrayPool<GridItem>.Shared.Rent(Math.Max(childCount, 1));
        var matrix = new CellOccupancyMatrix(estColCounts, estRowCounts);
        GridTrack[]? columnArray = null;
        GridTrack[]? rowArray = null;
        try
        {
            var itemCount = PlaceGridItems(
                node,
                ref matrix,
                itemArray,
                style.GridAutoFlow,
                alignItems ?? AlignItems.Stretch,
                justifyItems ?? AlignItems.Stretch);
            var items = itemArray.AsSpan(0, itemCount);

            // Auto-placement can add tracks.
            var finalColCounts = matrix.TrackCounts(AbsoluteAxis.Horizontal);
            var finalRowCounts = matrix.TrackCounts(AbsoluteAxis.Vertical);

            // 5. Initialize the (explicit and implicit) tracks and gutters.
            columnArray = ArrayPool<GridTrack>.Shared.Rent((finalColCounts.Len * 2) + 1);
            rowArray = ArrayPool<GridTrack>.Shared.Rent((finalRowCounts.Len * 2) + 1);
            var columns = columnArray.AsSpan(0, InitializeGridTracks(columnArray, finalColCounts, style, AbsoluteAxis.Horizontal, matrix));
            var rows = rowArray.AsSpan(0, InitializeGridTracks(rowArray, finalRowCounts, style, AbsoluteAxis.Vertical, matrix));

            // 6. Track sizing.
            ResolveItemTrackIndexes(items, finalColCounts, finalRowCounts);
            DetermineIfItemCrossesFlexibleOrIntrinsicTracks(items, columns, rows);

            var hasBaselineAlignedItem = false;
            foreach (ref readonly var item in items)
            {
                hasBaselineAlignedItem |= item.AlignSelf == AlignSelf.Baseline;
            }

            // Inline axis.
            TrackSizingAlgorithm(
                AbstractAxis.Inline,
                minSize.Width,
                maxSize.Width,
                justifyContent,
                alignContent,
                availableGridSpace,
                innerNodeSize,
                columns,
                rows,
                items,
                TrackSizeEstimate.MaxTrackDefiniteValue,
                hasBaselineAlignedItem);
            var initialColumnSum = SumBaseSizes(columns);
            innerNodeSize = innerNodeSize with { Width = innerNodeSize.Width ?? initialColumnSum };

            foreach (ref var item in items)
            {
                item.AvailableSpaceCache = null;
            }

            // Block axis.
            // TODO (as Taffy): baseline alignment in the vertical axis.
            TrackSizingAlgorithm(
                AbstractAxis.Block,
                minSize.Height,
                maxSize.Height,
                alignContent,
                justifyContent,
                availableGridSpace,
                innerNodeSize,
                rows,
                columns,
                items,
                TrackSizeEstimate.BaseSize,
                false);
            var initialRowSum = SumBaseSizes(rows);
            innerNodeSize = innerNodeSize with { Height = innerNodeSize.Height ?? initialRowSum };

            // 6. Compute the container size.
            var resolvedStyleSize = knownDimensions.Or(preferredSize);
            var containerBorderBox = new Size<float>(
                LayoutMath.Max(
                    (resolvedStyleSize.Width ?? (initialColumnSum + contentBoxInset.HorizontalSum())).MaybeClamp(minSize.Width, maxSize.Width),
                    paddingBorderSize.Width),
                LayoutMath.Max(
                    (resolvedStyleSize.Height ?? (initialRowSum + contentBoxInset.VerticalSum())).MaybeClamp(minSize.Height, maxSize.Height),
                    paddingBorderSize.Height));
            var containerContentBox = new Size<float>(
                LayoutMath.Max(0f, containerBorderBox.Width - contentBoxInset.HorizontalSum()),
                LayoutMath.Max(0f, containerBorderBox.Height - contentBoxInset.VerticalSum()));

            if (runMode == RunMode.ComputeSize)
            {
                return LayoutOutput.FromOuterSize(containerBorderBox);
            }

            // 7. Resolve percentage track base sizes. With an indefinite container these resolved to zero when the
            // tracks were initialized, so re-resolve them against the content-sized content box.
            if (!availableGridSpace.Width.IsDefinite)
            {
                foreach (ref var column in columns)
                {
                    var min = column.MinTrackSizingFunction.ResolvedPercentageSize(containerContentBox.Width);
                    var max = column.MaxTrackSizingFunction.ResolvedPercentageSize(containerContentBox.Width);
                    column.BaseSize = column.BaseSize.MaybeClamp(min, max);
                }
            }

            if (!availableGridSpace.Height.IsDefinite)
            {
                foreach (ref var row in rows)
                {
                    var min = row.MinTrackSizingFunction.ResolvedPercentageSize(containerContentBox.Height);
                    var max = row.MaxTrackSizingFunction.ResolvedPercentageSize(containerContentBox.Height);
                    row.BaseSize = row.BaseSize.MaybeClamp(min, max);
                }
            }

            // Column sizing runs again (once) when the container width was indefinite and some column uses a
            // percentage, or when the min-content contribution of an item crossing an intrinsic column changed.
            var hasPercentageColumn = false;
            foreach (ref readonly var column in columns)
            {
                hasPercentageColumn |= column.UsesPercentage;
            }

            var rerunColumnSizing = !availableSpace.Width.IsDefinite && hasPercentageColumn;
            if (!rerunColumnSizing)
            {
                rerunColumnSizing = MinContentContributionChanged(items, AbstractAxis.Inline, rows, innerNodeSize);
            }
            else
            {
                foreach (ref var item in items)
                {
                    item.AvailableSpaceCache = null;
                    item.MinContentContributionCache = item.MinContentContributionCache with { Width = null };
                    item.MaxContentContributionCache = item.MaxContentContributionCache with { Width = null };
                    item.MinimumContributionCache = item.MinimumContributionCache with { Width = null };
                }
            }

            if (rerunColumnSizing)
            {
                TrackSizingAlgorithm(
                    AbstractAxis.Inline,
                    minSize.Width,
                    maxSize.Width,
                    justifyContent,
                    alignContent,
                    availableGridSpace,
                    innerNodeSize,
                    columns,
                    rows,
                    items,
                    TrackSizeEstimate.BaseSize,
                    hasBaselineAlignedItem);

                var hasPercentageRow = false;
                foreach (ref readonly var row in rows)
                {
                    hasPercentageRow |= row.UsesPercentage;
                }

                var rerunRowSizing = !availableSpace.Height.IsDefinite && hasPercentageRow;
                if (!rerunRowSizing)
                {
                    rerunRowSizing = MinContentContributionChanged(items, AbstractAxis.Block, columns, innerNodeSize);
                }
                else
                {
                    foreach (ref var item in items)
                    {
                        item.AvailableSpaceCache = null;
                        item.MinContentContributionCache = item.MinContentContributionCache with { Height = null };
                        item.MaxContentContributionCache = item.MaxContentContributionCache with { Height = null };
                        item.MinimumContributionCache = item.MinimumContributionCache with { Height = null };
                    }
                }

                if (rerunRowSizing)
                {
                    TrackSizingAlgorithm(
                        AbstractAxis.Block,
                        minSize.Height,
                        maxSize.Height,
                        alignContent,
                        justifyContent,
                        availableGridSpace,
                        innerNodeSize,
                        rows,
                        columns,
                        items,
                        TrackSizeEstimate.BaseSize,
                        false);
                }
            }

            // 8. Track alignment.
            AlignTracks(containerContentBox.Width, new Line<float>(padding.Left, padding.Right), new Line<float>(border.Left, border.Right), columns, justifyContent);
            AlignTracks(containerContentBox.Height, new Line<float>(padding.Top, padding.Bottom), new Line<float>(border.Top, border.Bottom), rows, alignContent);

            // 9. Size, align and position the grid items.
            var itemContentSizeContribution = default(Size<float>);

            // Back to source order, to match items up with their styles.
            StableSort(items, default(BySourceOrder));

            for (var index = 0; index < items.Length; index++)
            {
                ref var item = ref items[index];
                var gridArea = new Rect<float>(
                    columns[item.ColumnIndexes.Start + 1].Offset,
                    columns[item.ColumnIndexes.End].Offset,
                    rows[item.RowIndexes.Start + 1].Offset,
                    rows[item.RowIndexes.End].Offset);
                var (contribution, yPosition, height) = AlignAndPositionGridItem(item.Node, index, gridArea, justifyItems, alignItems, item.BaselineShim);
                item.YPosition = yPosition;
                item.Height = height;
                itemContentSizeContribution = itemContentSizeContribution.F32Max(contribution);
            }

            // Position hidden and absolutely positioned children.
            var order = items.Length;
            for (var index = 0; index < childCount; index++)
            {
                var child = ChildAt(node, index);
                ref readonly var childStyle = ref StyleOf(child);

                if (childStyle.Display == Display.None)
                {
                    SetUnroundedLayout(child, NodeLayout.WithOrder(order));
                    PerformChildLayout(child, default, default, LayoutSize.MaxContent, SizingMode.InherentSize, default);
                    order++;
                    continue;
                }

                if (childStyle.Position != Position.Absolute)
                {
                    continue;
                }

                // Indexes into the track vectors, or null for auto (and spans that can't be resolved).
                var colLines = childStyle.GridColumn.IntoOriginZero(finalColCounts.Explicit).ResolveAbsolutelyPositionedGridTracks();
                var rowLines = childStyle.GridRow.IntoOriginZero(finalRowCounts.Explicit).ResolveAbsolutelyPositionedGridTracks();
                var colStart = colLines.Start?.TryIntoTrackVecIndex(finalColCounts);
                var colEnd = colLines.End?.TryIntoTrackVecIndex(finalColCounts);
                var rowStart = rowLines.Start?.TryIntoTrackVecIndex(finalRowCounts);
                var rowEnd = rowLines.End?.TryIntoTrackVecIndex(finalRowCounts);

                var gridArea = new Rect<float>(
                    colStart is { } cs ? columns[cs].Offset : border.Left,
                    colEnd is { } ce ? columns[ce].Offset : containerBorderBox.Width - border.Right - scrollbarGutter.X,
                    rowStart is { } rs ? rows[rs].Offset : border.Top,
                    rowEnd is { } re ? rows[re].Offset : containerBorderBox.Height - border.Bottom - scrollbarGutter.Y);

                // TODO (as Taffy): baseline alignment for absolutely positioned items.
                var (contribution, _, _) = AlignAndPositionGridItem(child, order, gridArea, justifyItems, alignItems, 0f);
                itemContentSizeContribution = itemContentSizeContribution.F32Max(contribution);
                order++;
            }

            // Without items there is no baseline.
            if (items.IsEmpty)
            {
                return LayoutOutput.FromOuterSize(containerBorderBox);
            }

            // The container's first baseline: the first baseline-aligned item of the first row with items, or else
            // that row's first item.
            StableSort(items, default(ByRowIndexStart));
            var firstRow = items[0].RowIndexes.Start;
            var firstRowLength = 1;
            while (firstRowLength < items.Length && items[firstRowLength].RowIndexes.Start == firstRow)
            {
                firstRowLength++;
            }

            var baselineItemIndex = 0;
            for (var i = 0; i < firstRowLength; i++)
            {
                if (items[i].AlignSelf == AlignSelf.Baseline)
                {
                    baselineItemIndex = i;
                    break;
                }
            }

            ref readonly var baselineItem = ref items[baselineItemIndex];
            var gridContainerBaseline = baselineItem.YPosition + (baselineItem.Baseline ?? baselineItem.Height);

            return LayoutOutput.FromSizesAndBaselines(
                containerBorderBox,
                itemContentSizeContribution,
                new Point<float?>(null, gridContainerBaseline));
        }
        finally
        {
            matrix.Dispose();
            ArrayPool<GridItem>.Shared.Return(itemArray);
            if (columnArray is not null)
            {
                ArrayPool<GridTrack>.Shared.Return(columnArray);
            }

            if (rowArray is not null)
            {
                ArrayPool<GridTrack>.Shared.Return(rowArray);
            }
        }
    }

    private static float SumBaseSizes(ReadOnlySpan<GridTrack> tracks)
    {
        var sum = 0f;
        foreach (ref readonly var track in tracks)
        {
            sum += track.BaseSize;
        }

        return sum;
    }

    /// <summary>
    /// Recomputes the min-content contributions in <paramref name="axis"/> of items crossing an intrinsic column
    /// and reports whether any changed, refreshing the caches. Stops at the first change, as Taffy's <c>any</c>.
    /// </summary>
    private bool MinContentContributionChanged(Span<GridItem> items, AbstractAxis axis, ReadOnlySpan<GridTrack> otherAxisTracks, Size<float?> innerNodeSize)
    {
        foreach (ref var item in items)
        {
            // QUIRK (as Taffy): both passes filter on crossing an intrinsic *column*.
            if (!item.CrossesIntrinsicColumn)
            {
                continue;
            }

            var available = ItemAvailableSpace(item, axis, otherAxisTracks, innerNodeSize.Get(axis.Other()), TrackSizeEstimate.BaseSize);
            var newMinContentContribution = ItemMinContentContribution(item, axis, available, innerNodeSize);
            var hasChanged = item.MinContentContributionCache.Get(axis) != newMinContentContribution;

            item.AvailableSpaceCache = available;
            item.MinContentContributionCache = item.MinContentContributionCache.With(axis, newMinContentContribution);
            item.MaxContentContributionCache = item.MaxContentContributionCache.With(axis, null);
            item.MinimumContributionCache = item.MinimumContributionCache.With(axis, null);

            if (hasChanged)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Aligns the tracks within the container per align-content (rows) or justify-content (columns).
    /// Port of <c>align_tracks</c>.
    /// </summary>
    private static void AlignTracks(float gridContainerContentBoxSize, Line<float> padding, Line<float> border, Span<GridTrack> tracks, AlignContent trackAlignmentStyle)
    {
        var usedSize = SumBaseSizes(tracks);
        var freeSpace = gridContainerContentBoxSize - usedSize;
        var origin = padding.Start + border.Start;

        // Count the non-collapsed tracks (not gutters).
        var numTracks = 0;
        for (var i = 1; i < tracks.Length; i += 2)
        {
            if (!tracks[i].IsCollapsed)
            {
                numTracks++;
            }
        }

        // Gaps are tracks in grid layout, so no gap is applied here; grid layout is never reversed.
        // TODO (as Taffy): safe alignment.
        var trackAlignment = ApplyAlignmentFallback(freeSpace, numTracks, trackAlignmentStyle, false);

        var totalOffset = origin;
        for (var i = 0; i < tracks.Length; i++)
        {
            ref var track = ref tracks[i];

            // Even indices are gutters; the first track is index 1.
            var isGutter = i % 2 == 0;
            var offset = isGutter ? 0f : ComputeAlignmentOffset(freeSpace, numTracks, 0f, trackAlignment, false, i == 1);
            track.Offset = totalOffset + offset;
            totalOffset = totalOffset + offset + track.BaseSize;
        }
    }

    /// <summary>
    /// Sizes and aligns a grid item (or absolutely positioned child) within its grid area and records its layout.
    /// Returns its content size contribution, y position and height. Port of <c>align_and_position_item</c>.
    /// </summary>
    private (Size<float> Contribution, float Y, float Height) AlignAndPositionGridItem(
        NodeId node, int order, Rect<float> gridArea, AlignItems? containerJustifyItems, AlignItems? containerAlignItems, float baselineShim)
    {
        var gridAreaSize = new Size<float>(gridArea.Right - gridArea.Left, gridArea.Bottom - gridArea.Top);

        ref readonly var style = ref StyleOf(node);

        var overflow = style.Overflow;
        var scrollbarWidth = style.ScrollbarWidth;
        var aspectRatio = style.AspectRatio;
        var justifySelf = style.JustifySelf;
        var alignSelf = style.AlignSelf;

        var position = style.Position;
        var insetHorizontal = new Line<float?>(style.Inset.Left.ResolveToOption(gridAreaSize.Width), style.Inset.Right.ResolveToOption(gridAreaSize.Width));
        var insetVertical = new Line<float?>(style.Inset.Top.ResolveToOption(gridAreaSize.Height), style.Inset.Bottom.ResolveToOption(gridAreaSize.Height));
        var padding = style.Padding.ResolveOrZero(gridAreaSize.Width);
        var border = style.Border.ResolveOrZero(gridAreaSize.Width);
        var paddingBorderSize = padding.Add(border).SumAxes();
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;

        var gridAreaSizeOption = gridAreaSize.ToOptions();
        var inherentSize = style.Size.MaybeResolve(gridAreaSizeOption).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var minSize = style.MinSize.MaybeResolve(gridAreaSizeOption)
            .MaybeAdd(boxSizingAdjustment)
            .Or(paddingBorderSize.ToOptions())
            .MaybeMax(paddingBorderSize)
            .MaybeApplyAspectRatio(aspectRatio);
        var maxSize = style.MaxSize.MaybeResolve(gridAreaSizeOption).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);

        // Default alignment when neither the item nor the container sets one: stretch, unless the item has a size
        // (or, vertically, an aspect ratio, in which case the width stretches and the height follows).
        var horizontalAlignment = justifySelf
            ?? containerJustifyItems?.ToAlignSelf()
            ?? (inherentSize.Width.HasValue ? AlignSelf.Start : AlignSelf.Stretch);
        var verticalAlignment = alignSelf
            ?? containerAlignItems?.ToAlignSelf()
            ?? (inherentSize.Height.HasValue || aspectRatio.HasValue ? AlignSelf.Start : AlignSelf.Stretch);

        // Per the spec, vertical margins also resolve against the grid area's width.
        var margin = style.Margin.ResolveToOption(gridAreaSize.Width);

        var gridAreaMinusItemMarginsSize = new Size<float>(
            gridAreaSize.Width.MaybeSub(margin.Left).MaybeSub(margin.Right),
            gridAreaSize.Height.MaybeSub(margin.Top).MaybeSub(margin.Bottom) - baselineShim);

        // An absolutely positioned node without a width takes it from its left and right insets; an in-flow node
        // with stretch alignment and no auto margins stretches.
        var width = inherentSize.Width;
        if (width is null)
        {
            if (position == Position.Absolute && insetHorizontal.Start is { } left && insetHorizontal.End is { } right)
            {
                width = LayoutMath.Max(gridAreaMinusItemMarginsSize.Width - left - right, 0f);
            }
            else if (margin.Left.HasValue && margin.Right.HasValue && horizontalAlignment == AlignSelf.Stretch && position != Position.Absolute)
            {
                width = gridAreaMinusItemMarginsSize.Width;
            }
        }

        // Reapply the aspect ratio after the stretch and inset adjustments.
        var size = new Size<float?>(width, inherentSize.Height).MaybeApplyAspectRatio(aspectRatio);

        var height = size.Height;
        if (height is null)
        {
            if (position == Position.Absolute && insetVertical.Start is { } top && insetVertical.End is { } bottom)
            {
                height = LayoutMath.Max(gridAreaMinusItemMarginsSize.Height - top - bottom, 0f);
            }
            else if (margin.Top.HasValue && margin.Bottom.HasValue && verticalAlignment == AlignSelf.Stretch && position != Position.Absolute)
            {
                height = gridAreaMinusItemMarginsSize.Height;
            }
        }

        size = new Size<float?>(size.Width, height).MaybeApplyAspectRatio(aspectRatio).MaybeClamp(minSize, maxSize);

        if (position == Position.Absolute && (size.Width is null || size.Height is null))
        {
            size = MeasureChildSizeBoth(node, size, gridAreaSizeOption, gridAreaMinusItemMarginsSize.ToAvailable(), SizingMode.InherentSize, default).ToOptions();
        }

        var layoutOutput = PerformChildLayout(node, size, gridAreaSizeOption, gridAreaMinusItemMarginsSize.ToAvailable(), SizingMode.InherentSize, default);

        // Resolve the final size.
        var finalSize = size.UnwrapOr(layoutOutput.Size).MaybeClamp(minSize, maxSize);

        var (x, xMargin) = AlignGridItemWithinArea(
            new Line<float>(gridArea.Left, gridArea.Right),
            justifySelf ?? horizontalAlignment,
            finalSize.Width,
            position,
            insetHorizontal,
            new Line<float?>(margin.Left, margin.Right),
            0f);
        var (y, yMargin) = AlignGridItemWithinArea(
            new Line<float>(gridArea.Top, gridArea.Bottom),
            alignSelf ?? verticalAlignment,
            finalSize.Height,
            position,
            insetVertical,
            new Line<float?>(margin.Top, margin.Bottom),
            baselineShim);

        SetUnroundedLayout(node, new NodeLayout
        {
            Order = order,
            Location = new Point<float>(x, y),
            Size = finalSize,
            ContentSize = layoutOutput.ContentSize,
            ScrollbarSize = LayoutMath.ScrollbarSize(overflow, scrollbarWidth),
            Padding = padding,
            Border = border,
            Margin = new Rect<float>(xMargin.Start, xMargin.End, yMargin.Start, yMargin.End),
        });

        var contribution = ContentSizeContribution(new Point<float>(x, y), finalSize, layoutOutput.ContentSize, overflow);
        return (contribution, y, finalSize.Height);
    }

    /// <summary>Aligns and sizes a grid item along one axis. Port of <c>align_item_within_area</c>.</summary>
    private static (float Start, Line<float> Margin) AlignGridItemWithinArea(
        Line<float> gridArea,
        AlignSelf alignmentStyle,
        float resolvedSize,
        Position position,
        Line<float?> inset,
        Line<float?> margin,
        float baselineShim)
    {
        var nonAutoMargin = new Line<float>((margin.Start ?? 0f) + baselineShim, margin.End ?? 0f);
        var gridAreaSize = LayoutMath.Max(gridArea.End - gridArea.Start, 0f);
        var freeSpace = LayoutMath.Max(gridAreaSize - resolvedSize - (nonAutoMargin.Start + nonAutoMargin.End), 0f);

        // Auto margins share the free space.
        var autoMarginCount = (margin.Start.HasValue ? 0 : 1) + (margin.End.HasValue ? 0 : 1);
        var autoMarginSize = autoMarginCount > 0 ? freeSpace / autoMarginCount : 0f;
        var resolvedMargin = new Line<float>((margin.Start ?? autoMarginSize) + baselineShim, margin.End ?? autoMarginSize);

        var alignmentBasedOffset = alignmentStyle switch
        {
            AlignSelf.Start or AlignSelf.FlexStart => resolvedMargin.Start,
            AlignSelf.End or AlignSelf.FlexEnd => gridAreaSize - resolvedSize - resolvedMargin.End,
            AlignSelf.Center => (gridAreaSize - resolvedSize + resolvedMargin.Start - resolvedMargin.End) / 2f,
            // TODO (as Taffy): baseline alignment; treated as start for now.
            AlignSelf.Baseline => resolvedMargin.Start,
            AlignSelf.Stretch => resolvedMargin.Start,
            _ => throw new ArgumentOutOfRangeException(nameof(alignmentStyle)),
        };

        var offsetWithinArea = alignmentBasedOffset;
        if (position == Position.Absolute)
        {
            if (inset.Start is { } start)
            {
                offsetWithinArea = start + nonAutoMargin.Start;
            }
            else if (inset.End is { } end)
            {
                offsetWithinArea = gridAreaSize - end - resolvedSize - nonAutoMargin.End;
            }
        }

        var result = gridArea.Start + offsetWithinArea;
        if (position == Position.Relative)
        {
            result += inset.Start ?? (inset.End is { } e ? -e : 0f);
        }

        return (result, resolvedMargin);
    }
}
