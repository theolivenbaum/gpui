using Gpui.LayerShell;

namespace Gpui.Examples.LayerShell;

using Anchor = Gpui.LayerShell.Anchor;

/// <summary>
/// A transparent clock on a Wayland layer-shell surface: 500×200, on the bottom edge 40px above it, taking no keyboard
/// input. Needs a compositor with <c>zwlr_layer_shell_v1</c> (wlroots-based ones such as Sway, KDE); on X11 the
/// window opens as a normal one, as with Rust's X11 backend.
/// </summary>
public sealed class LayerShellExample : IRender<LayerShellExample>
{
    private readonly Func<DateTimeOffset> _now;

    public LayerShellExample(Context<LayerShellExample> cx, Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _ = cx.Spawn(async (self, acx) =>
        {
            while (true)
            {
                if (!acx.Update(self, (_, c) => c.Notify()))
                {
                    return;
                }
                await acx.BackgroundExecutor.Timer(TimeSpan.FromMilliseconds(500));
            }
        });
    }

    /// <summary>The time shown: hours, minutes and seconds of the UTC day, as Rust computes them from the Unix time.</summary>
    public string Time
    {
        get
        {
            long now = _now().ToUnixTimeSeconds();
            return $"{now / 3600 % 24:00}:{now / 60 % 60:00}:{now % 60:00}";
        }
    }

    public IIntoElement Render(Window window, Context<LayerShellExample> cx) =>
        Div()
            .SizeFull()
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .TextSize(new Rems(4.5f))
            .FontWeight(FontWeight.ExtraBold)
            .TextColor(White())
            .Bg(Rgba(0x00000044))
            .RoundedXl()
            .Child(Time);

    public static WindowOptions Options => new()
    {
        Titlebar = null,
        WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(Px(0), Px(0)), new Size<Pixels>(Px(500), Px(200)))),
        AppId = "gpui-layer-shell-example",
        WindowBackground = WindowBackgroundAppearance.Transparent,
        Kind = WindowKind.LayerShell,
        LayerShell = new LayerShellOptions
        {
            Namespace = "gpui",
            Anchor = Anchor.Left | Anchor.Right | Anchor.Bottom,
            Margin = (Px(0), Px(0), Px(40), Px(0)),
            KeyboardInteractivity = KeyboardInteractivity.None,
        },
    };

    public static Entity<LayerShellExample> Build(Window window, App cx) => cx.New<LayerShellExample>(c => new LayerShellExample(c));

    public static void Launch(App cx) => _ = cx.OpenWindow(Options, Build);
}
