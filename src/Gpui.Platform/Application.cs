namespace Gpui.Platform;

/// <summary>Which backend <see cref="Application"/> uses.</summary>
public enum PlatformKind : byte
{
    /// <summary>The native backend for the current OS.</summary>
    Native,
    /// <summary>No display: software-rendered windows in memory.</summary>
    Headless,
}

/// <summary>Which text system <see cref="Application.CreateTextSystem()"/> uses.</summary>
public enum TextSystemKind : byte
{
    /// <summary>The OS's: DirectWrite on Windows, CoreText on macOS and iOS, HarfBuzz.Net on Linux and Android.</summary>
    Native,
    /// <summary>HarfBuzz.Net, the pure C# OpenType text system, on every OS.</summary>
    HarfBuzz,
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
    /// An app with accessibility forcibly disabled (Rust's <c>Application::new_inaccessible</c>): no window offers the
    /// platform an accessibility tree, and the accessibility APIs (<c>Div.Role</c>, …) do nothing.
    /// </summary>
    public static Application CreateInaccessible(IPlatform platform) => new(platform) { _inaccessible = true };

    /// <inheritdoc cref="CreateInaccessible(IPlatform)"/>
    public static Application CreateInaccessible(PlatformKind kind = PlatformKind.Native) => CreateInaccessible(CreatePlatform(kind));

    private bool _inaccessible;

    /// <summary>
    /// The Linux platform that can switch between <paramref name="allowedModes"/> at run time (Rust's
    /// <c>gpui_platform::linux</c>): see <see cref="App.RequestWindowing"/> and <see cref="WithWindowing"/>.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public static Application Linux(WindowingModes allowedModes) => new(new LinuxPlatform(CreateTextSystem(), allowedModes));

    private QuitMode? _quitMode;

    /// <summary>
    /// Sets the windowing mode the app starts in (Rust's <c>with_windowing</c>). Defaults to windowed; on Linux the
    /// default environment is the process's own, and the app starts headless if that names no allowed display server.
    /// Only platforms that can switch modes (<see cref="Linux"/>) use it.
    /// </summary>
    public Application WithWindowing(WindowingRequest request)
    {
        Platform.SetInitialWindowing(request);
        return this;
    }

    /// <summary>Sets when the app quits on its own (Rust's <c>with_quit_mode</c>).</summary>
    public Application WithQuitMode(QuitMode mode)
    {
        _quitMode = mode;
        return this;
    }

    /// <summary>
    /// Picks the backend: Win32 on Windows, AppKit on macOS, UIKit on iOS, the hosting activity's
    /// <see cref="Gpui.Platform.Android.AndroidPlatform"/> on Android (<c>Gpui.Platform.Android.Host.GpuiActivity</c>). On Linux a
    /// <see cref="LinuxPlatform"/> that starts on Wayland when <c>WAYLAND_DISPLAY</c> is set, else X11 when <c>DISPLAY</c> is set,
    /// else headless, and can switch at run time.
    /// <c>GPUI_PLATFORM=wayland|x11</c> allows only that display server; <c>GPUI_PLATFORM=headless</c> or
    /// <c>GPUI_HEADLESS=1</c> forces the headless platform everywhere.
    /// </summary>
    public static IPlatform CreatePlatform(PlatformKind kind = PlatformKind.Native)
    {
        IPlatformTextSystem textSystem = CreateTextSystem();
        string? forced = Environment.GetEnvironmentVariable("GPUI_PLATFORM")?.Trim().ToLowerInvariant();
        if (kind == PlatformKind.Headless || forced == "headless" || Environment.GetEnvironmentVariable("GPUI_HEADLESS") is "1" or "true")
        {
            return new HeadlessPlatform(textSystem);
        }
        // Before Linux: Android is Linux to some runtime checks.
        if (OperatingSystem.IsAndroid())
        {
            return Gpui.Platform.Android.AndroidPlatform.Create(textSystem);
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
        if (OperatingSystem.IsIOS())
        {
            return new Gpui.Platform.iOS.IosPlatform(textSystem);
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

    /// <summary>
    /// The modes <see cref="CreatePlatform"/>'s Linux platform may use for a <c>GPUI_PLATFORM</c> value: every mode
    /// (Rust's <c>WindowingModes::all()</c>) unless <c>wayland</c> or <c>x11</c> forces that display server.
    /// </summary>
    public static WindowingModes LinuxWindowingModes(string? forced) => forced switch
    {
        "wayland" => WindowingModes.Wayland,
        "x11" => WindowingModes.X11,
        _ => WindowingModes.All,
    };

    /// <summary>
    /// Rust's <c>gpui_platform_linux::current_platform</c>: a <see cref="LinuxPlatform"/>, so apps started with
    /// <see cref="Create(PlatformKind)"/> can switch modes at run time (<see cref="App.RequestWindowing"/>). It starts in
    /// the process's environment: Wayland, then X11, else headless (see <see cref="LinuxPlatform"/>).
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static IPlatform CreateLinuxPlatform(IPlatformTextSystem textSystem, string? forced, string? waylandDisplay, string? x11Display) =>
        new LinuxPlatform(textSystem, LinuxWindowingModes(forced));

    /// <summary>
    /// The OS's text system, as in Rust: DirectWrite on Windows, CoreText on macOS and iOS; HarfBuzz.Net (the pure C# OpenType
    /// text system) on Linux, Android (over <c>/system/fonts</c>, configured by <c>fonts.xml</c>) and elsewhere.
    /// <c>GPUI_TEXT_SYSTEM=harfbuzz</c> forces HarfBuzz.Net everywhere, and a native
    /// text system that fails to start falls back to it.
    /// </summary>
    public static IPlatformTextSystem CreateTextSystem() => CreateTextSystem(ChooseTextSystem(Environment.GetEnvironmentVariable("GPUI_TEXT_SYSTEM")));

    /// <summary>Creates <paramref name="kind"/>, or HarfBuzz.Net if it isn't available on this OS or fails to start.</summary>
    public static IPlatformTextSystem CreateTextSystem(TextSystemKind kind)
    {
        try
        {
            switch (kind)
            {
                case TextSystemKind.Native when OperatingSystem.IsWindows():
                    return new Gpui.Platform.Windows.DirectWrite.DirectWriteTextSystem();
                case TextSystemKind.Native when OperatingSystem.IsMacOS() || OperatingSystem.IsIOS():
                    return new Gpui.Platform.Apple.CoreText.CoreTextTextSystem();
                case TextSystemKind.Native or TextSystemKind.HarfBuzz when OperatingSystem.IsAndroid():
                    // HarfBuzz.Net over /system/fonts, configured by fonts.xml.
                    return Gpui.Platform.Android.Fonts.AndroidFonts.CreateTextSystem();
                case TextSystemKind.Native or TextSystemKind.HarfBuzz:
                    break;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"gpui: the native text system failed to start, using HarfBuzz.Net: {e.Message}");
        }
        return new Gpui.Text.OpenTypeTextSystem();
    }

    /// <summary>
    /// The text system for a <c>GPUI_TEXT_SYSTEM</c> value: <c>harfbuzz</c> (or <c>opentype</c>) forces HarfBuzz.Net;
    /// <c>native</c>, unset or anything else is the OS's (HarfBuzz.Net on Linux).
    /// </summary>
    public static TextSystemKind ChooseTextSystem(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "harfbuzz" or "harfbuzz.net" or "opentype" => TextSystemKind.HarfBuzz,
        _ => TextSystemKind.Native,
    };

    /// <summary>
    /// Creates the app, calls <paramref name="onLaunch"/>, and runs the event loop until quit. The app is constructed
    /// here, at launch, from the configuration collected so far (Rust's <c>Application::run</c>).
    /// </summary>
    public void Run(Action<App> onLaunch) => RunEmbedded(onLaunch);

    /// <summary>
    /// Launches the app like <see cref="Run"/> and returns a handle that keeps it alive (Rust's <c>run_embedded</c>). For
    /// platforms whose run loop belongs to someone else, <see cref="IPlatform.Run"/> calls the launch callback and
    /// returns; the embedder re-enters the app through the handle whenever its loop yields. Both share one launch path.
    /// </summary>
    public ApplicationHandle RunEmbedded(Action<App> onLaunch) => ApplicationHandle.Launch(Platform, app =>
    {
        app.AccessibilityForceDisabled = _inaccessible;
        if (_quitMode is { } quitMode)
        {
            app.QuitMode = quitMode;
        }
    }, onLaunch);
}
