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

public readonly record struct BoxShadow(Hsla Color, Point<Pixels> Offset, Pixels BlurRadius, Pixels SpreadRadius, bool Inset = false);
