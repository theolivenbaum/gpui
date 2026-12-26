namespace Gpui.Examples.Accessibility;

public sealed record Tab : IAction;
public sealed record TabPrev : IAction;

/// <summary>
/// Accessibility demo: elements with ids and roles become nodes of the window's accessibility tree,
/// which screen readers read and act on (AT-SPI on Linux). The window shows, stacked vertically:
/// <list type="bullet">
/// <item>a heading "Accessibility Demo";</item>
/// <item>a spin button "Counter: n" with Increment/Decrement actions (and increment on click),
/// clamped at 0, and a "Reset counter" button;</item>
/// <item>a switch "Enable feature" that starts off;</item>
/// <item>a list "Tasks" of three items.</item>
/// </list>
/// Run with a screen reader (e.g. Orca), or with <c>GPUI_A11Y=1</c> and inspect it with Accerciser.
/// </summary>
public sealed class AccessibilityExample : IRender<AccessibilityExample>
{
    private readonly FocusHandle _focusHandle;

    private static readonly string[] Tasks = ["Write code", "Run tests", "Ship it"];

    public AccessibilityExample(Window window, App cx)
    {
        _focusHandle = cx.FocusHandle();
        window.Focus(_focusHandle);
    }

    public int Count { get; private set; }

    public bool Enabled { get; private set; }

    public IIntoElement Render(Window window, Context<AccessibilityExample> cx)
    {
        Entity<AccessibilityExample> self = cx.Entity;
        return Div()
            .WithId("root")
            .Role(Role.Application)
            .AriaLabel("Accessibility Demo")
            .TrackFocus(_focusHandle)
            .OnAction(cx.Listener<Tab>((_, _, w, _) => w.FocusNext()))
            .OnAction(cx.Listener<TabPrev>((_, _, w, _) => w.FocusPrev()))
            .SizeFull()
            .Flex()
            .FlexCol()
            .Gap4()
            .P4()
            .Bg(Rgb(0x1e1e2e))
            .TextColor(Rgb(0xcdd6f4))
            // Heading
            .Child(Div()
                .WithId("heading")
                .Role(Role.Heading)
                .AriaLevel(1)
                .AriaLabel("Accessibility Demo")
                .TextXl()
                .FontWeight(FontWeight.Bold)
                .Child(AccessibleText("Accessibility Demo")))
            // Counter: a spin button with Increment/Decrement actions, so screen readers can adjust
            // the value directly. Click also works through the built-in handler.
            .Child(Div()
                .Flex()
                .ItemsCenter()
                .Gap3()
                .Child(Div()
                    .WithId("counter")
                    .TabIndex(0)
                    .Role(Role.SpinButton)
                    .AriaLabel($"Counter: {Count}")
                    .AriaNumericValue(Count)
                    .AriaMinNumericValue(0)
                    .OnA11yAction(AccessibleAction.Increment, (_, _, app) => self.Update(app, (v, c) =>
                    {
                        v.Count++;
                        c.Notify();
                    }))
                    .OnA11yAction(AccessibleAction.Decrement, (_, _, app) => self.Update(app, (v, c) =>
                    {
                        v.Count = Math.Max(v.Count - 1, 0);
                        c.Notify();
                    }))
                    .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                    {
                        v.Count++;
                        c.Notify();
                    }))
                    .Px3()
                    .Py1()
                    .RoundedMd()
                    .Bg(Rgb(0x89b4fa))
                    .TextColor(Rgb(0x1e1e2e))
                    .CursorPointer()
                    .Child(AccessibleText($"Count: {Count}")))
                .Child(Div()
                    .WithId("reset")
                    .TabIndex(0)
                    .Role(Role.Button)
                    .AriaLabel("Reset counter")
                    .Px3()
                    .Py1()
                    .RoundedMd()
                    .Bg(Rgb(0x585b70))
                    .CursorPointer()
                    .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                    {
                        v.Count = 0;
                        c.Notify();
                    }))
                    .Child(AccessibleText("Reset"))))
            // A toggle switch
            .Child(Div()
                .Flex()
                .ItemsCenter()
                .Gap2()
                .Child(Div()
                    .WithId("toggle")
                    .TabIndex(0)
                    .Role(Role.Switch)
                    .AriaLabel("Enable feature")
                    .AriaToggled(Enabled ? Toggled.True : Toggled.False)
                    .W(Px(44))
                    .H(Px(24))
                    .RoundedFull()
                    .CursorPointer()
                    .Bg(Enabled ? Rgb(0x89b4fa) : Rgb(0x585b70))
                    .Child(Div()
                        .Size(Px(20))
                        .RoundedFull()
                        .Bg(White())
                        .Mt(Px(2))
                        .Ml(Px(Enabled ? 22 : 2)))
                    .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                    {
                        v.Enabled = !v.Enabled;
                        c.Notify();
                    })))
                .Child(AccessibleText("Enable feature")))
            // A short list
            .Child(Div()
                .WithId("task-list")
                .Role(Role.List)
                .AriaLabel("Tasks")
                .AriaSizeOfSet(Tasks.Length)
                .Flex()
                .FlexCol()
                .Gap1()
                .Children(Tasks.Select((label, i) => (IIntoElement)Div()
                    .WithId(ElementId.Named("task", (ulong)i))
                    .Role(Role.ListItem)
                    .AriaLabel(label)
                    .AriaPositionInSet(i + 1)
                    .Py1()
                    .Px2()
                    // The text's id comes from this line; each item's own id keeps them distinct.
                    .Child(AccessibleText($"{i + 1}. {label}")))));
    }

    public static void BindKeys(App cx) =>
        cx.BindKeys(KeyBinding.Create("tab", new Tab()), KeyBinding.Create("shift-tab", new TabPrev()));

    public static Entity<AccessibilityExample> Build(Window window, App cx) => cx.New(() => new AccessibilityExample(window, cx));

    public static void Launch(App cx)
    {
        BindKeys(cx);
        WindowOptions options = ExampleApp.CenteredOptions(cx, 500, 400) with { Titlebar = new TitlebarOptions("GPUI Accessibility Demo") };
        _ = cx.OpenWindow(options, Build);
        cx.Activate(true);
    }
}
