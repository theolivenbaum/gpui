namespace Gpui.Tests;

public class MenuTests
{
    private sealed record Run : IAction;

    private sealed record Override : IAction;

    private sealed class Panes : IRender<Panes>
    {
        public readonly FocusHandle Left = new();
        public readonly FocusHandle Right = new();

        public IIntoElement Render(Window window, Context<Panes> cx) =>
            Div().KeyContext("Root")
                .Child(Div().KeyContext("Left").TrackFocus(Left))
                .Child(Div().KeyContext("Right").TrackFocus(Right).OnAction<Override>((_, _, _) => { }));
    }


    [Fact]
    public void MenuShortcutsFollowFocus()
    {
        var cx = new TestAppContext(0);
        cx.Update(app =>
        {
            app.Keymap.Add(
                KeyBinding.Create("ctrl-a", new Run(), "Root > Left"),
                KeyBinding.Create("ctrl-c", new Run(), "Right"),
                KeyBinding.Create("ctrl-d", new Run(), "Right"),
                KeyBinding.Create("ctrl-b", new Run(), "Right"),
                KeyBinding.Create("ctrl-b", new Override(), "Right"));
            app.SetMenus(new Menu("App").WithItems(MenuItem.ForAction("Run", new Run())));
        });
        var window = cx.OpenWindow((_, app) => app.New(() => new Panes()));
        Panes panes = cx.Update(app => window.RootView.Read(app));
        AppMenuCallbacks callbacks = cx.Platform.AppMenuCallbacks!;

        foreach ((FocusHandle focus, string key, bool overrideEnabled) in new[] { (panes.Left, "a", false), (panes.Right, "d", true), (panes.Left, "a", false) })
        {
            window.Window.Focus(focus);
            window.DrawIfDirty();
            MenuCommandState run = callbacks.Validate(new Run())!.Value;
            Assert.Equal(key, run.Binding!.Keystroke.Key);
            MenuCommandState over = callbacks.Validate(new Override())!.Value;
            Assert.Equal(overrideEnabled, over.Enabled);
            Assert.Equal(overrideEnabled, over.Binding is not null);
        }
    }

    [Fact]
    public void AppMenuSnapshot()
    {
        var cx = new TestAppContext(0);
        Assert.Null(cx.Update(app => app.GetMenus()));
        cx.Update(app => app.SetMenus(new Menu("App").WithItems(MenuItem.ForAction("Toggle", new Run()) with { Checked = true })));
        IReadOnlyList<Menu> snapshot = cx.Update(app => app.GetMenus())!;
        cx.Update(app => app.SetMenus());
        Assert.Empty(cx.Update(app => app.GetMenus())!);
        Assert.Equal("App", snapshot[0].Name);
        Assert.True(snapshot[0].Items[0].IsChecked);
        Assert.Same(snapshot, cx.Platform.InstalledMenus is { Count: 0 } ? snapshot : null);
    }
}
