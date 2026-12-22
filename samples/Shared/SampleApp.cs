using System.Reflection;
using Gpui.Platform;

namespace Gpui.Samples;

/// <summary>
/// Runs a sample app. Command line:
/// <list type="bullet">
/// <item><c>--screenshot path.png</c>: run on the headless platform, save the window's frame shortly after it is first
/// presented, and quit.</item>
/// <item><c>--dark</c> / <c>--light</c>: force the theme (otherwise it follows the system appearance).</item>
/// </list>
/// </summary>
public static class SampleApp
{
    /// <summary>How long after the first frame the screenshot is taken, so async startup work settles.</summary>
    private static readonly TimeSpan s_screenshotDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>Loads the embedded Inter faces into the app's text system (call once before rendering).</summary>
    public static void LoadFonts(App cx)
    {
        Assembly assembly = typeof(SampleApp).Assembly;
        List<ReadOnlyMemory<byte>> fonts = [];
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (name.StartsWith("Fonts/", StringComparison.Ordinal) && name.EndsWith(".ttf", StringComparison.Ordinal))
            {
                using Stream stream = assembly.GetManifestResourceStream(name)!;
                using MemoryStream copy = new();
                stream.CopyTo(copy);
                fonts.Add(copy.ToArray());
            }
        }
        cx.TextSystem.AddFonts(fonts);
    }

    /// <summary>Applies <c>--dark</c>/<c>--light</c> from <paramref name="args"/> to <see cref="Theme.ForcedDark"/>.</summary>
    public static void ApplyThemeArguments(string[] args)
    {
        if (args.Contains("--dark"))
        {
            Theme.ForcedDark = true;
        }
        else if (args.Contains("--light"))
        {
            Theme.ForcedDark = false;
        }
    }

    /// <summary>
    /// Window options for a macOS-like window: a transparent titlebar (AppKit keeps its traffic lights, drawn over the
    /// app's own titlebar strip), client-side decorations elsewhere so <see cref="WindowChrome"/> draws them.
    /// </summary>
    public static WindowOptions WindowOptions(App cx, string title, float width, float height, float minWidth = 480, float minHeight = 320) => new()
    {
        WindowBounds = WindowBounds.Windowed(Bounds<Pixels>.CenteredAt(
            cx.PrimaryDisplay?.VisibleBounds.Center ?? new Point<Pixels>(Px(width / 2), Px(height / 2)),
            new Size<Pixels>(Px(width), Px(height)))),
        Titlebar = new TitlebarOptions(title, AppearsTransparent: true, TrafficLightPosition: new Point<Pixels>(Px(14), Px(13))),
        WindowDecorations = Gpui.WindowDecorations.Client,
        WindowMinSize = new Size<Pixels>(Px(minWidth), Px(minHeight)),
        AppId = "gpui.samples." + title.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant(),
    };

    /// <summary>Runs the app: <paramref name="launch"/> opens its window(s); <paramref name="args"/> as described above.</summary>
    public static void Run(string[] args, Action<App> launch)
    {
        ApplyThemeArguments(args);
        string? screenshot = args.SkipWhile(a => a != "--screenshot").Skip(1).FirstOrDefault();
        Application application = Application.Create(screenshot is null ? PlatformKind.Native : PlatformKind.Headless);
        application.Run(cx =>
        {
            LoadFonts(cx);
            launch(cx);
            if (screenshot is not null && application.Platform is HeadlessPlatform headless && headless.Windows.Count > 0)
            {
                HeadlessWindow window = headless.Windows[0];
                bool scheduled = false;
                window.Presented += presented =>
                {
                    if (scheduled)
                    {
                        return;
                    }
                    scheduled = true;
                    _ = cx.Spawn(async acx =>
                    {
                        await acx.Timer(s_screenshotDelay);
                        window.SavePng(screenshot);
                        Console.WriteLine($"Saved {Path.GetFullPath(screenshot)}");
                        acx.Update(app => app.Quit());
                    });
                };
            }
        });
    }
}
