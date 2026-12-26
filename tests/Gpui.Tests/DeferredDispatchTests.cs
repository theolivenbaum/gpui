namespace Gpui.Tests;

/// <summary>A deferred element's key dispatch bubbles through the ancestors of the element that deferred it, as in GPUI.</summary>
public class DeferredDispatchTests
{
    private sealed record Close : IAction;

    private sealed class Host : IRender<Host>
    {
        public readonly FocusHandle Popup = new();
        public int Closed;

        public IIntoElement Render(Window window, Context<Host> cx) =>
            Div()
                .SizeFull()
                .KeyContext("Host")
                .OnAction<Close>((_, _, _) => Closed++)
                .Child(Div().Child(Deferred(Anchored().Child(Div().TrackFocus(Popup).W(Px(50)).H(Px(50))))));
    }

    [Fact]
    public void ActionsFromADeferredElementReachTheDeferringElementsAncestors()
    {
        var cx = new TestAppContext(0);
        cx.Update(app => app.BindKeys(KeyBinding.Create("escape", new Close(), "Host")));
        var window = cx.OpenWindow((_, app) => app.New(() => new Host()), new Size<Pixels>(200, 200));
        Host host = cx.Update(app => window.RootView.Read(app));
        cx.Update(_ => window.Window.Focus(host.Popup));
        window.Refresh();
        window.SimulateKeystrokes("escape");
        Assert.Equal(1, host.Closed);
    }
}
