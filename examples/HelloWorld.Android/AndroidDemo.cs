using Gpui.Examples.Input;

namespace Gpui.Examples.Android;

/// <summary>
/// The demo: GPUI's hello world blocks, what renders the window and its insets, a button that counts taps, the input
/// example's text field (soft keyboard and IME), and a list that scrolls by touch. Events go to logcat (tag DOTNET) so
/// scripts/android-emulator-test.sh can check them.
/// </summary>
public sealed class AndroidDemo : IRender<AndroidDemo>
{
    public required Entity<TextInput> Input { get; init; }

    public required FocusHandle Focus { get; init; }

    public int Taps { get; set; }

    public static void Launch(App cx)
    {
        // The input example's bindings (examples/Input/InputExample.cs).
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
        cx.ObserveKeystrokes((ev, _, _) => Console.WriteLine($"gpui-demo: key {ev.Keystroke}")).Detach();
        cx.OnAppLifecycle((phase, _) => Console.WriteLine($"gpui-demo: lifecycle {phase}")).Detach();
        cx.OnMemoryWarning(_ => Console.WriteLine("gpui-demo: memory warning")).Detach();
        Task<WindowHandle<AndroidDemo>> opening = cx.OpenWindow(new WindowOptions { Titlebar = new TitlebarOptions("GPUI Hello") }, (window, app) =>
        {
            Entity<TextInput> input = app.New(() => new TextInput { FocusHandle = app.FocusHandle(), Placeholder = "Tap to type..." });
            app.Observe(input, (i, a) => Console.WriteLine($"gpui-demo: text \"{i.Read(a).Content}\"")).Detach();
            return app.New(() => new AndroidDemo { Input = input, Focus = app.FocusHandle() });
        });
        _ = cx.Spawn(async acx =>
        {
            WindowHandle<AndroidDemo> handle = await opening;
            Console.WriteLine("gpui-demo: window open");
        });
    }

    public IIntoElement Render(Window window, Context<AndroidDemo> cx)
    {
        WindowInsets insets = window.Insets;
        Edges<Pixels> inset = insets.Effective;
        GpuSpecs? gpu = window.GpuSpecs;
        Div root = Div().TrackFocus(Focus);
        if (Input.Read(cx.App).FocusHandle.IsFocused(window))
        {
            // While typing, the back gesture leaves the field (the keyboard hides with it); otherwise Android's default.
            root = root.OnBackGesture((e, w, _) =>
            {
                Console.WriteLine($"gpui-demo: back {e.Phase}");
                if (e.Phase == BackGesturePhase.Committed)
                {
                    w.Focus(Focus);
                }
            });
        }
        return root
            .Flex()
            .FlexCol()
            .SizeFull()
            .Gap3()
            .Bg(Rgb(0x505050))
            .TextColor(White())
            .Pt(inset.Top + Px(8))
            .Pb(inset.Bottom + Px(8))
            .Pl(inset.Left + Px(12))
            .Pr(inset.Right + Px(12))
            .Child(Div().TextXl().Child("Hello, Android!"))
            .Child(
                Div()
                    .Flex()
                    .Gap2()
                    .Child(Div().Bg(Red()).Styled(Block))
                    .Child(Div().Bg(Green()).Styled(Block))
                    .Child(Div().Bg(Blue()).Styled(Block))
                    .Child(Div().Bg(Yellow()).Styled(Block))
                    .Child(Div().Bg(Black()).Styled(Block))
                    .Child(Div().Bg(White()).Styled(Block).BorderColor(Black())))
            .Child(Div().TextSm().Child(gpu is null ? "renderer: none yet" : $"renderer: {gpu.DriverName} ({gpu.DeviceName})"))
            .Child(Div().TextSm().Child(
                $"{window.ViewportSize.Width.Value:0}×{window.ViewportSize.Height.Value:0} @ {window.ScaleFactor:0.##}x · safe area {insets.SafeArea.Top.Value:0}/{insets.SafeArea.Bottom.Value:0} · keyboard {insets.Ime.Bottom.Value:0}"))
            .Child(
                Div()
                    .WithId("tap")
                    .Bg(Rgb(0x2f6fdf))
                    .Px3()
                    .Py2()
                    .RoundedMd()
                    .Child($"Tapped {Taps} times")
                    .OnClick(cx.Listener<ClickEvent>((view, _, _, vcx) =>
                    {
                        view.Taps++;
                        Console.WriteLine($"gpui-demo: tapped {view.Taps}");
                        vcx.Notify();
                    })))
            .Child(Div().Bg(White()).TextColor(Black()).Child(Input.AsView()))
            .Child(
                Div()
                    .WithId("list")
                    .Flex()
                    .FlexCol()
                    .Flex1()
                    .OverflowYScroll()
                    .Bg(Rgb(0x303030))
                    .Children(Enumerable.Range(1, 60).Select(i => (IIntoElement)Div().Px2().Py2().BorderB1().BorderColor(Rgb(0x606060)).Child($"Row {i}"))));
    }

    private static Div Block(Div div) => div.Size8().Border1().BorderDashed().RoundedMd().BorderColor(White());
}
