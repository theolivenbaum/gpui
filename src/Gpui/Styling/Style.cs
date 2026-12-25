using System.Diagnostics;

namespace Gpui;

/// <summary>
/// The resolved style of an element: layout (flexbox/block/grid) plus paint properties.
/// A value type so computing it per frame doesn't allocate; pass it by <c>in</c>.
/// </summary>
public struct Style
{
    public Display Display;
    public Visibility Visibility;
    public PointOf<Overflow> Overflow;
    public AbsoluteLength ScrollbarWidth;
    public bool AllowConcurrentScroll;
    public bool RestrictScrollToAxis;
    public Position Position;
    public Edges<Length> Inset;
    public SizeOf<Length> Size;
    public SizeOf<Length> MinSize;
    public SizeOf<Length> MaxSize;
    public float? AspectRatio;
    /// <summary>Port-only: which sizes a flex or grid container's aspect ratio transfers (Rust's definite sizes only by default).</summary>
    public AspectRatioTransfer AspectRatioTransfer;
    public Edges<Length> Margin;
    public Edges<DefiniteLength> Padding;
    public Edges<AbsoluteLength> BorderWidths;
    public AlignItems? AlignItems;
    public AlignItems? AlignSelf;
    public AlignContent? AlignContent;
    public AlignContent? JustifyContent;
    public SizeOf<DefiniteLength> Gap;
    public FlexDirection FlexDirection;
    public FlexWrap FlexWrap;
    public Length FlexBasis;
    public float FlexGrow;
    public float FlexShrink;
    public Background? Background;
    public Hsla? BorderColor;
    /// <summary>Port-only: per-side border colors (CSS <c>border-top-color</c>, ...); a null side uses <see cref="BorderColor"/>.</summary>
    public Hsla? BorderColorTop, BorderColorRight, BorderColorBottom, BorderColorLeft;
    public BorderStyle BorderStyle;
    public Corners<AbsoluteLength> CornerRadii;
    public BoxShadow[]? BoxShadow;
    public TextStyleRefinement? Text;
    public CursorStyle? MouseCursor;
    public float? Opacity;
    /// <summary>Port-only: the element's paint transform (rotate/scale/translate of it and its subtree).</summary>
    public ElementTransform? Transform;
    /// <summary>Port-only: CSS background layers above <see cref="Background"/>, the top layer first (CSS order).</summary>
    public BackgroundLayer[]? BackgroundLayers;
    /// <summary>Port-only: CSS <c>border-image</c>, drawn instead of the border once its image has loaded.</summary>
    public BorderImage? BorderImage;
    /// <summary>Port-only: CSS <c>filter</c>: the element and its subtree are drawn offscreen and filtered.</summary>
    public ElementFilter? Filter;
    /// <summary>Port-only: CSS <c>backdrop-filter</c>: what's drawn behind the border box is filtered first.</summary>
    public ElementFilter? BackdropFilter;
    /// <summary>Port-only: CSS <c>mask-image</c> layers (top first), whose alpha the element and its subtree are drawn through.</summary>
    public BackgroundLayer[]? MaskLayers;
    /// <summary>The grid columns of this element, roughly Tailwind's <c>grid-cols-&lt;n&gt;</c>.</summary>
    public GridTemplate? GridCols;
    /// <summary>The grid rows of this element, roughly Tailwind's <c>grid-rows-&lt;n&gt;</c>.</summary>
    public GridTemplate? GridRows;
    /// <summary>Where this element sits in its parent grid.</summary>
    public GridLocation? GridLocation;
    /// <summary>Port-only: CSS <c>grid-template-columns</c>; when set it replaces <see cref="GridCols"/>.</summary>
    public GridTrackList? GridTemplateColumns;
    /// <summary>Port-only: CSS <c>grid-template-rows</c>; when set it replaces <see cref="GridRows"/>.</summary>
    public GridTrackList? GridTemplateRows;
    /// <summary>Port-only: CSS <c>grid-auto-columns</c> (repeat counts are expanded; auto repetitions are invalid).</summary>
    public GridTrackList? GridAutoColumns;
    /// <summary>Port-only: CSS <c>grid-auto-rows</c>.</summary>
    public GridTrackList? GridAutoRows;
    /// <summary>Port-only: CSS <c>grid-auto-flow</c> (null = row, as Rust GPUI).</summary>
    public GridAutoFlow? GridAutoFlow;
    /// <summary>Port-only: CSS <c>justify-items</c> of a grid container (null = stretch).</summary>
    public AlignItems? JustifyItems;
    /// <summary>Port-only: CSS <c>justify-self</c> of a grid item (null = the container's justify-items).</summary>
    public AlignItems? JustifySelf;
    public bool Debug;
    /// <summary>Draws a debug outline around this element and every element painted inside it (Rust's <c>debug_below</c>).</summary>
    public bool DebugBelow;

    /// <summary>GPUI's default style. Built once: callers get a copy, and the initializer was a visible share of a frame.</summary>
    public static Style Default => s_default;

    private static readonly Style s_default = new()
    {
        Display = Display.Block,
        Visibility = Visibility.Visible,
        Overflow = new(Gpui.Overflow.Visible, Gpui.Overflow.Visible),
        Position = Position.Relative,
        Inset = Edges<Length>.All(Length.Auto),
        Margin = Edges<Length>.All(Length.Zero),
        Padding = Edges<DefiniteLength>.All(DefiniteLength.Zero),
        BorderWidths = Edges<AbsoluteLength>.All(AbsoluteLength.Zero),
        Size = new(Length.Auto, Length.Auto),
        MinSize = new(Length.Auto, Length.Auto),
        MaxSize = new(Length.Auto, Length.Auto),
        FlexDirection = FlexDirection.Row,
        FlexWrap = FlexWrap.NoWrap,
        FlexGrow = 0,
        FlexShrink = 1,
        FlexBasis = Length.Auto,
        BorderStyle = BorderStyle.Solid,
    };

    public readonly bool IsBorderVisible =>
        HasVisibleBorderColor
        && !(BorderWidths.Top.IsZero && BorderWidths.Right.IsZero && BorderWidths.Bottom.IsZero && BorderWidths.Left.IsZero);

    /// <summary>True when some side's border color is visible (<see cref="BorderColor"/> or a port-only side color).</summary>
    public readonly bool HasVisibleBorderColor =>
        !HasSideBorderColors ? BorderColor is { IsTransparent: false }
        : !(SideColor(BorderColorTop).IsTransparent && SideColor(BorderColorRight).IsTransparent
            && SideColor(BorderColorBottom).IsTransparent && SideColor(BorderColorLeft).IsTransparent);

    /// <summary>Port-only: true when a side color is set, so the border paints with <see cref="BorderSideColors"/>.</summary>
    public readonly bool HasSideBorderColors =>
        BorderColorTop is not null || BorderColorRight is not null || BorderColorBottom is not null || BorderColorLeft is not null;

    /// <summary>Port-only: each side's border color (a side without one takes <see cref="BorderColor"/>), or null when no side has its own.</summary>
    public readonly Edges<Hsla>? BorderSideColors => HasSideBorderColors
        ? new Edges<Hsla>(SideColor(BorderColorTop), SideColor(BorderColorRight), SideColor(BorderColorBottom), SideColor(BorderColorLeft))
        : null;

    private readonly Hsla SideColor(Hsla? side) => side ?? BorderColor ?? default;

    /// <summary>True when the element clips its content on either axis.</summary>
    public readonly bool ClipsContent => Overflow.X != Gpui.Overflow.Visible || Overflow.Y != Gpui.Overflow.Visible;

    /// <summary>
    /// The content mask this style gives its children (GPUI's <c>Style::overflow_mask</c>): null unless
    /// an axis clips. Without a visible border, the border box; with one, the box inside it, except that
    /// with one axis visible, that axis keeps the inset and the clipping axis takes the border box.
    /// </summary>
    public readonly ContentMask<Pixels>? OverflowMask(Bounds<Pixels> bounds, Pixels remSize)
    {
        bool xVisible = Overflow.X == Gpui.Overflow.Visible;
        bool yVisible = Overflow.Y == Gpui.Overflow.Visible;
        if (xVisible && yVisible)
        {
            return null;
        }
        Point<Pixels> min = bounds.Origin;
        Point<Pixels> max = bounds.BottomRight;
        if (HasVisibleBorderColor)
        {
            min = new Point<Pixels>(min.X + BorderWidths.Left.ToPixels(remSize), min.Y + BorderWidths.Top.ToPixels(remSize));
            max = new Point<Pixels>(max.X - BorderWidths.Right.ToPixels(remSize), max.Y - BorderWidths.Bottom.ToPixels(remSize));
        }
        Bounds<Pixels> mask = (xVisible, yVisible) switch
        {
            (true, false) => Bounds<Pixels>.FromCorners(new Point<Pixels>(min.X, bounds.Origin.Y), new Point<Pixels>(max.X, bounds.BottomRight.Y)),
            (false, true) => Bounds<Pixels>.FromCorners(new Point<Pixels>(bounds.Origin.X, min.Y), new Point<Pixels>(bounds.BottomRight.X, max.Y)),
            (false, false) => Bounds<Pixels>.FromCorners(min, max),
            (true, true) => throw new UnreachableException(),
        };
        return new ContentMask<Pixels>(mask);
    }

    /// <summary>Applies the set fields of <paramref name="refinement"/>.</summary>
    public void Refine(StyleRefinement refinement)
    {
        // Fields holding references (and backgrounds, which hold one) are stored only when the refinement sets them:
        // storing a reference back into the style costs a write barrier, a dozen per element and phase.
        Display = refinement.Display ?? Display;
        Visibility = refinement.Visibility ?? Visibility;
        Overflow = new(refinement.OverflowX ?? Overflow.X, refinement.OverflowY ?? Overflow.Y);
        ScrollbarWidth = refinement.ScrollbarWidth ?? ScrollbarWidth;
        AllowConcurrentScroll = refinement.AllowConcurrentScroll ?? AllowConcurrentScroll;
        RestrictScrollToAxis = refinement.RestrictScrollToAxis ?? RestrictScrollToAxis;
        Position = refinement.Position ?? Position;
        Inset = new(refinement.InsetTop ?? Inset.Top, refinement.InsetRight ?? Inset.Right, refinement.InsetBottom ?? Inset.Bottom, refinement.InsetLeft ?? Inset.Left);
        Size = new(refinement.Width ?? Size.Width, refinement.Height ?? Size.Height);
        MinSize = new(refinement.MinWidth ?? MinSize.Width, refinement.MinHeight ?? MinSize.Height);
        MaxSize = new(refinement.MaxWidth ?? MaxSize.Width, refinement.MaxHeight ?? MaxSize.Height);
        AspectRatio = refinement.AspectRatio ?? AspectRatio;
        AspectRatioTransfer = refinement.AspectRatioTransfer ?? AspectRatioTransfer;
        Margin = new(refinement.MarginTop ?? Margin.Top, refinement.MarginRight ?? Margin.Right, refinement.MarginBottom ?? Margin.Bottom, refinement.MarginLeft ?? Margin.Left);
        Padding = new(refinement.PaddingTop ?? Padding.Top, refinement.PaddingRight ?? Padding.Right, refinement.PaddingBottom ?? Padding.Bottom, refinement.PaddingLeft ?? Padding.Left);
        BorderWidths = new(refinement.BorderTop ?? BorderWidths.Top, refinement.BorderRight ?? BorderWidths.Right, refinement.BorderBottom ?? BorderWidths.Bottom, refinement.BorderLeft ?? BorderWidths.Left);
        AlignItems = refinement.AlignItems ?? AlignItems;
        AlignSelf = refinement.AlignSelf ?? AlignSelf;
        AlignContent = refinement.AlignContent ?? AlignContent;
        JustifyContent = refinement.JustifyContent ?? JustifyContent;
        Gap = new(refinement.ColumnGap ?? Gap.Width, refinement.RowGap ?? Gap.Height);
        FlexDirection = refinement.FlexDirection ?? FlexDirection;
        FlexWrap = refinement.FlexWrap ?? FlexWrap;
        FlexBasis = refinement.FlexBasis ?? FlexBasis;
        FlexGrow = refinement.FlexGrow ?? FlexGrow;
        FlexShrink = refinement.FlexShrink ?? FlexShrink;
        if (refinement.Background is { } background)
        {
            Background = background;
        }
        BorderColor = refinement.BorderColor ?? BorderColor;
        BorderColorTop = refinement.BorderColorTop ?? BorderColorTop;
        BorderColorRight = refinement.BorderColorRight ?? BorderColorRight;
        BorderColorBottom = refinement.BorderColorBottom ?? BorderColorBottom;
        BorderColorLeft = refinement.BorderColorLeft ?? BorderColorLeft;
        BorderStyle = refinement.BorderStyle ?? BorderStyle;
        CornerRadii = new(refinement.RadiusTopLeft ?? CornerRadii.TopLeft, refinement.RadiusTopRight ?? CornerRadii.TopRight, refinement.RadiusBottomRight ?? CornerRadii.BottomRight, refinement.RadiusBottomLeft ?? CornerRadii.BottomLeft);
        if (refinement.BoxShadow is { } boxShadow)
        {
            BoxShadow = boxShadow;
        }
        if (refinement.Text is { IsEmpty: false } text)
        {
            if (Text is null)
            {
                Text = text.Clone();
            }
            else
            {
                Text = Text.Clone();
                Text.Refine(text);
            }
        }
        MouseCursor = refinement.MouseCursor ?? MouseCursor;
        Opacity = refinement.Opacity ?? Opacity;
        Transform = refinement.Transform ?? Transform;
        if (refinement.BackgroundLayers is { } backgroundLayers)
        {
            BackgroundLayers = backgroundLayers;
        }
        if (refinement.BorderImage is { } borderImage)
        {
            BorderImage = borderImage;
        }
        if (refinement.Filter is { } filter)
        {
            Filter = filter;
        }
        if (refinement.BackdropFilter is { } backdropFilter)
        {
            BackdropFilter = backdropFilter;
        }
        if (refinement.MaskLayers is { } maskLayers)
        {
            MaskLayers = maskLayers;
        }
        GridCols = refinement.GridCols ?? GridCols;
        GridRows = refinement.GridRows ?? GridRows;
        GridLocation = refinement.GridLocation ?? GridLocation;
        if (refinement.GridTemplateColumns is { } gridTemplateColumns)
        {
            GridTemplateColumns = gridTemplateColumns;
        }
        if (refinement.GridTemplateRows is { } gridTemplateRows)
        {
            GridTemplateRows = gridTemplateRows;
        }
        if (refinement.GridAutoColumns is { } gridAutoColumns)
        {
            GridAutoColumns = gridAutoColumns;
        }
        if (refinement.GridAutoRows is { } gridAutoRows)
        {
            GridAutoRows = gridAutoRows;
        }
        GridAutoFlow = refinement.GridAutoFlow ?? GridAutoFlow;
        JustifyItems = refinement.JustifyItems ?? JustifyItems;
        JustifySelf = refinement.JustifySelf ?? JustifySelf;
        Debug = refinement.Debug ?? Debug;
        DebugBelow = refinement.DebugBelow ?? DebugBelow;
    }
}

/// <summary>An x/y pair of non-arithmetic values, unlike <see cref="Point{T}"/>.</summary>
public readonly record struct PointOf<T>(T X, T Y)
{
    public T Along(Axis axis) => axis switch
    {
        Axis.Horizontal => X,
        Axis.Vertical => Y,
    };
}

/// <summary>A width/height pair of non-arithmetic values (lengths), unlike <see cref="Size{T}"/>.</summary>
public readonly record struct SizeOf<T>(T Width, T Height)
{
    public T Along(Axis axis) => axis switch
    {
        Axis.Horizontal => Width,
        Axis.Vertical => Height,
    };
}

/// <summary>
/// Optional overrides of every <see cref="Style"/> field. Elements accumulate these through
/// the fluent <see cref="IStyled"/> API and apply them on top of <see cref="Style.Default"/>.
/// </summary>
public sealed class StyleRefinement : IStyled
{
    /// <summary>Refinements are styled with the same fluent API as elements: <c>.Hover(s =&gt; s.Bg(...))</c>.</summary>
    StyleRefinement IStyled.Style => this;

    public Display? Display;
    public Visibility? Visibility;
    public Overflow? OverflowX;
    public Overflow? OverflowY;
    public AbsoluteLength? ScrollbarWidth;
    public bool? AllowConcurrentScroll;
    public bool? RestrictScrollToAxis;
    public Position? Position;
    public Length? InsetTop, InsetRight, InsetBottom, InsetLeft;
    public Length? Width, Height;
    public Length? MinWidth, MinHeight;
    public Length? MaxWidth, MaxHeight;
    public float? AspectRatio;
    public AspectRatioTransfer? AspectRatioTransfer;
    public Length? MarginTop, MarginRight, MarginBottom, MarginLeft;
    public DefiniteLength? PaddingTop, PaddingRight, PaddingBottom, PaddingLeft;
    public AbsoluteLength? BorderTop, BorderRight, BorderBottom, BorderLeft;
    public AlignItems? AlignItems;
    public AlignItems? AlignSelf;
    public AlignContent? AlignContent;
    public AlignContent? JustifyContent;
    public DefiniteLength? ColumnGap, RowGap;
    public FlexDirection? FlexDirection;
    public FlexWrap? FlexWrap;
    public Length? FlexBasis;
    public float? FlexGrow;
    public float? FlexShrink;
    public Background? Background;
    public Hsla? BorderColor;
    /// <summary>Port-only: per-side border colors.</summary>
    public Hsla? BorderColorTop, BorderColorRight, BorderColorBottom, BorderColorLeft;
    public BorderStyle? BorderStyle;
    public AbsoluteLength? RadiusTopLeft, RadiusTopRight, RadiusBottomRight, RadiusBottomLeft;
    public BoxShadow[]? BoxShadow;
    public CursorStyle? MouseCursor;
    public float? Opacity;
    /// <summary>Port-only: the element's paint transform.</summary>
    public ElementTransform? Transform;
    /// <summary>Port-only: see <see cref="Style.BackgroundLayers"/>.</summary>
    public BackgroundLayer[]? BackgroundLayers;
    /// <summary>Port-only: see <see cref="Style.BorderImage"/>.</summary>
    public BorderImage? BorderImage;
    /// <summary>Port-only: see <see cref="Style.Filter"/>.</summary>
    public ElementFilter? Filter;
    /// <summary>Port-only: see <see cref="Style.BackdropFilter"/>.</summary>
    public ElementFilter? BackdropFilter;
    /// <summary>Port-only: CSS <c>mask-image</c> layers (top first), whose alpha the element and its subtree are drawn through.</summary>
    public BackgroundLayer[]? MaskLayers;
    public GridTemplate? GridCols;
    public GridTemplate? GridRows;
    public GridLocation? GridLocation;
    /// <summary>Port-only grid fields (see <see cref="Style.GridTemplateColumns"/>).</summary>
    public GridTrackList? GridTemplateColumns, GridTemplateRows, GridAutoColumns, GridAutoRows;
    public GridAutoFlow? GridAutoFlow;
    public AlignItems? JustifyItems, JustifySelf;
    public bool? Debug;
    public bool? DebugBelow;

    private TextStyleRefinement? _text;

    public TextStyleRefinement? Text => _text;

    /// <summary>The text refinement, created on first write.</summary>
    public TextStyleRefinement TextMut => _text ??= new TextStyleRefinement();

    /// <summary>Clears every field, for reuse from a pool.</summary>
    public void Reset()
    {
        Display = null;
        Visibility = null;
        OverflowX = null;
        OverflowY = null;
        ScrollbarWidth = null;
        AllowConcurrentScroll = null;
        RestrictScrollToAxis = null;
        Position = null;
        InsetTop = null;
        InsetRight = null;
        InsetBottom = null;
        InsetLeft = null;
        Width = null;
        Height = null;
        MinWidth = null;
        MinHeight = null;
        MaxWidth = null;
        MaxHeight = null;
        AspectRatio = null;
        AspectRatioTransfer = null;
        MarginTop = null;
        MarginRight = null;
        MarginBottom = null;
        MarginLeft = null;
        PaddingTop = null;
        PaddingRight = null;
        PaddingBottom = null;
        PaddingLeft = null;
        BorderTop = null;
        BorderRight = null;
        BorderBottom = null;
        BorderLeft = null;
        AlignItems = null;
        AlignSelf = null;
        AlignContent = null;
        JustifyContent = null;
        ColumnGap = null;
        RowGap = null;
        FlexDirection = null;
        FlexWrap = null;
        FlexBasis = null;
        FlexGrow = null;
        FlexShrink = null;
        Background = null;
        BorderColor = null;
        BorderColorTop = null;
        BorderColorRight = null;
        BorderColorBottom = null;
        BorderColorLeft = null;
        BorderStyle = null;
        RadiusTopLeft = null;
        RadiusTopRight = null;
        RadiusBottomRight = null;
        RadiusBottomLeft = null;
        BoxShadow = null;
        MouseCursor = null;
        Opacity = null;
        Transform = null;
        BackgroundLayers = null;
        BorderImage = null;
        Filter = null;
        BackdropFilter = null;
        MaskLayers = null;
        GridCols = null;
        GridRows = null;
        GridLocation = null;
        GridTemplateColumns = null;
        GridTemplateRows = null;
        GridAutoColumns = null;
        GridAutoRows = null;
        GridAutoFlow = null;
        JustifyItems = null;
        JustifySelf = null;
        Debug = null;
        DebugBelow = null;
        _text = null;
    }

    /// <summary>Applies <paramref name="other"/>'s set fields on top of this refinement.</summary>
    public void Refine(StyleRefinement other)
    {
        Display = other.Display ?? Display;
        Visibility = other.Visibility ?? Visibility;
        OverflowX = other.OverflowX ?? OverflowX;
        OverflowY = other.OverflowY ?? OverflowY;
        ScrollbarWidth = other.ScrollbarWidth ?? ScrollbarWidth;
        AllowConcurrentScroll = other.AllowConcurrentScroll ?? AllowConcurrentScroll;
        RestrictScrollToAxis = other.RestrictScrollToAxis ?? RestrictScrollToAxis;
        Position = other.Position ?? Position;
        InsetTop = other.InsetTop ?? InsetTop;
        InsetRight = other.InsetRight ?? InsetRight;
        InsetBottom = other.InsetBottom ?? InsetBottom;
        InsetLeft = other.InsetLeft ?? InsetLeft;
        Width = other.Width ?? Width;
        Height = other.Height ?? Height;
        MinWidth = other.MinWidth ?? MinWidth;
        MinHeight = other.MinHeight ?? MinHeight;
        MaxWidth = other.MaxWidth ?? MaxWidth;
        MaxHeight = other.MaxHeight ?? MaxHeight;
        AspectRatio = other.AspectRatio ?? AspectRatio;
        AspectRatioTransfer = other.AspectRatioTransfer ?? AspectRatioTransfer;
        MarginTop = other.MarginTop ?? MarginTop;
        MarginRight = other.MarginRight ?? MarginRight;
        MarginBottom = other.MarginBottom ?? MarginBottom;
        MarginLeft = other.MarginLeft ?? MarginLeft;
        PaddingTop = other.PaddingTop ?? PaddingTop;
        PaddingRight = other.PaddingRight ?? PaddingRight;
        PaddingBottom = other.PaddingBottom ?? PaddingBottom;
        PaddingLeft = other.PaddingLeft ?? PaddingLeft;
        BorderTop = other.BorderTop ?? BorderTop;
        BorderRight = other.BorderRight ?? BorderRight;
        BorderBottom = other.BorderBottom ?? BorderBottom;
        BorderLeft = other.BorderLeft ?? BorderLeft;
        AlignItems = other.AlignItems ?? AlignItems;
        AlignSelf = other.AlignSelf ?? AlignSelf;
        AlignContent = other.AlignContent ?? AlignContent;
        JustifyContent = other.JustifyContent ?? JustifyContent;
        ColumnGap = other.ColumnGap ?? ColumnGap;
        RowGap = other.RowGap ?? RowGap;
        FlexDirection = other.FlexDirection ?? FlexDirection;
        FlexWrap = other.FlexWrap ?? FlexWrap;
        FlexBasis = other.FlexBasis ?? FlexBasis;
        FlexGrow = other.FlexGrow ?? FlexGrow;
        FlexShrink = other.FlexShrink ?? FlexShrink;
        Background = other.Background ?? Background;
        BorderColor = other.BorderColor ?? BorderColor;
        BorderColorTop = other.BorderColorTop ?? BorderColorTop;
        BorderColorRight = other.BorderColorRight ?? BorderColorRight;
        BorderColorBottom = other.BorderColorBottom ?? BorderColorBottom;
        BorderColorLeft = other.BorderColorLeft ?? BorderColorLeft;
        BorderStyle = other.BorderStyle ?? BorderStyle;
        RadiusTopLeft = other.RadiusTopLeft ?? RadiusTopLeft;
        RadiusTopRight = other.RadiusTopRight ?? RadiusTopRight;
        RadiusBottomRight = other.RadiusBottomRight ?? RadiusBottomRight;
        RadiusBottomLeft = other.RadiusBottomLeft ?? RadiusBottomLeft;
        BoxShadow = other.BoxShadow ?? BoxShadow;
        MouseCursor = other.MouseCursor ?? MouseCursor;
        Opacity = other.Opacity ?? Opacity;
        Transform = other.Transform ?? Transform;
        BackgroundLayers = other.BackgroundLayers ?? BackgroundLayers;
        BorderImage = other.BorderImage ?? BorderImage;
        Filter = other.Filter ?? Filter;
        BackdropFilter = other.BackdropFilter ?? BackdropFilter;
        MaskLayers = other.MaskLayers ?? MaskLayers;
        GridCols = other.GridCols ?? GridCols;
        GridRows = other.GridRows ?? GridRows;
        GridLocation = other.GridLocation ?? GridLocation;
        GridTemplateColumns = other.GridTemplateColumns ?? GridTemplateColumns;
        GridTemplateRows = other.GridTemplateRows ?? GridTemplateRows;
        GridAutoColumns = other.GridAutoColumns ?? GridAutoColumns;
        GridAutoRows = other.GridAutoRows ?? GridAutoRows;
        GridAutoFlow = other.GridAutoFlow ?? GridAutoFlow;
        JustifyItems = other.JustifyItems ?? JustifyItems;
        JustifySelf = other.JustifySelf ?? JustifySelf;
        Debug = other.Debug ?? Debug;
        DebugBelow = other.DebugBelow ?? DebugBelow;
        if (other._text is { } text)
        {
            TextMut.Refine(text);
        }
    }
}
