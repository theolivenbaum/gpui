namespace Gpui;

/// <summary>Power, thermal and sleep notifications (Rust's <c>App::power_mode</c>, <c>on_system_sleep</c>, …).</summary>
public sealed partial class App
{
    private readonly List<(ulong Id, Action<App> Callback)> _thermalStateObservers = [];
    private readonly List<(ulong Id, Action<App> Callback)> _systemSleepObservers = [];
    private readonly List<(ulong Id, Action<App> Callback)> _systemWakeObservers = [];

    private void InitPower()
    {
        PowerMode = PlatformCore.PowerMode;
        PlatformCore.OnThermalStateChange(() => NotifySettingsObservers(_thermalStateObservers, refresh: false));
        PlatformCore.OnSystemSleep(() => NotifySettingsObservers(_systemSleepObservers, refresh: false));
        PlatformCore.OnSystemWake(() => NotifySettingsObservers(_systemWakeObservers, refresh: false));
        PlatformCore.OnPowerModeChange(() => PowerMode = PlatformCore.PowerMode);
    }

    /// <summary>The operating system's power mode as of the platform's last report (Rust's <c>power_mode</c>).</summary>
    public PowerMode PowerMode { get; private set; }

    /// <summary>The system's thermal state (Rust's <c>thermal_state</c>).</summary>
    public ThermalState ThermalState => PlatformCore.ThermalState;

    /// <summary>Calls <paramref name="callback"/> when the thermal state changes (Rust's <c>on_thermal_state_change</c>).</summary>
    public Subscription OnThermalStateChange(Action<App> callback) => AddSettingsObserver(_thermalStateObservers, callback);

    /// <summary>
    /// Calls <paramref name="callback"/> when the system is about to sleep (Rust's <c>on_system_sleep</c>). The platform
    /// gives the process little time, so record state or cancel work rather than start it; the callback may only run
    /// after the system resumes, though always before the matching <see cref="OnSystemWake"/>.
    /// </summary>
    public Subscription OnSystemSleep(Action<App> callback) => AddSettingsObserver(_systemSleepObservers, callback);

    /// <summary>Calls <paramref name="callback"/> when the system wakes from sleep (Rust's <c>on_system_wake</c>).</summary>
    public Subscription OnSystemWake(Action<App> callback) => AddSettingsObserver(_systemWakeObservers, callback);

    /// <summary>Prevents App Nap-style throttling while the guard is held; doesn't prevent idle sleep (Rust's <c>prevent_app_nap</c>).</summary>
    public ActivityGuard PreventAppNap(string reason) => PlatformCore.PreventAppNap(reason);

    /// <summary>Prevents idle sleep while the guard is held (Rust's <c>prevent_idle_sleep</c>); fails where the platform can't.</summary>
    public Task<ActivityGuard> PreventIdleSleep(string reason) => PlatformCore.PreventIdleSleep(reason);
}
