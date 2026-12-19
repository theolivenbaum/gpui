namespace Gpui.Examples.TabStop;

public sealed record Tab : IAction;
public sealed record TabPrev : IAction;

public sealed class TabStopExample : IRender<TabStopExample>
{
    private readonly FocusHandle _focusHandle;

    public TabStopExample(Window window, App cx)
    {
        Items =
        [
            cx.FocusHandle().WithTabIndex(1).WithTabStop(true),
            cx.FocusHandle().WithTabIndex(2).WithTabStop(true),
            cx.FocusHandle().WithTabIndex(3).WithTabStop(true),
            cx.FocusHandle(),
            cx.FocusHandle().WithTabIndex(2).WithTabStop(true),
        ];
        _focusHandle = cx.FocusHandle();
        window.Focus(_focusHandle);
    }

    public IReadOnlyList<FocusHandle> Items { get; }

    public string Message { get; private set; } = "Press `Tab`, `Shift-Tab` to switch focus.";

    private void OnTab(Window window)
    {
        window.FocusNext();
        Message = "You have pressed `Tab`.";
    }

    private void OnTabPrev(Window window)
    {
        window.FocusPrev();
        Message = "You have pressed `Shift-Tab`.";
    }

    private static T TabStopStyle<T>(T s) where T : IStyled => s.Border3().BorderColor(Blue());

    private static Div Button(ElementId id) =>
        Div()
            .WithId(id)
            .H10()
            .Flex1()
            .Flex()
            .JustifyCenter()
            .ItemsCenter()
            .Border1()
            .BorderColor(Black())
            .Bg(Black())
            .TextColor(White())
            .Focus(s => TabStopStyle(s))
            .ShadowSm();

    private static Div Group(string id, int tabIndex) =>
        Div()
            .WithId(id)
            .TabIndex(tabIndex)
            .TabGroup()
            .TabStop(false)
            .Child(Button($"{id}-button-1").TabIndex(1).Child($"Tab index [{tabIndex}, 1]"))
            .Child(Button($"{id}-button-2").TabIndex(2).Child($"Tab index [{tabIndex}, 2]"))
            .Child(Button($"{id}-button-3").TabIndex(3).Child($"Tab index [{tabIndex}, 3]"));

    public IIntoElement Render(Window window, Context<TabStopExample> cx) =>
        Div()
            .WithId("app")
            .TrackFocus(_focusHandle)
            .OnAction(cx.Listener<Tab>((v, _, w, _) => v.OnTab(w)))
            .OnAction(cx.Listener<TabPrev>((v, _, w, _) => v.OnTabPrev(w)))
            .SizeFull()
            .Flex()
            .FlexCol()
            .P4()
            .Gap3()
            .Bg(White())
            .TextColor(Black())
            .Child(Message)
            .Children(Items.Select((itemHandle, ix) => (IIntoElement)Div()
                .WithId(ElementId.Named("item", (ulong)ix))
                .TrackFocus(itemHandle)
                .H10()
                .WFull()
                .Flex()
                .JustifyCenter()
                .ItemsCenter()
                .Border1()
                .BorderColor(Black())
                .When(itemHandle.TabStop && itemHandle.IsFocused(window), TabStopStyle)
                .Map(d => itemHandle.TabStop
                    ? d.Hover(s => s.Bg(Black().Opacity(0.1f))).Child($"tab_index: {itemHandle.TabIndex}")
                    : d.Opacity(0.4f).Child("tab_stop: false"))))
            .Child(
                Div()
                    .Flex()
                    .FlexRow()
                    .Gap3()
                    .ItemsCenter()
                    .Child(
                        Button("el1")
                            .TabIndex(4)
                            .Child("Button 1")
                            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                            {
                                v.Message = "You have clicked Button 1.";
                                c.Notify();
                            })))
                    .Child(
                        Button("el2")
                            .TabIndex(5)
                            .Child("Button 2")
                            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                            {
                                v.Message = "You have clicked Button 2.";
                                c.Notify();
                            }))))
            .Child(Group("group-1", 6))
            .Child(Group("group-2", 7));

    public static void BindKeys(App cx) =>
        cx.BindKeys(KeyBinding.Create("tab", new Tab()), KeyBinding.Create("shift-tab", new TabPrev()));

    public static Entity<TabStopExample> Build(Window window, App cx) => cx.New(() => new TabStopExample(window, cx));

    public static void Launch(App cx)
    {
        BindKeys(cx);
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 800, 600), Build);
        cx.Activate(true);
    }
}
