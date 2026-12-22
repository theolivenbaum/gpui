namespace Gpui.Samples.FileExplorer;

public sealed record GoBack : IAction;
public sealed record GoForward : IAction;
public sealed record GoUp : IAction;
public sealed record OpenSelection : IAction;
public sealed record RenameSelection : IAction;
public sealed record NewFolder : IAction;
public sealed record MoveToTrash : IAction;
public sealed record DeletePermanently : IAction;
public sealed record CopyPath : IAction;
public sealed record SelectAllItems : IAction;
public sealed record SelectNext : IAction;
public sealed record SelectPrevious : IAction;
public sealed record ExtendNext : IAction;
public sealed record ExtendPrevious : IAction;
public sealed record SelectLeft : IAction;
public sealed record SelectRight : IAction;
public sealed record SelectFirst : IAction;
public sealed record SelectLast : IAction;
public sealed record ClearSelection : IAction;
public sealed record ShowAsList : IAction;
public sealed record ShowAsIcons : IAction;
public sealed record FocusSearch : IAction;
public sealed record TogglePreview : IAction;
public sealed record ToggleHiddenFiles : IAction;
public sealed record RefreshFolder : IAction;
public sealed record DialogConfirm : IAction;
public sealed record DialogCancel : IAction;
public sealed record CloseWindow : IAction;

/// <summary>The browser's key bindings ("secondary" is Cmd on macOS and Ctrl elsewhere).</summary>
public static class ExplorerKeys
{
    public const string RootContext = "FileExplorer";
    public const string ListContext = "FileList";
    public const string DialogContext = "Dialog";

    public static void Bind(App cx)
    {
        TextField.BindKeys(cx);
        cx.BindKeys(
            KeyBinding.Create("secondary-[", new GoBack(), RootContext),
            KeyBinding.Create("secondary-]", new GoForward(), RootContext),
            KeyBinding.Create("alt-left", new GoBack(), RootContext),
            KeyBinding.Create("alt-right", new GoForward(), RootContext),
            KeyBinding.Create("secondary-up", new GoUp(), RootContext),
            KeyBinding.Create("alt-up", new GoUp(), RootContext),
            KeyBinding.Create("secondary-shift-n", new NewFolder(), RootContext),
            KeyBinding.Create("secondary-f", new FocusSearch(), RootContext),
            KeyBinding.Create("secondary-1", new ShowAsList(), RootContext),
            KeyBinding.Create("secondary-2", new ShowAsIcons(), RootContext),
            KeyBinding.Create("secondary-shift-p", new TogglePreview(), RootContext),
            KeyBinding.Create("secondary-shift-.", new ToggleHiddenFiles(), RootContext),
            KeyBinding.Create("secondary-r", new RefreshFolder(), RootContext),
            KeyBinding.Create("f5", new RefreshFolder(), RootContext),
            KeyBinding.Create("secondary-w", new CloseWindow(), RootContext),

            KeyBinding.Create("down", new SelectNext(), ListContext),
            KeyBinding.Create("up", new SelectPrevious(), ListContext),
            KeyBinding.Create("shift-down", new ExtendNext(), ListContext),
            KeyBinding.Create("shift-up", new ExtendPrevious(), ListContext),
            KeyBinding.Create("left", new SelectLeft(), ListContext),
            KeyBinding.Create("right", new SelectRight(), ListContext),
            KeyBinding.Create("home", new SelectFirst(), ListContext),
            KeyBinding.Create("end", new SelectLast(), ListContext),
            KeyBinding.Create("secondary-a", new SelectAllItems(), ListContext),
            KeyBinding.Create("escape", new ClearSelection(), ListContext),
            KeyBinding.Create("secondary-down", new OpenSelection(), ListContext),
            KeyBinding.Create("secondary-o", new OpenSelection(), ListContext),
            // Finder renames on Return; elsewhere Enter opens, as in Explorer and Files.
            KeyBinding.Create("enter", OperatingSystem.IsMacOS() ? new RenameSelection() : new OpenSelection(), ListContext),
            KeyBinding.Create("f2", new RenameSelection(), ListContext),
            KeyBinding.Create("secondary-backspace", new MoveToTrash(), ListContext),
            KeyBinding.Create("delete", new MoveToTrash(), ListContext),
            KeyBinding.Create("shift-delete", new DeletePermanently(), ListContext),
            KeyBinding.Create("secondary-alt-backspace", new DeletePermanently(), ListContext),
            KeyBinding.Create("secondary-alt-c", new CopyPath(), ListContext),
            KeyBinding.Create("secondary-shift-c", new CopyPath(), ListContext),

            KeyBinding.Create("enter", new DialogConfirm(), DialogContext),
            KeyBinding.Create("escape", new DialogCancel(), DialogContext));
    }
}
