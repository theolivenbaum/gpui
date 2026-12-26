namespace Gpui.Examples.WindowDemo;

public sealed record Quit : IAction;

internal static class Buttons
{
    public static Div Button(string text, Action<Window, App> onClick) =>
        Div()
            .WithId(text)
            .FlexNone()
            .Px2()
            .Bg(Rgb(0xf7f7f7))
            .Active(s => s.Opacity(0.85f))
            .Border1()
            .BorderColor(Rgb(0xe0e0e0))
            .RoundedSm()
            .CursorPointer()
            .Child(text)
            .OnClick((_, window, cx) => onClick(window, cx));
}

public sealed class SubWindow : IRender<SubWindow>
{
    public bool CustomTitlebar { get; init; }
    public bool IsDialog { get; init; }

    public IIntoElement Render(Window window, Context<SubWindow> cx)
    {
        WindowBounds windowBounds = WindowBounds.Windowed(ExampleApp.Centered(cx.App, new Size<Pixels>(Px(250), Px(200))));
        return Div()
            .Flex()
            .FlexCol()
            .Bg(Rgb(0xffffff))
            .SizeFull()
            .Gap2()
            .When(CustomTitlebar, d => d.Child(
                Div()
                    .Flex()
                    .H(Px(32))
                    .Px4()
                    .Bg(Blue())
                    .TextColor(White())
                    .WFull()
                    .Child(Div().Flex().ItemsCenter().JustifyCenter().SizeFull().Child("Custom Titlebar"))))
            .Child(
                Div()
                    .P8()
                    .Flex()
                    .FlexCol()
                    .Gap2()
                    .Child("SubWindow")
                    .When(IsDialog, d => d.Child(Buttons.Button("Open Nested Dialog", (_, app) =>
                        app.OpenWindow(
                            new WindowOptions { WindowBounds = windowBounds, Kind = WindowKind.Dialog },
                            (_, a) => a.New(() => new SubWindow { CustomTitlebar = false, IsDialog = true })))))
                    .Child(Buttons.Button("Close", (w, _) => w.Close())));
    }
}

/// <summary>Buttons that open windows of every kind and option combination. (Named WindowDemo in Rust.)</summary>
public sealed class WindowDemoExample : IRender<WindowDemoExample>
{
    private static Div Opener(string label, WindowOptions options, bool customTitlebar = false, bool isDialog = false) =>
        Buttons.Button(label, (_, cx) =>
            cx.OpenWindow(options, (_, app) => app.New(() => new SubWindow { CustomTitlebar = customTitlebar, IsDialog = isDialog })));

    public IIntoElement Render(Window window, Context<WindowDemoExample> cx)
    {
        WindowBounds windowBounds = WindowBounds.Windowed(ExampleApp.Centered(cx.App, new Size<Pixels>(Px(300), Px(300))));
        Div buttons = Div()
            .P4()
            .Flex()
            .FlexWrap()
            .Bg(Rgb(0xffffff))
            .SizeFull()
            .JustifyCenter()
            .ContentCenter()
            .Gap2()
            .Child(Opener("Normal", new WindowOptions { WindowBounds = windowBounds }))
            .Child(Opener("Popup", new WindowOptions { WindowBounds = windowBounds, Kind = WindowKind.PopUp }))
            .Child(Opener("Floating", new WindowOptions { WindowBounds = windowBounds, Kind = WindowKind.Floating }))
            .Child(Opener("Dialog", new WindowOptions { WindowBounds = windowBounds, Kind = WindowKind.Dialog }, isDialog: true))
            .Child(Opener("Custom Titlebar", new WindowOptions { Titlebar = null, WindowBounds = windowBounds }, customTitlebar: true))
            .Child(Opener("Invisible", new WindowOptions { Show = false, WindowBounds = windowBounds }))
            .Child(Opener("Unmovable", new WindowOptions { IsMovable = false, Titlebar = null, WindowBounds = windowBounds }))
            .Child(Opener("Unresizable", new WindowOptions { IsResizable = false, WindowBounds = windowBounds }))
            .Child(Opener("Unminimizable", new WindowOptions { IsMinimizable = false, WindowBounds = windowBounds }));
        // TODO(port): macOS "Hide Application" button (needs App.Hide).
        return buttons
            .Child(Buttons.Button("Resize", (w, _) =>
            {
                Size<Pixels> contentSize = w.ViewportSize;
                w.Resize(new Size<Pixels>(contentSize.Height, contentSize.Width));
            }))
            .Child(Buttons.Button("Prompt", (w, app) => LogAnswer(app, w.Prompt(PromptLevel.Info, "Are you sure?", null, ["OK", "Cancel"]))))
            .Child(Buttons.Button("Prompt (non-English)", (w, app) =>
                LogAnswer(app, w.Prompt(PromptLevel.Info, "Are you sure?", null, [PromptButton.Ok("确定"), PromptButton.Cancel("取消")]))));
    }

    private static void LogAnswer(App cx, Task<int> answer) =>
        _ = cx.Spawn(async _ => Console.WriteLine(await answer == 0 ? "You have clicked Ok" : "You have clicked Cancel"));

    // TODO(port): Rust also logs window bounds changes with cx.observe_window_bounds.
    public static Entity<WindowDemoExample> Build(Window window, App cx) => cx.New(() => new WindowDemoExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 800, 600), Build);
        cx.Activate(true);
        cx.OnAction<Quit>((_, app) => app.Quit());
        cx.BindKeys(KeyBinding.Create("secondary-q", new Quit()));
    }
}
