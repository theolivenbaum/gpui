namespace Gpui;

public enum Display : byte
{
    Block,
    Flex,
    Grid,
    None,
}

public enum Visibility : byte
{
    Visible,
    Hidden,
}

public enum Overflow : byte
{
    Visible,
    Clip,
    Hidden,
    Scroll,
}

public enum Position : byte
{
    Relative,
    Absolute,
    /// <summary>
    /// Port-only: CSS <c>position: sticky</c>. Laid out as <see cref="Relative"/> without inset offsets; when painted
    /// (by a <see cref="Div"/>) it shifts to stay inside the nearest scrolling div's padding box shrunk by its
    /// definite insets, without leaving its parent div's content box, and paints after its in-flow siblings.
    /// </summary>
    Sticky,
}

/// <summary>Port-only: which sizes a flex or grid container's <see cref="Style.AspectRatio"/> transfers to the other axis.</summary>
public enum AspectRatioTransfer : byte
{
    /// <summary>
    /// Only its own definite sizes (Rust GPUI, as Taffy): a flex or grid box whose width comes from its content or its
    /// parent keeps its content height.
    /// </summary>
    DefiniteSizes,
    /// <summary>
    /// Also a size it gets from its parent or its content (CSS, as Chromium): an icon-only <c>inline-flex</c> button with
    /// <c>aspect-ratio: 1</c> is as tall as its content makes it wide, or taller if its content needs it.
    /// </summary>
    AnySize,
}

public enum FlexDirection : byte
{
    Row,
    Column,
    RowReverse,
    ColumnReverse,
}

public enum FlexWrap : byte
{
    NoWrap,
    Wrap,
    WrapReverse,
}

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

public enum WhiteSpace : byte
{
    Normal,
    Nowrap,
}

public enum TextAlign : byte
{
    Left,
    Center,
    Right,
}

public enum FontStyle : byte
{
    Normal,
    Italic,
    Oblique,
}

public enum ObjectFit : byte
{
    Fill,
    Contain,
    Cover,
    ScaleDown,
    None,
}

public enum CursorStyle : byte
{
    Arrow,
    IBeam,
    Crosshair,
    ClosedHand,
    OpenHand,
    PointingHand,
    ResizeLeft,
    ResizeRight,
    ResizeLeftRight,
    ResizeUp,
    ResizeDown,
    ResizeUpDown,
    ResizeUpLeftDownRight,
    ResizeUpRightDownLeft,
    ResizeColumn,
    ResizeRow,
    IBeamCursorForVerticalLayout,
    OperationNotAllowed,
    DragLink,
    DragCopy,
    ContextualMenu,
    None,
}

/// <summary>CSS-style font weight, 100–900.</summary>
public readonly record struct FontWeight(float Value)
{
    public static FontWeight Thin => new(100);
    public static FontWeight ExtraLight => new(200);
    public static FontWeight Light => new(300);
    public static FontWeight Normal => new(400);
    public static FontWeight Medium => new(500);
    public static FontWeight Semibold => new(600);
    public static FontWeight Bold => new(700);
    public static FontWeight ExtraBold => new(800);
    public static FontWeight Black => new(900);
}

/// <summary>How text that doesn't fit is truncated.</summary>
public readonly record struct TextOverflow(string Ellipsis, TextOverflowSide Side)
{
    public static TextOverflow Truncate(string ellipsis = "…") => new(ellipsis, TextOverflowSide.End);

    public static TextOverflow TruncateStart(string ellipsis = "…") => new(ellipsis, TextOverflowSide.Start);

    public static TextOverflow TruncateMiddle(string ellipsis = "…") => new(ellipsis, TextOverflowSide.Middle);
}

public enum TextOverflowSide : byte
{
    End,
    Start,
    Middle,
}

public readonly record struct UnderlineStyle(Pixels Thickness, Hsla? Color, bool Wavy);

public readonly record struct StrikethroughStyle(Pixels Thickness, Hsla? Color);

/// <param name="Clip">Port-only: where an outer shadow is drawn (Rust GPUI: under the box too).</param>
/// <param name="Corners">Obsolete and ignored: the spread always changes the corner radii as CSS does.</param>
#pragma warning disable CS0618 // the obsolete Corners parameter stays so existing callers keep compiling
public readonly record struct BoxShadow(Hsla Color, Point<Pixels> Offset, Pixels BlurRadius, Pixels SpreadRadius, bool Inset = false,
    BoxShadowClip Clip = BoxShadowClip.None, BoxShadowCorners Corners = BoxShadowCorners.BoxRadii)
#pragma warning restore CS0618
{
    /// <summary>
    /// The corner radius of a shadow whose edges are <paramref name="spread"/> outside the box's, for a box corner of
    /// <paramref name="radius"/>, as CSS Backgrounds 3 §7.1.1 and Rust's <c>spread_corner_radius</c>: <c>r + s</c>, or
    /// <c>r + s × (1 + (r / s − 1)³)</c> when the radius is less than a positive spread (square corners stay square),
    /// never below zero. Inset shadows pass the negated spread.
    /// </summary>
    public static Pixels SpreadCornerRadius(Pixels radius, Pixels spread)
    {
        float r = radius.Value;
        float s = spread.Value;
        if (s <= 0 || r >= s)
        {
            return new Pixels(MathF.Max(r + s, 0));
        }
        float ratio = (r / s) - 1;
        return new Pixels(r + (s * (1 + (ratio * ratio * ratio))));
    }
}

/// <summary>Formerly port-only: the corner radii of an outer <see cref="BoxShadow"/>'s shape.</summary>
[Obsolete("Shadow spread now always changes the corner radii as CSS does, as in Rust GPUI (#928); remove the Corners argument.")]
public enum BoxShadowCorners : byte
{
    /// <summary>Formerly the default (the box's own radii); now ignored.</summary>
    BoxRadii,
    /// <summary>Formerly the opt-in CSS radii; now always the behavior, so this is ignored.</summary>
    Spread,
}

/// <summary>Port-only: where an outer <see cref="BoxShadow"/> is drawn.</summary>
public enum BoxShadowClip : byte
{
    /// <summary>Everywhere, under the box too (Rust GPUI): a translucent box shows its own shadow through it.</summary>
    None,
    /// <summary>Only outside the element's border box (CSS): nothing is drawn under the box. Ignored for inset shadows.</summary>
    OutsideBorderBox,
}

/// <summary>
/// Port-only: a CSS-like paint transform of an element and its subtree: <c>translate(Translation) rotate(Rotation)
/// scale(ScaleX, ScaleY)</c> about the transform origin (fractions of the element's bounds; the center by default).
/// Layout and hit testing are unaffected; see <see cref="Window.PushPaintTransform"/> for the limits.
/// </summary>
public readonly record struct ElementTransform(Radians Rotation, float ScaleX, float ScaleY, Point<Pixels> Translation, float OriginX, float OriginY)
{
    /// <summary>No transform, about the center.</summary>
    public static ElementTransform Identity => new(default, 1, 1, default, 0.5f, 0.5f);

    public ElementTransform()
        : this(default, 1, 1, default, 0.5f, 0.5f)
    {
    }

    /// <summary>
    /// Port-only: a translation by fractions of the element's own bounds, added to <see cref="Translation"/>
    /// (CSS <c>translate(-50%, 10%)</c> is <c>TranslationFractionX = -0.5f, TranslationFractionY = 0.1f</c>).
    /// </summary>
    public float TranslationFractionX { get; init; }

    /// <inheritdoc cref="TranslationFractionX"/>
    public float TranslationFractionY { get; init; }

    public bool IsIdentity => Rotation.Value == 0 && ScaleX == 1 && ScaleY == 1 && Translation == default && TranslationFractionX == 0 && TranslationFractionY == 0;

    /// <summary>The logical-pixel matrix this transform applies to an element painted in <paramref name="bounds"/>.</summary>
    public TransformationMatrix ToMatrix(Bounds<Pixels> bounds)
    {
        if (IsIdentity)
        {
            return TransformationMatrix.Unit;
        }
        float ox = bounds.Origin.X.Value + (bounds.Size.Width.Value * OriginX);
        float oy = bounds.Origin.Y.Value + (bounds.Size.Height.Value * OriginY);
        float tx = Translation.X.Value + (bounds.Size.Width.Value * TranslationFractionX);
        float ty = Translation.Y.Value + (bounds.Size.Height.Value * TranslationFractionY);
        return TransformationMatrix.Translation(ox + tx, oy + ty)
            .Compose(TransformationMatrix.Rotation(Rotation))
            .Compose(TransformationMatrix.Scaling(ScaleX, ScaleY))
            .Compose(TransformationMatrix.Translation(-ox, -oy));
    }
}
