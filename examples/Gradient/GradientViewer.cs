namespace Gpui.Examples.Gradient;

public sealed class GradientViewer : IRender<GradientViewer>
{
    public ColorSpace ColorSpace { get; private set; } = ColorSpace.Srgb;

    private static string Name(ColorSpace space) => space switch
    {
        ColorSpace.Srgb => "sRGB",
        ColorSpace.Oklab => "Oklab",
    };

    private static Div SolidBox(Hsla color) =>
        Div().SizeFull().RoundedXl().Flex().ItemsCenter().JustifyCenter().Bg(color).TextColor(White()).Child("Solid Color");

    private Div GradientBox(float angle, Hsla from, float fromStop, Hsla to, float toStop) =>
        Div().Flex1().RoundedXl().Bg(LinearGradient(angle, LinearColorStop(from, fromStop), LinearColorStop(to, toStop)).WithColorSpace(ColorSpace));

    public IIntoElement Render(Window window, Context<GradientViewer> cx)
    {
        ColorSpace colorSpace = ColorSpace;
        return Div()
            .Bg(White())
            .SizeFull()
            .P4()
            .Flex()
            .FlexCol()
            .Gap3()
            .Child(
                Div()
                    .Flex()
                    .Gap2()
                    .JustifyBetween()
                    .ItemsCenter()
                    .Child("Gradient Examples")
                    .Child(
                        Div().Flex().Gap2().ItemsCenter().Child(
                            Div()
                                .WithId("method")
                                .Flex()
                                .Px3()
                                .Py1()
                                .TextSm()
                                .Bg(Black())
                                .TextColor(White())
                                .Child(Name(colorSpace))
                                .Active(s => s.Opacity(0.8f))
                                .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
                                {
                                    v.ColorSpace = v.ColorSpace switch
                                    {
                                        ColorSpace.Oklab => ColorSpace.Srgb,
                                        ColorSpace.Srgb => ColorSpace.Oklab,
                                    };
                                    c.Notify();
                                })))))
            .Child(Div().Flex().Flex1().Gap3().Child(SolidBox(Red())).Child(SolidBox(Blue())))
            .Child(
                Div()
                    .Flex()
                    .Flex1()
                    .Gap3()
                    .H24()
                    .TextColor(White())
                    .Child(GradientBox(45, Red(), 0, Blue(), 1))
                    .Child(GradientBox(135, Red(), 0, Green(), 1))
                    .Child(GradientBox(225, Green(), 0, Blue(), 1))
                    .Child(GradientBox(315, Green(), 0, Yellow(), 1)))
            .Child(
                Div()
                    .Flex()
                    .Flex1()
                    .Gap3()
                    .H24()
                    .TextColor(White())
                    .Child(GradientBox(0, Red(), 0, White(), 1))
                    .Child(GradientBox(90, Blue(), 0, White(), 1))
                    .Child(GradientBox(180, Green(), 0, White(), 1))
                    .Child(GradientBox(360, Yellow(), 0, White(), 1)))
            .Child(GradientBox(0, Green(), 0.05f, Yellow(), 0.95f))
            .Child(GradientBox(90, Blue(), 0.05f, Red(), 0.95f))
            .Child(
                Div()
                    .Flex()
                    .Flex1()
                    .Gap3()
                    .Child(Div().Flex().Flex1().Gap3().Child(GradientBox(90, Blue(), 0.5f, Red(), 0.5f)))
                    .Child(GradientBox(180, Green(), 0, Blue(), 0.5f)))
            .Child(Div().H24().Child(Canvas((bounds, w, _) =>
            {
                var size = new Size<Pixels>(bounds.Size.Width * 0.8f, Px(80));
                var squareBounds = new Bounds<Pixels>(
                    new Point<Pixels>(Pixels.Half(bounds.Size.Width) - Pixels.Half(size.Width), bounds.Origin.Y),
                    size);
                Pixels height = squareBounds.Size.Height;
                Pixels horizontalOffset = height;
                Pixels verticalOffset = Px(30);
                using var builder = new PathBuilder();
                builder.MoveTo(squareBounds.BottomLeft);
                builder.LineTo(squareBounds.Origin + new Point<Pixels>(horizontalOffset, verticalOffset));
                builder.LineTo(squareBounds.TopRight + new Point<Pixels>(-horizontalOffset, verticalOffset));
                builder.LineTo(squareBounds.BottomRight);
                builder.LineTo(squareBounds.BottomLeft);
                w.PaintPath(builder, LinearGradient(180, LinearColorStop(Red(), 0), LinearColorStop(Blue(), 1)).WithColorSpace(colorSpace));
            })));
    }

    public static Entity<GradientViewer> Build(Window window, App cx) => cx.New(() => new GradientViewer());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(new WindowOptions { Focus = true }, Build);
        cx.Activate(true);
    }
}
