namespace Gpui.Examples.OnWindowCloseQuit;

public sealed record CloseWindow : IAction;

/// <summary>Two windows; the app quits once both are closed (via <c>App.OnWindowClosed</c>). Named ExampleWindow in Rust.</summary>
public sealed class OnWindowCloseQuitExample(FocusHandle focus) : IRender<OnWindowCloseQuitExample>
{
    public FocusHandle Focus { get; } = focus;

    public IIntoElement Render(Window window, Context<OnWindowCloseQuitExample> cx) =>
        Div()
            .OnAction<CloseWindow>((_, w, _) => w.Close())
            .TrackFocus(Focus)
            .Flex().FlexCol().Gap3()
            .Bg(Rgb(0x505050))
            .Size(Px(500))
            .JustifyCenter().ItemsCenter()
            .ShadowLg()
            .Border1().BorderColor(Rgb(0x0000ff))
            .TextXl().TextColor(Rgb(0xffffff))
            .Child("Closing this window with cmd-w or the traffic lights should quit the application!");

    public static Entity<OnWindowCloseQuitExample> Build(Window window, App cx) =>
        cx.New(() =>
        {
            var focus = new FocusHandle();
            window.Focus(focus);
            return new OnWindowCloseQuitExample(focus);
        });

    /// <summary>Binds cmd-w and quits when the last window closes, like the Rust example.</summary>
    public static void Init(App cx)
    {
        cx.QuitMode = QuitMode.Explicit;
        cx.BindKeys(KeyBinding.Create("secondary-w", new CloseWindow()));
        cx.OnWindowClosed((app, _) =>
        {
            if (app.Windows.Count == 0)
            {
                app.Quit();
            }
        }).Detach();
    }

    public static void Launch(App cx)
    {
        Init(cx);
        Bounds<Pixels> bounds = ExampleApp.Centered(cx, new Size<Pixels>(500, 500));
        _ = cx.OpenWindow(new WindowOptions { WindowBounds = WindowBounds.Windowed(bounds) }, (window, app) =>
        {
            app.Activate(false);
            return Build(window, app);
        });
        bounds = bounds with { Origin = bounds.Origin with { X = bounds.Origin.X + bounds.Size.Width } };
        _ = cx.OpenWindow(new WindowOptions { WindowBounds = WindowBounds.Windowed(bounds) }, Build);
    }
}
