namespace Gpui.Samples.Gallery.Tests;

/// <summary>A window that places controls at fixed positions, so tests can click them.</summary>
internal sealed class Harness(Func<Window, Context<Harness>, Theme, IIntoElement> build) : IRender<Harness>
{
    public IIntoElement Render(Window window, Context<Harness> cx)
    {
        Theme theme = Theme.For(window);
        return Div().Relative().SizeFull().Bg(theme.WindowBackground).FontFamily(theme.Font).TextSize(Px(theme.Metrics.BodyText))
            .Child(build(window, cx, theme));
    }

    /// <summary>Wraps <paramref name="child"/> at (<paramref name="x"/>, <paramref name="y"/>), <paramref name="width"/> wide.</summary>
    public static Div At(float x, float y, float width, IIntoElement child) =>
        Div().Absolute().Left(Px(x)).Top(Px(y)).W(Px(width)).Child(child);

    public static (TestAppContext Cx, TestWindowHandle<Harness> Window) Open(Func<Window, Context<Harness>, Theme, IIntoElement> build,
        UiStyle style = UiStyle.MacOS, bool dark = false)
    {
        var cx = new TestAppContext(0);
        cx.Update(SampleApp.Install);
        TestWindowHandle<Harness> window = cx.OpenWindow((w, app) =>
        {
            Theme.Override(w, style, dark);
            return app.New(() => new Harness(build));
        }, new Size<Pixels>(Px(800), Px(600)));
        cx.RunUntilParked();
        window.DrawIfDirty();
        return (cx, window);
    }

    public static Point<Pixels> P(float x, float y) => new(Px(x), Px(y));
}

public class ControlTests
{
    public static TheoryData<UiStyle> Styles => [UiStyle.MacOS, UiStyle.Windows11];

    [Theory]
    [MemberData(nameof(Styles))]
    public void ToggleCheckboxAndRadioReportClicks(UiStyle style)
    {
        bool on = false;
        int checks = 0;
        string? radio = null;
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) => Div()
            .Child(Harness.At(10, 10, 200, Controls.Toggle("toggle", theme, on, (value, _, _) => on = value, "Wi-Fi")))
            .Child(Harness.At(10, 60, 200, Controls.Checkbox("check", theme, CheckState.Unchecked, "Check", (_, _) => checks++)))
            .Child(Harness.At(10, 110, 200, Controls.RadioButton("radio", theme, false, "Radio", (_, _) => radio = "picked")))
            .Child(Harness.At(10, 160, 200, Controls.Checkbox("check-disabled", theme, CheckState.Checked, "Disabled", (_, _) => checks += 100, ControlState.Disabled))), style);

        window.SimulateClick(Harness.P(20, 20));
        Assert.True(on);
        window.Refresh();
        window.SimulateClick(Harness.P(20, 20));
        Assert.False(on);
        window.SimulateClick(Harness.P(16, 68));
        Assert.Equal(1, checks);
        window.SimulateClick(Harness.P(16, 118));
        Assert.Equal("picked", radio);
        window.SimulateClick(Harness.P(16, 168));
        Assert.Equal(1, checks);
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void SliderDragKeepsTrackingOutsideTheSliderUntilRelease(UiStyle style)
    {
        double value = 0.5;
        double? committed = null;
        var drag = new SliderDrag();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) =>
            Harness.At(100, 100, 220, Controls.Slider("slider", theme, drag, value, 0, 100, (v, _, _) => value = v, (v, _, _) => committed = v)), style);
        float thumb = style == UiStyle.Windows11 ? 20 : 16;
        float height = style == UiStyle.Windows11 ? 32 : 20;
        float y = 100 + (height / 2);
        float left = 100 + (thumb / 2), right = 320 - (thumb / 2);

        // Press at a quarter of the track.
        window.SimulateMouseMove(Harness.P(left + ((right - left) * 0.25f), y));
        window.Visual.SimulateMouseDown(Harness.P(left + ((right - left) * 0.25f), y));
        Assert.True(drag.Active);
        Assert.Equal(25, value, 1);

        // Drag far below and to the right of the slider: the value follows and clamps.
        window.Visual.SimulateMouseMove(Harness.P(left + ((right - left) * 0.75f), y + 200), MouseButton.Left);
        Assert.Equal(75, value, 1);
        window.Visual.SimulateMouseMove(Harness.P(700, 500), MouseButton.Left);
        Assert.Equal(100, value, 1);
        Assert.Null(committed);

        // Releasing anywhere ends the drag and commits once.
        window.Visual.SimulateMouseUp(Harness.P(700, 500));
        Assert.False(drag.Active);
        Assert.Equal(100, committed);
        window.Visual.SimulateMouseMove(Harness.P(left, y));
        Assert.Equal(100, value, 1);
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void SegmentedSelectsEnabledSegmentsOnly(UiStyle style)
    {
        string selected = "a";
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) =>
            Harness.At(10, 10, 300, Controls.Segmented<string>("seg", theme,
                [new("a", "Alpha"), new("b", "Beta"), new("c", "Gamma", Enabled: false)], selected, (v, _, _) => selected = v, SegmentedWidth.Fill)), style);
        float h = style == UiStyle.Windows11 ? 32 : 26;
        window.SimulateClick(Harness.P(10 + 150, 10 + (h / 2)));
        Assert.Equal("b", selected);
        window.Refresh();
        window.SimulateClick(Harness.P(10 + 250, 10 + (h / 2)));
        Assert.Equal("b", selected);
        window.SimulateClick(Harness.P(10 + 50, 10 + (h / 2)));
        Assert.Equal("a", selected);
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void TextFieldTypesSelectsAllCopiesAndSubmits(UiStyle style)
    {
        Entity<TextField>? field = null;
        var events = new List<string>();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, c, _) =>
        {
            if (field is not { } existing)
            {
                existing = TextField.Create(c.App, "Name");
                field = existing;
                c.Subscribe<TextField, TextFieldSubmitted>(existing, (_, _, e, _) => events.Add("submit:" + e.Text)).Detach();
                c.Subscribe<TextField, TextFieldCancelled>(existing, (_, _, _, _) => events.Add("cancel")).Detach();
            }
            return Harness.At(10, 10, 300, existing.AsView());
        }, style);
        Entity<TextField> f = field!.Value;

        // Clicking focuses the field; typing inserts at the caret.
        window.SimulateClick(Harness.P(100, 24));
        Assert.True(f.Read(cx.App).FocusHandle.IsFocused(window.Window));
        window.SimulateInput("Hello world");
        Assert.Equal("Hello world", f.Read(cx.App).Content);
        window.SimulateKeystrokes("backspace backspace");
        Assert.Equal("Hello wor", f.Read(cx.App).Content);

        // Select all, copy, and type over the selection.
        window.SimulateKeystrokes("secondary-a secondary-c");
        Assert.Equal("Hello wor", cx.App.ReadClipboard(ClipboardKind.Standard)?.Text);
        window.SimulateInput("Bye");
        Assert.Equal("Bye", f.Read(cx.App).Content);
        window.SimulateKeystrokes("secondary-v");
        Assert.Equal("ByeHello wor", f.Read(cx.App).Content);

        // Shift-left selects; Return submits; Escape cancels.
        window.SimulateKeystrokes("shift-left shift-left shift-left");
        Assert.Equal("wor", f.Read(cx.App).SelectedText);
        window.SimulateKeystrokes("enter escape");
        Assert.Equal(["submit:ByeHello wor", "cancel"], events);
    }

    [Fact]
    public void UnclaimedKeysReachTheParent()
    {
        Entity<TextField>? field = null;
        int parentEscapes = 0;
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, c, _) =>
        {
            Entity<TextField> created = field ??= TextField.Create(c.App, "Name");
            created.Update(c.App, (f, _) => f.ClaimedKeys = TextFieldKeys.None);
            return Div().KeyContext("Parent").OnAction<SheetCancel>((_, _, _) => parentEscapes++).Size(Px(800)).Child(Harness.At(10, 10, 300, created.AsView()));
        });
        cx.Update(app => app.BindKeys(KeyBinding.Create("escape", new SheetCancel(), "Parent")));
        window.SimulateClick(Harness.P(100, 24));
        window.SimulateKeystrokes("escape");
        Assert.Equal(1, parentEscapes);
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void SheetConfirmsWithReturnAndCancelsWithEscape(UiStyle style)
    {
        var focus = new FocusHandle();
        bool open = true;
        var results = new List<string>();
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) => Div().SizeFull()
            .When(open, d => d.Child(Controls.Sheet("sheet", theme, focus, new SheetSpec("Delete?", "Delete") { Tone = SheetTone.Destructive },
                (_, _) => { results.Add("confirm"); open = false; },
                (_, _) => { results.Add("cancel"); open = false; }))), style);
        window.Window.Focus(focus);
        window.Refresh();
        window.SimulateKeystrokes("enter");
        Assert.Equal(["confirm"], results);

        open = true;
        window.Window.Focus(focus);
        window.Refresh();
        window.SimulateKeystrokes("escape");
        Assert.Equal(["confirm", "cancel"], results);
        _ = cx;
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public async Task PromptsUseTheThemedSheet(UiStyle style)
    {
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, _) => Div(), style);
        Task<int> answer = cx.Update(_ => window.Window.Prompt(PromptLevel.Warning, "Replace?", "It exists.", [PromptButton.Ok("Replace"), PromptButton.Cancel()]));
        window.Refresh();
        Assert.True(window.Window.HasActivePrompt);
        window.SimulateKeystrokes("escape");
        Assert.True(answer.IsCompleted);
        Assert.Equal(1, await answer);

        Task<int> second = cx.Update(_ => window.Window.Prompt(PromptLevel.Info, "Done", null, [PromptButton.Ok("OK")]));
        window.Refresh();
        window.SimulateKeystrokes("enter");
        Assert.True(second.IsCompleted);
        Assert.Equal(0, await second);
        Assert.False(window.Window.HasActivePrompt);
    }

    [Theory]
    [MemberData(nameof(Styles))]
    public void MenuRunsItemsAndDismissesOnOutsideClicks(UiStyle style)
    {
        string? ran = null;
        bool open = true;
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, theme) => Div().SizeFull()
            .When(open, d => d.Child(Controls.ContextMenu(Harness.P(100, 100), Controls.Menu("menu", theme,
                [
                    new MenuEntry("first", "First", (_, _) => ran = "first"),
                    MenuEntry.Separator,
                    new MenuEntry("second", "Second", (_, _) => ran = "second"),
                    new MenuEntry("disabled", "Disabled", (_, _) => ran = "disabled") { Enabled = false },
                ], (_, _) => open = false)))), style);
        float row = style == UiStyle.Windows11 ? 32 : 24;
        float pad = style == UiStyle.Windows11 ? 5 : 6;
        // The first row: menu top + border + padding + half a row.
        window.SimulateClick(Harness.P(150, 100 + pad + (row / 2)));
        Assert.Equal("first", ran);
        Assert.False(open);

        open = true;
        window.Refresh();
        window.SimulateClick(Harness.P(600, 500));
        Assert.False(open);
        Assert.Equal("first", ran);
        _ = cx;
    }

    [Theory]
    [InlineData(Anchor.TopLeft)]
    [InlineData(Anchor.TopRight)]
    public void AttachedPopoversHangBelowTheTrigger(Anchor anchor)
    {
        int trigger = 0, popover = 0;
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, _) => Div().SizeFull()
            .Child(Harness.At(300, 100, 120, Div().WithId("trigger").Relative().WFull().H(Px(30)).OnClick((_, _, _) => trigger++)
                .Child(Controls.Attached(Div().WithId("popover").W(Px(100)).H(Px(40)).Occlude().OnClick((_, _, _) => popover++), anchor)))));
        // The trigger's own area stays clickable: the popover isn't laid over it.
        window.SimulateClick(Harness.P(310, 110));
        window.SimulateClick(Harness.P(410, 110));
        Assert.Equal((2, 0), (trigger, popover));
        // The popover starts 4 px below the trigger's bottom edge, at its left (TopLeft) or right (TopRight) edge.
        float x = anchor == Anchor.TopLeft ? 305 : 415;
        float outside = anchor == Anchor.TopLeft ? 415 : 305;
        window.SimulateClick(Harness.P(x, 132));
        Assert.Equal(0, popover);
        window.SimulateClick(Harness.P(x, 136));
        window.SimulateClick(Harness.P(x, 172));
        Assert.Equal(2, popover);
        window.SimulateClick(Harness.P(x, 176));
        window.SimulateClick(Harness.P(outside, 150));
        Assert.Equal((2, 2), (trigger, popover));
        _ = cx;
    }

    [Fact]
    public void StyleAndStateComeFromTheCommandLine()
    {
        Assert.Equal(UiStyle.Windows11, SampleApp.ParseStyle("windows"));
        Assert.Equal(UiStyle.Windows11, SampleApp.ParseStyle("Win11"));
        Assert.Equal(UiStyle.MacOS, SampleApp.ParseStyle("macos"));
        Assert.Null(SampleApp.ParseStyle("gtk"));
        Assert.Equal("menu", SampleApp.ArgumentAfter(["--dark", "--state", "menu"], "--state"));
        Assert.Null(SampleApp.ArgumentAfter(["--state"], "--state"));
        Assert.Equal(OperatingSystem.IsWindows() ? UiStyle.Windows11 : UiStyle.MacOS, Theme.HostStyle);

        Assert.Same(Theme.WindowsDark, Theme.Get(UiStyle.Windows11, true));
        Assert.Same(Theme.Light, Theme.Get(UiStyle.MacOS, false));
        Assert.Equal(4, Theme.WindowsLight.Metrics.ControlRadius);
        Assert.Equal(32, Theme.WindowsLight.Metrics.ControlHeight);
        Assert.Equal(Theme.FromHex(0x005fb8), Theme.WindowsLight.Accent);
        Assert.Equal(Theme.FromHex(0x60cdff), Theme.WindowsDark.Accent);
        Assert.Equal(Hsla.Black, Theme.WindowsDark.OnAccent with { H = 0, S = 0 });
    }

    [Fact]
    public void WindowOverridesPickTheThemePerWindow()
    {
        (TestAppContext cx, TestWindowHandle<Harness> window) = Harness.Open((_, _, _) => Div(), UiStyle.Windows11, dark: true);
        Assert.Same(Theme.WindowsDark, Theme.For(window.Window));
        Theme.Override(window.Window, UiStyle.MacOS, false);
        Assert.Same(Theme.Light, Theme.For(window.Window));
        _ = cx;
    }

    [Fact]
    public void TheWindowsFontFallsBackToInterWithoutSegoe()
    {
        var cx = new TestAppContext(0);
        cx.Update(SampleApp.Install);
        bool hasSegoe = cx.App.TextSystem.Platform.AllFontNames().Any(n => n.StartsWith("Segoe UI", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(hasSegoe ? Theme.WindowsLight.Font : "Inter", Theme.WindowsLight.Font);
        Assert.Equal("Inter", Theme.Light.Font);
    }
}
