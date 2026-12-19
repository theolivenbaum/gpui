namespace Gpui.Testing;

// Power, thermal and sleep notifications on the test platform (Rust's TestPlatform: idle-sleep prevention counts its
// guards and can be set to fail), plus simulation of the platform's reports.
public sealed partial class TestPlatform
{
    private Action? _thermalStateChanged;
    private Action? _powerModeChanged;
    private Action? _systemSleep;
    private Action? _systemWake;
    private int _idleSleepPreventions;

    public ThermalState ThermalState { get; private set; }

    public PowerMode PowerMode { get; private set; }

    public void OnThermalStateChange(Action callback) => _thermalStateChanged = callback;

    public void OnPowerModeChange(Action callback) => _powerModeChanged = callback;

    public void OnSystemSleep(Action callback) => _systemSleep = callback;

    public void OnSystemWake(Action callback) => _systemWake = callback;

    /// <summary>Idle-sleep preventions held (guards not yet disposed).</summary>
    public int IdleSleepPreventions => Volatile.Read(ref _idleSleepPreventions);

    /// <summary>Makes <see cref="PreventIdleSleep"/> fail, as a platform that refuses would.</summary>
    public bool IdleSleepPreventionFails { get; set; }

    public Task<ActivityGuard> PreventIdleSleep(string reason)
    {
        if (IdleSleepPreventionFails)
        {
            return Task.FromException<ActivityGuard>(new InvalidOperationException($"Idle sleep prevention for \"{reason}\" is set to fail in this test"));
        }
        Interlocked.Increment(ref _idleSleepPreventions);
        return Task.FromResult(new ActivityGuard(() => Interlocked.Decrement(ref _idleSleepPreventions)));
    }

    public void SimulateThermalStateChange(ThermalState state)
    {
        ThermalState = state;
        _thermalStateChanged?.Invoke();
    }

    public void SimulatePowerModeChange(PowerMode mode)
    {
        PowerMode = mode;
        _powerModeChanged?.Invoke();
    }

    public void SimulateSystemSleep() => _systemSleep?.Invoke();

    public void SimulateSystemWake() => _systemWake?.Invoke();
}
