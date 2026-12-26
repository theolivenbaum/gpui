using System.Globalization;

namespace Gpui.Examples.MousePressure;

/// <summary>
/// Shows the stage and amount of the last force-touch trackpad pressure event. Only macOS reports pressure; on
/// Linux and Windows, as in Rust, the labels stay at <c>Zero</c> and <c>0.00</c>.
/// </summary>
public sealed class MousePressureExample : IRender<MousePressureExample>
{
    public PressureStage PressureStage { get; private set; } = PressureStage.Zero;

    public float PressureAmount { get; private set; }

    public IIntoElement Render(Window window, Context<MousePressureExample> cx) =>
        Div()
            .Flex()
            .FlexCol()
            .Gap3()
            .Bg(Rgb(0x505050))
            .Size(Px(500))
            .JustifyCenter()
            .ItemsCenter()
            .ShadowLg()
            .Border1()
            .BorderColor(Rgb(0x0000ff))
            .TextXl()
            .TextColor(Rgb(0xffffff))
            .Child($"Pressure stage: {PressureStage}")
            .Child($"Pressure amount: {PressureAmount.ToString("F2", CultureInfo.InvariantCulture)}")
            .OnMousePressure(cx.Listener<MousePressureEvent>((v, e, _, c) => v.OnMousePressure(e, c)));

    private void OnMousePressure(MousePressureEvent pressureEvent, Context<MousePressureExample> cx)
    {
        PressureAmount = pressureEvent.Pressure;
        PressureStage = pressureEvent.Stage;
        cx.Notify();
    }

    public static Entity<MousePressureExample> Build(Window window, App cx) => cx.New(() => new MousePressureExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 500, 500), Build);
        cx.Activate(true);
    }
}
