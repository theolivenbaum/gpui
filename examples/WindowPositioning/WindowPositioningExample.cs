namespace Gpui.Examples.WindowPositioning;

/// <summary>Pop-up windows placed at the corners, edges and center of every display. Named WindowContent in Rust.</summary>
public sealed class WindowPositioningExample(string text, Bounds<Pixels> bounds, Hsla bg) : IRender<WindowPositioningExample>
{
    public string Text { get; } = text;

    public Bounds<Pixels> RequestedBounds { get; } = bounds;

    public IIntoElement Render(Window window, Context<WindowPositioningExample> cx)
    {
        Bounds<Pixels> windowBounds = window.Bounds;
        return Div()
            .Flex().FlexCol()
            .Bg(bg)
            .SizeFull()
            .ItemsCenter()
            .TextColor(Rgb(0xffffff))
            .Child(Text)
            .Child(Div().Flex().FlexCol().TextSm().ItemsCenter().SizeFull()
                .Child($"origin: {RequestedBounds.Origin.X.Value}, {RequestedBounds.Origin.Y.Value} size: {RequestedBounds.Size.Width.Value}, {RequestedBounds.Size.Height.Value}")
                .Child($"cx.bounds() origin: {windowBounds.Origin.X.Value}, {windowBounds.Origin.Y.Value} size {windowBounds.Size.Width.Value}, {windowBounds.Size.Height.Value}"));
    }

    public static WindowOptions BuildWindowOptions(DisplayId displayId, Bounds<Pixels> bounds) => new()
    {
        // The bounds of the window in screen coordinates, on the given display.
        WindowBounds = WindowBounds.Windowed(bounds),
        DisplayId = displayId,
        Titlebar = null,
        WindowBackground = WindowBackgroundAppearance.Transparent,
        Focus = false,
        Show = true,
        Kind = WindowKind.PopUp,
        IsMovable = false,
    };

    /// <summary>Where the nine windows of one display go, with their labels and colors.</summary>
    public static IEnumerable<(string Text, Bounds<Pixels> Bounds, Hsla Bg)> Placements(IPlatformDisplay screen)
    {
        var size = new Size<Pixels>(350, 75);
        Pixels margin = 150;
        Bounds<Pixels> b = screen.Bounds;
        Pixels left = b.Origin.X + margin;
        Pixels right = b.Origin.X + b.Size.Width - size.Width - margin;
        Pixels top = b.Origin.Y + margin;
        Pixels bottom = b.Origin.Y + b.Size.Height - size.Height - margin;
        Pixels centerX = b.Center.X - size.Width / 2;
        Pixels centerY = b.Center.Y - size.Height / 2;
        string id = $"DisplayId({screen.Id.Value})";
        yield return ($"Top Left {id}", new(new(left, top), size), Red());
        yield return ($"Top Right {id}", new(new(right, top), size), Red());
        yield return ($"Bottom Left {id}", new(new(left, bottom), size), Blue());
        yield return ($"Bottom Right {id}", new(new(right, bottom), size), Blue());
        yield return ($"Top Center {id}", new(new(centerX, b.Origin.Y), size), Black());
        yield return ($"Left Center {id}", new(new(b.Origin.X, centerY), size), Black());
        yield return ($"Center {id}", new(new(centerX, centerY), size), Black());
        yield return ($"Right Center {id}", new(new(b.Origin.X + b.Size.Width - size.Width, centerY), size), Black());
        yield return ($"Bottom Center {id}", new(new(centerX, b.Origin.Y + b.Size.Height - size.Height), size), Black());
    }

    public static Entity<WindowPositioningExample> Build(Window window, App cx) =>
        cx.New(() => new WindowPositioningExample("Window", window.Bounds, Black()));

    public static void Launch(App cx)
    {
        foreach (IPlatformDisplay screen in cx.Displays)
        {
            foreach ((string text, Bounds<Pixels> bounds, Hsla bg) in Placements(screen))
            {
                _ = cx.OpenWindow(BuildWindowOptions(screen.Id, bounds), (_, app) => app.New(() => new WindowPositioningExample(text, bounds, bg)));
            }
        }
    }
}
