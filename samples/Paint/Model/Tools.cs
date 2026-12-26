namespace Gpui.Samples.Paint;

public enum Tool : byte
{
    Select,
    Pencil,
    Brush,
    Eraser,
    Line,
    Rectangle,
    Ellipse,
    Fill,
    Eyedropper,
    Text,
}

/// <summary>Whether rectangles and ellipses are outlined or filled.</summary>
public enum ShapeStyle : byte
{
    Outline,
    Filled,
}

/// <summary>Which color a pointer button paints with: the primary (left button) or the secondary (right button).</summary>
public enum ColorSlot : byte
{
    Primary,
    Secondary,
}

public static class ToolInfo
{
    /// <summary>Tools in tool rail order.</summary>
    public static ReadOnlySpan<Tool> All => [Tool.Select, Tool.Pencil, Tool.Brush, Tool.Eraser, Tool.Line, Tool.Rectangle, Tool.Ellipse, Tool.Fill, Tool.Eyedropper, Tool.Text];

    public static string Label(this Tool tool) => tool switch
    {
        Tool.Select => "Select",
        Tool.Pencil => "Pencil",
        Tool.Brush => "Brush",
        Tool.Eraser => "Eraser",
        Tool.Line => "Line",
        Tool.Rectangle => "Rectangle",
        Tool.Ellipse => "Ellipse",
        Tool.Fill => "Fill",
        Tool.Eyedropper => "Eyedropper",
        Tool.Text => "Text",
    };

    /// <summary>The single key that picks the tool (Photoshop's, where it has one).</summary>
    public static string Key(this Tool tool) => tool switch
    {
        Tool.Select => "m",
        Tool.Pencil => "p",
        Tool.Brush => "b",
        Tool.Eraser => "e",
        Tool.Line => "l",
        Tool.Rectangle => "r",
        Tool.Ellipse => "o",
        Tool.Fill => "g",
        Tool.Eyedropper => "i",
        Tool.Text => "t",
    };

    /// <summary>Whether the tool has a width (the options bar shows the width slider).</summary>
    public static bool HasWidth(this Tool tool) => tool switch
    {
        Tool.Pencil or Tool.Brush or Tool.Eraser or Tool.Line or Tool.Rectangle or Tool.Ellipse => true,
        Tool.Select or Tool.Fill or Tool.Eyedropper or Tool.Text => false,
    };

    /// <summary>Whether the tool has a soft or hard edge to choose.</summary>
    public static bool HasEdge(this Tool tool) => tool switch
    {
        Tool.Brush or Tool.Eraser => true,
        Tool.Select or Tool.Pencil or Tool.Line or Tool.Rectangle or Tool.Ellipse or Tool.Fill or Tool.Eyedropper or Tool.Text => false,
    };

    public static float DefaultWidth(this Tool tool) => tool switch
    {
        Tool.Pencil => 1,
        Tool.Brush => 12,
        Tool.Eraser => 24,
        Tool.Line or Tool.Rectangle or Tool.Ellipse => 4,
        Tool.Select or Tool.Fill or Tool.Eyedropper or Tool.Text => 1,
    };

    public static string UndoLabel(this Tool tool) => tool switch
    {
        Tool.Pencil => "Pencil",
        Tool.Brush => "Brush Stroke",
        Tool.Eraser => "Erase",
        Tool.Line => "Line",
        Tool.Rectangle => "Rectangle",
        Tool.Ellipse => "Ellipse",
        Tool.Fill => "Fill",
        Tool.Text => "Text",
        Tool.Select => "Move",
        Tool.Eyedropper => "Pick Color",
    };
}
