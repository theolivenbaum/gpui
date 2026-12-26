using System.Diagnostics;

namespace Gpui;

/// <summary>
/// The graphical session a platform that can switch windowing modes connects to (Rust's <c>GraphicalEnvironment</c>).
/// On Linux, the display variables; on Windows, the session id; elsewhere nothing yet.
/// </summary>
public sealed record GraphicalEnvironment
{
    /// <summary><c>WAYLAND_DISPLAY</c>: a socket name relative to <see cref="XdgRuntimeDir"/>, or an absolute path.</summary>
    public string? WaylandDisplay { get; init; }

    /// <summary><c>DISPLAY</c>: the X11 display name.</summary>
    public string? X11Display { get; init; }

    /// <summary><c>XDG_RUNTIME_DIR</c>: the directory holding Wayland sockets.</summary>
    public string? XdgRuntimeDir { get; init; }

    /// <summary><c>XDG_CURRENT_DESKTOP</c>, such as <c>ubuntu:GNOME</c>. Only reported; <see cref="ApplyTo"/> leaves it alone.</summary>
    public string? CurrentDesktop { get; init; }

    /// <summary><c>XDG_ACTIVATION_TOKEN</c>: lets the first window take focus on Wayland.</summary>
    public string? ActivationToken { get; init; }

    /// <summary>Windows: the session id (<c>ProcessIdToSessionId</c>); null means this process's own session.</summary>
    public uint? SessionId { get; init; }

    /// <summary>
    /// Reads the display variables from this process's environment (Rust's <c>detect</c>). Whether they name a reachable
    /// display server is only checked when a platform connects. Leaves <see cref="ActivationToken"/> unset.
    /// </summary>
    public static GraphicalEnvironment Detect() => new()
    {
        WaylandDisplay = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
        X11Display = Environment.GetEnvironmentVariable("DISPLAY"),
        XdgRuntimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
        CurrentDesktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"),
    };

    /// <summary>
    /// Sets this environment's display variables on <paramref name="process"/> and removes the ones it doesn't set, so
    /// the program connects to this session rather than the one this process started in (Rust's <c>apply_to</c>).
    /// Leaves <c>XDG_ACTIVATION_TOKEN</c> alone. Does nothing off Linux.
    /// </summary>
    public void ApplyTo(ProcessStartInfo process)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsFreeBSD())
        {
            return;
        }
        foreach ((string name, string? value) in (ReadOnlySpan<(string, string?)>)[("WAYLAND_DISPLAY", WaylandDisplay), ("DISPLAY", X11Display), ("XDG_RUNTIME_DIR", XdgRuntimeDir)])
        {
            if (value is null)
            {
                process.Environment.Remove(name);
            }
            else
            {
                process.Environment[name] = value;
            }
        }
    }

    /// <summary>The session's desktop environment (<see cref="CurrentDesktop"/> when set and not empty).</summary>
    public string? DesktopEnvironment => string.IsNullOrEmpty(CurrentDesktop) ? null : CurrentDesktop;
}

/// <summary>A display mode for <see cref="App.RequestWindowing"/> to switch to (Rust's <c>WindowingRequest</c>).</summary>
public abstract record WindowingRequest
{
    private WindowingRequest()
    {
    }

    /// <summary>No display server: windows lay out and handle input but nothing shows.</summary>
    public sealed record Headless : WindowingRequest;

    /// <summary>Connected to the display server <see cref="Environment"/> names.</summary>
    public sealed record Windowed(GraphicalEnvironment Environment) : WindowingRequest;
}

/// <summary>The windowing modes a Linux platform may start in or switch to (Rust's <c>WindowingModes</c>).</summary>
[Flags]
public enum WindowingModes : byte
{
    None = 0,

    /// <summary>Connected to a Wayland compositor.</summary>
    Wayland = 1 << 0,

    /// <summary>Connected to an X server.</summary>
    X11 = 1 << 1,

    /// <summary>No display server.</summary>
    Headless = 1 << 2,

    All = Wayland | X11 | Headless,
}

public sealed partial class App
{
    /// <summary>
    /// Switches between headless and windowed modes (Rust's <c>request_windowing</c>). On Linux, headless means no
    /// display server and windowed connects to the display server the environment names. The task completes once the
    /// switch is applied; it fails if the platform is already in that mode (switching display servers means going
    /// headless first), doesn't allow the mode or can't switch, if any window is open, or if the display server can't
    /// be reached.
    /// </summary>
    public Task RequestWindowing(WindowingRequest request) =>
        _windows.Count > 0
            ? Task.FromException(new InvalidOperationException("cannot switch windowing modes while windows are open"))
            : PlatformCore.RequestWindowing(request);

    /// <summary>
    /// The environment of the display server the platform is connected to, or null while headless (Rust's
    /// <c>graphical_environment</c>); its activation token is unset. Always null on platforms that can't switch modes.
    /// </summary>
    public GraphicalEnvironment? GraphicalEnvironment => PlatformCore.GraphicalEnvironment;

    /// <summary>On Linux, the kind of display server in use (<c>Wayland</c>, <c>X11</c>, <c>headless</c>); "" elsewhere (Rust's <c>compositor_name</c>).</summary>
    public string CompositorName => PlatformCore.CompositorName;
}
