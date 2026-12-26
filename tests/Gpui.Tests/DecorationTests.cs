namespace Gpui.Tests;

public class DecorationTests
{
    private sealed class TitlebarView : IRender<TitlebarView>
    {
        public IIntoElement Render(Window window, Context<TitlebarView> cx) =>
            Div().SizeFull().Child(
                Div().Flex().H(Px(30)).WFull().WindowControlArea(WindowControlArea.Drag)
                    .OnMouseDown(MouseButton.Left, (_, w, _) => w.StartWindowMove())
                    .Child(Div().Size(Px(30)).WindowControlArea(WindowControlArea.Close))
                    .Child(Div().Size(Px(30)).WindowControlArea(WindowControlArea.Max)));
    }

    [Fact]
    public void WindowControlAreasAreHitTestedTopmostFirst()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TitlebarView()));
        Assert.Equal(WindowControlArea.Close, window.Window.WindowControlAreaAt(new Point<Pixels>(10, 10)));
        Assert.Equal(WindowControlArea.Max, window.Window.WindowControlAreaAt(new Point<Pixels>(40, 10)));
        Assert.Equal(WindowControlArea.Drag, window.Window.WindowControlAreaAt(new Point<Pixels>(300, 10)));
        Assert.Null(window.Window.WindowControlAreaAt(new Point<Pixels>(300, 100)));
    }

    [Fact]
    public void TitlebarPressStartsAWindowMoveAndResizeNeedsAResizableWindow()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TitlebarView()));
        window.SimulateMouseMove(new Point<Pixels>(300, 10));
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(300, 10), Modifiers.None));
        Assert.Equal(1, window.PlatformWindow.WindowMoves);

        window.Window.StartWindowResize(ResizeEdge.BottomRight);
        Assert.Equal(ResizeEdge.BottomRight, window.PlatformWindow.LastResizeEdge);
        Assert.Equal(Decorations.Server, window.Window.WindowDecorations);
    }
}
