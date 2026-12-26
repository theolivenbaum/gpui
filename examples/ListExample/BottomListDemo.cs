using System.Globalization;

namespace Gpui.Examples.ListExample;

/// <summary>A bottom-aligned list with a hand-drawn scrollbar whose thumb exposes scroll-fraction bugs.</summary>
public sealed class BottomListDemo : IRender<BottomListDemo>
{
    private const int ItemCount = 40;
    private const float ScrollbarWidth = 12;

    public ListState ListState { get; } = new ListState(ItemCount, ListAlignment.Bottom, Px(500)).MeasureAll();

    public IIntoElement Render(Window window, Context<BottomListDemo> cx)
    {
        Pixels maxOffset = ListState.MaxOffsetForScrollbar.Y;
        Pixels currentOffset = -ListState.ScrollPxOffsetForScrollbar.Y;
        Pixels viewportHeight = ListState.ViewportBounds.Size.Height;

        float rawFraction = maxOffset > Px(0) ? currentOffset / maxOffset : 0;
        Pixels totalHeight = viewportHeight + maxOffset;
        Pixels thumbHeight = totalHeight > Px(0)
            ? Pixels.Max(Px(viewportHeight.Value * viewportHeight.Value / totalHeight.Value), Px(30))
            : Px(30);
        Pixels trackSpace = viewportHeight - thumbHeight;
        Pixels thumbTop = trackSpace * rawFraction;
        bool bugDetected = rawFraction > 1.0f;

        return Div()
            .SizeFull()
            .Bg(Rgb(0xFFFFFF))
            .Flex()
            .FlexCol()
            .P4()
            .Gap2()
            .Child(
                Div()
                    .TextSm()
                    .Flex()
                    .FlexCol()
                    .Gap1()
                    .Child(string.Create(CultureInfo.InvariantCulture,
                        $"offset: {currentOffset.Value:F0} / max: {maxOffset.Value:F0} | fraction: {rawFraction:F3}"))
                    .Child(
                        Div()
                            .TextColor(bugDetected ? Rgb(0xCC0000) : Rgb(0x008800))
                            .Child(bugDetected
                                ? string.Create(CultureInfo.InvariantCulture, $"BUG: fraction is {rawFraction:F3} (> 1.0) — thumb is off-track!")
                                : "OK: fraction <= 1.0 — thumb is within track.")))
            .Child(
                Div()
                    .Flex1()
                    .Flex()
                    .FlexRow()
                    .OverflowHidden()
                    .Border1()
                    .BorderColor(Rgb(0xCCCCCC))
                    .RoundedSm()
                    .Child(
                        List(ListState, (index, _, _) =>
                        {
                            Pixels height = Px(30f + (index % 5 * 10f));
                            return Div()
                                .H(height)
                                .WFull()
                                .Flex()
                                .ItemsCenter()
                                .Px3()
                                .BorderB1()
                                .BorderColor(Rgb(0xEEEEEE))
                                .Bg(index % 2 == 0 ? Rgb(0xFAFAFA) : Rgb(0xFFFFFF))
                                .TextSm()
                                .Child($"Item {index}");
                        })
                        .Flex1())
                    // Scrollbar track
                    .Child(
                        Div()
                            .W(Px(ScrollbarWidth))
                            .HFull()
                            .FlexShrink0()
                            .Bg(Rgb(0xE0E0E0))
                            .Relative()
                            .Child(
                                // Thumb — position is unclamped to expose the bug
                                Div()
                                    .Absolute()
                                    .Top(thumbTop)
                                    .WFull()
                                    .H(thumbHeight)
                                    .Bg(bugDetected ? Rgb(0xCC0000) : Rgb(0x888888))
                                    .RoundedSm())));
    }

    public static Entity<BottomListDemo> Build(Window window, App cx) => cx.New(() => new BottomListDemo());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 400, 500) with { Focus = true }, Build);
        cx.Activate(true);
    }
}
