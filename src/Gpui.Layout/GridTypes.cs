using System.Buffers;
using System.Runtime.CompilerServices;

namespace Gpui.Layout;

// Port of taffy/src/compute/grid/types (Taffy 0.9.2) and the grid parts of taffy/src/geometry.rs.

/// <summary>A logical axis: inline is horizontal and block is vertical (GPUI has no writing modes).</summary>
internal enum AbstractAxis : byte
{
    Inline,
    Block,
}

internal static class GridAxisHelpers
{
    public static AbstractAxis Other(this AbstractAxis axis) => axis switch
    {
        AbstractAxis.Inline => AbstractAxis.Block,
        AbstractAxis.Block => AbstractAxis.Inline,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public static AbsoluteAxis ToAbsolute(this AbstractAxis axis) => axis switch
    {
        AbstractAxis.Inline => AbsoluteAxis.Horizontal,
        AbstractAxis.Block => AbsoluteAxis.Vertical,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public static AbsoluteAxis Other(this AbsoluteAxis axis) => axis switch
    {
        AbsoluteAxis.Horizontal => AbsoluteAxis.Vertical,
        AbsoluteAxis.Vertical => AbsoluteAxis.Horizontal,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Get<T>(this Size<T> size, AbstractAxis axis) => axis switch
    {
        AbstractAxis.Inline => size.Width,
        AbstractAxis.Block => size.Height,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public static Size<T> With<T>(this Size<T> size, AbstractAxis axis, T value) => axis switch
    {
        AbstractAxis.Inline => size with { Width = value },
        AbstractAxis.Block => size with { Height = value },
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public static T Get<T>(this Point<T> point, AbstractAxis axis) => axis switch
    {
        AbstractAxis.Inline => point.X,
        AbstractAxis.Block => point.Y,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public static bool IsDense(this GridAutoFlow flow) => flow switch
    {
        GridAutoFlow.Row or GridAutoFlow.Column => false,
        GridAutoFlow.RowDense or GridAutoFlow.ColumnDense => true,
        _ => throw new ArgumentOutOfRangeException(nameof(flow)),
    };

    public static AbsoluteAxis PrimaryAxis(this GridAutoFlow flow) => flow switch
    {
        GridAutoFlow.Row or GridAutoFlow.RowDense => AbsoluteAxis.Horizontal,
        GridAutoFlow.Column or GridAutoFlow.ColumnDense => AbsoluteAxis.Vertical,
        _ => throw new ArgumentOutOfRangeException(nameof(flow)),
    };

    public static AlignSelf ToAlignSelf(this AlignItems value) => value switch
    {
        AlignItems.Start => AlignSelf.Start,
        AlignItems.End => AlignSelf.End,
        AlignItems.FlexStart => AlignSelf.FlexStart,
        AlignItems.FlexEnd => AlignSelf.FlexEnd,
        AlignItems.Center => AlignSelf.Center,
        AlignItems.Baseline => AlignSelf.Baseline,
        AlignItems.Stretch => AlignSelf.Stretch,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static AlignContent ToAlignContent(this JustifyContent value) => value switch
    {
        JustifyContent.Start => AlignContent.Start,
        JustifyContent.End => AlignContent.End,
        JustifyContent.FlexStart => AlignContent.FlexStart,
        JustifyContent.FlexEnd => AlignContent.FlexEnd,
        JustifyContent.Center => AlignContent.Center,
        JustifyContent.Stretch => AlignContent.Stretch,
        JustifyContent.SpaceBetween => AlignContent.SpaceBetween,
        JustifyContent.SpaceEvenly => AlignContent.SpaceEvenly,
        JustifyContent.SpaceAround => AlignContent.SpaceAround,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    public static Line<GridPlacement> GridPlacement(this in LayoutStyle style, AbsoluteAxis axis) => axis switch
    {
        AbsoluteAxis.Horizontal => style.GridColumn,
        AbsoluteAxis.Vertical => style.GridRow,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };
}

/// <summary>
/// A grid line in "origin-zero" coordinates: 0 is the start line of the explicit grid, negative lines lie in the
/// implicit grid before it. Port of <c>OriginZeroLine</c>.
/// </summary>
internal readonly record struct OriginZeroLine(int Value) : IComparable<OriginZeroLine>
{
    public static OriginZeroLine operator +(OriginZeroLine a, int b) => new(a.Value + b);

    public static OriginZeroLine operator -(OriginZeroLine a, int b) => new(a.Value - b);

    public static bool operator <(OriginZeroLine a, OriginZeroLine b) => a.Value < b.Value;

    public static bool operator >(OriginZeroLine a, OriginZeroLine b) => a.Value > b.Value;

    public static bool operator <=(OriginZeroLine a, OriginZeroLine b) => a.Value <= b.Value;

    public static bool operator >=(OriginZeroLine a, OriginZeroLine b) => a.Value >= b.Value;

    public static OriginZeroLine Min(OriginZeroLine a, OriginZeroLine b) => a.Value <= b.Value ? a : b;

    public static OriginZeroLine Max(OriginZeroLine a, OriginZeroLine b) => a.Value >= b.Value ? a : b;

    public int CompareTo(OriginZeroLine other) => Value.CompareTo(other.Value);

    /// <summary>Converts a CSS grid line (1-based, negative from the end) to origin-zero. Line 0 is invalid.</summary>
    public static OriginZeroLine FromGridLine(short line, int explicitTrackCount) => line switch
    {
        > 0 => new(line - 1),
        < 0 => new(line + explicitTrackCount + 1),
        0 => throw new InvalidOperationException("grid line 0 is invalid"),
    };

    public int ImpliedNegativeImplicitTracks() => Value < 0 ? -Value : 0;

    public int ImpliedPositiveImplicitTracks(int explicitTrackCount) => Value > explicitTrackCount ? Value - explicitTrackCount : 0;

    /// <summary>The index of this line in a track vector (lines and tracks interleaved), or null when out of range.</summary>
    public int? TryIntoTrackVecIndex(TrackCounts counts)
    {
        if (Value < -counts.NegativeImplicit || Value > counts.Explicit + counts.PositiveImplicit)
        {
            return null;
        }

        return 2 * (Value + counts.NegativeImplicit);
    }

    public int IntoTrackVecIndex(TrackCounts counts) =>
        TryIntoTrackVecIndex(counts) ?? throw new InvalidOperationException("origin-zero grid line is outside the grid");
}

internal static class OriginZeroLineHelpers
{
    public static int Span(this Line<OriginZeroLine> line) => Math.Max(line.End.Value - line.Start.Value, 0);
}

/// <summary>The number of tracks before, in and after the explicit grid in one axis. Port of <c>TrackCounts</c>.</summary>
internal record struct TrackCounts(int NegativeImplicit, int Explicit, int PositiveImplicit)
{
    public readonly int Len => NegativeImplicit + Explicit + PositiveImplicit;

    public readonly OriginZeroLine ImplicitStartLine => new(-NegativeImplicit);

    public readonly OriginZeroLine ImplicitEndLine => new(Explicit + PositiveImplicit);

    public readonly int OzLineToNextTrack(OriginZeroLine line) => line.Value + NegativeImplicit;

    public readonly OriginZeroLine TrackToPrevOzLine(int index) => new(index - NegativeImplicit);
}

/// <summary>A grid placement in origin-zero coordinates (named lines already resolved).</summary>
internal readonly record struct OzPlacement(GridPlacementKind Kind, int Value)
{
    public static OzPlacement Auto => default;

    public OriginZeroLine Line => new(Value);

    public static OzPlacement From(GridPlacement placement, int explicitTrackCount) => placement.Kind switch
    {
        GridPlacementKind.Auto => Auto,
        GridPlacementKind.Span => new(GridPlacementKind.Span, placement.Value),
        // Grid line zero is invalid, so it is treated as auto.
        GridPlacementKind.Line => placement.Value == 0
            ? Auto
            : new(GridPlacementKind.Line, OriginZeroLine.FromGridLine(placement.Value, explicitTrackCount).Value),
        _ => throw new ArgumentOutOfRangeException(nameof(placement)),
    };
}

internal static class OzPlacementHelpers
{
    public static Line<OzPlacement> IntoOriginZero(this Line<GridPlacement> line, int explicitTrackCount) =>
        new(OzPlacement.From(line.Start, explicitTrackCount), OzPlacement.From(line.End, explicitTrackCount));

    public static bool IsDefinite(this Line<OzPlacement> line) =>
        line.Start.Kind == GridPlacementKind.Line || line.End.Kind == GridPlacementKind.Line;

    public static int IndefiniteSpan(this Line<OzPlacement> line) => (line.Start.Kind, line.End.Kind) switch
    {
        (GridPlacementKind.Line, GridPlacementKind.Auto) => 1,
        (GridPlacementKind.Auto, GridPlacementKind.Line) => 1,
        (GridPlacementKind.Auto, GridPlacementKind.Auto) => 1,
        (GridPlacementKind.Line, GridPlacementKind.Span) => line.End.Value,
        (GridPlacementKind.Span, GridPlacementKind.Line) => line.Start.Value,
        (GridPlacementKind.Span, GridPlacementKind.Auto) => line.Start.Value,
        (GridPlacementKind.Auto, GridPlacementKind.Span) => line.End.Value,
        (GridPlacementKind.Span, GridPlacementKind.Span) => line.Start.Value,
        _ => throw new InvalidOperationException("IndefiniteSpan should only be called on indefinite grid tracks"),
    };

    public static Line<OriginZeroLine> ResolveDefiniteGridLines(this Line<OzPlacement> line) => (line.Start.Kind, line.End.Kind) switch
    {
        (GridPlacementKind.Line, GridPlacementKind.Line) => line.Start.Value == line.End.Value
            ? new(line.Start.Line, line.Start.Line + 1)
            : new(OriginZeroLine.Min(line.Start.Line, line.End.Line), OriginZeroLine.Max(line.Start.Line, line.End.Line)),
        (GridPlacementKind.Line, GridPlacementKind.Span) => new(line.Start.Line, line.Start.Line + line.End.Value),
        (GridPlacementKind.Line, GridPlacementKind.Auto) => new(line.Start.Line, line.Start.Line + 1),
        (GridPlacementKind.Span, GridPlacementKind.Line) => new(line.End.Line - line.Start.Value, line.End.Line),
        (GridPlacementKind.Auto, GridPlacementKind.Line) => new(line.End.Line - 1, line.End.Line),
        _ => throw new InvalidOperationException("ResolveDefiniteGridLines should only be called on definite grid tracks"),
    };

    public static Line<OriginZeroLine?> ResolveAbsolutelyPositionedGridTracks(this Line<OzPlacement> line) => (line.Start.Kind, line.End.Kind) switch
    {
        (GridPlacementKind.Line, GridPlacementKind.Line) => line.Start.Value == line.End.Value
            ? new(line.Start.Line, line.Start.Line + 1)
            : new(OriginZeroLine.Min(line.Start.Line, line.End.Line), OriginZeroLine.Max(line.Start.Line, line.End.Line)),
        (GridPlacementKind.Line, GridPlacementKind.Span) => new(line.Start.Line, line.Start.Line + line.End.Value),
        (GridPlacementKind.Line, GridPlacementKind.Auto) => new(line.Start.Line, null),
        (GridPlacementKind.Span, GridPlacementKind.Line) => new(line.End.Line - line.Start.Value, line.End.Line),
        (GridPlacementKind.Auto, GridPlacementKind.Line) => new(null, line.End.Line),
        _ => new(null, null),
    };

    public static Line<OriginZeroLine> ResolveIndefiniteGridTracks(this Line<OzPlacement> line, OriginZeroLine start) => (line.Start.Kind, line.End.Kind) switch
    {
        (GridPlacementKind.Auto, GridPlacementKind.Auto) => new(start, start + 1),
        (GridPlacementKind.Span, GridPlacementKind.Auto) => new(start, start + line.Start.Value),
        (GridPlacementKind.Auto, GridPlacementKind.Span) => new(start, start + line.End.Value),
        (GridPlacementKind.Span, GridPlacementKind.Span) => new(start, start + line.Start.Value),
        _ => throw new InvalidOperationException("ResolveIndefiniteGridTracks should only be called on indefinite grid tracks"),
    };
}

/// <summary>Whether a grid track is a real track or the gutter (gap) between two tracks.</summary>
internal enum GridTrackKind : byte
{
    Track,
    Gutter,
}

/// <summary>
/// A row or column of the grid, or a gutter between two of them, with its sizing state. Port of <c>GridTrack</c>.
/// Track vectors interleave gutters and tracks: index 0 is the leading gutter (collapsed), odd indices are tracks.
/// </summary>
internal struct GridTrack
{
    public GridTrackKind Kind;
    public bool IsCollapsed;
    public MinTrackSizingFunction MinTrackSizingFunction;
    public MaxTrackSizingFunction MaxTrackSizingFunction;
    public float Offset;
    public float BaseSize;
    public float GrowthLimit;
    public float ContentAlignmentAdjustment;
    public float ItemIncurredIncrease;
    public float BaseSizePlannedIncrease;
    public float GrowthLimitPlannedIncrease;
    public bool InfinitelyGrowable;

    public static GridTrack New(MinTrackSizingFunction min, MaxTrackSizingFunction max) =>
        new() { Kind = GridTrackKind.Track, MinTrackSizingFunction = min, MaxTrackSizingFunction = max };

    public static GridTrack Gutter(LengthPercentage size) =>
        new() { Kind = GridTrackKind.Gutter, MinTrackSizingFunction = size, MaxTrackSizingFunction = size };

    public void Collapse()
    {
        IsCollapsed = true;
        MinTrackSizingFunction = MinTrackSizingFunction.Zero;
        MaxTrackSizingFunction = MaxTrackSizingFunction.Zero;
    }

    public readonly bool IsFlexible => MaxTrackSizingFunction.IsFr;

    public readonly bool UsesPercentage => MinTrackSizingFunction.UsesPercentage || MaxTrackSizingFunction.UsesPercentage;

    public readonly bool HasIntrinsicSizingFunction => MinTrackSizingFunction.IsIntrinsic || MaxTrackSizingFunction.IsIntrinsic;

    public readonly float FitContentLimit(float? axisAvailableGridSpace) => MaxTrackSizingFunction.Kind switch
    {
        MaxTrackSizingKind.FitContentLength => MaxTrackSizingFunction.Value,
        MaxTrackSizingKind.FitContentPercent => axisAvailableGridSpace is { } space ? space * MaxTrackSizingFunction.Value : float.PositiveInfinity,
        _ => float.PositiveInfinity,
    };

    public readonly float FitContentLimitedGrowthLimit(float? axisAvailableGridSpace) =>
        LayoutMath.Min(GrowthLimit, FitContentLimit(axisAvailableGridSpace));

    public readonly float FlexFactor => MaxTrackSizingFunction.IsFr ? MaxTrackSizingFunction.Value : 0f;
}

/// <summary>A grid item (in-flow child) with its placement and cached size contributions. Port of <c>GridItem</c>.</summary>
internal struct GridItem
{
    public NodeId Node;
    public int SourceOrder;
    public Line<OriginZeroLine> Row;
    public Line<OriginZeroLine> Column;
    public Point<Overflow> Overflow;
    public BoxSizing BoxSizing;
    public Size<Dimension> Size;
    public Size<Dimension> MinSize;
    public Size<Dimension> MaxSize;
    public float? AspectRatio;
    public Rect<LengthPercentage> Padding;
    public Rect<LengthPercentage> Border;
    public Rect<LengthPercentageAuto> Margin;
    public AlignSelf AlignSelf;
    public AlignSelf JustifySelf;
    public float? Baseline;
    public float BaselineShim;
    public Line<int> RowIndexes;
    public Line<int> ColumnIndexes;
    public bool CrossesFlexibleRow;
    public bool CrossesFlexibleColumn;
    public bool CrossesIntrinsicRow;
    public bool CrossesIntrinsicColumn;
    public Size<float?>? AvailableSpaceCache;
    public Size<float?> MinContentContributionCache;
    public Size<float?> MinimumContributionCache;
    public Size<float?> MaxContentContributionCache;
    public float YPosition;
    public float Height;

    public readonly Line<OriginZeroLine> Placement(AbstractAxis axis) => axis switch
    {
        AbstractAxis.Block => Row,
        AbstractAxis.Inline => Column,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public readonly Line<int> PlacementIndexes(AbstractAxis axis) => axis switch
    {
        AbstractAxis.Block => RowIndexes,
        AbstractAxis.Inline => ColumnIndexes,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    /// <summary>The start index and length of the tracks (and inner gutters) the item spans, excluding its outer lines.</summary>
    public readonly (int Start, int Length) TrackRangeExcludingLines(AbstractAxis axis)
    {
        var indexes = PlacementIndexes(axis);
        return (indexes.Start + 1, indexes.End - (indexes.Start + 1));
    }

    public readonly int Span(AbstractAxis axis) => Placement(axis).Span();

    public readonly bool CrossesFlexibleTrack(AbstractAxis axis) => axis switch
    {
        AbstractAxis.Inline => CrossesFlexibleColumn,
        AbstractAxis.Block => CrossesFlexibleRow,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public readonly bool CrossesIntrinsicTrack(AbstractAxis axis) => axis switch
    {
        AbstractAxis.Inline => CrossesIntrinsicColumn,
        AbstractAxis.Block => CrossesIntrinsicRow,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };
}

/// <summary>The occupancy of one grid cell during placement.</summary>
internal enum CellOccupancyState : byte
{
    Unoccupied,
    DefinitelyPlaced,
    AutoPlaced,
}

/// <summary>
/// Which cells of the grid are occupied, grown as placement adds implicit tracks. Port of
/// <c>CellOccupancyMatrix</c>. The cell storage is rented from the array pool; call <see cref="Dispose"/>.
/// </summary>
internal struct CellOccupancyMatrix : IDisposable
{
    private CellOccupancyState[] _cells;
    private int _rows;
    private int _cols;
    private TrackCounts _columns;
    private TrackCounts _rowCounts;

    public CellOccupancyMatrix(TrackCounts columns, TrackCounts rows)
    {
        _rows = rows.Len;
        _cols = columns.Len;
        _columns = columns;
        _rowCounts = rows;
        _cells = ArrayPool<CellOccupancyState>.Shared.Rent(Math.Max(_rows * _cols, 1));
        _cells.AsSpan(0, _rows * _cols).Clear();
    }

    public readonly TrackCounts TrackCounts(AbsoluteAxis axis) => axis switch
    {
        AbsoluteAxis.Horizontal => _columns,
        AbsoluteAxis.Vertical => _rowCounts,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    private readonly CellOccupancyState Get(int row, int col) => _cells[(row * _cols) + col];

    private readonly bool IsAreaInRange(AbsoluteAxis primaryAxis, (int Start, int End) primary, (int Start, int End) secondary)
    {
        if (primary.Start < 0 || primary.End > TrackCounts(primaryAxis).Len)
        {
            return false;
        }

        if (secondary.Start < 0 || secondary.End > TrackCounts(primaryAxis.Other()).Len)
        {
            return false;
        }

        return true;
    }

    private void ExpandToFitRange((int Start, int End) rowRange, (int Start, int End) colRange)
    {
        var reqNegativeRows = Math.Max(-rowRange.Start, 0);
        var reqPositiveRows = Math.Max(rowRange.End - _rowCounts.Len, 0);
        var reqNegativeCols = Math.Max(-colRange.Start, 0);
        var reqPositiveCols = Math.Max(colRange.End - _columns.Len, 0);

        var oldRows = _rows;
        var oldCols = _cols;
        var newRows = oldRows + reqNegativeRows + reqPositiveRows;
        var newCols = oldCols + reqNegativeCols + reqPositiveCols;

        var data = ArrayPool<CellOccupancyState>.Shared.Rent(Math.Max(newRows * newCols, 1));
        data.AsSpan(0, newRows * newCols).Clear();
        for (var row = 0; row < oldRows; row++)
        {
            _cells.AsSpan(row * oldCols, oldCols).CopyTo(data.AsSpan(((row + reqNegativeRows) * newCols) + reqNegativeCols));
        }

        ArrayPool<CellOccupancyState>.Shared.Return(_cells);
        _cells = data;
        _rows = newRows;
        _cols = newCols;
        _rowCounts.NegativeImplicit += reqNegativeRows;
        _rowCounts.PositiveImplicit += reqPositiveRows;
        _columns.NegativeImplicit += reqNegativeCols;
        _columns.PositiveImplicit += reqPositiveCols;
    }

    private static (int Start, int End) OzLineRangeToTrackRange(TrackCounts counts, Line<OriginZeroLine> input) =>
        (counts.OzLineToNextTrack(input.Start), counts.OzLineToNextTrack(input.End));

    public void MarkAreaAs(AbsoluteAxis primaryAxis, Line<OriginZeroLine> primarySpan, Line<OriginZeroLine> secondarySpan, CellOccupancyState value)
    {
        var (rowSpan, columnSpan) = primaryAxis switch
        {
            AbsoluteAxis.Horizontal => (secondarySpan, primarySpan),
            AbsoluteAxis.Vertical => (primarySpan, secondarySpan),
            _ => throw new ArgumentOutOfRangeException(nameof(primaryAxis)),
        };

        var colRange = OzLineRangeToTrackRange(_columns, columnSpan);
        var rowRange = OzLineRangeToTrackRange(_rowCounts, rowSpan);

        // Expand the grid to fit the area if needed, then re-resolve the ranges as the indexes may have changed.
        if (!IsAreaInRange(AbsoluteAxis.Horizontal, colRange, rowRange))
        {
            ExpandToFitRange(rowRange, colRange);
            colRange = OzLineRangeToTrackRange(_columns, columnSpan);
            rowRange = OzLineRangeToTrackRange(_rowCounts, rowSpan);
        }

        for (var x = rowRange.Start; x < rowRange.End; x++)
        {
            for (var y = colRange.Start; y < colRange.End; y++)
            {
                _cells[(x * _cols) + y] = value;
            }
        }
    }

    public readonly bool LineAreaIsUnoccupied(AbsoluteAxis primaryAxis, Line<OriginZeroLine> primarySpan, Line<OriginZeroLine> secondarySpan)
    {
        var primaryRange = OzLineRangeToTrackRange(TrackCounts(primaryAxis), primarySpan);
        var secondaryRange = OzLineRangeToTrackRange(TrackCounts(primaryAxis.Other()), secondarySpan);
        return TrackAreaIsUnoccupied(primaryAxis, primaryRange, secondaryRange);
    }

    private readonly bool TrackAreaIsUnoccupied(AbsoluteAxis primaryAxis, (int Start, int End) primaryRange, (int Start, int End) secondaryRange)
    {
        var (rowRange, colRange) = primaryAxis switch
        {
            AbsoluteAxis.Horizontal => (secondaryRange, primaryRange),
            AbsoluteAxis.Vertical => (primaryRange, secondaryRange),
            _ => throw new ArgumentOutOfRangeException(nameof(primaryAxis)),
        };

        // Out of bounds cells are considered unoccupied.
        for (var x = rowRange.Start; x < rowRange.End; x++)
        {
            for (var y = colRange.Start; y < colRange.End; y++)
            {
                if ((uint)x >= (uint)_rows || (uint)y >= (uint)_cols)
                {
                    continue;
                }

                if (Get(x, y) != CellOccupancyState.Unoccupied)
                {
                    return false;
                }
            }
        }

        return true;
    }

    public readonly bool RowIsOccupied(int rowIndex)
    {
        if (rowIndex >= _rows)
        {
            return false;
        }

        foreach (var cell in _cells.AsSpan(rowIndex * _cols, _cols))
        {
            if (cell != CellOccupancyState.Unoccupied)
            {
                return true;
            }
        }

        return false;
    }

    public readonly bool ColumnIsOccupied(int columnIndex)
    {
        if (columnIndex >= _cols)
        {
            return false;
        }

        for (var row = 0; row < _rows; row++)
        {
            if (Get(row, columnIndex) != CellOccupancyState.Unoccupied)
            {
                return true;
            }
        }

        return false;
    }

    public readonly bool IsOccupied(AbsoluteAxis axis, int index) => axis switch
    {
        AbsoluteAxis.Horizontal => ColumnIsOccupied(index),
        AbsoluteAxis.Vertical => RowIsOccupied(index),
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    /// <summary>
    /// The origin-zero line before the last cell of state <paramref name="kind"/> in the track of the other axis that
    /// starts at <paramref name="startAt"/>, searching along <paramref name="trackType"/>.
    /// </summary>
    public readonly OriginZeroLine? LastOfType(AbsoluteAxis trackType, OriginZeroLine startAt, CellOccupancyState kind)
    {
        var trackCounts = TrackCounts(trackType.Other());
        var trackComputedIndex = trackCounts.OzLineToNextTrack(startAt);

        int? maybeIndex = null;
        switch (trackType)
        {
            case AbsoluteAxis.Horizontal:
                if (trackComputedIndex >= 0 && trackComputedIndex < _rows)
                {
                    for (var col = _cols - 1; col >= 0; col--)
                    {
                        if (Get(trackComputedIndex, col) == kind)
                        {
                            maybeIndex = col;
                            break;
                        }
                    }
                }

                break;
            case AbsoluteAxis.Vertical:
                if (trackComputedIndex >= 0 && trackComputedIndex < _cols)
                {
                    for (var row = _rows - 1; row >= 0; row--)
                    {
                        if (Get(row, trackComputedIndex) == kind)
                        {
                            maybeIndex = row;
                            break;
                        }
                    }
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(trackType));
        }

        return maybeIndex is { } index ? trackCounts.TrackToPrevOzLine(index) : null;
    }

    public void Dispose()
    {
        if (_cells is not null)
        {
            ArrayPool<CellOccupancyState>.Shared.Return(_cells);
            _cells = null!;
        }
    }
}
