namespace Gpui.Examples.WindowShadow;

/// <summary>
/// Client-side decorations: a transparent backdrop with resize edges, a rounded bordered window body with a
/// shadow, and a custom titlebar that moves the window. (Named WindowShadow in Rust.)
/// </summary>
// Things to do:
// 1. We need a way of calculating which edge or corner the mouse is on,
//    and then dispatch on that
// 2. We need to improve the shadow rendering significantly
// 3. We need to implement the techniques in here in Zed
public sealed class WindowShadowExample : IRender<WindowShadowExample>
{
    public IIntoElement Render(Window window, Context<WindowShadowExample> cx)
    {
        Decorations decorations = window.WindowDecorations;
        Pixels rounding = Px(10);
        Pixels shadowSize = Px(10);
        Rgba grey = Rgb(0x808080);
        window.SetClientInset(shadowSize);
        Tiling tiling = decorations.Tiling;
        bool client = decorations.Kind == WindowDecorations.Client;

        return Div()
            .WithId("window-backdrop")
            .Bg(TransparentBlack())
            .When(client, d => d
                .Bg(TransparentBlack())
                .Child(
                    Canvas(
                        (_, w, _) => w.InsertHitbox(new Bounds<Pixels>(new Point<Pixels>(Px(0), Px(0)), w.PlatformWindow.WindowBounds.Bounds.Size), HitboxBehavior.Normal),
                        (_, hitbox, w, _) =>
                        {
                            Point<Pixels> mouse = w.MousePosition;
                            Size<Pixels> size = w.PlatformWindow.WindowBounds.Bounds.Size;
                            if (ResizeEdgeAt(mouse, shadowSize, size) is not { } edge)
                            {
                                return;
                            }
                            w.SetCursorStyle(
                                edge switch
                                {
                                    ResizeEdge.Top or ResizeEdge.Bottom => CursorStyle.ResizeUpDown,
                                    ResizeEdge.Left or ResizeEdge.Right => CursorStyle.ResizeLeftRight,
                                    ResizeEdge.TopLeft or ResizeEdge.BottomRight => CursorStyle.ResizeUpLeftDownRight,
                                    ResizeEdge.TopRight or ResizeEdge.BottomLeft => CursorStyle.ResizeUpRightDownLeft,
                                },
                                hitbox);
                        })
                    .SizeFull()
                    .Absolute())
                .When(!(tiling.Top || tiling.Right), e => e.RoundedTr(rounding))
                .When(!(tiling.Top || tiling.Left), e => e.RoundedTl(rounding))
                .When(!tiling.Top, e => e.Pt(shadowSize))
                .When(!tiling.Bottom, e => e.Pb(shadowSize))
                .When(!tiling.Left, e => e.Pl(shadowSize))
                .When(!tiling.Right, e => e.Pr(shadowSize))
                .OnMouseMove((_, w, _) => w.Refresh())
                .OnMouseDown(MouseButton.Left, (e, w, _) =>
                {
                    Size<Pixels> size = w.PlatformWindow.WindowBounds.Bounds.Size;
                    if (ResizeEdgeAt(e.Position, shadowSize, size) is { } edge)
                    {
                        w.StartWindowResize(edge);
                    }
                    else
                    {
                        w.StartWindowMove();
                    }
                }))
            .SizeFull()
            .Child(
                Div()
                    .Cursor(CursorStyle.Arrow)
                    .When(client, d => d
                        .BorderColor(grey)
                        .When(!(tiling.Top || tiling.Right), e => e.RoundedTr(rounding))
                        .When(!(tiling.Top || tiling.Left), e => e.RoundedTl(rounding))
                        .When(!tiling.Top, e => e.BorderT1())
                        .When(!tiling.Bottom, e => e.BorderB1())
                        .When(!tiling.Left, e => e.BorderL1())
                        .When(!tiling.Right, e => e.BorderR1())
                        .When(!tiling.IsTiled, e => e.Shadow(new BoxShadow(new Hsla(0, 0, 0, 0.4f), default, shadowSize / 2f, Px(0)))))
                    .OnMouseMove((_, w, _) => w.StopPropagation())
                    .Bg(Rgb(0xCCCCFF))
                    .SizeFull()
                    .Flex()
                    .FlexCol()
                    .JustifyAround()
                    .Child(
                        Div().WFull().Flex().FlexRow().JustifyAround().Child(
                            Div()
                                .Flex()
                                .Bg(White())
                                .Size(Px(300))
                                .JustifyCenter()
                                .ItemsCenter()
                                .ShadowLg()
                                .Border1()
                                .BorderColor(Rgb(0x0000ff))
                                .TextXl()
                                .TextColor(Rgb(0xffffff))
                                .Child(
                                    Div()
                                        .WithId("hello")
                                        .W(Px(200))
                                        .H(Px(100))
                                        .Bg(Green())
                                        .Shadow(new BoxShadow(new Hsla(0, 0, 0, 1), default, Px(20), Px(0)))
                                        .When(client, d => d
                                            .OnMouseDown(MouseButton.Left, (_, w, _) => w.StartWindowMove())
                                            // Rust opens the window menu from on_click when it's a right click.
                                            .OnMouseUp(MouseButton.Right, (e, w, _) => w.ShowWindowMenu(e.Position))
                                            .TextColor(Black())
                                            .Child("this is the custom titlebar"))))));
    }

    private static ResizeEdge? ResizeEdgeAt(Point<Pixels> pos, Pixels shadowSize, Size<Pixels> size)
    {
        if (pos.Y < shadowSize && pos.X < shadowSize)
        {
            return ResizeEdge.TopLeft;
        }
        if (pos.Y < shadowSize && pos.X > size.Width - shadowSize)
        {
            return ResizeEdge.TopRight;
        }
        if (pos.Y < shadowSize)
        {
            return ResizeEdge.Top;
        }
        if (pos.Y > size.Height - shadowSize && pos.X < shadowSize)
        {
            return ResizeEdge.BottomLeft;
        }
        if (pos.Y > size.Height - shadowSize && pos.X > size.Width - shadowSize)
        {
            return ResizeEdge.BottomRight;
        }
        if (pos.Y > size.Height - shadowSize)
        {
            return ResizeEdge.Bottom;
        }
        if (pos.X < shadowSize)
        {
            return ResizeEdge.Left;
        }
        if (pos.X > size.Width - shadowSize)
        {
            return ResizeEdge.Right;
        }
        return null;
    }

    // TODO(port): Rust refreshes on cx.observe_window_appearance; there's no appearance observer yet.
    public static Entity<WindowShadowExample> Build(Window window, App cx) => cx.New(() => new WindowShadowExample());

    public static void Launch(App cx) =>
        _ = cx.OpenWindow(
            ExampleApp.CenteredOptions(cx, 600, 600) with
            {
                WindowBackground = WindowBackgroundAppearance.Opaque,
                WindowDecorations = Gpui.WindowDecorations.Client,
            },
            Build);
}
