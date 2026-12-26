namespace Gpui.Examples.FocusVisible;

public sealed record Tab : IAction;
public sealed record TabPrev : IAction;
public sealed record Quit : IAction;

/// <summary>Compares <c>Focus</c> (always) with <c>FocusVisible</c> (keyboard only) styles. (Named Example in Rust.)</summary>
public sealed class FocusVisibleExample : IRender<FocusVisibleExample>
{
    private readonly FocusHandle _focusHandle;

    public FocusVisibleExample(Window window, App cx)
    {
        Items =
        [
            (cx.FocusHandle().WithTabIndex(1).WithTabStop(true), "Button with .focus() - always shows border when focused"),
            (cx.FocusHandle().WithTabIndex(2).WithTabStop(true), "Button with .focus_visible() - only shows border with keyboard"),
            (cx.FocusHandle().WithTabIndex(3).WithTabStop(true), "Button with both .focus() and .focus_visible()"),
        ];
        _focusHandle = cx.FocusHandle();
        window.Focus(_focusHandle);
    }

    public IReadOnlyList<(FocusHandle Handle, string Label)> Items { get; }

    public string Message { get; private set; } = "Try clicking vs tabbing! Click shows no border, Tab shows border.";

    private static Div ButtonBase(ElementId id, string label) =>
        Div()
            .WithId(id)
            .H16()
            .WFull()
            .Flex()
            .JustifyCenter()
            .ItemsCenter()
            .Bg(Rgb(0x2563eb))
            .TextColor(White())
            .RoundedMd()
            .CursorPointer()
            .Hover(s => s.Bg(Rgb(0x1d4ed8)))
            .Child(label);

    private static Div Caption(string text) =>
        Div().TextSm().FontWeight(FontWeight.Bold).TextColor(Rgb(0x374151)).Child(text);

    private Action<ClickEvent, Window, App> SetMessage(Context<FocusVisibleExample> cx, string message) =>
        cx.Listener<ClickEvent>((v, _, _, c) =>
        {
            v.Message = message;
            c.Notify();
        });

    public IIntoElement Render(Window window, Context<FocusVisibleExample> cx) =>
        Div()
            .WithId("app")
            .TrackFocus(_focusHandle)
            .OnAction(cx.Listener<Tab>((v, _, w, _) =>
            {
                w.FocusNext();
                v.Message = "Pressed Tab - focus-visible border should appear!";
            }))
            .OnAction(cx.Listener<TabPrev>((v, _, w, _) =>
            {
                w.FocusPrev();
                v.Message = "Pressed Shift-Tab - focus-visible border should appear!";
            }))
            .OnAction(cx.Listener<Quit>((_, _, _, c) => c.App.Quit()))
            .SizeFull()
            .Flex()
            .FlexCol()
            .P8()
            .Gap6()
            .Bg(Rgb(0xf3f4f6))
            .Child(Div().Text2xl().FontWeight(FontWeight.Bold).TextColor(Rgb(0x111827)).Child("CSS focus-visible Demo"))
            .Child(Div().P4().RoundedMd().Bg(Rgb(0xdbeafe)).TextColor(Rgb(0x1e3a8a)).Child(Message))
            .Child(
                Div()
                    .Flex()
                    .FlexCol()
                    .Gap4()
                    .Child(
                        Div().Flex().FlexCol().Gap2()
                            .Child(Caption("1. Regular .focus() - always visible:"))
                            .Child(
                                ButtonBase("button1", Items[0].Label)
                                    .TrackFocus(Items[0].Handle)
                                    .Focus(s => s.Border4().BorderColor(Rgb(0xfbbf24)))
                                    .OnClick(SetMessage(cx, "Clicked button 1 - focus border is visible!"))))
                    .Child(
                        Div().Flex().FlexCol().Gap2()
                            .Child(Caption("2. New .focus_visible() - only keyboard:"))
                            .Child(
                                ButtonBase("button2", Items[1].Label)
                                    .TrackFocus(Items[1].Handle)
                                    .FocusVisible(s => s.Border4().BorderColor(Rgb(0x10b981)))
                                    .OnClick(SetMessage(cx, "Clicked button 2 - no border! Try Tab instead."))))
                    .Child(
                        Div().Flex().FlexCol().Gap2()
                            .Child(Caption("3. Both .focus() (yellow) and .focus_visible() (green):"))
                            .Child(
                                ButtonBase("button3", Items[2].Label)
                                    .TrackFocus(Items[2].Handle)
                                    .Focus(s => s.Border4().BorderColor(Rgb(0xfbbf24)))
                                    .FocusVisible(s => s.Border4().BorderColor(Rgb(0x10b981)))
                                    .OnClick(SetMessage(cx, "Clicked button 3 - yellow border. Tab shows green!")))));

    public static void BindKeys(App cx) =>
        cx.BindKeys(
            KeyBinding.Create("tab", new Tab()),
            KeyBinding.Create("shift-tab", new TabPrev()),
            KeyBinding.Create("secondary-q", new Quit()));

    public static Entity<FocusVisibleExample> Build(Window window, App cx) => cx.New(() => new FocusVisibleExample(window, cx));

    public static void Launch(App cx)
    {
        BindKeys(cx);
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 800, 600), Build);
        cx.Activate(true);
    }
}
