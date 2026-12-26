using System.Buffers;

namespace Gpui.Layout;

// Port of taffy/src/compute/grid/mod.rs and grid/alignment.rs (Taffy 0.16.1): CSS Grid layout
// (https://www.w3.org/TR/css-grid-1/#layout-algorithm), without named lines, grid-template-areas, direction, sizing
// keywords, replaced elements and contain (GPUI's styles have none of them) and without detailed grid info (GPUI does
// not enable it): the grid areas of absolutely positioned children, which Taffy resolves from that info during the
// out-of-flow pass, are resolved here when the children are collected.
public sealed partial class LayoutTree
{
    private readonly CellOccupancyMatrix _cellOccupancy = new();

    private LayoutOutput ComputeGridLayout(NodeId node, in LayoutInput inputs)
    {
        ref readonly var style = ref StyleOf(node);
        var knownDimensions = inputs.KnownDimensions;
        var parentSize = inputs.ParentSize;
        var runMode = inputs.RunMode;

        // 1. Compute "available grid space" (https://www.w3.org/TR/css-grid-1/#available-grid-space).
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

        // Scrollbar gutters are reserved in the opposite axis to the one that scrolls.
        var scrollbarGutter = LayoutMath.ScrollbarGutter(style);
        var contentBoxInset = paddingBorder with
        {
            Right = paddingBorder.Right + scrollbarGutter.X,
            Bottom = paddingBorder.Bottom + scrollbarGutter.Y,
        };

        // normal behaves as stretch for grid containers' content alignment.
        var alignContent = style.AlignContent.Keyword() is var ac && ac == AlignContentKeyword.Normal ? AlignContentKeyword.Stretch : ac;
        var justifyContent = style.JustifyContent.Keyword() is var jc && jc == AlignContentKeyword.Normal ? AlignContentKeyword.Stretch : jc;
        var alignItems = style.AlignItems.Keyword();
        var justifyItems = style.JustifyItems.Keyword();

        var styleKnown = knownDimensions.Or(preferredSize);
        var constrainedAvailableSpace = new Size<AvailableSpace>(
                styleKnown.Width is { } kw ? AvailableSpace.Definite(kw) : inputs.AvailableSpace.Width,
                styleKnown.Height is { } kh ? AvailableSpace.Definite(kh) : inputs.AvailableSpace.Height);
        constrainedAvailableSpace = new Size<AvailableSpace>(
            constrainedAvailableSpace.Width.MaybeClamp(minSize.Width, maxSize.Width).MaybeMax(paddingBorderSize.Width),
            constrainedAvailableSpace.Height.MaybeClamp(minSize.Height, maxSize.Height).MaybeMax(paddingBorderSize.Height));
        var availableGridSpace = new Size<AvailableSpace>(
            constrainedAvailableSpace.Width.IsDefinite ? AvailableSpace.Definite(constrainedAvailableSpace.Width.Value - contentBoxInset.HorizontalSum()) : constrainedAvailableSpace.Width,
            constrainedAvailableSpace.Height.IsDefinite ? AvailableSpace.Definite(constrainedAvailableSpace.Height.Value - contentBoxInset.VerticalSum()) : constrainedAvailableSpace.Height);

        var outerNodeSize = styleKnown.MaybeClamp(minSize, maxSize).MaybeMax(paddingBorderSize);
        // The track sizing algorithm operates on the content box, so the (border-box) min/max sizes are converted.
        var innerMinSize = minSize.MaybeSub(contentBoxInset.SumAxes());
        var innerMaxSize = maxSize.MaybeSub(contentBoxInset.SumAxes());
        var innerNodeSize = new Size<float?>(
            outerNodeSize.Width - contentBoxInset.HorizontalSum(),
            outerNodeSize.Height - contentBoxInset.VerticalSum());

        // Short-circuit layout if the container's size is fully determined and only its size is requested.
        if (runMode == RunMode.ComputeSize)
        {
            if (outerNodeSize.Width is { } w && outerNodeSize.Height is { } h)
            {
                return LayoutOutput.FromOuterSize(new Size<float>(w, h));
            }

            // We can also short-circuit if the width is known and only the width has been requested.
            if (inputs.Axis == RequestedAxis.Horizontal && outerNodeSize.Width is { } width)
            {
                return LayoutOutput.FromOuterSize(new Size<float>(width, 0f));
            }
        }

        // 2. Resolve the explicit grid. Like the inner node size, except that a min or max size stands in for an
        // indefinite size.
        var autoFitContainerSize = outerNodeSize
            .Or(maxSize)
            .Or(minSize)
            .MaybeClamp(minSize, maxSize)
            .MaybeMax(paddingBorderSize)
            .MaybeSub(contentBoxInset.SumAxes());

        // With a definite size or max size, the number of repetitions is the largest that does not overflow the
        // content box; otherwise, with a definite min size, the smallest that fulfills it; otherwise one.
        var sizeOrMax = outerNodeSize.Or(maxSize);
        var colStrategy = sizeOrMax.Width is not null ? AutoRepeatStrategy.MaxRepetitionsThatDoNotOverflow : AutoRepeatStrategy.MinRepetitionsThatDoOverflow;
        var rowStrategy = sizeOrMax.Height is not null ? AutoRepeatStrategy.MaxRepetitionsThatDoNotOverflow : AutoRepeatStrategy.MinRepetitionsThatDoOverflow;
        var (colAutoRepetitionCount, gridTemplateColCount) = ComputeExplicitGridSizeInAxis(style, autoFitContainerSize.Width, colStrategy, AbsoluteAxis.Horizontal);
        var (rowAutoRepetitionCount, gridTemplateRowCount) = ComputeExplicitGridSizeInAxis(style, autoFitContainerSize.Height, rowStrategy, AbsoluteAxis.Vertical);

        // Clamp the explicit grid to MaxGridTracks tracks in each axis (https://www.w3.org/TR/css-grid-1/#overlarge-grids).
        var explicitColCount = Math.Min(gridTemplateColCount, OriginZeroLine.MaxGridTracks);
        var explicitRowCount = Math.Min(gridTemplateRowCount, OriginZeroLine.MaxGridTracks);

        var childCount = ChildCountOf(node);
        var itemArray = ArrayPool<GridItem>.Shared.Rent(Math.Max(childCount, 1));
        var placementArray = ArrayPool<Line<OzPlacement>>.Shared.Rent(Math.Max(childCount * 2, 2));
        GridTrack[]? columnArray = null;
        GridTrack[]? rowArray = null;
        try
        {
            // 3. Create the grid items in document order. Absolutely positioned children do not take part in grid
            // placement and do not create implicit tracks, so they are excluded.
            var itemCount = 0;
            var columnPlacements = placementArray.AsSpan(0, childCount);
            var rowPlacements = placementArray.AsSpan(childCount, childCount);
            for (var index = 0; index < childCount; index++)
            {
                var child = ChildAt(node, index);
                ref readonly var childStyle = ref StyleOf(child);
                if (childStyle.Display == Display.None || childStyle.Position == Position.Absolute)
                {
                    continue;
                }

                columnPlacements[itemCount] = childStyle.GridColumn.IntoOriginZero(explicitColCount);
                rowPlacements[itemCount] = childStyle.GridRow.IntoOriginZero(explicitRowCount);
                itemArray[itemCount++] = NewGridItem(child, childStyle, alignItems, justifyItems, index);
            }

            var items = itemArray.AsSpan(0, itemCount);
            columnPlacements = columnPlacements[..itemCount];
            rowPlacements = rowPlacements[..itemCount];

            // 4. Implicit Grid: estimate the track counts (pre-sizes the occupancy matrix).
            var (estColCounts, estRowCounts) = ComputeGridSizeEstimate(explicitColCount, explicitRowCount, columnPlacements, rowPlacements);

            // 5. Grid Item Placement: match items to a definite grid position.
            var matrix = _cellOccupancy;
            matrix.Reset(estColCounts, estRowCounts);
            PlaceGridItems(matrix, items, columnPlacements, rowPlacements, style.GridAutoFlow);

            // Extract the track counts (auto-placement can expand the number of tracks).
            var finalColCounts = matrix.TrackCounts(AbsoluteAxis.Horizontal);
            var finalRowCounts = matrix.TrackCounts(AbsoluteAxis.Vertical);

            // 5. Initialize the (explicit and implicit) grid tracks and gutters.
            var columnLength = GridTrackVecLength(finalColCounts);
            var rowLength = GridTrackVecLength(finalRowCounts);
            columnArray = ArrayPool<GridTrack>.Shared.Rent(columnLength);
            rowArray = ArrayPool<GridTrack>.Shared.Rent(rowLength);
            var columns = columnArray.AsSpan(0, columnLength);
            var rows = rowArray.AsSpan(0, rowLength);
            InitializeGridTracks(columns, finalColCounts, style, AbsoluteAxis.Horizontal, colAutoRepetitionCount, matrix);
            InitializeGridTracks(rows, finalRowCounts, style, AbsoluteAxis.Vertical, rowAutoRepetitionCount, matrix);

            // 6. Track Sizing
            // Convert grid placements to indexes into the track vectors.
            ResolveItemTrackIndexes(items, finalColCounts, finalRowCounts);

            // Record whether each item crosses flexible (fr) or intrinsic tracks in each axis.
            DetermineIfItemCrossesFlexibleOrIntrinsicTracks(items, columns, rows);

            var hasBaselineAlignedItem = false;
            foreach (ref readonly var item in items)
            {
                hasBaselineAlignedItem |= item.ParticipatesInBaselineAlignment;
            }

            // Run the track sizing algorithm for the inline axis.
            TrackSizingAlgorithm(
                AbstractAxis.Inline,
                innerMinSize.Width,
                innerMaxSize.Width,
                justifyContent,
                alignContent,
                availableGridSpace,
                innerNodeSize,
                columns,
                rows,
                items,
                TrackEstimate.MaxDefiniteValue,
                hasBaselineAlignedItem);
            var initialColumnSum = SumBaseSizes(columns);
            innerNodeSize = innerNodeSize with { Width = innerNodeSize.Width ?? initialColumnSum };

            // If only the container's width has been requested then row sizing can be skipped entirely.
            if (runMode == RunMode.ComputeSize && inputs.Axis == RequestedAxis.Horizontal)
            {
                var width = LayoutMath.Max(
                    (initialColumnSum + contentBoxInset.HorizontalSum()).MaybeClamp(minSize.Width, maxSize.Width),
                    paddingBorderSize.Width);
                return LayoutOutput.FromOuterSize(new Size<float>(width, 0f));
            }

            foreach (ref var item in items)
            {
                item.HasGridAreaSizeCache = false;
            }

            // Run the track sizing algorithm for the block axis.
            TrackSizingAlgorithm(
                AbstractAxis.Block,
                innerMinSize.Height,
                innerMaxSize.Height,
                alignContent,
                justifyContent,
                availableGridSpace,
                innerNodeSize,
                rows,
                columns,
                items,
                TrackEstimate.BaseSize,
                false);
            var initialRowSum = SumBaseSizes(rows);

            // 6. Compute the container size.
            var resolvedStyleSize = knownDimensions.Or(preferredSize);
            var containerBorderBox = new Size<float>(
                LayoutMath.Max((resolvedStyleSize.Width ?? initialColumnSum + contentBoxInset.HorizontalSum()).MaybeClamp(minSize.Width, maxSize.Width), paddingBorderSize.Width),
                LayoutMath.Max((resolvedStyleSize.Height ?? initialRowSum + contentBoxInset.VerticalSum()).MaybeClamp(minSize.Height, maxSize.Height), paddingBorderSize.Height));
            var containerContentBox = new Size<float>(
                LayoutMath.Max(0f, containerBorderBox.Width - contentBoxInset.HorizontalSum()),
                LayoutMath.Max(0f, containerBorderBox.Height - contentBoxInset.VerticalSum()));

            // If only the container's size has been requested.
            if (runMode == RunMode.ComputeSize)
            {
                return LayoutOutput.FromOuterSize(containerBorderBox);
            }

            // The container's size is now determined, so percentages resolve against its content box when re-running
            // track sizing (a no-op if the size was known upfront).
            innerNodeSize = containerContentBox.ToOptions();

            // Column sizing is re-run (once) if the container's width was initially indefinite and there are any
            // percentage columns, or if any item crossing an intrinsic column's min-content contribution width changed.
            var intrinsicColumnContributionChanged = false;
            var hasPercentageColumn = AnyUsesPercentage(columns);
            var hasPercentageRow = AnyUsesPercentage(rows);
            var parentWidthIndefinite = outerNodeSize.Width is null;
            var rerunColumnSizing = parentWidthIndefinite && hasPercentageColumn;
            if (!rerunColumnSizing)
            {
                // Every item must be visited (no short-circuiting) as this updates each item's caches.
                intrinsicColumnContributionChanged = RecomputeIntrinsicContributions(AbstractAxis.Inline, items, columns, rows, innerNodeSize);
                rerunColumnSizing = intrinsicColumnContributionChanged;
            }
            else
            {
                // Clear intrinsic width caches.
                foreach (ref var item in items)
                {
                    item.HasGridAreaSizeCache = false;
                    item.ClearContributionCaches(AbstractAxis.Inline);
                }
            }

            // Row sizing is re-run (once) if the container's height was initially indefinite and there are any
            // percentage rows, or if column sizing was re-run and any item crossing an intrinsic row's min-content
            // contribution height changed.
            var parentHeightIndefinite = outerNodeSize.Height is null;
            var rerunRowSizing = parentHeightIndefinite && hasPercentageRow;
            var intrinsicRowContributionChanged = false;
            if (rerunRowSizing)
            {
                // Clear intrinsic height caches.
                foreach (ref var item in items)
                {
                    item.HasGridAreaSizeCache = false;
                    item.ClearContributionCaches(AbstractAxis.Block);
                }
            }

            if (rerunColumnSizing)
            {
                TrackSizingAlgorithm(
                    AbstractAxis.Inline,
                    innerMinSize.Width,
                    innerMaxSize.Width,
                    justifyContent,
                    alignContent,
                    availableGridSpace,
                    innerNodeSize,
                    columns,
                    rows,
                    items,
                    TrackEstimate.BaseSize,
                    hasBaselineAlignedItem);

                // The column widths may have changed, so the items' intrinsic height contributions are recomputed
                // (unless row sizing is re-run anyway, in which case the caches have already been cleared).
                if (!rerunRowSizing)
                {
                    intrinsicRowContributionChanged = RecomputeIntrinsicContributions(AbstractAxis.Block, items, rows, columns, innerNodeSize);
                    rerunRowSizing = intrinsicRowContributionChanged;
                }
            }

            if (rerunRowSizing)
            {
                TrackSizingAlgorithm(
                    AbstractAxis.Block,
                    innerMinSize.Height,
                    innerMaxSize.Height,
                    alignContent,
                    justifyContent,
                    availableGridSpace,
                    innerNodeSize,
                    rows,
                    columns,
                    items,
                    TrackEstimate.BaseSize,
                    false);
            }

            if (intrinsicColumnContributionChanged && !hasPercentageColumn)
            {
                containerBorderBox = containerBorderBox with
                {
                    Width = LayoutMath.Max(
                        (resolvedStyleSize.Width ?? SumBaseSizes(columns) + contentBoxInset.HorizontalSum()).MaybeClamp(minSize.Width, maxSize.Width),
                        paddingBorderSize.Width),
                };
                containerContentBox = containerContentBox with { Width = LayoutMath.Max(0f, containerBorderBox.Width - contentBoxInset.HorizontalSum()) };
            }

            if (intrinsicRowContributionChanged && !hasPercentageRow)
            {
                containerBorderBox = containerBorderBox with
                {
                    Height = LayoutMath.Max(
                        (resolvedStyleSize.Height ?? SumBaseSizes(rows) + contentBoxInset.VerticalSum()).MaybeClamp(minSize.Height, maxSize.Height),
                        paddingBorderSize.Height),
                };
                containerContentBox = containerContentBox with { Height = LayoutMath.Max(0f, containerBorderBox.Height - contentBoxInset.VerticalSum()) };
            }

            // 8. Track Alignment
            // (A left-to-right grid reserves the inline scrollbar gutter at the end, so it does not move the origin.)
            AlignTracks(containerContentBox.Width, padding.Left, border.Left, columns, justifyContent);
            AlignTracks(containerContentBox.Height, padding.Top, border.Top, rows, alignContent);

            // 9. Size, Align, and Position Grid Items.
            for (var index = 0; index < items.Length; index++)
            {
                ref var item = ref items[index];
                var gridArea = new Rect<float>(
                    columns[item.ColumnIndexes.Start + 1].Offset,
                    columns[item.ColumnIndexes.End].Offset,
                    rows[item.RowIndexes.Start + 1].Offset,
                    rows[item.RowIndexes.End].Offset);
                var (yPosition, height, baseline) = AlignAndPositionGridItem(
                    item.Node,
                    index,
                    gridArea,
                    alignItems,
                    justifyItems,
                    item.BaselineShim);
                item.YPosition = yPosition;
                item.Height = height;
                item.Baseline = baseline;
            }

            // Position hidden and absolutely positioned children (items are in document order).
            var paddingBoxInset = border with
            {
                Right = border.Right + scrollbarGutter.X,
                Bottom = border.Bottom + scrollbarGutter.Y,
            };
            var absolutePositionArea = containerBorderBox.Sub(paddingBoxInset.SumAxes());
            var absolutePositionOffset = new Point<float>(paddingBoxInset.Left, paddingBoxInset.Top);
            var order = items.Length;
            var nextItem = 0;
            for (var index = 0; index < childCount; index++)
            {
                if (nextItem < items.Length && items[nextItem].SourceOrder == index)
                {
                    nextItem++;
                    continue;
                }

                var child = ChildAt(node, index);
                ref readonly var childStyle = ref StyleOf(child);

                // Position hidden child.
                if (childStyle.Display == Display.None)
                {
                    SetUnroundedLayout(child, NodeLayout.WithOrder(order));
                    PerformChildLayout(child, default, default, LayoutSize.MaxContent, SizingMode.InherentSize, default);
                    order++;
                    continue;
                }

                // Emit out-of-flow children as candidates for the positioning pass. The static-position rectangle is
                // the grid area determined by the grid-placement properties, as this grid is the child's containing
                // block (https://www.w3.org/TR/css-grid-1/#static-position).
                if (childStyle.Position == Position.Absolute)
                {
                    var justifySelf = childStyle.JustifySelf.Keyword() ?? justifyItems;
                    var alignSelf = childStyle.AlignSelf.Keyword() ?? alignItems;
                    var area = ResolveStaticPositionGridArea(childStyle, finalRowCounts, finalColCounts, rows, columns, border, scrollbarGutter, containerBorderBox);
                    var paddingBox = new Rect<float>(
                        absolutePositionOffset.X,
                        absolutePositionOffset.X + absolutePositionArea.Width,
                        absolutePositionOffset.Y,
                        absolutePositionOffset.Y + absolutePositionArea.Height);
                    var gridArea = ResolveAbsoluteGridArea(childStyle, finalRowCounts, finalColCounts, rows, columns, paddingBox);
                    PushOofCandidate(new OofCandidate(
                        child,
                        order,
                        new Point<AxisStaticPosition>(
                            new AxisStaticPosition(new Line<float>(area.Left, area.Right), StaticEdgeForAlignment(justifySelf)),
                            new AxisStaticPosition(new Line<float>(area.Top, area.Bottom), StaticEdgeForAlignment(alignSelf))),
                        gridArea));
                    order++;
                }
            }

            var oofPositioningArea = new OofPositioningArea(absolutePositionArea, absolutePositionOffset);

            // If there are no in-flow items then return the container size (no baseline).
            if (items.IsEmpty)
            {
                return LayoutOutput.FromOuterSize(containerBorderBox) with { OofPositioningArea = oofPositioningArea };
            }

            // Determine the grid container's first baseline, from the first row containing items. Items with an auto
            // block-axis margin do not participate (https://www.w3.org/TR/css-align-3/#baseline-align-self).
            var firstRow = int.MaxValue;
            foreach (ref readonly var item in items)
            {
                firstRow = Math.Min(firstRow, item.RowIndexes.Start);
            }

            var chosen = -1;
            var firstInRow = -1;
            for (var i = 0; i < items.Length; i++)
            {
                if (items[i].RowIndexes.Start != firstRow)
                {
                    continue;
                }

                if (firstInRow < 0)
                {
                    firstInRow = i;
                }

                if (items[i].ParticipatesInBaselineAlignment)
                {
                    chosen = i;
                    break;
                }
            }

            ref readonly var baselineItem = ref items[chosen >= 0 ? chosen : firstInRow];
            float? gridContainerBaseline = baselineItem.YPosition + (baselineItem.Baseline ?? baselineItem.Height);

            return LayoutOutput.FromSizesAndBaselines(containerBorderBox, Baselines.FromFirst(gridContainerBaseline)) with
            {
                OofPositioningArea = oofPositioningArea,
            };
        }
        finally
        {
            ArrayPool<GridItem>.Shared.Return(itemArray);
            ArrayPool<Line<OzPlacement>>.Shared.Return(placementArray);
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

    private static GridItem NewGridItem(NodeId node, in LayoutStyle style, AlignItemsKeyword parentAlignItems, AlignItemsKeyword parentJustifyItems, int sourceOrder) => new()
    {
        Node = node,
        SourceOrder = sourceOrder,
        Overflow = style.Overflow,
        BoxSizing = style.BoxSizing,
        Size = style.Size,
        MinSize = style.MinSize,
        MaxSize = style.MaxSize,
        AspectRatio = style.AspectRatio,
        Padding = style.Padding,
        Border = style.Border,
        Margin = style.Margin,
        AlignSelf = style.AlignSelf.Keyword() ?? parentAlignItems,
        JustifySelf = style.JustifySelf.Keyword() ?? parentJustifyItems,
    };

    private static float SumBaseSizes(ReadOnlySpan<GridTrack> tracks)
    {
        var sum = 0f;
        foreach (ref readonly var track in tracks)
        {
            sum += track.BaseSize;
        }

        return sum;
    }

    private static bool AnyUsesPercentage(ReadOnlySpan<GridTrack> tracks)
    {
        foreach (ref readonly var track in tracks)
        {
            if (track.UsesPercentage)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Recomputes the min-content contribution in <paramref name="axis"/> of every item crossing an intrinsic track
    /// in that axis, with the tracks as sized so far, and reports whether any changed.
    /// </summary>
    private bool RecomputeIntrinsicContributions(AbstractAxis axis, Span<GridItem> items, ReadOnlySpan<GridTrack> axisTracks, ReadOnlySpan<GridTrack> otherTracks, Size<float?> innerNodeSize)
    {
        var anyChanged = false;
        foreach (ref var item in items)
        {
            if (!item.CrossesIntrinsicTrack(axis))
            {
                continue;
            }

            var gridAreaSize = GridAreaSize(item, axis, axisTracks, otherTracks, innerNodeSize, TrackEstimate.BaseSize);
            var availableSpace = gridAreaSize.With(axis, null);
            var newMinContentContribution = GridItemContentContribution(ref item, axis, gridAreaSize, availableSpace, AvailableSpace.MinContent);
            var hasChanged = newMinContentContribution != item.MinContentContributionCache.Get(axis);
            item.HasGridAreaSizeCache = true;
            item.GridAreaSizeCache = gridAreaSize;
            item.ClearContributionCaches(axis);
            item.MinContentContributionCache = item.MinContentContributionCache.With(axis, newMinContentContribution);
            anyChanged |= hasChanged;
        }

        return anyChanged;
    }

    // align_tracks (left-to-right).
    private static void AlignTracks(float gridContainerContentBoxSize, float paddingStart, float borderStart, Span<GridTrack> tracks, AlignContentKeyword trackAlignmentStyle)
    {
        var usedSize = SumBaseSizes(tracks);
        var freeSpace = gridContainerContentBoxSize - usedSize;
        var origin = paddingStart + borderStart;

        // Count the number of non-collapsed tracks (not counting gutters).
        var numTracks = 0;
        for (var i = 1; i < tracks.Length; i += 2)
        {
            if (!tracks[i].IsCollapsed)
            {
                numTracks++;
            }
        }

        // Grid layout treats gaps as full tracks rather than applying them at alignment, so the gap is zero. Grid layout
        // is never reversed.
        const float Gap = 0f;
        var trackAlignment = AlignmentMath.ApplyAlignmentFallback(freeSpace, numTracks, trackAlignmentStyle);

        // If every track is collapsed then no track receives the alignment offset, but the grid's lines should still be
        // aligned within the container, so the offset is applied to the origin instead.
        var emptyGridOffset = numTracks == 0
            ? AlignmentMath.ComputeAlignmentOffset(freeSpace, numTracks, Gap, trackAlignment, false, true)
            : 0f;

        var totalOffset = origin + emptyGridOffset;
        var seenNonCollapsedTrack = false;
        for (var i = 0; i < tracks.Length; i++)
        {
            ref var track = ref tracks[i];
            // Odd tracks are gutters (but slices are zero-indexed, so odd tracks have even indices).
            var isGutter = i % 2 == 0;
            var isNonCollapsedTrack = !isGutter && !track.IsCollapsed;

            // Alignment offsets are applied only to non-collapsed tracks.
            var isFirst = isNonCollapsedTrack && !seenNonCollapsedTrack;
            var offset = isNonCollapsedTrack
                ? AlignmentMath.ComputeAlignmentOffset(freeSpace, numTracks, Gap, trackAlignment, false, isFirst)
                : 0f;
            track.Offset = totalOffset + offset;
            totalOffset = totalOffset + offset + track.BaseSize;
            if (isNonCollapsedTrack)
            {
                seenNonCollapsedTrack = true;
            }
        }
    }

    // align_and_position_item for an in-flow grid item. Returns its y position (without its relative offset), its
    // height and its first baseline.
    private (float YPosition, float Height, float? Baseline) AlignAndPositionGridItem(
        NodeId node,
        int order,
        Rect<float> gridArea,
        AlignItemsKeyword containerAlignItems,
        AlignItemsKeyword containerJustifyItems,
        float baselineShim)
    {
        var gridAreaSize = new Size<float>(gridArea.Right - gridArea.Left, gridArea.Bottom - gridArea.Top);
        // The percentage basis for the item's styles is the grid area.
        var containingBlockSize = gridAreaSize;
        ref readonly var style = ref StyleOf(node);
        var overflow = style.Overflow;
        var scrollbarWidth = style.ScrollbarWidth;
        var aspectRatio = style.AspectRatio;
        var justifySelf = style.JustifySelf.Keyword() ?? containerJustifyItems;
        var alignSelf = style.AlignSelf.Keyword() ?? containerAlignItems;
        var position = style.Position;
        var inset = style.Inset;
        var insetHorizontal = new Line<float?>(inset.Left.ResolveToOption(containingBlockSize.Width), inset.Right.ResolveToOption(containingBlockSize.Width));
        var insetVertical = new Line<float?>(inset.Top.ResolveToOption(containingBlockSize.Height), inset.Bottom.ResolveToOption(containingBlockSize.Height));
        var padding = style.Padding.ResolveOrZero(containingBlockSize.Width);
        var border = style.Border.ResolveOrZero(containingBlockSize.Width);
        var paddingBorderSize = padding.Add(border).SumAxes();
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;
        var containingBlockOptions = containingBlockSize.ToOptions();
        var inherentSize = style.Size.MaybeResolve(containingBlockOptions).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var minSize = style.MinSize.MaybeResolve(containingBlockOptions)
            .MaybeAdd(boxSizingAdjustment)
            .Or(paddingBorderSize.ToOptions())
            .MaybeMax(paddingBorderSize)
            .MaybeApplyAspectRatio(aspectRatio);
        var maxSize = style.MaxSize.MaybeResolve(containingBlockOptions).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);

        // Resolve normal alignment: an item with a preferred size (or, in the block axis, an aspect ratio) is aligned
        // to the start; otherwise it is stretched. With an aspect ratio but neither width nor height, the width is
        // stretched and the height computed from it (https://www.w3.org/TR/css-grid-1/#grid-item-sizing).
        var horizontalAlignment = justifySelf == AlignItemsKeyword.Normal
            ? inherentSize.Width is not null ? AlignItemsKeyword.Start : AlignItemsKeyword.Stretch
            : justifySelf;
        var verticalAlignment = alignSelf == AlignItemsKeyword.Normal
            ? inherentSize.Height is not null || aspectRatio is not null ? AlignItemsKeyword.Start : AlignItemsKeyword.Stretch
            : alignSelf;

        // Both horizontal and vertical margins resolve against the width of the grid area (this is the CSS spec).
        var marginStyle = style.Margin;
        var margin = new Rect<float?>(
            marginStyle.Left.ResolveToOption(containingBlockSize.Width),
            marginStyle.Right.ResolveToOption(containingBlockSize.Width),
            marginStyle.Top.ResolveToOption(containingBlockSize.Width),
            marginStyle.Bottom.ResolveToOption(containingBlockSize.Width));

        var gridAreaMinusItemMarginsSize = new Size<float>(
            LayoutMath.Max(gridAreaSize.Width.MaybeSub(margin.Left).MaybeSub(margin.Right), 0f),
            LayoutMath.Max(gridAreaSize.Height.MaybeSub(margin.Top).MaybeSub(margin.Bottom) - baselineShim, 0f));

        // Apply the width from stretch alignment when the item has no auto margins in this axis.
        var width = inherentSize.Width
            ?? (margin.Left is not null && margin.Right is not null && horizontalAlignment == AlignItemsKeyword.Stretch
                ? gridAreaMinusItemMarginsSize.Width
                : null);

        // Reapply the aspect ratio after the stretch adjustments.
        var size = new Size<float?>(width, inherentSize.Height).MaybeApplyAspectRatio(aspectRatio);
        var height = size.Height
            ?? (margin.Top is not null && margin.Bottom is not null && verticalAlignment == AlignItemsKeyword.Stretch
                ? gridAreaMinusItemMarginsSize.Height
                : null);
        size = new Size<float?>(size.Width, height).MaybeApplyAspectRatio(aspectRatio).MaybeClamp(minSize, maxSize);

        var layoutOutput = ComputeChildLayout(node, new LayoutInput(
            RunMode.PerformLayout,
            SizingMode.InherentSize,
            RequestedAxis.Both,
            size,
            LayoutInput.BothDefinite,
            containingBlockOptions,
            new Size<AvailableSpace>(AvailableSpace.Definite(gridAreaMinusItemMarginsSize.Width), AvailableSpace.Definite(gridAreaMinusItemMarginsSize.Height)),
            default));

        // Resolve the final size.
        var finalSize = size.UnwrapOr(layoutOutput.Size).MaybeClamp(minSize, maxSize);

        var (x, xMargin) = AlignGridItemWithinArea(
            new Line<float>(gridArea.Left, gridArea.Right),
            horizontalAlignment,
            finalSize.Width,
            new Line<float?>(margin.Left, margin.Right),
            0f);
        var (yWithoutRelativeOffset, yMargin) = AlignGridItemWithinArea(
            new Line<float>(gridArea.Top, gridArea.Bottom),
            verticalAlignment,
            finalSize.Height,
            new Line<float?>(margin.Top, margin.Bottom),
            baselineShim);

        // A relative offset moves the item, but does not affect the container's baseline (which is computed from the
        // returned y position, without the offset).
        x += RelativeOffset(position, insetHorizontal);
        var y = yWithoutRelativeOffset + RelativeOffset(position, insetVertical);

        SetUnroundedLayout(node, new NodeLayout
        {
            Order = order,
            Location = new Point<float>(x, y),
            Size = finalSize,
            ScrollbarSize = LayoutMath.ScrollbarSize(overflow, scrollbarWidth),
            Padding = padding,
            Border = border,
            Margin = new Rect<float>(xMargin.Start, xMargin.End, yMargin.Start, yMargin.End),
        });

        var baseline = AlignmentMath.ChildFirstBaseline(layoutOutput.Baselines.First, finalSize.Height, overflow.Y);
        return (yWithoutRelativeOffset, finalSize.Height, baseline);
    }

    // align_item_within_area for an in-flow item in a left-to-right axis.
    private static (float Offset, Line<float> Margin) AlignGridItemWithinArea(
        Line<float> gridArea,
        AlignItemsKeyword alignmentStyle,
        float resolvedSize,
        Line<float?> margin,
        float baselineShim)
    {
        // Calculate the grid area dimension in the axis.
        var nonAutoMargin = new Line<float>((margin.Start ?? 0f) + baselineShim, margin.End ?? 0f);
        var gridAreaSize = LayoutMath.Max(gridArea.End - gridArea.Start, 0f);
        var freeSpace = LayoutMath.Max(gridAreaSize - resolvedSize - (nonAutoMargin.Start + nonAutoMargin.End), 0f);

        // Expand auto margins to fill available space.
        var autoMarginCount = (margin.Start is null ? 1 : 0) + (margin.End is null ? 1 : 0);
        var autoMarginSize = autoMarginCount > 0 ? freeSpace / autoMarginCount : 0f;
        var resolvedMargin = new Line<float>((margin.Start ?? autoMarginSize) + baselineShim, margin.End ?? autoMarginSize);

        // Compute the offset in the axis. Baseline alignment is treated as start (as in Taffy).
        var alignmentBasedOffset = alignmentStyle switch
        {
            AlignItemsKeyword.Start or AlignItemsKeyword.FlexStart or AlignItemsKeyword.Baseline or AlignItemsKeyword.Stretch => resolvedMargin.Start,
            AlignItemsKeyword.End or AlignItemsKeyword.FlexEnd => gridAreaSize - resolvedSize - resolvedMargin.End,
            AlignItemsKeyword.Center => (gridAreaSize - resolvedSize + resolvedMargin.Start - resolvedMargin.End) / 2f,
            _ => throw new InvalidOperationException("normal alignment reached grid item alignment"),
        };

        return (gridArea.Start + alignmentBasedOffset, resolvedMargin);
    }

    private static float RelativeOffset(Position position, Line<float?> inset) =>
        position != Position.Relative ? 0f : inset.Start ?? -inset.End ?? 0f;

    /// <summary>The tracks an absolutely positioned child's placement resolves to, as track vector indexes.</summary>
    private static Line<int?> AbsolutelyPositionedTrackIndexes(Line<GridPlacement> placement, TrackCounts counts)
    {
        var lines = placement.IntoOriginZero(counts.Explicit).ResolveAbsolutelyPositionedGridTracks();
        return new Line<int?>(
            lines.Start is { } start ? start.TryIntoTrackVecIndex(counts) : null,
            lines.End is { } end ? end.TryIntoTrackVecIndex(counts) : null);
    }

    private static float LineAsStartEdge(ReadOnlySpan<GridTrack> tracks, int index) =>
        index + 1 < tracks.Length ? tracks[index + 1].Offset : tracks[index].Offset;

    private static float LineAsEndEdge(ReadOnlySpan<GridTrack> tracks, int index) =>
        index == 0 ? (tracks.Length > 1 ? tracks[1].Offset : tracks[0].Offset) : tracks[index].Offset;

    // resolve_static_position_grid_area (left-to-right).
    private static Rect<float> ResolveStaticPositionGridArea(
        in LayoutStyle childStyle,
        TrackCounts finalRowCounts,
        TrackCounts finalColCounts,
        ReadOnlySpan<GridTrack> rows,
        ReadOnlySpan<GridTrack> columns,
        Rect<float> border,
        Point<float> scrollbarGutter,
        Size<float> containerBorderBox)
    {
        // Indexes into the track vectors, or null for auto and unresolvable spans.
        var colIndexes = AbsolutelyPositionedTrackIndexes(childStyle.GridColumn, finalColCounts);
        var rowIndexes = AbsolutelyPositionedTrackIndexes(childStyle.GridRow, finalRowCounts);
        return new Rect<float>(
            colIndexes.Start is { } cs ? LineAsStartEdge(columns, cs) : border.Left,
            colIndexes.End is { } ce ? LineAsEndEdge(columns, ce) : containerBorderBox.Width - border.Right - scrollbarGutter.X,
            rowIndexes.Start is { } rs ? LineAsStartEdge(rows, rs) : border.Top,
            rowIndexes.End is { } re ? LineAsEndEdge(rows, re) : containerBorderBox.Height - border.Bottom - scrollbarGutter.Y);
    }

    // DetailedGridInfo::resolve_absolute_grid_area (left-to-right), from the track positions of this layout.
    private static Rect<float> ResolveAbsoluteGridArea(
        in LayoutStyle childStyle,
        TrackCounts rowCounts,
        TrackCounts columnCounts,
        ReadOnlySpan<GridTrack> rows,
        ReadOnlySpan<GridTrack> columns,
        Rect<float> paddingBox)
    {
        var horizontal = ResolveAbsoluteGridAxis(childStyle.GridColumn, columnCounts, columns, paddingBox.Left, paddingBox.Right);
        var vertical = ResolveAbsoluteGridAxis(childStyle.GridRow, rowCounts, rows, paddingBox.Top, paddingBox.Bottom);
        return new Rect<float>(horizontal.Start, horizontal.End, vertical.Start, vertical.End);
    }

    private static Line<float> ResolveAbsoluteGridAxis(Line<GridPlacement> placement, TrackCounts counts, ReadOnlySpan<GridTrack> tracks, float paddingStart, float paddingEnd)
    {
        var minLine = -counts.NegativeImplicit;
        var maxLine = counts.Explicit + counts.PositiveImplicit;

        // Resolve the placement to a pair of (sorted) lines first, and only then treat lines outside the grid as auto.
        var lines = placement.IntoOriginZero(counts.Explicit).ResolveAbsolutelyPositionedGridTracks();
        int? startTrack = lines.Start is { } s && s.Value >= minLine && s.Value <= maxLine ? s.TryIntoTrackVecIndex(counts) / 2 : null;
        int? endTrack = lines.End is { } e && e.Value >= minLine && e.Value <= maxLine ? e.TryIntoTrackVecIndex(counts) / 2 : null;

        // The positions of the tracks (not gutters), in order: track k is tracks[2k + 1].
        var positionCount = tracks.Length / 2;
        float? emptyAxisLine = positionCount == 0 && tracks.Length > 0 ? tracks[0].Offset : null;

        float startPosition;
        if (startTrack is { } line)
        {
            startPosition = line < positionCount
                ? AbsoluteTrackEdge(tracks, positionCount, line, isStart: true)
                : positionCount > 0 ? TrackEnd(tracks, positionCount - 1) : emptyAxisLine ?? paddingStart;
        }
        else
        {
            startPosition = paddingStart;
        }

        float endPosition;
        if (endTrack is { } endLine)
        {
            endPosition = endLine >= 1 && endLine - 1 < positionCount
                ? AbsoluteTrackEdge(tracks, positionCount, endLine - 1, isStart: false)
                : positionCount > 0 ? TrackStart(tracks, 0) : emptyAxisLine ?? paddingEnd;
        }
        else
        {
            endPosition = paddingEnd;
        }

        // An area whose lines all fall within a collapsed run is zero-sized and anchored at its logical start edge.
        return new Line<float>(startPosition, LayoutMath.Max(startPosition, endPosition));
    }

    private static float TrackStart(ReadOnlySpan<GridTrack> tracks, int position) => tracks[(2 * position) + 1].Offset;

    private static float TrackEnd(ReadOnlySpan<GridTrack> tracks, int position) =>
        tracks[(2 * position) + 1].Offset + tracks[(2 * position) + 1].BaseSize;

    private static bool TrackIsCollapsed(ReadOnlySpan<GridTrack> tracks, int position) => tracks[(2 * position) + 1].IsCollapsed;

    // DetailedGridTracksInfo::absolute_track_edge: an edge inside a run of collapsed tracks resolves to the track
    // after (start edges) or before (end edges) the run. Collapsed gutters overlap: a start edge follows the shared
    // gutter, while an end edge precedes it.
    private static float AbsoluteTrackEdge(ReadOnlySpan<GridTrack> tracks, int positionCount, int index, bool isStart)
    {
        var position = index;
        if (TrackIsCollapsed(tracks, index))
        {
            var runStart = index;
            while (runStart > 0 && TrackIsCollapsed(tracks, runStart - 1))
            {
                runStart--;
            }

            var runEnd = index + 1;
            while (runEnd < positionCount && TrackIsCollapsed(tracks, runEnd))
            {
                runEnd++;
            }

            int? adjacent = isStart ? runEnd : runStart > 0 ? runStart - 1 : null;
            if (adjacent is { } a && a < positionCount)
            {
                position = a;
            }
        }

        return isStart ? TrackStart(tracks, position) : TrackEnd(tracks, position);
    }
}
