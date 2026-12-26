using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Gpui.Layout;

/// <summary>Which layout algorithm a node uses for its children. Port of <c>taffy::style::Display</c>.</summary>
public enum Display : byte
{
    /// <summary>CSS block layout (with vertical margin collapsing).</summary>
    Block,
    /// <summary>CSS flexbox layout. Taffy's default.</summary>
    Flex,
    /// <summary>CSS grid layout (without named lines and areas).</summary>
    Grid,
    /// <summary>The node and its subtree generate no boxes and are laid out with zero size.</summary>
    None,
}

/// <summary>How a node is positioned. Port of <c>taffy::style::Position</c>.</summary>
public enum Position : byte
{
    /// <summary>In flow; insets offset it from its in-flow position.</summary>
    Relative,
    /// <summary>Out of flow; positioned against its parent's padding box by its insets.</summary>
    Absolute,
}

/// <summary>How content that overflows a node is handled. Port of <c>taffy::style::Overflow</c>.</summary>
public enum Overflow : byte
{
    /// <summary>Content spills; the node's automatic minimum size is its content size.</summary>
    Visible,
    /// <summary>Content is clipped but the node is not a scroll container.</summary>
    Clip,
    /// <summary>Content is clipped; the node is a scroll container (automatic minimum size is zero).</summary>
    Hidden,
    /// <summary>Like <see cref="Hidden"/>, and space for a scrollbar is reserved.</summary>
    Scroll,
}

/// <summary>Which box a node's size styles refer to. Port of <c>taffy::style::BoxSizing</c>.</summary>
public enum BoxSizing : byte
{
    /// <summary>Sizes include padding and border (Taffy's and GPUI's default).</summary>
    BorderBox,
    /// <summary>Sizes exclude padding and border.</summary>
    ContentBox,
}

/// <summary>Port-only: which sizes a flex or grid container's <see cref="LayoutStyle.AspectRatio"/> transfers.</summary>
public enum AspectRatioTransfer : byte
{
    /// <summary>
    /// Only its own definite sizes (Taffy, so Rust GPUI): a container whose size comes from its parent or its content
    /// keeps its content size in the other axis.
    /// </summary>
    DefiniteSizes,
    /// <summary>
    /// Also a size it gets in one axis from its parent or its content (CSS Sizing 4, as Chromium): the other axis
    /// follows through the ratio, at least as large as its content needs (CSS's automatic minimum size), clamped by
    /// min/max sizes. Block containers already transfer a known size in Taffy.
    /// </summary>
    AnySize,
}

/// <summary>The main axis of a flex container. Port of <c>taffy::style::FlexDirection</c>.</summary>
// AxisHelpers reads bit 0 as the axis (column) and bit 1 as the direction (reverse): keep the values.
public enum FlexDirection : byte
{
    /// <summary>Left to right.</summary>
    Row,
    /// <summary>Top to bottom.</summary>
    Column,
    /// <summary>Right to left.</summary>
    RowReverse,
    /// <summary>Bottom to top.</summary>
    ColumnReverse,
}

/// <summary>Whether flex items wrap onto multiple lines. Port of <c>taffy::style::FlexWrap</c>.</summary>
public enum FlexWrap : byte
{
    /// <summary>Single line.</summary>
    NoWrap,
    /// <summary>Wrap onto new lines in the cross-start to cross-end direction.</summary>
    Wrap,
    /// <summary>Wrap onto new lines in the reverse cross direction.</summary>
    WrapReverse,
}

/// <summary>Default cross-axis alignment of a container's items. Port of <c>taffy::style::AlignItems</c>.</summary>
public enum AlignItems : byte
{
    Start,
    End,
    FlexStart,
    FlexEnd,
    Center,
    Baseline,
    Stretch,
}

/// <summary>Cross-axis alignment of one item, overriding its container's <see cref="AlignItems"/>.</summary>
public enum AlignSelf : byte
{
    Start,
    End,
    FlexStart,
    FlexEnd,
    Center,
    Baseline,
    Stretch,
}

/// <summary>Distribution of flex lines in the cross axis. Port of <c>taffy::style::AlignContent</c>.</summary>
public enum AlignContent : byte
{
    Start,
    End,
    FlexStart,
    FlexEnd,
    Center,
    Stretch,
    SpaceBetween,
    SpaceEvenly,
    SpaceAround,
}

/// <summary>Distribution of items along the main axis. Port of <c>taffy::style::JustifyContent</c>.</summary>
public enum JustifyContent : byte
{
    Start,
    End,
    FlexStart,
    FlexEnd,
    Center,
    Stretch,
    SpaceBetween,
    SpaceEvenly,
    SpaceAround,
}

/// <summary>
/// The style of one layout node: the subset of <c>taffy::style::Style</c> GPUI uses. All lengths are in the
/// same units (GPUI passes device pixels, with rems already resolved). Percentages are fractions (0.5 = 50%).
/// </summary>
/// <remarks>
/// Construct with <c>new LayoutStyle { ... }</c> or start from <see cref="Default"/>; both give Taffy's
/// defaults. <c>default(LayoutStyle)</c> does not (its sizes are zero-length, not auto).
/// </remarks>
public struct LayoutStyle : IEquatable<LayoutStyle>
{
    /// <summary>Creates a style with Taffy's default values.</summary>
    public LayoutStyle()
    {
    }

    /// <summary>Taffy's default style: flex row, auto sizes, zero spacing, shrink 1.</summary>
    public static LayoutStyle Default => new();

    public Display Display { get; set; } = Display.Flex;
    public BoxSizing BoxSizing { get; set; } = BoxSizing.BorderBox;
    public Point<Overflow> Overflow { get; set; } = new(Layout.Overflow.Visible, Layout.Overflow.Visible);
    /// <summary>Space reserved for a scrollbar in each axis whose overflow is <see cref="Overflow.Scroll"/>.</summary>
    public float ScrollbarWidth { get; set; }
    public Position Position { get; set; } = Position.Relative;
    public Rect<LengthPercentageAuto> Inset { get; set; } = new(
        LengthPercentageAuto.Auto, LengthPercentageAuto.Auto, LengthPercentageAuto.Auto, LengthPercentageAuto.Auto);
    public Size<Dimension> Size { get; set; } = new(Dimension.Auto, Dimension.Auto);
    public Size<Dimension> MinSize { get; set; } = new(Dimension.Auto, Dimension.Auto);
    public Size<Dimension> MaxSize { get; set; } = new(Dimension.Auto, Dimension.Auto);
    /// <summary>Width divided by height, or null for none.</summary>
    public float? AspectRatio { get; set; }
    /// <summary>Port-only: which sizes a flex or grid container's aspect ratio transfers (Taffy's by default).</summary>
    public AspectRatioTransfer AspectRatioTransfer { get; set; }
    public Rect<LengthPercentageAuto> Margin { get; set; }
    public Rect<LengthPercentage> Padding { get; set; }
    public Rect<LengthPercentage> Border { get; set; }
    /// <summary>Null means the algorithm's default (stretch).</summary>
    public AlignItems? AlignItems { get; set; }
    /// <summary>Null means inherit the parent's <see cref="AlignItems"/>.</summary>
    public AlignSelf? AlignSelf { get; set; }
    /// <summary>Null means the algorithm's default (stretch).</summary>
    public AlignContent? AlignContent { get; set; }
    /// <summary>Null means the algorithm's default (flex-start).</summary>
    public JustifyContent? JustifyContent { get; set; }
    /// <summary>Gap between columns (width) and rows (height).</summary>
    public Size<LengthPercentage> Gap { get; set; }
    public FlexDirection FlexDirection { get; set; } = FlexDirection.Row;
    public FlexWrap FlexWrap { get; set; } = FlexWrap.NoWrap;
    public Dimension FlexBasis { get; set; } = Dimension.Auto;
    public float FlexGrow { get; set; }
    public float FlexShrink { get; set; } = 1f;
    /// <summary>The tracks of the explicit grid's rows (<c>grid-template-rows</c>). Default (or empty) means none.</summary>
    public ImmutableArray<GridTemplateComponent> GridTemplateRows { get; set; }
    /// <summary>The tracks of the explicit grid's columns (<c>grid-template-columns</c>).</summary>
    public ImmutableArray<GridTemplateComponent> GridTemplateColumns { get; set; }
    /// <summary>The sizes of implicitly created rows, cycled (<c>grid-auto-rows</c>). Empty means auto.</summary>
    public ImmutableArray<TrackSizingFunction> GridAutoRows
    {
        readonly get => _gridAutoTracks switch
        {
            TrackSizingFunction[] rows => ImmutableCollectionsMarshal.AsImmutableArray(rows),
            GridAutoTracks tracks => tracks.Rows,
            _ => default,
        };
        set => _gridAutoTracks = GridAutoTracksOf(value, GridAutoColumns);
    }

    /// <summary>The sizes of implicitly created columns, cycled (<c>grid-auto-columns</c>). Empty means auto.</summary>
    public ImmutableArray<TrackSizingFunction> GridAutoColumns
    {
        readonly get => _gridAutoTracks is GridAutoTracks tracks ? tracks.Columns : default;
        set => _gridAutoTracks = GridAutoTracksOf(GridAutoRows, value);
    }

    // Both auto track lists live in one reference, so a style holds three object references instead of four: the JIT
    // copies structs with four or more through the bulk write-barrier helper, even into locals, which made building a
    // style (`var style = LayoutStyle.Default; ...`) and storing it in a node several times slower than a plain copy.
    // The field is null when neither list is set, the rows' array when only rows are (no allocation, as for the
    // template lists), and a holder otherwise.
    private object? _gridAutoTracks;

    private static object? GridAutoTracksOf(ImmutableArray<TrackSizingFunction> rows, ImmutableArray<TrackSizingFunction> columns) =>
        columns.IsDefault ? ImmutableCollectionsMarshal.AsArray(rows) : new GridAutoTracks(rows, columns);

    private sealed class GridAutoTracks(ImmutableArray<TrackSizingFunction> rows, ImmutableArray<TrackSizingFunction> columns)
    {
        public ImmutableArray<TrackSizingFunction> Rows { get; } = rows;
        public ImmutableArray<TrackSizingFunction> Columns { get; } = columns;
    }

    /// <summary>How auto-placed items flow into the grid.</summary>
    public GridAutoFlow GridAutoFlow { get; set; }
    /// <summary>The item's row placement (<c>grid-row-start</c>/<c>grid-row-end</c>).</summary>
    public Line<GridPlacement> GridRow { get; set; }
    /// <summary>The item's column placement (<c>grid-column-start</c>/<c>grid-column-end</c>).</summary>
    public Line<GridPlacement> GridColumn { get; set; }
    /// <summary>Default inline-axis alignment of a grid container's items. Null means the algorithm's default.</summary>
    public AlignItems? JustifyItems { get; set; }
    /// <summary>Inline-axis alignment of one grid item, overriding its container's <see cref="JustifyItems"/>.</summary>
    public AlignSelf? JustifySelf { get; set; }

    public readonly bool Equals(LayoutStyle other)
    {
        // Every field is compared, so adding one without updating this fails review rather than silently
        // making cached comparisons wrong.
        return Display == other.Display
            && BoxSizing == other.BoxSizing
            && Overflow == other.Overflow
            && ScrollbarWidth.Equals(other.ScrollbarWidth)
            && Position == other.Position
            && Inset == other.Inset
            && Size == other.Size
            && MinSize == other.MinSize
            && MaxSize == other.MaxSize
            && Nullable.Equals(AspectRatio, other.AspectRatio)
            && AspectRatioTransfer == other.AspectRatioTransfer
            && Margin == other.Margin
            && Padding == other.Padding
            && Border == other.Border
            && AlignItems == other.AlignItems
            && AlignSelf == other.AlignSelf
            && AlignContent == other.AlignContent
            && JustifyContent == other.JustifyContent
            && Gap == other.Gap
            && FlexDirection == other.FlexDirection
            && FlexWrap == other.FlexWrap
            && FlexBasis == other.FlexBasis
            && FlexGrow.Equals(other.FlexGrow)
            && FlexShrink.Equals(other.FlexShrink)
            && GridTemplateRows.AsSpan().SequenceEqual(other.GridTemplateRows.AsSpan())
            && GridTemplateColumns.AsSpan().SequenceEqual(other.GridTemplateColumns.AsSpan())
            && GridAutoRows.AsSpan().SequenceEqual(other.GridAutoRows.AsSpan())
            && GridAutoColumns.AsSpan().SequenceEqual(other.GridAutoColumns.AsSpan())
            && GridAutoFlow == other.GridAutoFlow
            && GridRow == other.GridRow
            && GridColumn == other.GridColumn
            && JustifyItems == other.JustifyItems
            && JustifySelf == other.JustifySelf;
    }

    public override readonly bool Equals(object? obj) => obj is LayoutStyle other && Equals(other);

    public override readonly int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Display);
        hash.Add(BoxSizing);
        hash.Add(Overflow);
        hash.Add(ScrollbarWidth);
        hash.Add(Position);
        hash.Add(Inset);
        hash.Add(Size);
        hash.Add(MinSize);
        hash.Add(MaxSize);
        hash.Add(AspectRatio);
        hash.Add(AspectRatioTransfer);
        hash.Add(Margin);
        hash.Add(Padding);
        hash.Add(Border);
        hash.Add(AlignItems);
        hash.Add(AlignSelf);
        hash.Add(AlignContent);
        hash.Add(JustifyContent);
        hash.Add(Gap);
        hash.Add(FlexDirection);
        hash.Add(FlexWrap);
        hash.Add(FlexBasis);
        hash.Add(FlexGrow);
        hash.Add(FlexShrink);
        hash.Add(GridTemplateRows.AsSpan().Length);
        hash.Add(GridTemplateColumns.AsSpan().Length);
        hash.Add(GridAutoRows.AsSpan().Length);
        hash.Add(GridAutoColumns.AsSpan().Length);
        hash.Add(GridAutoFlow);
        hash.Add(GridRow);
        hash.Add(GridColumn);
        hash.Add(JustifyItems);
        hash.Add(JustifySelf);
        return hash.ToHashCode();
    }

    public static bool operator ==(LayoutStyle left, LayoutStyle right) => left.Equals(right);

    public static bool operator !=(LayoutStyle left, LayoutStyle right) => !left.Equals(right);
}
