using System.Buffers;
using System.Runtime.CompilerServices;

namespace Gpui.Layout;

// Port of taffy/src/compute/grid/types (Taffy 0.16.1) and the grid parts of taffy/src/geometry.rs and style/grid.rs.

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
        > 0 => Clamped(line - 1),
        < 0 => Clamped(line + explicitTrackCount + 1),
        0 => throw new InvalidOperationException("grid line 0 is invalid"),
    };

    /// <summary>The most tracks a grid has in each axis (https://www.w3.org/TR/css-grid-1/#overlarge-grids).</summary>
    public const int MaxGridTracks = 10_000;

    public const int MinOzLine = -MaxGridTracks;

    public const int MaxOzLine = MaxGridTracks;

    /// <summary>A line clamped into the limited grid.</summary>
    public static OriginZeroLine Clamped(int line) => new(Math.Clamp(line, MinOzLine, MaxOzLine));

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
        // Spans are clamped between 1 (a zero span is invalid and treated as 1) and the maximum track limit.
        GridPlacementKind.Span => new(GridPlacementKind.Span, Math.Clamp((int)placement.Value, 1, OriginZeroLine.MaxGridTracks)),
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
/// One track or gutter of a grid axis, with the working state of the track sizing algorithm. Port of
/// <c>GridTrack</c>. Track vectors interleave gutters (even indexes) and tracks (odd indexes).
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
    public float FitContentLimitValue;

    private static GridTrack NewWithKind(GridTrackKind kind, MinTrackSizingFunction min, MaxTrackSizingFunction max) => new()
    {
        Kind = kind,
        MinTrackSizingFunction = min,
        MaxTrackSizingFunction = max,
        FitContentLimitValue = float.PositiveInfinity,
    };

    public static GridTrack New(MinTrackSizingFunction min, MaxTrackSizingFunction max) => NewWithKind(GridTrackKind.Track, min, max);

    public static GridTrack Gutter(LengthPercentage size) => NewWithKind(GridTrackKind.Gutter, size, size);

    public void Collapse()
    {
        IsCollapsed = true;
        MinTrackSizingFunction = MinTrackSizingFunction.Zero;
        MaxTrackSizingFunction = MaxTrackSizingFunction.Zero;
        FitContentLimitValue = float.PositiveInfinity;
    }

    public readonly bool IsFlexible => MaxTrackSizingFunction.IsFr;

    public readonly bool UsesPercentage => MinTrackSizingFunction.UsesPercentage || MaxTrackSizingFunction.UsesPercentage;

    public readonly bool HasIntrinsicSizingFunction => MinTrackSizingFunction.IsIntrinsic || MaxTrackSizingFunction.IsIntrinsic;

    /// <summary>Resolves the fit-content() argument against the container's inner size, for the rest of a sizing pass.</summary>
    public void ResolveFitContentLimit(float? axisInnerNodeSize) =>
        FitContentLimitValue = MaxTrackSizingFunction.FitContentLimit(axisInnerNodeSize) ?? float.PositiveInfinity;

    public readonly float FitContentLimit => FitContentLimitValue;

    public readonly float FitContentLimitedGrowthLimit => LayoutMath.Min(GrowthLimit, FitContentLimitValue);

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
    public AlignItemsKeyword AlignSelf;
    public AlignItemsKeyword JustifySelf;
    public float? Baseline;
    public float BaselineShim;
    public Line<int> RowIndexes;
    public Line<int> ColumnIndexes;
    public bool CrossesFlexibleRow;
    public bool CrossesFlexibleColumn;
    public bool CrossesIntrinsicRow;
    public bool CrossesIntrinsicColumn;

    // Caches for intrinsic size computation, only valid for one run of the track sizing algorithm.
    public bool HasGridAreaSizeCache;
    public Size<float?> GridAreaSizeCache;
    public bool HasKnownDimensionsCache;
    public Size<float?> KnownDimensionsCacheGridArea;
    public Size<float?> KnownDimensionsCacheValue;
    public Size<float?> MinContentContributionCache;
    public Size<float?> MinimumContributionCache;
    public Size<float?> MaxContentContributionCache;

    public float YPosition;
    public float Height;

    public readonly bool HasAutoBlockMargin => Margin.Top.IsAuto || Margin.Bottom.IsAuto;

    public readonly bool HasCyclicBlockSizeDependency =>
        Size.Height.Kind is DimensionKind.Percent or DimensionKind.Calc && (CrossesIntrinsicRow || CrossesFlexibleRow);

    public readonly bool ParticipatesInBaselineAlignment =>
        AlignSelf == AlignItemsKeyword.Baseline && !HasAutoBlockMargin && !HasCyclicBlockSizeDependency;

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

    /// <summary>The range of the track vector (tracks and the gutters between them) the item spans.</summary>
    public readonly (int Start, int Length) TrackRangeExcludingLines(AbstractAxis axis)
    {
        var indexes = PlacementIndexes(axis);
        return (indexes.Start + 1, indexes.End - indexes.Start - 1);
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

    public void ClearContributionCaches(AbstractAxis axis)
    {
        MinContentContributionCache = MinContentContributionCache.With(axis, null);
        MaxContentContributionCache = MaxContentContributionCache.With(axis, null);
        MinimumContributionCache = MinimumContributionCache.With(axis, null);
    }
}

/// <summary>Whether a grid cell is occupied, and by what kind of placement.</summary>
internal enum CellOccupancyState : byte
{
    Unoccupied,
    DefinitelyPlaced,
    AutoPlaced,
}

/// <summary>
/// The occupied cells of a grid during item placement. Port of Taffy 0.16.1's <c>CellOccupancyMatrix</c>, which
/// keeps, for every row and every column, the occupied intervals of the other axis (in origin-zero coordinates) and
/// an auto-placement cursor. One instance belongs to a <see cref="LayoutTree"/> and is reset for each grid: its
/// interval lists are kept between layouts, so steady-state placement allocates nothing.
/// </summary>
internal sealed class CellOccupancyMatrix
{
    private TrackCounts _columns;
    private TrackCounts _rows;
    private TrackIntervalList _rowIntervals = new();
    private TrackIntervalList _columnIntervals = new();

    public void Reset(TrackCounts columns, TrackCounts rows)
    {
        _columns = columns;
        _rows = rows;
        _rowIntervals.Reset(rows.Len);
        _columnIntervals.Reset(columns.Len);
    }

    private TrackIntervalList TrackLists(AbsoluteAxis trackAxis) => trackAxis switch
    {
        AbsoluteAxis.Horizontal => _columnIntervals,
        AbsoluteAxis.Vertical => _rowIntervals,
        _ => throw new ArgumentOutOfRangeException(nameof(trackAxis)),
    };

    public TrackCounts TrackCounts(AbsoluteAxis axis) => axis switch
    {
        AbsoluteAxis.Horizontal => _columns,
        AbsoluteAxis.Vertical => _rows,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    private void ExpandToFitRange(Line<OriginZeroLine> rowSpan, Line<OriginZeroLine> colSpan)
    {
        // Calculate number of rows and columns missing to accommodate ranges (if any).
        var reqNegativeRows = Math.Max(-_rows.NegativeImplicit - rowSpan.Start.Value, 0);
        var reqPositiveRows = Math.Max(rowSpan.End.Value - _rows.ImplicitEndLine.Value, 0);
        var reqNegativeCols = Math.Max(-_columns.NegativeImplicit - colSpan.Start.Value, 0);
        var reqPositiveCols = Math.Max(colSpan.End.Value - _columns.ImplicitEndLine.Value, 0);

        // Interval contents are stored in origin-zero coordinates, so they do not need to shift.
        _rowIntervals.InsertFront(reqNegativeRows);
        _rowIntervals.AddBack(reqPositiveRows);
        _columnIntervals.InsertFront(reqNegativeCols);
        _columnIntervals.AddBack(reqPositiveCols);

        _rows = _rows with { NegativeImplicit = _rows.NegativeImplicit + reqNegativeRows, PositiveImplicit = _rows.PositiveImplicit + reqPositiveRows };
        _columns = _columns with { NegativeImplicit = _columns.NegativeImplicit + reqNegativeCols, PositiveImplicit = _columns.PositiveImplicit + reqPositiveCols };
    }

    public void MarkAreaAs(AbsoluteAxis primaryAxis, Line<OriginZeroLine> primarySpan, Line<OriginZeroLine> secondarySpan, CellOccupancyState value)
    {
        var (rowSpan, columnSpan) = primaryAxis switch
        {
            AbsoluteAxis.Horizontal => (secondarySpan, primarySpan),
            AbsoluteAxis.Vertical => (primarySpan, secondarySpan),
            _ => throw new ArgumentOutOfRangeException(nameof(primaryAxis)),
        };
        ExpandToFitRange(rowSpan, columnSpan);
        if (value == CellOccupancyState.AutoPlaced && primarySpan.Start < primarySpan.End && secondarySpan.Start < secondarySpan.End)
        {
            AdvanceAutoPlacementCursor(primaryAxis, secondarySpan.Start, primarySpan.End);
        }

        var rowStart = _rows.OzLineToNextTrack(rowSpan.Start);
        var rowEnd = _rows.OzLineToNextTrack(rowSpan.End);
        var colStart = _columns.OzLineToNextTrack(columnSpan.Start);
        var colEnd = _columns.OzLineToNextTrack(columnSpan.End);
        for (var rowIndex = rowStart; rowIndex < rowEnd; rowIndex++)
        {
            _rowIntervals.Paint(rowIndex, columnSpan.Start.Value, columnSpan.End.Value, value);
        }

        for (var columnIndex = colStart; columnIndex < colEnd; columnIndex++)
        {
            _columnIntervals.Paint(columnIndex, rowSpan.Start.Value, rowSpan.End.Value, value);
        }
    }

    /// <summary>
    /// If the area collides with occupied cells, the line just past the furthest collision along the primary axis;
    /// null if the area is free.
    /// </summary>
    public OriginZeroLine? LineAreaCollisionJump(AbsoluteAxis primaryAxis, Line<OriginZeroLine> primarySpan, Line<OriginZeroLine> secondarySpan)
    {
        var trackLists = TrackLists(primaryAxis.Other());
        var secondaryCounts = TrackCounts(primaryAxis.Other());
        // Out of bounds cells are considered unoccupied, so clamp the secondary range to the tracks which exist.
        var secondaryStart = Math.Max(secondaryCounts.OzLineToNextTrack(secondarySpan.Start), 0);
        var secondaryEnd = Math.Min(secondaryCounts.OzLineToNextTrack(secondarySpan.End), trackLists.Count);
        int? extent = null;
        for (var secondaryIndex = secondaryStart; secondaryIndex < secondaryEnd; secondaryIndex++)
        {
            if (trackLists.CollisionExtent(secondaryIndex, primarySpan.Start.Value, primarySpan.End.Value) is { } cell)
            {
                extent = extent is { } best ? Math.Max(best, cell) : cell;
            }
        }

        return extent is { } e ? new OriginZeroLine(e + 1) : null;
    }

    /// <summary>The line just past the last non-empty track of <paramref name="span"/>, or null if all are empty.</summary>
    public OriginZeroLine? OccupiedTrackJump(AbsoluteAxis axis, Line<OriginZeroLine> span)
    {
        var counts = TrackCounts(axis);
        var trackLists = TrackLists(axis);
        var start = Math.Max(counts.OzLineToNextTrack(span.Start), 0);
        var end = Math.Min(counts.OzLineToNextTrack(span.End), trackLists.Count);
        for (var index = end - 1; index >= start; index--)
        {
            if (!trackLists.IsEmpty(index))
            {
                return counts.TrackToPrevOzLine(index) + 1;
            }
        }

        return null;
    }

    public bool RowIsOccupied(int rowIndex) => rowIndex < _rowIntervals.Count && !_rowIntervals.IsEmpty(rowIndex);

    public bool ColumnIsOccupied(int columnIndex) => columnIndex < _columnIntervals.Count && !_columnIntervals.IsEmpty(columnIndex);

    public bool IsOccupied(AbsoluteAxis axis, int index) => axis switch
    {
        AbsoluteAxis.Horizontal => ColumnIsOccupied(index),
        AbsoluteAxis.Vertical => RowIsOccupied(index),
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public OriginZeroLine? AutoPlacementCursor(AbsoluteAxis trackType, OriginZeroLine startAt)
    {
        var trackCounts = TrackCounts(trackType.Other());
        var index = trackCounts.OzLineToNextTrack(startAt);
        var trackLists = TrackLists(trackType.Other());
        if (index < 0 || index >= trackLists.Count)
        {
            // Index out of bounds: no tracks to search.
            return null;
        }

        return trackLists.Cursor(index);
    }

    private void AdvanceAutoPlacementCursor(AbsoluteAxis primaryAxis, OriginZeroLine secondaryStart, OriginZeroLine primaryEnd)
    {
        var trackIndex = TrackCounts(primaryAxis.Other()).OzLineToNextTrack(secondaryStart);
        var tracks = primaryAxis switch
        {
            AbsoluteAxis.Horizontal => _rowIntervals,
            AbsoluteAxis.Vertical => _columnIntervals,
            _ => throw new ArgumentOutOfRangeException(nameof(primaryAxis)),
        };
        var cursor = tracks.Cursor(trackIndex);
        tracks.SetCursor(trackIndex, cursor is { } c && c.Value >= primaryEnd.Value ? c : primaryEnd);
    }

    private readonly record struct OccupiedInterval(int Start, int End, CellOccupancyState State);

    /// <summary>
    /// The occupied intervals of every track of one axis (Taffy's <c>Vec&lt;TrackIntervals&gt;</c>), each track's list
    /// in a buffer that is kept, with its capacity, when the matrix is reset.
    /// </summary>
    private sealed class TrackIntervalList
    {
        private OccupiedInterval[][] _intervals = new OccupiedInterval[8][];
        private int[] _counts = new int[8];
        private OriginZeroLine?[] _cursors = new OriginZeroLine?[8];
        private OccupiedInterval[] _scratch = new OccupiedInterval[8];
        private OccupiedInterval[][] _rotateScratch = [];

        public int Count { get; private set; }

        public void Reset(int count)
        {
            EnsureCapacity(count);
            Count = count;
            _counts.AsSpan(0, count).Clear();
            _cursors.AsSpan(0, count).Clear();
        }

        private void EnsureCapacity(int count)
        {
            if (count > _intervals.Length)
            {
                var newLength = Math.Max(count, _intervals.Length * 2);
                Array.Resize(ref _intervals, newLength);
                Array.Resize(ref _counts, newLength);
                Array.Resize(ref _cursors, newLength);
            }
        }

        /// <summary>Inserts empty tracks before the existing ones.</summary>
        public void InsertFront(int count)
        {
            if (count <= 0)
            {
                return;
            }

            EnsureCapacity(Count + count);
            // Rotate the buffers so that the inserted tracks keep (empty) buffers of their own.
            if (_rotateScratch.Length < count)
            {
                _rotateScratch = new OccupiedInterval[count][];
            }

            _intervals.AsSpan(Count, count).CopyTo(_rotateScratch);
            Array.Copy(_intervals, 0, _intervals, count, Count);
            Array.Copy(_counts, 0, _counts, count, Count);
            Array.Copy(_cursors, 0, _cursors, count, Count);
            _rotateScratch.AsSpan(0, count).CopyTo(_intervals.AsSpan(0, count));
            _counts.AsSpan(0, count).Clear();
            _cursors.AsSpan(0, count).Clear();
            Count += count;
        }

        /// <summary>Adds empty tracks after the existing ones.</summary>
        public void AddBack(int count)
        {
            if (count <= 0)
            {
                return;
            }

            EnsureCapacity(Count + count);
            _counts.AsSpan(Count, count).Clear();
            _cursors.AsSpan(Count, count).Clear();
            Count += count;
        }

        public bool IsEmpty(int track) => _counts[track] == 0;

        public OriginZeroLine? Cursor(int track) => _cursors[track];

        public void SetCursor(int track, OriginZeroLine cursor) => _cursors[track] = cursor;

        private ReadOnlySpan<OccupiedInterval> Intervals(int track) => _intervals[track].AsSpan(0, _counts[track]);

        private void Push(int track, in OccupiedInterval interval)
        {
            ref var buffer = ref _intervals[track];
            buffer ??= new OccupiedInterval[2];
            if (_counts[track] == buffer.Length)
            {
                Array.Resize(ref buffer, buffer.Length * 2);
            }

            buffer[_counts[track]++] = interval;
        }

        public CellOccupancyState StateAt(int track, int coordinate)
        {
            foreach (var interval in Intervals(track))
            {
                if (interval.Start <= coordinate && coordinate < interval.End)
                {
                    return interval.State;
                }
            }

            return CellOccupancyState.Unoccupied;
        }

        public void Paint(int track, int start, int end, CellOccupancyState state)
        {
            if (start >= end)
            {
                return;
            }

            var count = _counts[track];
            // Fast path: the painted range lies entirely after all existing intervals (the common case, as
            // placement queries and inserts mostly advance forwards).
            if (count == 0)
            {
                Push(track, new OccupiedInterval(start, end, state));
                return;
            }

            ref var last = ref _intervals[track][count - 1];
            if (last.End <= start)
            {
                if (last.State == state && last.End == start)
                {
                    last = last with { End = end };
                }
                else
                {
                    Push(track, new OccupiedInterval(start, end, state));
                }

                return;
            }

            if (_scratch.Length < count + 2)
            {
                _scratch = new OccupiedInterval[Math.Max(count + 2, _scratch.Length * 2)];
            }

            var result = 0;
            var intervals = _intervals[track];
            // Intervals (or partial intervals) entirely before the painted range.
            for (var i = 0; i < count; i++)
            {
                var interval = intervals[i];
                if (interval.End <= start)
                {
                    _scratch[result++] = interval;
                }
                else if (interval.Start < start)
                {
                    _scratch[result++] = interval with { End = start };
                }
            }

            // The painted range, merged with the preceding interval if it touches and has the same state.
            if (result > 0 && _scratch[result - 1].State == state && _scratch[result - 1].End == start)
            {
                _scratch[result - 1] = _scratch[result - 1] with { End = end };
            }
            else
            {
                _scratch[result++] = new OccupiedInterval(start, end, state);
            }

            // Intervals (or partial intervals) entirely after the painted range.
            for (var i = 0; i < count; i++)
            {
                var interval = intervals[i];
                OccupiedInterval trimmed;
                if (interval.Start >= end)
                {
                    trimmed = interval;
                }
                else if (interval.End > end)
                {
                    trimmed = interval with { Start = end };
                }
                else
                {
                    continue;
                }

                if (_scratch[result - 1].State == trimmed.State && _scratch[result - 1].End == trimmed.Start)
                {
                    _scratch[result - 1] = _scratch[result - 1] with { End = trimmed.End };
                }
                else
                {
                    _scratch[result++] = trimmed;
                }
            }

            _counts[track] = 0;
            for (var i = 0; i < result; i++)
            {
                Push(track, _scratch[i]);
            }
        }

        /// <summary>The last cell of the last interval overlapping [start, end), or null.</summary>
        public int? CollisionExtent(int track, int start, int end)
        {
            var intervals = Intervals(track);
            for (var i = intervals.Length - 1; i >= 0; i--)
            {
                var interval = intervals[i];
                if (interval.End <= start)
                {
                    break;
                }

                if (interval.Start < end && interval.End > start)
                {
                    return interval.End - 1;
                }
            }

            return null;
        }
    }
}
