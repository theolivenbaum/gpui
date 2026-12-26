// Shared launcher for the ported examples: compiled into every example project.
using Gpui.Platform;

namespace Gpui.Examples;

/// <summary>
/// Runs an example like Rust's <c>application().run(...)</c>. With <c>--screenshot path.png</c> it runs on
/// the headless platform, saves the first window's frame shortly after it is first presented, and quits.
/// </summary>
internal static class ExampleApp
{
    /// <summary>How long after the first frame the screenshot is taken, so async startup work (focus, measuring) settles.</summary>
    private static readonly TimeSpan s_screenshotDelay = TimeSpan.FromMilliseconds(300);

    public static void Run(string[] args, Action<App> launch)
    {
        string? screenshot = args.SkipWhile(a => a != "--screenshot").Skip(1).FirstOrDefault();
        Application application = Application.Create(screenshot is null ? PlatformKind.Native : PlatformKind.Headless);
        application.Run(cx =>
        {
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

    /// <summary>Bounds of <paramref name="size"/> centered on the primary display (Rust's <c>Bounds::centered(None, size, cx)</c>).</summary>
    public static Bounds<Pixels> Centered(App cx, Size<Pixels> size) =>
        Bounds<Pixels>.CenteredAt(cx.PrimaryDisplay?.VisibleBounds.Center ?? default, size);

    /// <summary>Windowed options centered on the primary display.</summary>
    public static WindowOptions CenteredOptions(App cx, float width, float height) =>
        new() { WindowBounds = WindowBounds.Windowed(Centered(cx, new Size<Pixels>(width, height))) };
}
