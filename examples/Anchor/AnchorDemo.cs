namespace Gpui.Examples.Anchor;

public sealed record ButtonDemo(string Label, Gpui.Anchor? Corner);

public sealed class AnchorDemo : IRender<AnchorDemo>
{
    public int? HoveredButton { get; set; }

    /// <summary>The anchor mirrored top ↔ bottom (Rust's <c>Anchor::other_side_along(Axis::Vertical)</c>).</summary>
    private static Gpui.Anchor OtherSideVertically(Gpui.Anchor anchor) => anchor switch
    {
        Gpui.Anchor.TopLeft => Gpui.Anchor.BottomLeft,
        Gpui.Anchor.TopCenter => Gpui.Anchor.BottomCenter,
        Gpui.Anchor.TopRight => Gpui.Anchor.BottomRight,
        Gpui.Anchor.BottomLeft => Gpui.Anchor.TopLeft,
        Gpui.Anchor.BottomCenter => Gpui.Anchor.TopCenter,
        Gpui.Anchor.BottomRight => Gpui.Anchor.TopRight,
        Gpui.Anchor.LeftCenter => Gpui.Anchor.LeftCenter,
        Gpui.Anchor.Center => Gpui.Anchor.Center,
        Gpui.Anchor.RightCenter => Gpui.Anchor.RightCenter,
    };

    private static Point<Pixels> ResolvedPosition(Gpui.Anchor corner, Size<Pixels> buttonSize)
    {
        var offset = new Point<Pixels>(Px(0), -buttonSize.Height);
        return offset + OtherSideVertically(corner) switch
        {
            Gpui.Anchor.TopLeft => new Point<Pixels>(Px(0), Px(0)),
            Gpui.Anchor.TopCenter => new Point<Pixels>(Pixels.Half(buttonSize.Width), Px(0)),
            Gpui.Anchor.TopRight => new Point<Pixels>(buttonSize.Width, Px(0)),
            Gpui.Anchor.LeftCenter => new Point<Pixels>(buttonSize.Width, Pixels.Half(buttonSize.Height)),
            Gpui.Anchor.RightCenter => new Point<Pixels>(Px(0), Pixels.Half(buttonSize.Height)),
            Gpui.Anchor.BottomLeft => new Point<Pixels>(Px(0), buttonSize.Height),
            Gpui.Anchor.BottomCenter => new Point<Pixels>(buttonSize.Width / 2f, buttonSize.Height),
            Gpui.Anchor.BottomRight => new Point<Pixels>(buttonSize.Width, buttonSize.Height),
            Gpui.Anchor.Center => new Point<Pixels>(Pixels.Half(buttonSize.Width), Pixels.Half(buttonSize.Height)),
        };
    }

    public static IReadOnlyList<ButtonDemo> Buttons() =>
    [
        new("TopLeft", Gpui.Anchor.TopLeft),
        new("TopCenter", Gpui.Anchor.TopCenter),
        new("TopRight", Gpui.Anchor.TopRight),
        new("LeftCenter", Gpui.Anchor.LeftCenter),
        new("Center", null),
        new("RightCenter", Gpui.Anchor.RightCenter),
        new("BottomLeft", Gpui.Anchor.BottomLeft),
        new("BottomCenter", Gpui.Anchor.BottomCenter),
        new("BottomRight", Gpui.Anchor.BottomRight),
    ];

    public IIntoElement Render(Window window, Context<AnchorDemo> cx)
    {
        IReadOnlyList<ButtonDemo> buttons = Buttons();
        var buttonSize = new Size<Pixels>(Px(120), Px(65));
        return Div()
            .Flex()
            .FlexCol()
            .SizeFull()
            .ItemsCenter()
            .JustifyCenter()
            .Bg(White())
            .Gap4()
            .P10()
            .Child("Popover with Anchor")
            .Child(
                Div()
                    .Size128()
                    .Grid()
                    .GridCols(3)
                    .Gap6()
                    .Relative()
                    .Children(buttons.Select((button, index) =>
                    {
                        bool isHovered = HoveredButton == index;
                        bool isHoverable = button.Corner is not null;
                        return (IIntoElement)Div()
                            .Relative()
                            .Child(
                                Div()
                                    .WithId(ElementId.Named("button", (ulong)index))
                                    .W(buttonSize.Width)
                                    .H(buttonSize.Height)
                                    .Flex()
                                    .ItemsCenter()
                                    .JustifyCenter()
                                    .Bg(White())
                                    .When(isHoverable, d => d
                                        .Border1()
                                        .RoundedLg()
                                        .BorderColor(Black())
                                        .Hover(s => s.Bg(Black()).TextColor(White()))
                                        .OnHover(cx.Listener<bool>((v, hovered, _, c) =>
                                        {
                                            if (hovered)
                                            {
                                                v.HoveredButton = index;
                                            }
                                            else if (v.HoveredButton == index)
                                            {
                                                v.HoveredButton = null;
                                            }
                                            c.Notify();
                                        }))
                                        .Child(button.Label)))
                            .WhenSome(isHovered ? HoveredButton : null, (d, hoveredIndex) =>
                            {
                                ButtonDemo hovered = buttons[hoveredIndex];
                                if (hovered.Corner is not { } corner)
                                {
                                    return d;
                                }
                                Point<Pixels> position = ResolvedPosition(corner, buttonSize);
                                return d.Child(Deferred(
                                    Anchored()
                                        .WithAnchor(corner)
                                        .Position(position)
                                        .PositionMode(AnchoredPositionMode.Local)
                                        .SnapToWindow()
                                        .Child(
                                            Div()
                                                .Py0p5()
                                                .Px2()
                                                .Bg(Black().Opacity(0.75f))
                                                .TextColor(Rgb(0xffffff))
                                                .RoundedSm()
                                                .ShadowSm()
                                                .MinW(Px(100))
                                                .TextSm()
                                                .Child(hovered.Label))));
                            });
                    })));
    }

    public static Entity<AnchorDemo> Build(Window window, App cx) => cx.New(() => new AnchorDemo());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 750, 600), Build);
        cx.Activate(true);
    }
}
