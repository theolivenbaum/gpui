using System.Reflection;
using Gpui.Platform;
using Gpui.Samples.Ui;

namespace Gpui.Samples;

/// <summary>
/// Runs a sample app. Command line:
/// <list type="bullet">
/// <item><c>--screenshot path.png</c>: run on the headless platform, save the window's frame once the app is settled
/// (see <see cref="ScreenshotWhen"/>), and quit.</item>
/// <item><c>--dark</c> / <c>--light</c>: force the appearance (otherwise it follows the system).</item>
/// <item><c>--style macos|windows</c>: the visual style (otherwise the host OS's: Windows 11 on Windows, else macOS).</item>
/// <item><c>--state name</c>: a state the app shows on launch, for screenshots of non-default states; read it from
/// <see cref="State"/>.</item>
/// </list>
/// </summary>
public static class SampleApp
{
    /// <summary>How long after the app is settled the screenshot is taken, so the last frame is presented.</summary>
    private static readonly TimeSpan s_screenshotSettle = TimeSpan.FromMilliseconds(250);
    /// <summary>The longest the screenshot waits for <see cref="ScreenshotWhen"/> conditions.</summary>
    private static readonly TimeSpan s_screenshotTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan s_screenshotPoll = TimeSpan.FromMilliseconds(50);

    private static readonly List<Func<App, bool>> s_settled = [];

    /// <summary>The command line the app was started with.</summary>
    public static IReadOnlyList<string> Args { get; private set; } = [];

    /// <summary>The <c>--state</c> argument, if any.</summary>
    public static string? State { get; private set; }

    /// <summary>Whether this run only takes a screenshot (<c>--screenshot</c>).</summary>
    public static bool IsScreenshot { get; private set; }

    /// <summary>
    /// Delays the <c>--screenshot</c> until <paramref name="settled"/> returns true (polled on the foreground thread),
    /// e.g. until a background scan finished; several conditions must all hold. Gives up after 20 s.
    /// </summary>
    public static void ScreenshotWhen(Func<App, bool> settled) => s_settled.Add(settled);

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

    /// <summary>
    /// Everything a sample needs before it opens a window, also for tests: the fonts (and the Windows font choice), the
    /// shared controls' key bindings, and <see cref="PromptSheet"/> as the in-window prompt.
    /// </summary>
    public static void Install(App cx)
    {
        LoadFonts(cx);
        Theme.ResolveFonts(cx);
        Controls.BindKeys(cx);
        cx.SetPromptBuilder(PromptSheet.Build);
    }

    /// <summary>Applies <c>--dark</c>/<c>--light</c>, <c>--style</c> and <c>--state</c> from <paramref name="args"/>.</summary>
    public static void ApplyThemeArguments(string[] args)
    {
        Args = args;
        if (args.Contains("--dark"))
        {
            Theme.ForcedDark = true;
        }
        else if (args.Contains("--light"))
        {
            Theme.ForcedDark = false;
        }
        if (ArgumentAfter(args, "--style") is { } style && ParseStyle(style) is { } parsed)
        {
            Theme.CurrentStyle = parsed;
        }
        State = ArgumentAfter(args, "--state");
    }

    /// <summary>Parses a <c>--style</c> value: <c>macos</c>/<c>mac</c> or <c>windows</c>/<c>windows11</c>/<c>win</c>/<c>fluent</c>.</summary>
    public static UiStyle? ParseStyle(string value) => value.ToLowerInvariant() switch
    {
        "macos" or "mac" or "osx" => UiStyle.MacOS,
        "windows" or "windows11" or "win" or "win11" or "fluent" => UiStyle.Windows11,
        _ => null,
    };

    /// <summary>The options of <see cref="SampleApp"/> that take a value (skip their values when parsing positional arguments).</summary>
    public static IReadOnlySet<string> OptionsWithValues { get; } = new HashSet<string>(StringComparer.Ordinal) { "--screenshot", "--style", "--state" };

    /// <summary>
    /// The positional arguments (e.g. a file to open): those that aren't <c>--options</c> or the values of
    /// <see cref="OptionsWithValues"/> and of the app's own <paramref name="appOptionsWithValues"/>.
    /// </summary>
    public static List<string> PositionalArguments(IReadOnlyList<string> args, params ReadOnlySpan<string> appOptionsWithValues)
    {
        var positional = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (OptionsWithValues.Contains(arg) || appOptionsWithValues.Contains(arg))
            {
                i++;
            }
            else if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(arg);
            }
        }
        return positional;
    }

    /// <summary>The argument after <paramref name="flag"/>, if present.</summary>
    public static string? ArgumentAfter(IReadOnlyList<string> args, string flag)
    {
        for (int i = 0; i + 1 < args.Count; i++)
        {
            if (args[i] == flag)
            {
                return args[i + 1];
            }
        }
        return null;
    }

    /// <summary>
    /// Window options for a sample window with client-side decorations, so <see cref="WindowChrome"/> draws the frame:
    /// on macOS a transparent titlebar (AppKit keeps its traffic lights, drawn over the app's own titlebar strip); on
    /// Windows the caption buttons are the app's, hit-tested through <see cref="WindowControlArea"/>.
    /// </summary>
    public static WindowOptions WindowOptions(App cx, string title, float width, float height, float minWidth = 480, float minHeight = 320) => new()
    {
        WindowBounds = WindowBounds.Windowed(Bounds<Pixels>.CenteredAt(
            cx.PrimaryDisplay?.VisibleBounds.Center ?? new Point<Pixels>(Px(width / 2), Px(height / 2)),
            new Size<Pixels>(Px(width), Px(height)))),
        Titlebar = Theme.CurrentStyle == UiStyle.Windows11
            ? new TitlebarOptions(title, AppearsTransparent: true)
            : new TitlebarOptions(title, AppearsTransparent: true, TrafficLightPosition: new Point<Pixels>(Px(14), Px(13))),
        WindowDecorations = Gpui.WindowDecorations.Client,
        WindowMinSize = new Size<Pixels>(Px(minWidth), Px(minHeight)),
        AppId = "gpui.samples." + title.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant(),
    };

    /// <summary>Runs the app: <paramref name="launch"/> opens its window(s); <paramref name="args"/> as described above.</summary>
    public static void Run(string[] args, Action<App> launch)
    {
        ApplyThemeArguments(args);
        string? screenshot = ArgumentAfter(args, "--screenshot");
        IsScreenshot = screenshot is not null;
        Application application = Application.Create(screenshot is null ? PlatformKind.Native : PlatformKind.Headless);
        application.Run(cx =>
        {
            Install(cx);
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
                        TimeSpan waited = TimeSpan.Zero;
                        while (waited < s_screenshotTimeout && !acx.Update(app => s_settled.TrueForAll(settled => settled(app))))
                        {
                            await acx.Timer(s_screenshotPoll);
                            waited += s_screenshotPoll;
                        }
                        await acx.Timer(s_screenshotSettle);
                        window.SavePng(screenshot);
                        Console.WriteLine($"Saved {Path.GetFullPath(screenshot)}");
                        acx.Update(app => app.Quit());
                    });
                };
            }
        });
    }
}
