namespace Gpui;

/// <summary>An element whose style can be refined with the fluent, Tailwind-like API.</summary>
public interface IStyled
{
    StyleRefinement Style { get; }
}

/// <summary>
/// Fluent style methods. Generic so each call returns the receiver's own type:
/// <c>Div().Flex().FlexCol().Gap3().Bg(Rgb(0x505050))</c>. The prefix×suffix matrix
/// (<c>W4</c>, <c>P2</c>, <c>RoundedMd</c>, <c>Border1</c>, ...) is in Styled.Generated.cs.
/// </summary>
public static partial class StyledExtensions
{
    private static readonly BoxShadow[] s_noShadow = [];

    // Display, visibility, position
    public static T Block<T>(this T s) where T : IStyled { s.Style.Display = Display.Block; return s; }
    public static T Flex<T>(this T s) where T : IStyled { s.Style.Display = Display.Flex; return s; }
    public static T Grid<T>(this T s) where T : IStyled { s.Style.Display = Display.Grid; return s; }
    public static T Hidden<T>(this T s) where T : IStyled { s.Style.Display = Display.None; return s; }
    public static T Visible<T>(this T s) where T : IStyled { s.Style.Visibility = Visibility.Visible; return s; }
    public static T Invisible<T>(this T s) where T : IStyled { s.Style.Visibility = Visibility.Hidden; return s; }
    public static T Relative<T>(this T s) where T : IStyled { s.Style.Position = Position.Relative; return s; }
    public static T Absolute<T>(this T s) where T : IStyled { s.Style.Position = Position.Absolute; return s; }
    /// <summary>Port-only: CSS <c>position: sticky</c> (see <see cref="Position.Sticky"/>); set the insets with <c>.Top(...)</c> etc.</summary>
    public static T Sticky<T>(this T s) where T : IStyled { s.Style.Position = Position.Sticky; return s; }

    // Overflow
    public static T OverflowHidden<T>(this T s) where T : IStyled { s.Style.OverflowX = Overflow.Hidden; s.Style.OverflowY = Overflow.Hidden; return s; }
    public static T OverflowXHidden<T>(this T s) where T : IStyled { s.Style.OverflowX = Overflow.Hidden; return s; }
    public static T OverflowYHidden<T>(this T s) where T : IStyled { s.Style.OverflowY = Overflow.Hidden; return s; }
    public static T OverflowScroll<T>(this T s) where T : IStyled { s.Style.OverflowX = Overflow.Scroll; s.Style.OverflowY = Overflow.Scroll; return s; }
    public static T OverflowXScroll<T>(this T s) where T : IStyled { s.Style.OverflowX = Overflow.Scroll; return s; }
    public static T OverflowYScroll<T>(this T s) where T : IStyled { s.Style.OverflowY = Overflow.Scroll; return s; }

    // Flexbox
    public static T FlexRow<T>(this T s) where T : IStyled { s.Style.FlexDirection = FlexDirection.Row; return s; }
    public static T FlexRowReverse<T>(this T s) where T : IStyled { s.Style.FlexDirection = FlexDirection.RowReverse; return s; }
    public static T FlexCol<T>(this T s) where T : IStyled { s.Style.FlexDirection = FlexDirection.Column; return s; }
    public static T FlexColReverse<T>(this T s) where T : IStyled { s.Style.FlexDirection = FlexDirection.ColumnReverse; return s; }
    public static T FlexWrap<T>(this T s) where T : IStyled { s.Style.FlexWrap = Gpui.FlexWrap.Wrap; return s; }
    public static T FlexWrapReverse<T>(this T s) where T : IStyled { s.Style.FlexWrap = Gpui.FlexWrap.WrapReverse; return s; }
    public static T FlexNoWrap<T>(this T s) where T : IStyled { s.Style.FlexWrap = Gpui.FlexWrap.NoWrap; return s; }

    /// <summary>Grow and shrink, ignoring the initial size (<c>flex: 1 1 0%</c>).</summary>
    public static T Flex1<T>(this T s) where T : IStyled
    {
        s.Style.FlexGrow = 1;
        s.Style.FlexShrink = 1;
        s.Style.FlexBasis = DefiniteLength.Fraction(0);
        return s;
    }

    public static T FlexAuto<T>(this T s) where T : IStyled { s.Style.FlexGrow = 1; s.Style.FlexShrink = 1; s.Style.FlexBasis = Length.Auto; return s; }
    public static T FlexInitial<T>(this T s) where T : IStyled { s.Style.FlexGrow = 0; s.Style.FlexShrink = 1; s.Style.FlexBasis = Length.Auto; return s; }
    public static T FlexNone<T>(this T s) where T : IStyled { s.Style.FlexGrow = 0; s.Style.FlexShrink = 0; return s; }
    public static T FlexGrow<T>(this T s) where T : IStyled { s.Style.FlexGrow = 1; return s; }
    public static T FlexGrow<T>(this T s, float grow) where T : IStyled { s.Style.FlexGrow = grow; return s; }
    public static T FlexShrink<T>(this T s) where T : IStyled { s.Style.FlexShrink = 1; return s; }
    public static T FlexShrink0<T>(this T s) where T : IStyled { s.Style.FlexShrink = 0; return s; }
    public static T FlexBasis<T>(this T s, Length basis) where T : IStyled { s.Style.FlexBasis = basis; return s; }
    public static T FlexGrow0<T>(this T s) where T : IStyled { s.Style.FlexGrow = 0; return s; }
    public static T FlexGrow1<T>(this T s) where T : IStyled { s.Style.FlexGrow = 1; return s; }
    public static T FlexShrink1<T>(this T s) where T : IStyled { s.Style.FlexShrink = 1; return s; }
    /// <summary>GPUI's <c>flex_nowrap</c> (same as <see cref="FlexNoWrap"/>).</summary>
    public static T FlexNowrap<T>(this T s) where T : IStyled { s.Style.FlexWrap = Gpui.FlexWrap.NoWrap; return s; }
    public static T SelfFlexStart<T>(this T s) where T : IStyled { s.Style.AlignSelf = AlignItems.FlexStart; return s; }
    public static T SelfFlexEnd<T>(this T s) where T : IStyled { s.Style.AlignSelf = AlignItems.FlexEnd; return s; }
    public static T SelfBaseline<T>(this T s) where T : IStyled { s.Style.AlignSelf = AlignItems.Baseline; return s; }
    /// <summary>Clears <c>align-content</c> back to the layout default (GPUI's <c>content_normal</c>).</summary>
    public static T ContentNormal<T>(this T s) where T : IStyled { s.Style.AlignContent = null; return s; }
    public static T ScrollbarWidth<T>(this T s, AbsoluteLength width) where T : IStyled { s.Style.ScrollbarWidth = width; return s; }
    public static T TextAlign<T>(this T s, TextAlign align) where T : IStyled { s.Style.TextMut.TextAlign = align; return s; }

    public static T ItemsStart<T>(this T s) where T : IStyled { s.Style.AlignItems = AlignItems.FlexStart; return s; }
    public static T ItemsEnd<T>(this T s) where T : IStyled { s.Style.AlignItems = AlignItems.FlexEnd; return s; }
    public static T ItemsCenter<T>(this T s) where T : IStyled { s.Style.AlignItems = AlignItems.Center; return s; }
    public static T ItemsBaseline<T>(this T s) where T : IStyled { s.Style.AlignItems = AlignItems.Baseline; return s; }
    public static T ItemsStretch<T>(this T s) where T : IStyled { s.Style.AlignItems = AlignItems.Stretch; return s; }
    public static T SelfStart<T>(this T s) where T : IStyled { s.Style.AlignSelf = AlignItems.FlexStart; return s; }
    public static T SelfEnd<T>(this T s) where T : IStyled { s.Style.AlignSelf = AlignItems.FlexEnd; return s; }
    public static T SelfCenter<T>(this T s) where T : IStyled { s.Style.AlignSelf = AlignItems.Center; return s; }
    public static T SelfStretch<T>(this T s) where T : IStyled { s.Style.AlignSelf = AlignItems.Stretch; return s; }
    public static T JustifyStart<T>(this T s) where T : IStyled { s.Style.JustifyContent = AlignContent.Start; return s; }
    public static T JustifyEnd<T>(this T s) where T : IStyled { s.Style.JustifyContent = AlignContent.End; return s; }
    public static T JustifyCenter<T>(this T s) where T : IStyled { s.Style.JustifyContent = AlignContent.Center; return s; }
    public static T JustifyBetween<T>(this T s) where T : IStyled { s.Style.JustifyContent = AlignContent.SpaceBetween; return s; }
    public static T JustifyAround<T>(this T s) where T : IStyled { s.Style.JustifyContent = AlignContent.SpaceAround; return s; }
    public static T JustifyEvenly<T>(this T s) where T : IStyled { s.Style.JustifyContent = AlignContent.SpaceEvenly; return s; }
    public static T ContentStart<T>(this T s) where T : IStyled { s.Style.AlignContent = AlignContent.FlexStart; return s; }
    public static T ContentEnd<T>(this T s) where T : IStyled { s.Style.AlignContent = AlignContent.FlexEnd; return s; }
    public static T ContentCenter<T>(this T s) where T : IStyled { s.Style.AlignContent = AlignContent.Center; return s; }
    public static T ContentBetween<T>(this T s) where T : IStyled { s.Style.AlignContent = AlignContent.SpaceBetween; return s; }
    public static T ContentAround<T>(this T s) where T : IStyled { s.Style.AlignContent = AlignContent.SpaceAround; return s; }
    public static T ContentEvenly<T>(this T s) where T : IStyled { s.Style.AlignContent = AlignContent.SpaceEvenly; return s; }
    public static T ContentStretch<T>(this T s) where T : IStyled { s.Style.AlignContent = AlignContent.Stretch; return s; }
    public static T AspectRatio<T>(this T s, float ratio) where T : IStyled { s.Style.AspectRatio = ratio; return s; }
    public static T AspectSquare<T>(this T s) where T : IStyled { s.Style.AspectRatio = 1; return s; }
    /// <summary>
    /// Port-only: which sizes a flex or grid container's aspect ratio transfers; <see cref="Gpui.AspectRatioTransfer.AnySize"/>
    /// also takes a width (or height) from its content or parent, as CSS does.
    /// </summary>
    public static T AspectRatioTransfer<T>(this T s, AspectRatioTransfer transfer) where T : IStyled { s.Style.AspectRatioTransfer = transfer; return s; }

    // Grid
    /// <summary>Sets <paramref name="columns"/> equal columns that may shrink to 0 (<c>repeat(n, minmax(0, 1fr))</c>).</summary>
    public static T GridCols<T>(this T s, ushort columns) where T : IStyled { s.Style.GridCols = new GridTemplate(columns, GridTemplateMinSize.Zero); return s; }
    /// <summary>Sets columns that won't shrink below their min-content width under a min-content constraint.</summary>
    public static T GridColsMinContent<T>(this T s, ushort columns) where T : IStyled { s.Style.GridCols = new GridTemplate(columns, GridTemplateMinSize.MinContent); return s; }
    /// <summary>Sets columns sized to their content (<c>repeat(n, minmax(0, max-content))</c>).</summary>
    public static T GridColsMaxContent<T>(this T s, ushort columns) where T : IStyled { s.Style.GridCols = new GridTemplate(columns, GridTemplateMinSize.MaxContent); return s; }
    /// <summary>Sets <paramref name="rows"/> equal rows that may shrink to 0.</summary>
    public static T GridRows<T>(this T s, ushort rows) where T : IStyled { s.Style.GridRows = new GridTemplate(rows, GridTemplateMinSize.Zero); return s; }
    /// <summary>Sets rows that won't shrink below their min-content height under a min-content constraint.</summary>
    public static T GridRowsMinContent<T>(this T s, ushort rows) where T : IStyled { s.Style.GridRows = new GridTemplate(rows, GridTemplateMinSize.MinContent); return s; }
    /// <summary>Sets rows sized to their content.</summary>
    public static T GridRowsMaxContent<T>(this T s, ushort rows) where T : IStyled { s.Style.GridRows = new GridTemplate(rows, GridTemplateMinSize.MaxContent); return s; }

    public static T ColStart<T>(this T s, short start) where T : IStyled => s.WithColumn(s.GridColumn() with { Start = GridPlacement.Line(start) });
    public static T ColStartAuto<T>(this T s) where T : IStyled => s.WithColumn(s.GridColumn() with { Start = GridPlacement.Auto });
    public static T ColEnd<T>(this T s, short end) where T : IStyled => s.WithColumn(s.GridColumn() with { End = GridPlacement.Line(end) });
    public static T ColEndAuto<T>(this T s) where T : IStyled => s.WithColumn(s.GridColumn() with { End = GridPlacement.Auto });
    public static T ColSpan<T>(this T s, ushort span) where T : IStyled => s.WithColumn(new GridRange(GridPlacement.Span(span), GridPlacement.Span(span)));
    /// <summary>Spans every explicit column (lines 1 to -1).</summary>
    public static T ColSpanFull<T>(this T s) where T : IStyled => s.WithColumn(new GridRange(GridPlacement.Line(1), GridPlacement.Line(-1)));
    public static T RowStart<T>(this T s, short start) where T : IStyled => s.WithRow(s.GridRow() with { Start = GridPlacement.Line(start) });
    public static T RowStartAuto<T>(this T s) where T : IStyled => s.WithRow(s.GridRow() with { Start = GridPlacement.Auto });
    public static T RowEnd<T>(this T s, short end) where T : IStyled => s.WithRow(s.GridRow() with { End = GridPlacement.Line(end) });
    public static T RowEndAuto<T>(this T s) where T : IStyled => s.WithRow(s.GridRow() with { End = GridPlacement.Auto });
    public static T RowSpan<T>(this T s, ushort span) where T : IStyled => s.WithRow(new GridRange(GridPlacement.Span(span), GridPlacement.Span(span)));
    /// <summary>Spans every explicit row (lines 1 to -1).</summary>
    public static T RowSpanFull<T>(this T s) where T : IStyled => s.WithRow(new GridRange(GridPlacement.Line(1), GridPlacement.Line(-1)));

    // Port-only: full CSS grid (track lists, auto tracks, auto flow, justify-items/self, line placement).
    /// <summary>Port-only: <c>grid-template-columns</c> (takes precedence over <see cref="GridCols{T}"/>).</summary>
    public static T GridTemplateColumns<T>(this T s, GridTrackList tracks) where T : IStyled { s.Style.GridTemplateColumns = tracks; return s; }
    /// <summary>Port-only: <c>grid-template-rows</c> (takes precedence over <see cref="GridRows{T}"/>).</summary>
    public static T GridTemplateRows<T>(this T s, GridTrackList tracks) where T : IStyled { s.Style.GridTemplateRows = tracks; return s; }
    /// <summary>Port-only: <c>grid-auto-columns</c>.</summary>
    public static T GridAutoColumns<T>(this T s, GridTrackList tracks) where T : IStyled { s.Style.GridAutoColumns = tracks; return s; }
    /// <summary>Port-only: <c>grid-auto-rows</c>.</summary>
    public static T GridAutoRows<T>(this T s, GridTrackList tracks) where T : IStyled { s.Style.GridAutoRows = tracks; return s; }
    /// <summary>Port-only: <c>grid-auto-flow</c>.</summary>
    public static T GridAutoFlow<T>(this T s, GridAutoFlow flow) where T : IStyled { s.Style.GridAutoFlow = flow; return s; }
    /// <summary>Port-only: <c>justify-items</c> of a grid container.</summary>
    public static T JustifyItems<T>(this T s, AlignItems align) where T : IStyled { s.Style.JustifyItems = align; return s; }
    /// <summary>Port-only: <c>justify-self</c> of a grid item.</summary>
    public static T JustifySelf<T>(this T s, AlignItems align) where T : IStyled { s.Style.JustifySelf = align; return s; }
    /// <summary>Port-only: <c>grid-column: start / end</c> (lines, spans or auto).</summary>
    public static T GridColumn<T>(this T s, GridPlacement start, GridPlacement end) where T : IStyled => s.WithColumn(new GridRange(start, end));
    /// <summary>Port-only: <c>grid-row: start / end</c> (lines, spans or auto).</summary>
    public static T GridRow<T>(this T s, GridPlacement start, GridPlacement end) where T : IStyled => s.WithRow(new GridRange(start, end));

    private static GridRange GridColumn<T>(this T s) where T : IStyled => (s.Style.GridLocation ?? default).Column;

    private static GridRange GridRow<T>(this T s) where T : IStyled => (s.Style.GridLocation ?? default).Row;

    private static T WithColumn<T>(this T s, GridRange column) where T : IStyled
    {
        s.Style.GridLocation = (s.Style.GridLocation ?? default) with { Column = column };
        return s;
    }

    private static T WithRow<T>(this T s, GridRange row) where T : IStyled
    {
        s.Style.GridLocation = (s.Style.GridLocation ?? default) with { Row = row };
        return s;
    }

    // Paint
    public static T Bg<T>(this T s, Background background) where T : IStyled { s.Style.Background = background; return s; }
    public static T Bg<T>(this T s, Hsla color) where T : IStyled { s.Style.Background = color; return s; }
    public static T Bg<T>(this T s, Rgba color) where T : IStyled { s.Style.Background = color; return s; }
    public static T BorderColor<T>(this T s, Hsla color) where T : IStyled { s.Style.BorderColor = color; return s; }
    public static T BorderColor<T>(this T s, Rgba color) where T : IStyled { s.Style.BorderColor = color; return s; }
    /// <summary>Port-only: the top border's color (CSS <c>border-top-color</c>); other sides keep <see cref="BorderColor{T}(T, Hsla)"/>.</summary>
    public static T BorderTopColor<T>(this T s, Hsla color) where T : IStyled { s.Style.BorderColorTop = color; return s; }
    /// <summary>Port-only: the right border's color (CSS <c>border-right-color</c>).</summary>
    public static T BorderRightColor<T>(this T s, Hsla color) where T : IStyled { s.Style.BorderColorRight = color; return s; }
    /// <summary>Port-only: the bottom border's color (CSS <c>border-bottom-color</c>).</summary>
    public static T BorderBottomColor<T>(this T s, Hsla color) where T : IStyled { s.Style.BorderColorBottom = color; return s; }
    /// <summary>Port-only: the left border's color (CSS <c>border-left-color</c>).</summary>
    public static T BorderLeftColor<T>(this T s, Hsla color) where T : IStyled { s.Style.BorderColorLeft = color; return s; }
    /// <summary>Port-only: all four border colors (CSS <c>border-color: top right bottom left</c>).</summary>
    public static T BorderColors<T>(this T s, Edges<Hsla> colors) where T : IStyled
    {
        s.Style.BorderColorTop = colors.Top;
        s.Style.BorderColorRight = colors.Right;
        s.Style.BorderColorBottom = colors.Bottom;
        s.Style.BorderColorLeft = colors.Left;
        return s;
    }
    public static T BorderDashed<T>(this T s) where T : IStyled { s.Style.BorderStyle = Gpui.BorderStyle.Dashed; return s; }
    public static T BorderSolid<T>(this T s) where T : IStyled { s.Style.BorderStyle = Gpui.BorderStyle.Solid; return s; }
    public static T Opacity<T>(this T s, float opacity) where T : IStyled { s.Style.Opacity = opacity; return s; }
    /// <summary>Port-only: paints this element and its subtree transformed (CSS <c>transform</c>); layout and hit testing are unaffected.</summary>
    public static T Transform<T>(this T s, ElementTransform transform) where T : IStyled { s.Style.Transform = transform; return s; }
    /// <summary>Port-only: rotates the painted element about its transform origin (CSS <c>rotate</c>), clockwise on screen.</summary>
    public static T Rotate<T>(this T s, Radians angle) where T : IStyled { s.Style.Transform = (s.Style.Transform ?? ElementTransform.Identity) with { Rotation = angle }; return s; }
    /// <summary>Port-only: scales the painted element about its transform origin (CSS <c>scale</c>).</summary>
    public static T Scale<T>(this T s, float scale) where T : IStyled => s.Scale(scale, scale);
    /// <summary>Port-only: scales the painted element about its transform origin per axis (CSS <c>scale(x, y)</c>).</summary>
    public static T Scale<T>(this T s, float scaleX, float scaleY) where T : IStyled { s.Style.Transform = (s.Style.Transform ?? ElementTransform.Identity) with { ScaleX = scaleX, ScaleY = scaleY }; return s; }
    /// <summary>Port-only: moves the painted element (CSS <c>translate</c>) without moving its layout box.</summary>
    public static T Translate<T>(this T s, Point<Pixels> offset) where T : IStyled { s.Style.Transform = (s.Style.Transform ?? ElementTransform.Identity) with { Translation = offset }; return s; }
    /// <summary>
    /// Port-only: translates by fractions of the element's own size (CSS <c>translate(x%, y%)</c>; <c>-0.5f</c> is
    /// <c>-50%</c>), on top of any pixel <see cref="Translate{T}(T, Point{Pixels})"/>. Paint only, like every transform.
    /// </summary>
    public static T TranslatePercent<T>(this T s, float x, float y) where T : IStyled { s.Style.Transform = (s.Style.Transform ?? ElementTransform.Identity) with { TranslationFractionX = x, TranslationFractionY = y }; return s; }
    /// <summary>Port-only: the transform origin, as fractions of the element's bounds (CSS <c>transform-origin</c>; the center by default).</summary>
    public static T TransformOrigin<T>(this T s, float x, float y) where T : IStyled { s.Style.Transform = (s.Style.Transform ?? ElementTransform.Identity) with { OriginX = x, OriginY = y }; return s; }
    /// <summary>Port-only: CSS background layers (images or fills) above the background color, the top layer first.</summary>
    public static T BackgroundLayers<T>(this T s, params BackgroundLayer[] layers) where T : IStyled { s.Style.BackgroundLayers = layers; return s; }
    /// <summary>Port-only: one CSS background image (<c>background-image: url()</c> with the other background properties' defaults).</summary>
    public static T BackgroundImage<T>(this T s, ImageSource image) where T : IStyled { s.Style.BackgroundLayers = [BackgroundLayer.FromImage(image)]; return s; }
    /// <summary>Port-only: CSS <c>border-image</c>, drawn instead of the border once its image has loaded.</summary>
    public static T BorderImage<T>(this T s, BorderImage borderImage) where T : IStyled { s.Style.BorderImage = borderImage; return s; }
    /// <summary>Port-only: CSS <c>filter</c> (the element and its subtree drawn offscreen and filtered).</summary>
    public static T Filter<T>(this T s, ElementFilter filter) where T : IStyled { s.Style.Filter = filter; return s; }
    /// <summary>Port-only: CSS <c>filter</c> from its functions (allocates: prefer building the <see cref="ElementFilter"/> once).</summary>
    public static T Filter<T>(this T s, params ReadOnlySpan<FilterFunction> functions) where T : IStyled { s.Style.Filter = ElementFilter.Of(functions); return s; }
    /// <summary>Port-only: CSS <c>backdrop-filter</c> (what's drawn behind the border box is filtered, inside its rounded corners).</summary>
    public static T BackdropFilter<T>(this T s, ElementFilter filter) where T : IStyled { s.Style.BackdropFilter = filter; return s; }
    /// <summary>
    /// Port-only: CSS <c>mask-image</c> (and <c>mask-size</c>/<c>-position</c>/<c>-repeat</c>/<c>-origin</c>/<c>-clip</c>, as
    /// <see cref="BackgroundLayer"/>s, top first): the element and its subtree are drawn offscreen and multiplied by the
    /// layers' alpha. CSS's defaults differ from backgrounds': origin and clip are the border box.
    /// </summary>
    public static T MaskLayers<T>(this T s, params BackgroundLayer[] layers) where T : IStyled { s.Style.MaskLayers = layers; return s; }
    /// <summary>Port-only: CSS <c>mask-image</c> with a gradient (or any fill) over the border box.</summary>
    public static T MaskImage<T>(this T s, Background fill) where T : IStyled { s.Style.MaskLayers = [BackgroundLayer.MaskFromFill(fill)]; return s; }
    /// <summary>Port-only: CSS <c>mask-image: url()</c> with CSS's mask defaults (repeated from the border box's corner).</summary>
    public static T MaskImage<T>(this T s, ImageSource image) where T : IStyled { s.Style.MaskLayers = [BackgroundLayer.MaskFromImage(image)]; return s; }
    public static T Cursor<T>(this T s, CursorStyle cursor) where T : IStyled { s.Style.MouseCursor = cursor; return s; }
    public static T CursorDefault<T>(this T s) where T : IStyled => s.Cursor(CursorStyle.Arrow);
    public static T CursorPointer<T>(this T s) where T : IStyled => s.Cursor(CursorStyle.PointingHand);
    public static T CursorText<T>(this T s) where T : IStyled => s.Cursor(CursorStyle.IBeam);
    public static T CursorMove<T>(this T s) where T : IStyled => s.Cursor(CursorStyle.ClosedHand);
    public static T CursorNotAllowed<T>(this T s) where T : IStyled => s.Cursor(CursorStyle.OperationNotAllowed);
    public static T DebugOutline<T>(this T s) where T : IStyled { s.Style.Debug = true; return s; }
    /// <summary>Draws a red debug outline around this element (Rust's <c>debug</c>).</summary>
    public static T Debug<T>(this T s) where T : IStyled { s.Style.Debug = true; return s; }
    /// <summary>Draws a red debug outline around this element and every element painted inside it (Rust's <c>debug_below</c>).</summary>
    public static T DebugBelow<T>(this T s) where T : IStyled { s.Style.DebugBelow = true; return s; }

    // Shadows (values from gpui_macros, matching Tailwind)
    public static T Shadow<T>(this T s, params BoxShadow[] shadows) where T : IStyled { s.Style.BoxShadow = shadows; return s; }
    public static T ShadowNone<T>(this T s) where T : IStyled { s.Style.BoxShadow = s_noShadow; return s; }
    public static T Shadow2xs<T>(this T s) where T : IStyled => s.Shadow(Shadows.TwoXs);
    public static T ShadowXs<T>(this T s) where T : IStyled => s.Shadow(Shadows.Xs);
    public static T ShadowSm<T>(this T s) where T : IStyled => s.Shadow(Shadows.Sm);
    public static T ShadowMd<T>(this T s) where T : IStyled => s.Shadow(Shadows.Md);
    public static T ShadowLg<T>(this T s) where T : IStyled => s.Shadow(Shadows.Lg);
    public static T ShadowXl<T>(this T s) where T : IStyled => s.Shadow(Shadows.Xl);
    public static T Shadow2xl<T>(this T s) where T : IStyled => s.Shadow(Shadows.TwoXl);

    // Text
    public static T TextColor<T>(this T s, Hsla color) where T : IStyled { s.Style.TextMut.Color = color; return s; }
    public static T TextColor<T>(this T s, Rgba color) where T : IStyled { s.Style.TextMut.Color = color; return s; }
    public static T TextBg<T>(this T s, Hsla color) where T : IStyled { s.Style.TextMut.BackgroundColor = color; return s; }
    public static T TextSize<T>(this T s, AbsoluteLength size) where T : IStyled { s.Style.TextMut.FontSize = size; return s; }
    public static T TextXs<T>(this T s) where T : IStyled => s.TextSize(new Rems(0.75f));
    public static T TextSm<T>(this T s) where T : IStyled => s.TextSize(new Rems(0.875f));
    public static T TextBase<T>(this T s) where T : IStyled => s.TextSize(new Rems(1f));
    public static T TextLg<T>(this T s) where T : IStyled => s.TextSize(new Rems(1.125f));
    public static T TextXl<T>(this T s) where T : IStyled => s.TextSize(new Rems(1.25f));
    public static T Text2xl<T>(this T s) where T : IStyled => s.TextSize(new Rems(1.5f));
    public static T Text3xl<T>(this T s) where T : IStyled => s.TextSize(new Rems(1.875f));
    public static T FontFamily<T>(this T s, string family) where T : IStyled { s.Style.TextMut.FontFamily = family; return s; }
    public static T FontWeight<T>(this T s, FontWeight weight) where T : IStyled { s.Style.TextMut.FontWeight = weight; return s; }
    /// <summary>Port-only: variable font axis values for this subtree's text (CSS <c>font-variation-settings</c>), e.g. <c>("opsz", 14)</c>.</summary>
    public static T FontVariations<T>(this T s, params (string Tag, float Value)[] settings) where T : IStyled { s.Style.TextMut.FontVariations = new FontVariations(settings); return s; }
    /// <summary>Port-only: whether variable fonts' <c>opsz</c> follows the font size (CSS <c>font-optical-sizing</c>) in this subtree.</summary>
    public static T FontOpticalSizing<T>(this T s, FontOpticalSizing sizing) where T : IStyled { s.Style.TextMut.FontOpticalSizing = sizing; return s; }
    public static T FontBold<T>(this T s) where T : IStyled => s.FontWeight(Gpui.FontWeight.Bold);
    public static T Italic<T>(this T s) where T : IStyled { s.Style.TextMut.FontStyle = FontStyle.Italic; return s; }
    public static T NotItalic<T>(this T s) where T : IStyled { s.Style.TextMut.FontStyle = FontStyle.Normal; return s; }
    public static T LineHeight<T>(this T s, DefiniteLength height) where T : IStyled { s.Style.TextMut.LineHeight = height; return s; }
    /// <summary>Port-only: CSS <c>text-shadow</c>s for this subtree's text (the first on top; none clears inherited ones).</summary>
    public static T TextShadow<T>(this T s, params TextShadow[] shadows) where T : IStyled { s.Style.TextMut.TextShadows = shadows; return s; }
    /// <summary>Port-only: CSS <c>background-clip: text</c>: paints the text with <paramref name="fill"/> (e.g. a gradient) over each text element.</summary>
    public static T TextFill<T>(this T s, Background fill) where T : IStyled { s.Style.TextMut.TextFill = fill; return s; }
    /// <summary>Port-only: CSS <c>letter-spacing</c> for this subtree's text.</summary>
    public static T LetterSpacing<T>(this T s, Pixels spacing) where T : IStyled { s.Style.TextMut.LetterSpacing = spacing; return s; }
    /// <summary>Port-only: how line heights become pixels (<see cref="Gpui.LineHeightRounding"/>), inherited like other text styles.</summary>
    public static T LineHeightRounding<T>(this T s, LineHeightRounding rounding) where T : IStyled { s.Style.TextMut.LineHeightRounding = rounding; return s; }
    /// <summary>
    /// Port-only: what wrapping text does with a word wider than the line (CSS <c>overflow-wrap</c>;
    /// <see cref="Gpui.OverflowWrap.Normal"/> lets it overflow), inherited like other text styles.
    /// </summary>
    public static T OverflowWrap<T>(this T s, OverflowWrap wrap) where T : IStyled { s.Style.TextMut.OverflowWrap = wrap; return s; }
    /// <summary>
    /// Port-only: whether rows broken at a soft hyphen show a hyphen (<see cref="Gpui.SoftHyphens.ShownAtBreaks"/>, CSS
    /// <c>hyphens: manual</c>), inherited like other text styles.
    /// </summary>
    public static T SoftHyphens<T>(this T s, SoftHyphens hyphens) where T : IStyled { s.Style.TextMut.SoftHyphens = hyphens; return s; }
    /// <summary>
    /// Port-only: where this subtree's text may wrap (<see cref="Gpui.LineBreakRules.Css"/> breaks as Chromium does),
    /// inherited like other text styles.
    /// </summary>
    public static T LineBreakRules<T>(this T s, LineBreakRules rules) where T : IStyled { s.Style.TextMut.LineBreakRules = rules; return s; }
    /// <summary>
    /// Port-only: the min-content width this subtree's wrapping text reports (<see cref="Gpui.TextMinContent.Css"/>: its
    /// widest word, so flex items holding it shrink as in CSS), inherited like other text styles.
    /// </summary>
    public static T TextMinContent<T>(this T s, TextMinContent minContent) where T : IStyled { s.Style.TextMut.MinContent = minContent; return s; }
    /// <summary>
    /// Port-only: where this subtree's baselines sit in their line boxes (<see cref="Gpui.BaselineMetrics.Css"/> rounds
    /// as Chromium does), inherited like other text styles.
    /// </summary>
    public static T BaselineMetrics<T>(this T s, BaselineMetrics metrics) where T : IStyled { s.Style.TextMut.BaselineMetrics = metrics; return s; }
    /// <summary>Port-only: how text widths and glyph origins round (<see cref="Gpui.TextWidthRounding"/>), inherited like other text styles.</summary>
    public static T TextWidthRounding<T>(this T s, TextWidthRounding rounding) where T : IStyled { s.Style.TextMut.WidthRounding = rounding; return s; }
    /// <summary>Port-only: CSS-like fractional text widths and glyph positions for this subtree (<see cref="Gpui.TextWidthRounding.Fractional"/>).</summary>
    public static T FractionalTextWidth<T>(this T s) where T : IStyled => s.TextWidthRounding(Gpui.TextWidthRounding.Fractional);
    /// <summary>Port-only: CSS-like fractional line heights for this subtree (<see cref="Gpui.LineHeightRounding.Fractional"/>).</summary>
    public static T FractionalLineHeight<T>(this T s) where T : IStyled => s.LineHeightRounding(Gpui.LineHeightRounding.Fractional);
    public static T Underline<T>(this T s) where T : IStyled { s.Style.TextMut.Underline = new UnderlineStyle(Units.Px(1), null, false); return s; }
    public static T LineThrough<T>(this T s) where T : IStyled { s.Style.TextMut.Strikethrough = new StrikethroughStyle(Units.Px(1), null); return s; }
    public static T WhitespaceNormal<T>(this T s) where T : IStyled { s.Style.TextMut.WhiteSpace = WhiteSpace.Normal; return s; }
    public static T WhitespaceNowrap<T>(this T s) where T : IStyled { s.Style.TextMut.WhiteSpace = WhiteSpace.Nowrap; return s; }
    public static T TextEllipsis<T>(this T s) where T : IStyled { s.Style.TextMut.TextOverflow = Gpui.TextOverflow.Truncate(); return s; }
    public static T TextEllipsisStart<T>(this T s) where T : IStyled { s.Style.TextMut.TextOverflow = Gpui.TextOverflow.TruncateStart(); return s; }
    public static T TextEllipsisMiddle<T>(this T s) where T : IStyled { s.Style.TextMut.TextOverflow = Gpui.TextOverflow.TruncateMiddle(); return s; }
    public static T Truncate<T>(this T s) where T : IStyled => s.OverflowHidden().WhitespaceNowrap().TextEllipsis();
    public static T TextLeft<T>(this T s) where T : IStyled { s.Style.TextMut.TextAlign = Gpui.TextAlign.Left; return s; }
    public static T TextCenter<T>(this T s) where T : IStyled { s.Style.TextMut.TextAlign = Gpui.TextAlign.Center; return s; }
    public static T TextRight<T>(this T s) where T : IStyled { s.Style.TextMut.TextAlign = Gpui.TextAlign.Right; return s; }
    public static T LineClamp<T>(this T s, int lines) where T : IStyled { s.Style.TextMut.LineClamp = lines; return s; }

    /// <summary>Applies a reusable styling function, like GPUI's <c>.styled(f)</c>.</summary>
    public static T Styled<T>(this T s, Func<T, T> styler) where T : IStyled => styler(s);
}

/// <summary>Predefined shadows matching the Rust style macros.</summary>
public static class Shadows
{
    private static BoxShadow Make(float y, float a, float blur = 0, float spread = 0) =>
        new(Hsla.Create(0, 0, 0, a), new Point<Pixels>(0, y), blur, spread);

    public static readonly BoxShadow[] TwoXs = [Make(1, 0.05f)];
    public static readonly BoxShadow[] Xs = [Make(1, 0.05f, 2)];
    public static readonly BoxShadow[] Sm = [Make(1, 0.1f, 3), Make(1, 0.1f, 2, -1)];
    public static readonly BoxShadow[] Md = [Make(4, 0.1f, 6, -1), Make(2, 0.1f, 4, -2)];
    public static readonly BoxShadow[] Lg = [Make(10, 0.1f, 15, -3), Make(4, 0.1f, 6, -4)];
    public static readonly BoxShadow[] Xl = [Make(20, 0.1f, 25, -5), Make(8, 0.1f, 10, -6)];
    public static readonly BoxShadow[] TwoXl = [Make(25, 0.25f, 50, -12)];
}
