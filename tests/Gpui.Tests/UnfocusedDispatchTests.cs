namespace Gpui.Tests;

/// <summary>
/// With nothing focused, GPUI dispatches from the window's root node only: listeners on the root
/// view's div (a child node) don't see keys or dispatched actions. Checked against the original by
/// running the same test on Rust GPUI (0 hits for both).
/// </summary>
public class UnfocusedDispatchTests
{
    private sealed record Foo : IAction;

    private sealed class Root : IRender<Root>
    {
        public int Hits;

        public IIntoElement Render(Window window, Context<Root> cx) =>
            Div().SizeFull().OnAction<Foo>((_, _, _) => Hits++);
    }

    [Fact]
    public void RootDivActionsDoNotRunWithoutFocus()
    {
        var cx = new TestAppContext(0);
        cx.Update(app => app.BindKeys(KeyBinding.Create("a", new Foo())));
        var window = cx.OpenWindow((_, app) => app.New(() => new Root()), new Size<Pixels>(200, 200));
        Root root = cx.Update(app => window.RootView.Read(app));
        window.SimulateKeystrokes("a");
        Assert.Equal(0, root.Hits);
        cx.DispatchAction(window.Window.Id, new Foo());
        Assert.Equal(0, root.Hits);
    }
}
