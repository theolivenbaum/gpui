using Gpui.Examples.Input;

namespace Gpui.Examples.Android;

/// <summary>
/// The demo: GPUI's hello world blocks, what renders the window and its insets, a button that counts taps, the input
/// example's text field (soft keyboard and IME), buttons for the clipboard image and the document prompts, and a list
/// that scrolls by touch. Its elements have accessibility roles, so TalkBack and <c>uiautomator dump</c> see them.
/// Events go to logcat (tag DOTNET) so scripts/android-emulator-test.sh can check them.
/// </summary>
public sealed class AndroidDemo : IRender<AndroidDemo>
{
    public required Entity<TextInput> Input { get; init; }

    public required FocusHandle Focus { get; init; }

    public int Taps { get; set; }

    public bool Checked { get; set; }

    public string Status { get; set; } = "";

    private readonly ScrollHandle _list = new();

    /// <summary>A 16×16 blue PNG to copy.</summary>
    private static readonly byte[] s_png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAGUlEQVR4nGPQz7//nxLMMGrAqAGjBgwXAwC/pnwfulqzbwAAAABJRU5ErkJggg==");

    private void Report(string status, Context<AndroidDemo> cx)
    {
        Status = status;
        Console.WriteLine($"gpui-demo: {status}");
        cx.Notify();
    }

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
            .Child(Div().WithId("title").Role(Role.Heading).AriaLevel(1).AriaValue("Hello, Android!").TextXl().Child("Hello, Android!"))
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
                    .Flex()
                    .Gap2()
                    .Child(
                        Div()
                            .WithId("tap")
                            .Role(Role.Button)
                            .AriaLabel($"Tapped {Taps} times")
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
                    .Child(
                        Div()
                            .WithId("check")
                            .Role(Role.CheckBox)
                            .AriaLabel("Check me")
                            .AriaToggled(Checked ? Toggled.True : Toggled.False)
                            .Px3()
                            .Py2()
                            .RoundedMd()
                            .Border1()
                            .BorderColor(White())
                            .Child(Checked ? "☑ Check me" : "☐ Check me")
                            .OnClick(cx.Listener<ClickEvent>((view, _, _, vcx) =>
                            {
                                view.Checked = !view.Checked;
                                Console.WriteLine($"gpui-demo: checked {view.Checked}");
                                vcx.Notify();
                            }))))
            .Child(
                Div()
                    .WithId("field")
                    .Role(Role.TextInput)
                    .AriaLabel("Name")
                    .AriaPlaceholder(Input.Read(cx.App).Placeholder)
                    .AriaValue(Input.Read(cx.App).Content)
                    .OnA11yAction(AccessibleAction.SetValue, (data, _, app) =>
                    {
                        Input.Update(app, (input, icx) =>
                        {
                            input.Content = data?.Value ?? "";
                            input.SelectedRange = new Range(input.Content.Length, input.Content.Length);
                            icx.Notify();
                        });
                    })
                    .Bg(White())
                    .TextColor(Black())
                    .Child(Input.AsView()))
            .Child(
                Div()
                    .Flex()
                    .Gap2()
                    .TextSm()
                    .Child(DemoButton("copy-image", "Copy image", cx, (view, window, vcx) =>
                    {
                        vcx.App.WriteClipboard(ClipboardKind.Standard, ClipboardItem.FromImage(new Image(ImageFormat.Png, s_png)));
                        view.Report("copied image", vcx);
                    }))
                    .Child(DemoButton("paste", "Paste", cx, (view, window, vcx) =>
                    {
                        ClipboardItem? item = vcx.App.ReadClipboard(ClipboardKind.Standard);
                        view.Report(item?.Image is { } image
                            ? $"pasted image {image.Format.MimeType} {image.Bytes.Length} bytes"
                            : $"pasted text \"{item?.Text}\"", vcx);
                    }))
                    .Child(DemoButton("open", "Open…", cx, (view, window, vcx) =>
                    {
                        Task<IReadOnlyList<string>?> prompt = vcx.App.PromptForPaths(new PathPromptOptions(Multiple: true));
                        WeakEntity<AndroidDemo> weak = vcx.WeakEntity;
                        _ = vcx.App.Spawn(async acx =>
                        {
                            IReadOnlyList<string>? paths = await prompt;
                            string status = paths is null ? "opened nothing"
                                : "opened " + string.Join(", ", paths.Select(p => $"{Path.GetFileName(p)} ({new FileInfo(p).Length} bytes)"));
                            acx.Update(weak, (v, c) => v.Report(status, c));
                        });
                    }))
                    .Child(DemoButton("save", "Save…", cx, (view, window, vcx) =>
                    {
                        Task<string?> prompt = vcx.App.PromptForNewPath("", "gpui-note.txt");
                        string text = $"Saved by GPUI: {Input.Read(vcx.App).Content}\n";
                        WeakEntity<AndroidDemo> weak = vcx.WeakEntity;
                        _ = vcx.App.Spawn(async acx =>
                        {
                            string? path = await prompt;
                            if (path is not null)
                            {
                                File.WriteAllText(path, text);
                            }
                            acx.Update(weak, (v, c) => v.Report(path is null ? "saved nothing" : $"saved {Path.GetFileName(path)}", c));
                        });
                    })))
            .Child(Div().WithId("status").Role(Role.Status).AriaValue(Status).TextSm().Child(Status.Length > 0 ? Status : " "))
            .Child(
                Div()
                    .WithId("list")
                    .Role(Role.List)
                    .AriaLabel("Rows")
                    .TrackScroll(_list)
                    .OnA11yAction(AccessibleAction.ScrollDown, (_, w, _) => ScrollList(1, w))
                    .OnA11yAction(AccessibleAction.ScrollUp, (_, w, _) => ScrollList(-1, w))
                    .Flex()
                    .FlexCol()
                    .Flex1()
                    .OverflowYScroll()
                    .Bg(Rgb(0x303030))
                    .Children(Enumerable.Range(1, 60).Select(i => (IIntoElement)Div().WithId($"row{i}").Role(Role.ListItem).AriaLabel($"Row {i}")
                        .Px2().Py2().BorderB1().BorderColor(Rgb(0x606060)).Child($"Row {i}"))));
    }

    /// <summary>Scrolls the list by a page, as TalkBack's scroll actions ask.</summary>
    private void ScrollList(int pages, Window window)
    {
        Bounds<Pixels> viewport = _list.Bounds;
        Point<Pixels> offset = _list.Offset;
        float y = Math.Clamp(offset.Y.Value - (viewport.Size.Height.Value * pages), -_list.MaxOffset.Height.Value, 0);
        _list.SetOffset(new Point<Pixels>(offset.X, new Pixels(y)));
        window.Refresh();
        Console.WriteLine($"gpui-demo: list scrolled {(pages > 0 ? "down" : "up")}");
    }

    private static Div DemoButton(string id, string label, Context<AndroidDemo> cx, Action<AndroidDemo, Window, Context<AndroidDemo>> onClick) =>
        Div()
            .WithId(id)
            .Role(Role.Button)
            .AriaLabel(label)
            .Bg(Rgb(0x3a3a3a))
            .Px2()
            .Py1()
            .RoundedMd()
            .Child(label)
            .OnClick(cx.Listener<ClickEvent>((view, _, window, vcx) => onClick(view, window, vcx)));

    private static Div Block(Div div) => div.Size8().Border1().BorderDashed().RoundedMd().BorderColor(White());
}
