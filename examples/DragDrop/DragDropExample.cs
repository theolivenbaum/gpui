namespace Gpui.Examples.DragDrop;

/// <summary>The dragged value; it also renders the drag preview centered on the cursor.</summary>
public sealed record DragInfo(int Ix, Hsla Color, Point<Pixels> Position = default) : IRender<DragInfo>
{
    public IIntoElement Render(Window window, Context<DragInfo> cx)
    {
        var size = new Size<Pixels>(Px(120), Px(50));
        return Div()
            .Pl(Position.X - Pixels.Half(size.Width))
            .Pt(Position.Y - Pixels.Half(size.Height))
            .Child(
                Div()
                    .Flex()
                    .JustifyCenter()
                    .ItemsCenter()
                    .W(size.Width)
                    .H(size.Height)
                    .Bg(Color.Opacity(0.5f))
                    .TextColor(White())
                    .TextXs()
                    .ShadowMd()
                    .Child($"Item {Ix}"));
    }
}

public sealed class DragDropExample : IRender<DragDropExample>
{
    public DragInfo? DropOn { get; private set; }

    public IIntoElement Render(Window window, Context<DragDropExample> cx)
    {
        Hsla[] items = [Blue(), Red(), Green()];
        return Div()
            .SizeFull()
            .Flex()
            .FlexCol()
            .Gap5()
            .Bg(White())
            .JustifyCenter()
            .ItemsCenter()
            .TextColor(Rgb(0x333333))
            .Child(Div().TextXl().TextCenter().Child("Drop & Drop"))
            .Child(
                Div()
                    .WFull()
                    .Mb10()
                    .JustifyCenter()
                    .Flex()
                    .FlexRow()
                    .Gap4()
                    .ItemsCenter()
                    .Children(items.Select((color, ix) =>
                    {
                        var dragInfo = new DragInfo(ix, color);
                        return (IIntoElement)Div()
                            .WithId(ElementId.Named("item", (ulong)ix))
                            .Size32()
                            .Flex()
                            .JustifyCenter()
                            .ItemsCenter()
                            .Border2()
                            .BorderColor(color)
                            .TextColor(color)
                            .CursorMove()
                            .Hover(s => s.Bg(color.Opacity(0.2f)))
                            .Child($"Item ({ix})")
                            .OnDrag(dragInfo, (info, position, _, app) => app.New(() => info with { Position = position }).AsView());
                    })))
            .Child(
                Div()
                    .WithId("drop-target")
                    .W128()
                    .H32()
                    .Flex()
                    .JustifyCenter()
                    .ItemsCenter()
                    .Border3()
                    .BorderColor(DropOn?.Color ?? Black())
                    .WhenSome(DropOn, (d, info) => d.Bg(info.Color.Opacity(0.5f)))
                    .OnDrop(cx.Listener<DragInfo>((view, info, _, _) => view.DropOn = info))
                    .Child("Drop items here"));
    }

    public static Entity<DragDropExample> Build(Window window, App cx) => cx.New(() => new DragDropExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 800, 600), Build);
        cx.Activate(true);
    }
}
