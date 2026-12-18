namespace Gpui.Platform;

/// <summary>Which backend <see cref="Application"/> uses.</summary>
public enum PlatformKind : byte
{
    /// <summary>The native backend for the current OS.</summary>
    Native,
    /// <summary>No display: software-rendered windows in memory.</summary>
    Headless,
}

/// <summary>
/// Entry point for GPUI apps, like Rust's <c>gpui_platform::application()</c>:
/// <code>
/// Application.Create().Run(cx =&gt; cx.OpenWindow(new WindowOptions(), (w, cx) =&gt; cx.New(() =&gt; new MyView())));
/// </code>
/// Set <c>GPUI_HEADLESS=1</c> to force the headless platform.
/// </summary>
public sealed class Application
{
    private Application(IPlatform platform) => Platform = platform;

    public IPlatform Platform { get; }

    public static Application Create(PlatformKind kind = PlatformKind.Native) => new(CreatePlatform(kind));

    public static Application Create(IPlatform platform) => new(platform);

    public static IPlatform CreatePlatform(PlatformKind kind = PlatformKind.Native)
    {
        IPlatformTextSystem textSystem = CreateTextSystem();
        if (kind == PlatformKind.Headless || Environment.GetEnvironmentVariable("GPUI_HEADLESS") is "1" or "true")
        {
            return new HeadlessPlatform(textSystem);
        }
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
        {
            // TODO(port): prefer Wayland when WAYLAND_DISPLAY is set and the backend exists.
            if (Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 } && OperatingSystem.IsLinux())
            {
                return new Gpui.Platform.Linux.X11.X11Platform(textSystem);
            }
            return new HeadlessPlatform(textSystem);
        }
        if (OperatingSystem.IsWindows())
        {
            return new Gpui.Platform.Windows.Win32Platform(textSystem);
        }
        if (OperatingSystem.IsMacOS())
        {
            return new Gpui.Platform.MacOS.MacPlatform(textSystem);
        }
        return new HeadlessPlatform(textSystem);
    }

    /// <summary>The pure C# OpenType text system with the OS's fonts. TODO(port): DirectWrite and CoreText.</summary>
    public static IPlatformTextSystem CreateTextSystem() => new Gpui.Text.OpenTypeTextSystem();

    /// <summary>Creates the app, calls <paramref name="onLaunch"/>, and runs the event loop until quit.</summary>
    public void Run(Action<App> onLaunch)
    {
        var app = new App(Platform);
        Platform.Run(() => app.Updating(() => onLaunch(app)));
    }
}
