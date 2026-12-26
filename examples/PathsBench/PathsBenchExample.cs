namespace Gpui.Examples.PathsBench;

/// <summary>
/// A path stress test: 2,000 identical gradient-filled stars, all repainted every frame
/// (the view requests an animation frame from each render).
/// </summary>
public sealed class PathsBenchExample : IRender<PathsBenchExample>
{
    public const int PathCount = 2000;

    private static readonly Size<Pixels> s_defaultWindowSize = new(Px(1024), Px(768));

    private readonly List<(PathBuilder Path, Background Color)> _defaultLines;

    public PathsBenchExample()
    {
        _defaultLines = new List<(PathBuilder, Background)>(PathCount);
        for (int i = 0; i < PathCount; i++)
        {
            // draw a ⭐
            var builder = PathBuilder.Fill();
            builder.MoveTo(P(350, 100));
            builder.LineTo(P(370, 160));
            builder.LineTo(P(430, 160));
            builder.LineTo(P(380, 200));
            builder.LineTo(P(400, 260));
            builder.LineTo(P(350, 220));
            builder.LineTo(P(300, 260));
            builder.LineTo(P(320, 200));
            builder.LineTo(P(270, 160));
            builder.LineTo(P(330, 160));
            builder.LineTo(P(350, 100));
            // Rust's `build()` closes the path; the built paths are painted every frame.
            builder.Close();
            _defaultLines.Add((builder, LinearGradient(180, LinearColorStop(Rgb(0xFACC15), 0.7f), LinearColorStop(Rgb(0xD56D0C), 1)).WithColorSpace(ColorSpace.Oklab)));
        }
    }

    /// <summary>How many times the view has rendered (each render asks for the next frame).</summary>
    public int Renders { get; private set; }

    private static Point<Pixels> P(float x, float y) => new(Px(x), Px(y));

    public IIntoElement Render(Window window, Context<PathsBenchExample> cx)
    {
        window.RequestAnimationFrame();
        Renders++;
        List<(PathBuilder Path, Background Color)> lines = _defaultLines;
        return Div().SizeFull().Child(
            Canvas((_, w, _) =>
            {
                foreach ((PathBuilder path, Background color) in lines)
                {
                    w.PaintPath(path, color);
                }
            })
            .SizeFull());
    }

    public static Entity<PathsBenchExample> Build(Window window, App cx) => cx.New(() => new PathsBenchExample());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(
            new WindowOptions
            {
                Titlebar = new TitlebarOptions("Vulkan"),
                Focus = true,
                WindowBounds = WindowBounds.Windowed(ExampleApp.Centered(cx, s_defaultWindowSize)),
            },
            Build);
        cx.Activate(true);
    }
}
