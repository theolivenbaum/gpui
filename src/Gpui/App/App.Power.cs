namespace Gpui;

/// <summary>Power, thermal and sleep notifications (Rust's <c>App::power_mode</c>, <c>on_system_sleep</c>, …).</summary>
public sealed partial class App
{
    private readonly List<(ulong Id, Action<App> Callback)> _thermalStateObservers = [];
    private readonly List<(ulong Id, Action<App> Callback)> _systemSleepObservers = [];
    private readonly List<(ulong Id, Action<App> Callback)> _systemWakeObservers = [];

    private readonly List<(ulong Id, Action<DisplayEvent, App> Callback)> _displayObservers = [];
    private Dictionary<DisplayId, (Bounds<Pixels> Bounds, TimeSpan? RefreshInterval)> _displays = [];

    private void InitPower()
    {
        _displays = ReadDisplays();
        PlatformCore.OnDisplaysChanged(() => Updating(DisplaysChanged));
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

    /// <summary>
    /// Calls <paramref name="callback"/> when a display is connected, disconnected, or its bounds or refresh interval
    /// change (Rust's <c>observe_displays</c>). Windows on a changed display also notify their display observers.
    /// </summary>
    public Subscription ObserveDisplays(Action<DisplayEvent, App> callback)
    {
        ulong id = _nextSettingsObserverId++;
        _displayObservers.Add((id, callback));
        return new Subscription(() => _displayObservers.RemoveAll(o => o.Id == id));
    }

    private Dictionary<DisplayId, (Bounds<Pixels> Bounds, TimeSpan? RefreshInterval)> ReadDisplays()
    {
        var displays = new Dictionary<DisplayId, (Bounds<Pixels>, TimeSpan?)>();
        foreach (IPlatformDisplay display in PlatformCore.Displays)
        {
            displays[display.Id] = (display.Bounds, display.RefreshInterval);
        }
        return displays;
    }

    /// <summary>The events that turn one snapshot of the displays into the next (Rust's <c>display_events</c>): removals first.</summary>
    internal static List<DisplayEvent> DisplayEvents(
        IReadOnlyDictionary<DisplayId, (Bounds<Pixels> Bounds, TimeSpan? RefreshInterval)> previous,
        IReadOnlyDictionary<DisplayId, (Bounds<Pixels> Bounds, TimeSpan? RefreshInterval)> current)
    {
        var events = new List<DisplayEvent>();
        foreach (DisplayId id in previous.Keys)
        {
            if (!current.ContainsKey(id))
            {
                events.Add(new DisplayEvent.Removed(id));
            }
        }
        foreach ((DisplayId id, (Bounds<Pixels> bounds, TimeSpan? refresh)) in current)
        {
            if (!previous.TryGetValue(id, out (Bounds<Pixels> Bounds, TimeSpan? RefreshInterval) before))
            {
                events.Add(new DisplayEvent.Added(id));
                continue;
            }
            DisplayChanges changes = (bounds != before.Bounds ? DisplayChanges.Bounds : DisplayChanges.None)
                | (refresh != before.RefreshInterval ? DisplayChanges.RefreshInterval : DisplayChanges.None);
            if (changes != DisplayChanges.None)
            {
                events.Add(new DisplayEvent.Changed(id, changes));
            }
        }
        return events;
    }

    /// <summary>Reads the displays again at launch: some platforms only connect to their display server in <c>Run</c>.</summary>
    internal void RefreshDisplays() => DisplaysChanged();

    private void DisplaysChanged()
    {
        Dictionary<DisplayId, (Bounds<Pixels> Bounds, TimeSpan? RefreshInterval)> current = ReadDisplays();
        List<DisplayEvent> events = DisplayEvents(_displays, current);
        _displays = current;
        foreach (DisplayEvent displayEvent in events)
        {
            if (displayEvent is not DisplayEvent.Changed changed)
            {
                continue;
            }
            foreach (Window window in Windows.ToArray())
            {
                if (window.Display?.Id == changed.Id)
                {
                    window.NotifyDisplayObservers();
                }
            }
        }
        foreach (DisplayEvent displayEvent in events)
        {
            foreach ((_, Action<DisplayEvent, App> callback) in _displayObservers.ToArray())
            {
                callback(displayEvent, this);
            }
        }
    }

    /// <summary>The host operating system and application target the platform reports (Rust's <c>platform_info</c>).</summary>
    public PlatformInfo PlatformInfo => PlatformCore.PlatformInfo;

    /// <summary>A helper executable beside the running one, not checked for existence (Rust's <c>path_for_auxiliary_executable</c>).</summary>
    public string PathForAuxiliaryExecutable(string name) => PlatformCore.PathForAuxiliaryExecutable(name);

    /// <summary>Prevents App Nap-style throttling while the guard is held; doesn't prevent idle sleep (Rust's <c>prevent_app_nap</c>).</summary>
    public ActivityGuard PreventAppNap(string reason) => PlatformCore.PreventAppNap(reason);

    /// <summary>Prevents idle sleep while the guard is held (Rust's <c>prevent_idle_sleep</c>); fails where the platform can't.</summary>
    public Task<ActivityGuard> PreventIdleSleep(string reason) => PlatformCore.PreventIdleSleep(reason);
}
