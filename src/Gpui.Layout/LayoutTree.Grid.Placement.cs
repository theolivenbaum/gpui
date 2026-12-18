namespace Gpui.Layout;

// Port of taffy/src/compute/grid/{explicit_grid,implicit_grid,placement}.rs (Taffy 0.9.2), without named lines
// and grid areas.
public sealed partial class LayoutTree
{
    /// <summary>How many times an auto-repeated track list repeats.</summary>
    private enum AutoRepeatStrategy : byte
    {
        /// <summary>The container has a definite size or max size: the most repetitions that don't overflow it.</summary>
        MaxRepetitionsThatDoNotOverflow,
        /// <summary>The container has a definite min size: the fewest repetitions that fill it.</summary>
        MinRepetitionsThatDoOverflow,
    }

    private static ReadOnlySpan<GridTemplateComponent> GridTemplate(in LayoutStyle style, AbsoluteAxis axis) => axis switch
    {
        AbsoluteAxis.Horizontal => style.GridTemplateColumns.AsSpan(),
        AbsoluteAxis.Vertical => style.GridTemplateRows.AsSpan(),
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    private static ReadOnlySpan<TrackSizingFunction> GridAutoTracks(in LayoutStyle style, AbsoluteAxis axis) => axis switch
    {
        AbsoluteAxis.Horizontal => style.GridAutoColumns.AsSpan(),
        AbsoluteAxis.Vertical => style.GridAutoRows.AsSpan(),
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    private static LengthPercentage GridGap(in LayoutStyle style, AbsoluteAxis axis) => axis switch
    {
        AbsoluteAxis.Horizontal => style.Gap.Width,
        AbsoluteAxis.Vertical => style.Gap.Height,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    /// <summary>
    /// The number of auto-repetitions and the number of tracks of the explicit grid in one axis.
    /// Port of <c>compute_explicit_grid_size_in_axis</c>.
    /// </summary>
    private static (int AutoRepetitionCount, int TrackCount) ComputeExplicitGridSizeInAxis(
        in LayoutStyle style, float? autoFitContainerSize, AutoRepeatStrategy autoFitStrategy, AbsoluteAxis axis)
    {
        var template = GridTemplate(style, axis);
        if (template.IsEmpty)
        {
            return (0, 0);
        }

        // A repetition without tracks invalidates the whole definition.
        foreach (var def in template)
        {
            if (def.IsRepeat && def.RepeatedTrackCount == 0)
            {
                return (0, 0);
            }
        }

        var nonAutoRepeatingTrackCount = 0;
        var autoRepetitionCount = 0;
        var allTrackDefsHaveFixedComponent = true;
        var repetitionIndex = -1;
        for (var i = 0; i < template.Length; i++)
        {
            ref readonly var def = ref template[i];
            if (def.Repetition is not { } count)
            {
                nonAutoRepeatingTrackCount++;
                allTrackDefsHaveFixedComponent &= def.Single.HasFixedComponent;
                continue;
            }

            switch (count.Kind)
            {
                case RepetitionKind.Count:
                    nonAutoRepeatingTrackCount += count.Value * def.RepeatedTrackCount;
                    break;
                case RepetitionKind.AutoFill:
                case RepetitionKind.AutoFit:
                    autoRepetitionCount++;
                    if (repetitionIndex < 0)
                    {
                        repetitionIndex = i;
                    }

                    break;
                default:
                    throw new InvalidOperationException("invalid repetition count");
            }

            foreach (var track in def.RepeatedTrackSpan)
            {
                allTrackDefsHaveFixedComponent &= track.HasFixedComponent;
            }
        }

        // Several auto-repetitions, or an auto-repetition mixed with non-fixed tracks, invalidate the template.
        var templateIsValid = autoRepetitionCount == 0 || (autoRepetitionCount == 1 && allTrackDefsHaveFixedComponent);
        if (!templateIsValid)
        {
            return (0, 0);
        }

        if (autoRepetitionCount == 0)
        {
            return (0, nonAutoRepeatingTrackCount);
        }

        var repetitionTracks = template[repetitionIndex].RepeatedTrackSpan;
        var repetitionTrackCount = repetitionTracks.Length;

        int numRepetitions;
        if (autoFitContainerSize is not { } innerContainerSize)
        {
            numRepetitions = 1;
        }
        else
        {
            float? parentSize = innerContainerSize;

            // Treat each track as its max track sizing function if that is definite, or else as its min track sizing
            // function, flooring the max by the min if both are definite.
            static float TrackDefiniteValue(TrackSizingFunction sizingFunction, float? parentSize)
            {
                var maxSize = sizingFunction.Max.DefiniteValue(parentSize);
                var minSize = sizingFunction.Min.DefiniteValue(parentSize);
                return maxSize is { } max
                    ? max.MaybeMax(minSize)
                    : minSize ?? throw new InvalidOperationException("auto-repeated track has no fixed component");
            }

            var nonRepeatingTrackUsedSpace = 0f;
            foreach (var def in template)
            {
                if (def.Repetition is not { } count)
                {
                    nonRepeatingTrackUsedSpace += TrackDefiniteValue(def.Single, parentSize);
                    continue;
                }

                switch (count.Kind)
                {
                    case RepetitionKind.Count:
                        var sum = 0f;
                        foreach (var track in def.RepeatedTrackSpan)
                        {
                            sum += TrackDefiniteValue(track, parentSize);
                        }

                        nonRepeatingTrackUsedSpace += sum * count.Value;
                        break;
                    case RepetitionKind.AutoFill:
                    case RepetitionKind.AutoFit:
                        break;
                    default:
                        throw new InvalidOperationException("invalid repetition count");
                }
            }

            var gapSize = GridGap(style, axis).ResolveOrZero(innerContainerSize);

            var perRepetitionTrackUsedSpace = 0f;
            foreach (var track in repetitionTracks)
            {
                perRepetitionTrackUsedSpace += TrackDefiniteValue(track, parentSize);
            }

            // The first repetition is special-cased because its gap count depends on the non-repeating tracks.
            var firstRepetitionAndNonRepeatingTracksUsedSpace = nonRepeatingTrackUsedSpace
                + perRepetitionTrackUsedSpace
                + (Math.Max(nonAutoRepeatingTrackCount + repetitionTrackCount - 1, 0) * gapSize);

            if (firstRepetitionAndNonRepeatingTracksUsedSpace > innerContainerSize)
            {
                // The repetition count is floored at 1.
                numRepetitions = 1;
            }
            else
            {
                var perRepetitionGapUsedSpace = repetitionTrackCount * gapSize;
                var perRepetitionUsedSpace = perRepetitionTrackUsedSpace + perRepetitionGapUsedSpace;
                var numRepetitionsThatFit = (innerContainerSize - firstRepetitionAndNonRepeatingTracksUsedSpace) / perRepetitionUsedSpace;
                numRepetitions = autoFitStrategy switch
                {
                    AutoRepeatStrategy.MaxRepetitionsThatDoNotOverflow => RustFloatToU16(MathF.Floor(numRepetitionsThatFit)) + 1,
                    AutoRepeatStrategy.MinRepetitionsThatDoOverflow => RustFloatToU16(MathF.Ceiling(numRepetitionsThatFit)) + 1,
                    _ => throw new ArgumentOutOfRangeException(nameof(autoFitStrategy)),
                };
            }
        }

        var gridTemplateTrackCount = nonAutoRepeatingTrackCount + (repetitionTrackCount * numRepetitions);
        return (numRepetitions, gridTemplateTrackCount);
    }

    /// <summary>Rust's saturating <c>f32 as u16</c> cast (NaN becomes 0).</summary>
    private static int RustFloatToU16(float value) =>
        float.IsNaN(value) ? 0 : value <= 0f ? 0 : value >= ushort.MaxValue ? ushort.MaxValue : (int)value;

    /// <summary>
    /// Estimates the track counts of the implicit grid from the children's definite placements. Exact for negative
    /// implicit and explicit tracks, a lower bound for positive implicit tracks. Port of <c>compute_grid_size_estimate</c>.
    /// </summary>
    private (TrackCounts Columns, TrackCounts Rows) ComputeGridSizeEstimate(NodeId node, int explicitColCount, int explicitRowCount)
    {
        OriginZeroLine colMin = default, colMax = default, rowMin = default, rowMax = default;
        var colMaxSpan = 0;
        var rowMaxSpan = 0;
        var childCount = ChildCountOf(node);
        for (var i = 0; i < childCount; i++)
        {
            ref readonly var childStyle = ref StyleOf(ChildAt(node, i));
            var (childColMin, childColMax, childColSpan) = ChildMinLineMaxLineSpan(childStyle.GridColumn, explicitColCount);
            var (childRowMin, childRowMax, childRowSpan) = ChildMinLineMaxLineSpan(childStyle.GridRow, explicitRowCount);
            colMin = OriginZeroLine.Min(colMin, childColMin);
            colMax = OriginZeroLine.Max(colMax, childColMax);
            colMaxSpan = Math.Max(colMaxSpan, childColSpan);
            rowMin = OriginZeroLine.Min(rowMin, childRowMin);
            rowMax = OriginZeroLine.Max(rowMax, childRowMax);
            rowMaxSpan = Math.Max(rowMaxSpan, childRowSpan);
        }

        var negativeImplicitInlineTracks = colMin.ImpliedNegativeImplicitTracks();
        var positiveImplicitInlineTracks = colMax.ImpliedPositiveImplicitTracks(explicitColCount);
        var negativeImplicitBlockTracks = rowMin.ImpliedNegativeImplicitTracks();
        var positiveImplicitBlockTracks = rowMax.ImpliedPositiveImplicitTracks(explicitRowCount);

        // Grow the positive estimate when an item's span doesn't fit within the estimated tracks.
        if (negativeImplicitInlineTracks + explicitColCount + positiveImplicitInlineTracks < colMaxSpan)
        {
            positiveImplicitInlineTracks = colMaxSpan - explicitColCount - negativeImplicitInlineTracks;
        }

        if (negativeImplicitBlockTracks + explicitRowCount + positiveImplicitBlockTracks < rowMaxSpan)
        {
            positiveImplicitBlockTracks = rowMaxSpan - explicitRowCount - negativeImplicitBlockTracks;
        }

        return (
            new TrackCounts(negativeImplicitInlineTracks, explicitColCount, positiveImplicitInlineTracks),
            new TrackCounts(negativeImplicitBlockTracks, explicitRowCount, positiveImplicitBlockTracks));
    }

    /// <summary>
    /// A conservative estimate of the smallest and greatest origin-zero lines a single item uses, and its span when
    /// it is placed indefinitely. Port of <c>child_min_line_max_line_span</c>.
    /// </summary>
    private static (OriginZeroLine Min, OriginZeroLine Max, int Span) ChildMinLineMaxLineSpan(Line<GridPlacement> line, int explicitTrackCount)
    {
        var oz = line.IntoOriginZero(explicitTrackCount);
        var start = oz.Start;
        var end = oz.End;

        // 8.3.1. Grid Placement Conflict Handling: swap reversed lines, drop an end line equal to the start line,
        // and treat spans separately (they never affect the min/max estimate).
        var min = (start.Kind, end.Kind) switch
        {
            (GridPlacementKind.Line, GridPlacementKind.Line) => start.Value == end.Value ? start.Line : OriginZeroLine.Min(start.Line, end.Line),
            (GridPlacementKind.Line, GridPlacementKind.Auto) => start.Line,
            (GridPlacementKind.Line, GridPlacementKind.Span) => start.Line,
            (GridPlacementKind.Auto, GridPlacementKind.Line) => end.Line,
            (GridPlacementKind.Span, GridPlacementKind.Line) => end.Line - start.Value,
            _ => default,
        };

        var max = (start.Kind, end.Kind) switch
        {
            (GridPlacementKind.Line, GridPlacementKind.Line) => start.Value == end.Value ? start.Line + 1 : OriginZeroLine.Max(start.Line, end.Line),
            (GridPlacementKind.Line, GridPlacementKind.Auto) => start.Line + 1,
            (GridPlacementKind.Line, GridPlacementKind.Span) => start.Line + end.Value,
            (GridPlacementKind.Auto, GridPlacementKind.Line) => end.Line,
            (GridPlacementKind.Span, GridPlacementKind.Line) => end.Line,
            _ => default,
        };

        var span = start.Kind != GridPlacementKind.Line && end.Kind != GridPlacementKind.Line ? oz.IndefiniteSpan() : 1;
        return (min, max, span);
    }

    private static bool IsInFlowGridChild(in LayoutStyle style) => style.Display != Display.None && style.Position != Position.Absolute;

    /// <summary>
    /// 8.5. Grid Item Placement Algorithm: places the in-flow children into the grid, growing the implicit grid as
    /// needed. Port of <c>place_grid_items</c>. Returns the number of items written to <paramref name="items"/>.
    /// </summary>
    private int PlaceGridItems(
        NodeId node,
        ref CellOccupancyMatrix matrix,
        GridItem[] items,
        GridAutoFlow gridAutoFlow,
        AlignItems alignItems,
        AlignItems justifyItems)
    {
        var primaryAxis = gridAutoFlow.PrimaryAxis();
        var secondaryAxis = primaryAxis.Other();
        var explicitColCount = matrix.TrackCounts(AbsoluteAxis.Horizontal).Explicit;
        var explicitRowCount = matrix.TrackCounts(AbsoluteAxis.Vertical).Explicit;
        var childCount = ChildCountOf(node);
        var itemCount = 0;

        // 1. Place children with definite positions.
        for (var index = 0; index < childCount; index++)
        {
            var child = ChildAt(node, index);
            ref readonly var style = ref StyleOf(child);
            if (!IsInFlowGridChild(style))
            {
                continue;
            }

            var placement = OriginZeroPlacement(style, explicitColCount, explicitRowCount);
            if (!placement.Horizontal.IsDefinite() || !placement.Vertical.IsDefinite())
            {
                continue;
            }

            var primarySpan = placement.Get(primaryAxis).ResolveDefiniteGridLines();
            var secondarySpan = placement.Get(secondaryAxis).ResolveDefiniteGridLines();
            RecordGridPlacement(ref matrix, items, ref itemCount, child, index, style, alignItems, justifyItems, primaryAxis, primarySpan, secondarySpan, CellOccupancyState.DefinitelyPlaced);
        }

        // 2. Place remaining children with definite secondary axis positions.
        for (var index = 0; index < childCount; index++)
        {
            var child = ChildAt(node, index);
            ref readonly var style = ref StyleOf(child);
            if (!IsInFlowGridChild(style))
            {
                continue;
            }

            var placement = OriginZeroPlacement(style, explicitColCount, explicitRowCount);
            if (!placement.Get(secondaryAxis).IsDefinite() || placement.Get(primaryAxis).IsDefinite())
            {
                continue;
            }

            var (primarySpan, secondarySpan) = PlaceDefiniteSecondaryAxisItem(matrix, placement, gridAutoFlow);
            RecordGridPlacement(ref matrix, items, ref itemCount, child, index, style, alignItems, justifyItems, primaryAxis, primarySpan, secondarySpan, CellOccupancyState.AutoPlaced);
        }

        // 3. The implicit grid's column count is already accounted for by the size estimate and by the matrix growing
        //    in MarkAreaAs.

        // 4. Position the remaining grid items.
        var primaryNegTracks = matrix.TrackCounts(primaryAxis).NegativeImplicit;
        var secondaryNegTracks = matrix.TrackCounts(secondaryAxis).NegativeImplicit;
        var gridStartPosition = (new OriginZeroLine(-primaryNegTracks), new OriginZeroLine(-secondaryNegTracks));
        var gridPosition = gridStartPosition;
        for (var index = 0; index < childCount; index++)
        {
            var child = ChildAt(node, index);
            ref readonly var style = ref StyleOf(child);
            if (!IsInFlowGridChild(style))
            {
                continue;
            }

            var placement = OriginZeroPlacement(style, explicitColCount, explicitRowCount);
            if (placement.Get(secondaryAxis).IsDefinite())
            {
                continue;
            }

            var (primarySpan, secondarySpan) = PlaceIndefinitelyPositionedItem(matrix, placement, gridAutoFlow, gridPosition);
            RecordGridPlacement(ref matrix, items, ref itemCount, child, index, style, alignItems, justifyItems, primaryAxis, primarySpan, secondarySpan, CellOccupancyState.AutoPlaced);

            // Dense placement restarts every search from the grid start; sparse continues after the last item.
            gridPosition = gridAutoFlow.IsDense() ? gridStartPosition : (primarySpan.End, secondarySpan.Start);
        }

        return itemCount;
    }

    private readonly record struct InBothAxes(Line<OzPlacement> Horizontal, Line<OzPlacement> Vertical)
    {
        public Line<OzPlacement> Get(AbsoluteAxis axis) => axis switch
        {
            AbsoluteAxis.Horizontal => Horizontal,
            AbsoluteAxis.Vertical => Vertical,
            _ => throw new ArgumentOutOfRangeException(nameof(axis)),
        };
    }

    private static InBothAxes OriginZeroPlacement(in LayoutStyle style, int explicitColCount, int explicitRowCount) =>
        new(style.GridColumn.IntoOriginZero(explicitColCount), style.GridRow.IntoOriginZero(explicitRowCount));

    /// <summary>Step 2: places an item whose secondary axis position is definite. Port of <c>place_definite_secondary_axis_item</c>.</summary>
    private static (Line<OriginZeroLine> Primary, Line<OriginZeroLine> Secondary) PlaceDefiniteSecondaryAxisItem(
        in CellOccupancyMatrix matrix, InBothAxes placement, GridAutoFlow autoFlow)
    {
        var primaryAxis = autoFlow.PrimaryAxis();
        var secondaryAxis = primaryAxis.Other();

        var secondaryAxisPlacement = placement.Get(secondaryAxis).ResolveDefiniteGridLines();
        var primaryAxisGridStartLine = matrix.TrackCounts(primaryAxis).ImplicitStartLine;
        var position = autoFlow.IsDense()
            ? primaryAxisGridStartLine
            : matrix.LastOfType(primaryAxis, secondaryAxisPlacement.Start, CellOccupancyState.AutoPlaced) ?? primaryAxisGridStartLine;

        while (true)
        {
            var primaryAxisPlacement = placement.Get(primaryAxis).ResolveIndefiniteGridTracks(position);
            if (matrix.LineAreaIsUnoccupied(primaryAxis, primaryAxisPlacement, secondaryAxisPlacement))
            {
                return (primaryAxisPlacement, secondaryAxisPlacement);
            }

            position += 1;
        }
    }

    /// <summary>Step 4: places an item without a definite secondary axis position. Port of <c>place_indefinitely_positioned_item</c>.</summary>
    private static (Line<OriginZeroLine> Primary, Line<OriginZeroLine> Secondary) PlaceIndefinitelyPositionedItem(
        in CellOccupancyMatrix matrix, InBothAxes placement, GridAutoFlow autoFlow, (OriginZeroLine Primary, OriginZeroLine Secondary) gridPosition)
    {
        var primaryAxis = autoFlow.PrimaryAxis();
        var primaryPlacementStyle = placement.Get(primaryAxis);
        var secondaryPlacementStyle = placement.Get(primaryAxis.Other());

        var secondarySpanLength = secondaryPlacementStyle.IndefiniteSpan();
        var primaryAxisGridStartLine = matrix.TrackCounts(primaryAxis).ImplicitStartLine;
        var primaryAxisGridEndLine = matrix.TrackCounts(primaryAxis).ImplicitEndLine;
        var secondaryAxisGridStartLine = matrix.TrackCounts(primaryAxis.Other()).ImplicitStartLine;

        var (primaryIdx, secondaryIdx) = gridPosition;

        if (primaryPlacementStyle.IsDefinite())
        {
            var primarySpan = primaryPlacementStyle.ResolveDefiniteGridLines();

            // Dense flow searches from the first track; sparse flow moves on to the next track when the item would
            // otherwise be placed before the previous one.
            secondaryIdx = autoFlow.IsDense()
                ? secondaryAxisGridStartLine
                : primarySpan.Start < primaryIdx ? secondaryIdx + 1 : secondaryIdx;

            while (true)
            {
                var secondarySpan = new Line<OriginZeroLine>(secondaryIdx, secondaryIdx + secondarySpanLength);
                if (!matrix.LineAreaIsUnoccupied(primaryAxis, primarySpan, secondarySpan))
                {
                    secondaryIdx += 1;
                    continue;
                }

                return (primarySpan, secondarySpan);
            }
        }
        else
        {
            var primarySpanLength = primaryPlacementStyle.IndefiniteSpan();

            // Search along the primary axis to the end of the existing tracks, then move on to the next secondary
            // track, until the item fits.
            while (true)
            {
                var primarySpan = new Line<OriginZeroLine>(primaryIdx, primaryIdx + primarySpanLength);
                var secondarySpan = new Line<OriginZeroLine>(secondaryIdx, secondaryIdx + secondarySpanLength);

                if (primarySpan.End > primaryAxisGridEndLine)
                {
                    secondaryIdx += 1;
                    primaryIdx = primaryAxisGridStartLine;
                    continue;
                }

                if (!matrix.LineAreaIsUnoccupied(primaryAxis, primarySpan, secondarySpan))
                {
                    primaryIdx += 1;
                    continue;
                }

                return (primarySpan, secondarySpan);
            }
        }
    }

    /// <summary>Marks the item's area as occupied and records the item. Port of <c>record_grid_placement</c>.</summary>
    private static void RecordGridPlacement(
        ref CellOccupancyMatrix matrix,
        GridItem[] items,
        ref int itemCount,
        NodeId node,
        int index,
        in LayoutStyle style,
        AlignItems parentAlignItems,
        AlignItems parentJustifyItems,
        AbsoluteAxis primaryAxis,
        Line<OriginZeroLine> primarySpan,
        Line<OriginZeroLine> secondarySpan,
        CellOccupancyState placementType)
    {
        matrix.MarkAreaAs(primaryAxis, primarySpan, secondarySpan, placementType);

        var (colSpan, rowSpan) = primaryAxis switch
        {
            AbsoluteAxis.Horizontal => (primarySpan, secondarySpan),
            AbsoluteAxis.Vertical => (secondarySpan, primarySpan),
            _ => throw new ArgumentOutOfRangeException(nameof(primaryAxis)),
        };

        items[itemCount++] = new GridItem
        {
            Node = node,
            SourceOrder = index,
            Row = rowSpan,
            Column = colSpan,
            Overflow = style.Overflow,
            BoxSizing = style.BoxSizing,
            Size = style.Size,
            MinSize = style.MinSize,
            MaxSize = style.MaxSize,
            AspectRatio = style.AspectRatio,
            Padding = style.Padding,
            Border = style.Border,
            Margin = style.Margin,
            AlignSelf = style.AlignSelf ?? parentAlignItems.ToAlignSelf(),
            JustifySelf = style.JustifySelf ?? parentJustifyItems.ToAlignSelf(),
        };
    }

    /// <summary>
    /// Writes the tracks and gutters of one axis (explicit and implicit) into <paramref name="tracks"/> and returns
    /// how many were written (<c>2 * counts.Len + 1</c>). Port of <c>initialize_grid_tracks</c>.
    /// </summary>
    private static int InitializeGridTracks(
        Span<GridTrack> tracks, TrackCounts counts, in LayoutStyle style, AbsoluteAxis axis, in CellOccupancyMatrix matrix)
    {
        var trackTemplate = GridTemplate(style, axis);
        var autoTracks = GridAutoTracks(style, axis);
        var gap = GridGap(style, axis);
        var count = 0;

        tracks[count++] = GridTrack.Gutter(gap);

        // Negative implicit tracks cycle the auto tracks backwards from the explicit grid.
        if (counts.NegativeImplicit > 0)
        {
            if (autoTracks.IsEmpty)
            {
                CreateImplicitTracks(tracks, ref count, counts.NegativeImplicit, [], 0, gap);
            }
            else
            {
                var offset = autoTracks.Length - (counts.NegativeImplicit % autoTracks.Length);
                CreateImplicitTracks(tracks, ref count, counts.NegativeImplicit, autoTracks, offset, gap);
            }
        }

        var currentTrackIndex = counts.NegativeImplicit;

        // A count of zero can come from an invalid template, which must then be ignored.
        if (counts.Explicit > 0)
        {
            foreach (var def in trackTemplate)
            {
                if (def.Repetition is not { } repetition)
                {
                    tracks[count++] = GridTrack.New(def.Single.Min, def.Single.Max);
                    tracks[count++] = GridTrack.Gutter(gap);
                    currentTrackIndex++;
                    continue;
                }

                var repeated = def.RepeatedTrackSpan;
                switch (repetition.Kind)
                {
                    case RepetitionKind.Count:
                        for (var i = 0; i < repeated.Length * repetition.Value; i++)
                        {
                            var sizing = repeated[i % repeated.Length];
                            tracks[count++] = GridTrack.New(sizing.Min, sizing.Max);
                            tracks[count++] = GridTrack.Gutter(gap);
                            currentTrackIndex++;
                        }

                        break;
                    case RepetitionKind.AutoFill:
                    case RepetitionKind.AutoFit:
                        var autoRepeatedTrackCount = counts.Explicit - (trackTemplate.Length - 1);
                        for (var i = 0; i < autoRepeatedTrackCount; i++)
                        {
                            var sizing = repeated[i % repeated.Length];
                            var track = GridTrack.New(sizing.Min, sizing.Max);
                            var gutter = GridTrack.Gutter(gap);

                            // Auto-fit tracks that don't contain items collapse.
                            if (repetition.Kind == RepetitionKind.AutoFit && !matrix.IsOccupied(axis, currentTrackIndex))
                            {
                                track.Collapse();
                                gutter.Collapse();
                            }

                            tracks[count++] = track;
                            tracks[count++] = gutter;
                            currentTrackIndex++;
                        }

                        break;
                    default:
                        throw new InvalidOperationException("invalid repetition count");
                }
            }
        }

        var gridAreaTracks = counts.NegativeImplicit + counts.Explicit - currentTrackIndex;

        // Positive implicit tracks cycle the auto tracks forwards.
        CreateImplicitTracks(tracks, ref count, counts.PositiveImplicit + gridAreaTracks, autoTracks, 0, gap);

        // The outer grid lines collapse.
        tracks[0].Collapse();
        tracks[count - 1].Collapse();
        return count;
    }

    private static void CreateImplicitTracks(
        Span<GridTrack> tracks, ref int count, int trackCount, ReadOnlySpan<TrackSizingFunction> autoTracks, int offset, LengthPercentage gap)
    {
        for (var i = 0; i < trackCount; i++)
        {
            var def = autoTracks.IsEmpty ? TrackSizingFunction.Auto : autoTracks[(offset + i) % autoTracks.Length];
            tracks[count++] = GridTrack.New(def.Min, def.Max);
            tracks[count++] = GridTrack.Gutter(gap);
        }
    }
}
