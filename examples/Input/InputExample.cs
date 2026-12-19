namespace Gpui.Examples.Input;

/// <summary>The example's root view: a header with the keyboard layout and a reset button, the input, and recent keystrokes.</summary>
public sealed class InputExample : IRender<InputExample>
{
    public required Entity<TextInput> TextInput { get; init; }
    public List<Keystroke> RecentKeystrokes { get; } = [];
    public required FocusHandle FocusHandle { get; init; }

    private void OnResetClick(Context<InputExample> cx)
    {
        RecentKeystrokes.Clear();
        TextInput.Update(cx, (input, icx) => input.Reset(icx));
        cx.Notify();
    }

    public IIntoElement Render(Window window, Context<InputExample> cx) =>
        Div()
            .Bg(Rgb(0xaaaaaa))
            .TrackFocus(FocusHandle)
            .Flex()
            .FlexCol()
            .SizeFull()
            .Child(
                Div()
                    .Bg(White())
                    .BorderB1()
                    .BorderColor(Black())
                    .Flex()
                    .FlexRow()
                    .JustifyBetween()
                    .Child($"Keyboard {cx.App.KeyboardLayout.Name}")
                    .Child(
                        Div()
                            .Border1()
                            .BorderColor(Black())
                            .Px2()
                            .Bg(Yellow())
                            .Child("Reset")
                            .Hover(style => style.Bg(Yellow().Blend(OpaqueGrey(0.5f, 0.5f))).CursorPointer())
                            .OnMouseUp(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, c) => v.OnResetClick(c)))))
            .Child(TextInput.AsView())
            .Children(Enumerable.Reverse(RecentKeystrokes).Select(ks =>
                (IIntoElement)TextElement.Create($"{ks} {(ks.KeyChar is { } keyChar ? $"-> \"{keyChar}\"" : "")}")));

    public static void BindKeys(App cx)
    {
        cx.BindKeys(
            KeyBinding.Create("backspace", new Backspace()),
            KeyBinding.Create("delete", new Delete()),
            KeyBinding.Create("left", new Left()),
            KeyBinding.Create("right", new Right()),
            KeyBinding.Create("shift-left", new SelectLeft()),
            KeyBinding.Create("shift-right", new SelectRight()),
            KeyBinding.Create("secondary-a", new SelectAll()),
            KeyBinding.Create("secondary-v", new Paste()),
            KeyBinding.Create("secondary-c", new Copy()),
            KeyBinding.Create("secondary-x", new Cut()),
            KeyBinding.Create("home", new Home()),
            KeyBinding.Create("end", new End()));
    }

    public static Entity<InputExample> Build(Window window, App cx)
    {
        Entity<TextInput> textInput = cx.New(() => new TextInput { FocusHandle = cx.FocusHandle(), Placeholder = "Type here..." });
        return cx.New(() => new InputExample { TextInput = textInput, FocusHandle = cx.FocusHandle() });
    }

    /// <summary>Records keystrokes and focuses the text input, as the Rust example's spawned setup does.</summary>
    public static void AfterOpen(WindowHandle<InputExample> handle, App cx)
    {
        Entity<InputExample> view = handle.RootView(cx);
        cx.ObserveKeystrokes((ev, _, app) => view.Update(app, (v, vcx) =>
        {
            v.RecentKeystrokes.Add(ev.Keystroke);
            vcx.Notify();
        })).Detach();
        handle.Update(cx, (window, app) =>
        {
            window.Focus(view.Read(app).TextInput.Read(app).FocusHandle);
            app.Activate(true);
        });
    }

    public static void Launch(App cx)
    {
        // Rust binds cmd-* (which the keymap maps to the platform key); "secondary" is cmd on macOS and ctrl elsewhere.
        BindKeys(cx);
        Task<WindowHandle<InputExample>> opening = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 300, 300), Build);
        _ = cx.Spawn(async acx =>
        {
            WindowHandle<InputExample> window = await opening;
            acx.Update(app => AfterOpen(window, app));
        });
        cx.OnAction<Quit>((_, app) => app.Quit());
        cx.BindKeys(KeyBinding.Create("secondary-q", new Quit()));
    }
}
