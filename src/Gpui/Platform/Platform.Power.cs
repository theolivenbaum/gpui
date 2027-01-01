namespace Gpui;

/// <summary>The operating system's power mode (Rust's <c>PowerMode</c>).</summary>
public enum PowerMode : byte
{
    /// <summary>The platform can't tell, or can't tell the active mode from other non-low-power modes.</summary>
    Unknown,

    /// <summary>The system prioritizes reducing energy use.</summary>
    LowPower,

    /// <summary>The system balances energy use and performance.</summary>
    Balanced,

    /// <summary>The system prioritizes performance over energy use.</summary>
    HighPower,
}

/// <summary>The system's thermal state (Rust's <c>ThermalState</c>).</summary>
public enum ThermalState : byte
{
    /// <summary>No thermal constraints.</summary>
    Nominal,

    /// <summary>Slightly constrained: reduce discretionary work.</summary>
    Fair,

    /// <summary>Moderately constrained: reduce CPU/GPU intensive work.</summary>
    Serious,

    /// <summary>Critically constrained: minimize all resource usage.</summary>
    Critical,
}

/// <summary>
/// Holds a platform activity (idle-sleep prevention, App Nap prevention) until disposed (Rust's <c>ActivityGuard</c>,
/// released on drop). Disposing twice releases once.
/// </summary>
public sealed class ActivityGuard(Action release) : IDisposable
{
    private Action? _release = release;

    /// <summary>A guard for platforms without the activity.</summary>
    public static ActivityGuard Noop() => new(static () => { });

    /// <summary>Whether the guard was released.</summary>
    public bool IsReleased => Volatile.Read(ref _release) is null;

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}

/// <summary>The display properties a <see cref="DisplayEvent"/> reports as changed (Rust's <c>DisplayChanges</c>).</summary>
[Flags]
public enum DisplayChanges : byte
{
    None = 0,

    /// <summary><see cref="IPlatformDisplay.Bounds"/> changed.</summary>
    Bounds = 1 << 0,

    /// <summary><see cref="IPlatformDisplay.RefreshInterval"/> changed.</summary>
    RefreshInterval = 1 << 1,
}

/// <summary>What changed among the connected displays (Rust's <c>DisplayEvent</c>).</summary>
public abstract record DisplayEvent
{
    private DisplayEvent()
    {
    }

    /// <summary>A display was connected.</summary>
    public sealed record Added(DisplayId Id) : DisplayEvent;

    /// <summary>A display was disconnected; the platform moves its windows elsewhere.</summary>
    public sealed record Removed(DisplayId Id) : DisplayEvent;

    /// <summary>A connected display's properties changed.</summary>
    public sealed record Changed(DisplayId Id, DisplayChanges Changes) : DisplayEvent;
}

/// <summary>The host operating system (Rust's <c>OperatingSystem</c>).</summary>
public enum OperatingSystemKind : byte
{
    Mac,
    Windows,
    Linux,
    FreeBsd,
    Ios,
    Android,
    Unknown,
}

/// <summary>How the application is delivered (Rust's <c>PlatformTarget</c>).</summary>
public enum PlatformTarget : byte
{
    /// <summary>A native application, including headless execution.</summary>
    Native,

    /// <summary>An application running in a browser.</summary>
    Web,
}

/// <summary>The host operating system and the kind of application (Rust's <c>PlatformInfo</c>).</summary>
public readonly record struct PlatformInfo(OperatingSystemKind Os, PlatformTarget Target)
{
    public bool IsMac => Os == OperatingSystemKind.Mac;

    /// <summary>This process's operating system, natively.</summary>
    public static PlatformInfo Current => new(
        System.OperatingSystem.IsMacOS() ? OperatingSystemKind.Mac
        : System.OperatingSystem.IsWindows() ? OperatingSystemKind.Windows
        : System.OperatingSystem.IsLinux() ? OperatingSystemKind.Linux
        : System.OperatingSystem.IsFreeBSD() ? OperatingSystemKind.FreeBsd
        : System.OperatingSystem.IsIOS() ? OperatingSystemKind.Ios
        : System.OperatingSystem.IsAndroid() ? OperatingSystemKind.Android
        : OperatingSystemKind.Unknown,
        PlatformTarget.Native);
}

// Power, thermal and sleep notifications from platform.rs's `Platform` trait, with Rust's defaults.
public partial interface IPlatform
{
    /// <summary>The host operating system and application target (Rust's <c>platform_info</c>).</summary>
    PlatformInfo PlatformInfo => PlatformInfo.Current;

    /// <summary>
    /// A helper executable beside the running one, not checked for existence (Rust's
    /// <c>path_for_auxiliary_executable</c> on Linux/Windows: <c>sibling_executable</c>; Windows adds <c>.exe</c>).
    /// Throws for a name that isn't a bare file name.
    /// </summary>
    string PathForAuxiliaryExecutable(string name)
    {
        if (name.Length == 0 || Path.GetFileName(name) != name || name.Contains('\0', StringComparison.Ordinal)
            || (System.OperatingSystem.IsWindows() && name.Contains(':', StringComparison.Ordinal)))
        {
            throw new ArgumentException($"expected an executable filename, got \"{name}\"", nameof(name));
        }
        string directory = Path.GetDirectoryName(Environment.ProcessPath) ?? System.AppContext.BaseDirectory;
        if (System.OperatingSystem.IsWindows() && !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name += ".exe";
        }
        return Path.Combine(directory, name);
    }

    /// <summary>
    /// The platform's gesture recognition services (Rust's <c>gestures</c>); null means GPUI's default tuning and its
    /// portable recognizers for everything.
    /// </summary>
    IPlatformGestures? Gestures => null;

    /// <summary>Registers the callback invoked when displays may have been connected, removed or changed (Rust's <c>on_displays_changed</c>).</summary>
    void OnDisplaysChanged(Action callback)
    {
    }

    /// <summary>The system's thermal state; <see cref="Gpui.ThermalState.Nominal"/> where unavailable (Rust's <c>thermal_state</c>).</summary>
    ThermalState ThermalState => ThermalState.Nominal;

    /// <summary>Registers the callback invoked when the thermal state changes (Rust's <c>on_thermal_state_change</c>).</summary>
    void OnThermalStateChange(Action callback)
    {
    }

    /// <summary>The operating system's power mode; <see cref="Gpui.PowerMode.Unknown"/> where it can't tell (Rust's <c>power_mode</c>).</summary>
    PowerMode PowerMode => PowerMode.Unknown;

    /// <summary>Registers the callback invoked when <see cref="PowerMode"/> changes (Rust's <c>on_power_mode_change</c>).</summary>
    void OnPowerModeChange(Action callback)
    {
    }

    /// <summary>Registers the callback invoked when the system is about to sleep (Rust's <c>on_system_sleep</c>).</summary>
    void OnSystemSleep(Action callback)
    {
    }

    /// <summary>Registers the callback invoked when the system resumes from sleep (Rust's <c>on_system_wake</c>).</summary>
    void OnSystemWake(Action callback)
    {
    }

    /// <summary>Prevents App Nap-style throttling without inhibiting idle sleep (Rust's <c>prevent_app_nap</c>; macOS only).</summary>
    ActivityGuard PreventAppNap(string reason) => ActivityGuard.Noop();

    /// <summary>
    /// Prevents idle sleep until the guard is disposed (Rust's <c>prevent_idle_sleep</c>). Fails where the platform
    /// can't (the default).
    /// </summary>
    Task<ActivityGuard> PreventIdleSleep(string reason) =>
        Task.FromException<ActivityGuard>(new NotSupportedException($"Idle sleep prevention for \"{reason}\" is not supported on this platform."));
}
