namespace Gpui.Samples.Paint;

public sealed record Undo : IAction;
public sealed record Redo : IAction;
public sealed record NewImage : IAction;
public sealed record OpenImage : IAction;
public sealed record Save : IAction;
public sealed record SaveAs : IAction;
public sealed record CopySelection : IAction;
public sealed record CutSelection : IAction;
public sealed record PasteImage : IAction;
public sealed record DeleteSelection : IAction;
public sealed record SelectAll : IAction;
public sealed record Deselect : IAction;
public sealed record CropToSelection : IAction;
/// <summary>Escape: abandons a drag, drops floating pixels, or deselects.</summary>
public sealed record EscapeAction : IAction;
public sealed record ZoomIn : IAction;
public sealed record ZoomOut : IAction;
public sealed record ZoomToFit : IAction;
public sealed record ActualSize : IAction;
public sealed record SwapColors : IAction;
public sealed record ResetColors : IAction;
public sealed record Thinner : IAction;
public sealed record Thicker : IAction;
public sealed record TogglePixelGrid : IAction;
public sealed record PickTool(Tool Tool) : IAction;
public sealed record Nudge(int Dx, int Dy) : IAction;
/// <summary>Rotates or flips the selection, or the canvas without one.</summary>
public sealed record TransformImage(ImageTransform Transform) : IAction;

public static class PaintKeys
{
    public const string Context = "PaintApp";

    public static void Bind(App cx)
    {
        const string c = Context;
        // Single keys only when no text field has focus.
        const string single = "PaintApp && !UiTextField";
        List<KeyBinding> bindings =
        [
            KeyBinding.Create("secondary-z", new Undo(), c),
            KeyBinding.Create("secondary-shift-z", new Redo(), c),
            KeyBinding.Create("secondary-y", new Redo(), c),
            KeyBinding.Create("secondary-n", new NewImage(), c),
            KeyBinding.Create("secondary-o", new OpenImage(), c),
            KeyBinding.Create("secondary-s", new Save(), c),
            KeyBinding.Create("secondary-shift-s", new SaveAs(), c),
            KeyBinding.Create("secondary-c", new CopySelection(), c),
            KeyBinding.Create("secondary-x", new CutSelection(), c),
            KeyBinding.Create("secondary-v", new PasteImage(), c),
            KeyBinding.Create("secondary-a", new SelectAll(), c),
            KeyBinding.Create("secondary-d", new Deselect(), c),
            KeyBinding.Create("secondary-shift-x", new CropToSelection(), c),
            KeyBinding.Create("secondary-=", new ZoomIn(), c),
            KeyBinding.Create("secondary-+", new ZoomIn(), c),
            KeyBinding.Create("secondary--", new ZoomOut(), c),
            KeyBinding.Create("secondary-0", new ZoomToFit(), c),
            KeyBinding.Create("secondary-1", new ActualSize(), c),
            KeyBinding.Create("secondary-'", new TogglePixelGrid(), c),
            KeyBinding.Create("escape", new EscapeAction(), single),
            KeyBinding.Create("enter", new Deselect(), single),
            KeyBinding.Create("backspace", new DeleteSelection(), single),
            KeyBinding.Create("delete", new DeleteSelection(), single),
            KeyBinding.Create("x", new SwapColors(), single),
            KeyBinding.Create("d", new ResetColors(), single),
            KeyBinding.Create("[", new Thinner(), single),
            KeyBinding.Create("]", new Thicker(), single),
            KeyBinding.Create("left", new Nudge(-1, 0), single),
            KeyBinding.Create("right", new Nudge(1, 0), single),
            KeyBinding.Create("up", new Nudge(0, -1), single),
            KeyBinding.Create("down", new Nudge(0, 1), single),
            KeyBinding.Create("shift-left", new Nudge(-10, 0), single),
            KeyBinding.Create("shift-right", new Nudge(10, 0), single),
            KeyBinding.Create("shift-up", new Nudge(0, -10), single),
            KeyBinding.Create("shift-down", new Nudge(0, 10), single),
        ];
        foreach (ImageTransform transform in ImageTransforms.All)
        {
            if (TransformShortcut(transform) is { } keys)
            {
                bindings.Add(KeyBinding.Create(keys.Replace("Ctrl+Shift+", "secondary-shift-", StringComparison.Ordinal).ToLowerInvariant(), new TransformImage(transform), c));
            }
        }
        foreach (Tool tool in ToolInfo.All)
        {
            bindings.Add(KeyBinding.Create(tool.Key(), new PickTool(tool), single));
        }
        cx.BindKeys([.. bindings]);
    }

    /// <summary>The shortcut of a rotation or flip, as written in menus (before <see cref="Controls.Shortcut"/>).</summary>
    public static string? TransformShortcut(ImageTransform transform) => transform switch
    {
        ImageTransform.RotateRight => "Ctrl+Shift+R",
        ImageTransform.RotateLeft => "Ctrl+Shift+L",
        ImageTransform.Rotate180 => null,
        ImageTransform.FlipHorizontal => "Ctrl+Shift+H",
        ImageTransform.FlipVertical => "Ctrl+Shift+J",
    };
}
