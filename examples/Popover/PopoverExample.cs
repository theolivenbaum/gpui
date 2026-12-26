namespace Gpui.Examples.Popover;

/// <summary>Shows how <c>Deferred</c> draws floating layers, including nested ones. (Named HelloWorld in Rust.)</summary>
public sealed class PopoverExample : IRender<PopoverExample>
{
    public bool Open { get; set; }
    public bool SecondaryOpen { get; set; }

    private static Div Button(string id) => Div().WithId(id).Bg(Black()).TextColor(White()).Px3().Py1();

    private static Div Popover() =>
        Div()
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .JustifyCenter()
            .ShadowLg()
            .P3()
            .RoundedMd()
            .Bg(White())
            .TextColor(Black())
            .Border1()
            .TextSm()
            .BorderColor(Black().Opacity(0.1f));

    private static Div Line(Hsla color) => Div().W(Px(480)).H2().Bg(color.Opacity(0.25f));

    private Div RenderSecondaryPopover(Context<PopoverExample> cx) =>
        Button("secondary-btn")
            .Mt2()
            .Child("Child Popover")
            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
            {
                v.SecondaryOpen = true;
                c.Notify();
            }))
            .When(SecondaryOpen, d => d.Child(
                // Now GPUI supports nested deferred!
                Deferred(
                    Anchored()
                        .WithAnchor(Gpui.Anchor.TopLeft)
                        .SnapToWindowWithMargin(Edges<Pixels>.All(Px(8)))
                        .Child(
                            Popover()
                                .Child("This is second level Popover with nested deferred!")
                                .Bg(White())
                                .BorderColor(Blue())
                                .OnMouseDownOut(cx.Listener<MouseDownEvent>((v, _, _, c) =>
                                {
                                    v.SecondaryOpen = false;
                                    c.Notify();
                                }))))
                .WithPriority(2)));

    public IIntoElement Render(Window window, Context<PopoverExample> cx) =>
        Div()
            .Flex()
            .FlexCol()
            .Gap3()
            .SizeFull()
            .Bg(White())
            .TextColor(Black())
            .JustifyCenter()
            .ItemsCenter()
            .Child(
                Div()
                    .Flex()
                    .FlexRow()
                    .Gap4()
                    .Child(
                        Button("popover0").Child("Opened Popover").Child(
                            Deferred(
                                Anchored()
                                    .WithAnchor(Gpui.Anchor.TopLeft)
                                    .SnapToWindowWithMargin(Edges<Pixels>.All(Px(8)))
                                    .Child(Popover().W96().Gap3().Child(
                                        "This is a default opened Popover, we can use deferred to render it in a floating layer.")))
                            .WithPriority(0)))
                    .Child(
                        Button("popover1")
                            .Child("Open Popover")
                            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                            {
                                v.Open = true;
                                c.Notify();
                            }))
                            .When(Open, d => d.Child(
                                Deferred(
                                    Anchored()
                                        .WithAnchor(Gpui.Anchor.TopLeft)
                                        .SnapToWindowWithMargin(Edges<Pixels>.All(Px(8)))
                                        .Child(
                                            Popover()
                                                .W96()
                                                .Gap3()
                                                .Child("This is first level Popover, we can use deferred to render it in a floating layer.\nClick outside to close.")
                                                .When(!SecondaryOpen, p => p.OnMouseDownOut(cx.Listener<MouseDownEvent>((v, _, _, c) =>
                                                {
                                                    v.Open = false;
                                                    c.Notify();
                                                })))
                                                // Here we need render popover after the content
                                                // to ensure it will be on top layer.
                                                .Child(RenderSecondaryPopover(cx))))
                                .WithPriority(1)))))
            .Child("Here is an example text rendered, to ensure the Popover will float above this contents.")
            .Children(Line(Red()), Line(Yellow()), Line(Blue()), Line(Green()));

    public static Entity<PopoverExample> Build(Window window, App cx) => cx.New(() => new PopoverExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(new WindowOptions(), Build);
        cx.Activate(true);
    }
}
