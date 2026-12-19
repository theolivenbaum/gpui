namespace Gpui.Platform;

/// <summary>Which backend <see cref="Application"/> uses.</summary>
public enum PlatformKind : byte
{
    /// <summary>The native backend for the current OS.</summary>
    Native,
    /// <summary>No display: software-rendered windows in memory.</summary>
    Headless,
}

/// <summary>The Linux display backends.</summary>
public enum LinuxBackend : byte
{
    Wayland,
    X11,
    Headless,
}

/// <summary>
/// Entry point for GPUI apps, like Rust's <c>gpui_platform::application()</c>:
/// <code>
/// Application.Create().Run(cx =&gt; cx.OpenWindow(new WindowOptions(), (w, cx) =&gt; cx.New(() =&gt; new MyView())));
/// </code>
/// Set <c>GPUI_HEADLESS=1</c> to force the headless platform, or <c>GPUI_PLATFORM=wayland|x11|headless</c> on Linux.
/// </summary>
public sealed class Application
{
    private Application(IPlatform platform) => Platform = platform;

    public IPlatform Platform { get; }

    public static Application Create(PlatformKind kind = PlatformKind.Native) => new(CreatePlatform(kind));

    public static Application Create(IPlatform platform) => new(platform);

    /// <summary>
    /// Picks the backend. On Linux: Wayland when <c>WAYLAND_DISPLAY</c> is set, else X11 when
    /// <c>DISPLAY</c> is set, else headless. <c>GPUI_PLATFORM=wayland|x11|headless</c> forces one;
    /// <c>GPUI_HEADLESS=1</c> still forces headless everywhere.
    /// </summary>
    public static IPlatform CreatePlatform(PlatformKind kind = PlatformKind.Native)
    {
        IPlatformTextSystem textSystem = CreateTextSystem();
        string? forced = Environment.GetEnvironmentVariable("GPUI_PLATFORM")?.Trim().ToLowerInvariant();
        if (kind == PlatformKind.Headless || forced == "headless" || Environment.GetEnvironmentVariable("GPUI_HEADLESS") is "1" or "true")
        {
            return new HeadlessPlatform(textSystem);
        }
        if (OperatingSystem.IsLinux())
        {
            return CreateLinuxPlatform(textSystem, forced, Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"), Environment.GetEnvironmentVariable("DISPLAY"));
        }
        if (OperatingSystem.IsFreeBSD())
        {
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

    /// <summary>Which Linux backend to use for the given <c>GPUI_PLATFORM</c>, <c>WAYLAND_DISPLAY</c> and <c>DISPLAY</c>.</summary>
    public static LinuxBackend ChooseLinuxBackend(string? forced, string? waylandDisplay, string? x11Display) => forced switch
    {
        "wayland" => LinuxBackend.Wayland,
        "x11" => LinuxBackend.X11,
        "headless" => LinuxBackend.Headless,
        _ when !string.IsNullOrEmpty(waylandDisplay) => LinuxBackend.Wayland,
        _ when !string.IsNullOrEmpty(x11Display) => LinuxBackend.X11,
        _ => LinuxBackend.Headless,
    };

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static IPlatform CreateLinuxPlatform(IPlatformTextSystem textSystem, string? forced, string? waylandDisplay, string? x11Display)
    {
        LinuxBackend backend = ChooseLinuxBackend(forced, waylandDisplay, x11Display);
        switch (backend)
        {
            case LinuxBackend.Wayland:
                try
                {
                    return new Gpui.Platform.Linux.Wayland.WaylandPlatform(textSystem);
                }
                catch (InvalidOperationException) when (forced != "wayland" && !string.IsNullOrEmpty(x11Display))
                {
                    // The compositor is unreachable or unsuitable; fall back to XWayland/X11.
                    return new Gpui.Platform.Linux.X11.X11Platform(textSystem);
                }
            case LinuxBackend.X11:
                return new Gpui.Platform.Linux.X11.X11Platform(textSystem);
            case LinuxBackend.Headless:
                return new HeadlessPlatform(textSystem);
        }
        throw new InvalidOperationException($"Unknown backend {backend}.");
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
