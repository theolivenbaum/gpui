namespace Gpui;

// Port of GridTemplate/GridTemplateMinSize (gpui/src/style.rs) and GridLocation/GridPlacement (gpui/src/geometry.rs).

/// <summary>The minimum size of a column or row in a <see cref="GridTemplate"/>.</summary>
public enum GridTemplateMinSize : byte
{
    /// <summary>The column or row may shrink to 0: <c>repeat(n, minmax(0, 1fr))</c>.</summary>
    Zero,
    /// <summary>The column or row is at least its min-content size: <c>repeat(n, minmax(min-content, 1fr))</c>.</summary>
    MinContent,
    /// <summary>The column or row is sized to its max-content size: <c>repeat(n, minmax(0, max-content))</c>.</summary>
    MaxContent,
}

/// <summary>A simplified <c>grid-template-columns</c>/<c>grid-template-rows</c>: <paramref name="Repeat"/> equal tracks.</summary>
/// <param name="Repeat">How many tracks the template repeats.</param>
/// <param name="MinSize">The minimum size of each track.</param>
public readonly record struct GridTemplate(ushort Repeat, GridTemplateMinSize MinSize = GridTemplateMinSize.Zero);

/// <summary>Which variant a <see cref="GridPlacement"/> holds.</summary>
public enum GridPlacementKind : byte
{
    /// <summary>Placed automatically, equivalent to a span of 1 (the default).</summary>
    Auto,
    /// <summary>At a grid line: 1-based, negative indices count from the end of the explicit grid.</summary>
    Line,
    /// <summary>Spans a number of tracks.</summary>
    Span,
}

/// <summary>The placement of an item within a grid layout's column or row. <c>default</c> is <see cref="Auto"/>.</summary>
public readonly record struct GridPlacement
{
    private GridPlacement(GridPlacementKind kind, short value)
    {
        Kind = kind;
        Value = value;
    }

    /// <summary>The variant.</summary>
    public GridPlacementKind Kind { get; }

    /// <summary>The line index for <see cref="GridPlacementKind.Line"/>, the track count for a span, else zero.</summary>
    public short Value { get; }

    /// <summary>Automatic placement.</summary>
    public static GridPlacement Auto => default;

    /// <summary>The grid line <paramref name="index"/> (1 is the first line, -1 the last explicit line).</summary>
    public static GridPlacement Line(short index) => new(GridPlacementKind.Line, index);

    /// <summary>Spans <paramref name="tracks"/> tracks.</summary>
    public static GridPlacement Span(ushort tracks) => new(GridPlacementKind.Span, checked((short)tracks));
}

/// <summary>The start and end placement of a grid item in one axis (Rust's <c>Range&lt;GridPlacement&gt;</c>).</summary>
public readonly record struct GridRange(GridPlacement Start, GridPlacement End);

/// <summary>The rows and columns a grid item occupies.</summary>
/// <param name="Row">The rows this item uses within the grid.</param>
/// <param name="Column">The columns this item uses within the grid.</param>
public readonly record struct GridLocation(GridRange Row, GridRange Column);
