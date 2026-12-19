using Gpui.Testing;

namespace Gpui.Tests;

/// <summary>App-level power, thermal and sleep notifications (Rust's <c>power_mode</c>, <c>on_system_sleep</c>, …).</summary>
public class PowerTests
{
    [Fact]
    public void ThePowerModeFollowsThePlatform()
    {
        var cx = new TestAppContext(0);
        Assert.Equal(PowerMode.Unknown, cx.Update(app => app.PowerMode));
        cx.Platform.SimulatePowerModeChange(PowerMode.LowPower);
        Assert.Equal(PowerMode.LowPower, cx.Update(app => app.PowerMode));
        cx.Platform.SimulateThermalStateChange(ThermalState.Serious);
        Assert.Equal(ThermalState.Serious, cx.Update(app => app.ThermalState));
    }

    [Fact]
    public void SleepWakeAndThermalObserversRunUntilTheirSubscriptionIsDropped()
    {
        var cx = new TestAppContext(0);
        var events = new List<string>();
        Subscription sleep = cx.Update(app => app.OnSystemSleep(_ => events.Add("sleep")));
        Subscription wake = cx.Update(app => app.OnSystemWake(_ => events.Add("wake")));
        Subscription thermal = cx.Update(app => app.OnThermalStateChange(a => events.Add("thermal " + a.ThermalState)));
        cx.Platform.SimulateSystemSleep();
        cx.Platform.SimulateSystemWake();
        cx.Platform.SimulateThermalStateChange(ThermalState.Fair);
        Assert.Equal(["sleep", "wake", "thermal Fair"], events);

        sleep.Dispose();
        wake.Dispose();
        thermal.Dispose();
        cx.Platform.SimulateSystemSleep();
        cx.Platform.SimulateSystemWake();
        cx.Platform.SimulateThermalStateChange(ThermalState.Critical);
        Assert.Equal(3, events.Count);
    }

    [Fact]
    public async Task IdleSleepPreventionHoldsUntilTheGuardIsDisposed()
    {
        var cx = new TestAppContext(0);
        ActivityGuard guard = await cx.Update(app => app.PreventIdleSleep("download"));
        Assert.Equal(1, cx.Platform.IdleSleepPreventions);
        guard.Dispose();
        guard.Dispose();
        Assert.Equal(0, cx.Platform.IdleSleepPreventions);
        Assert.True(guard.IsReleased);

        cx.Platform.IdleSleepPreventionFails = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => cx.Update(app => app.PreventIdleSleep("refused")));

        // App Nap is macOS-only: elsewhere the guard does nothing.
        using ActivityGuard nap = cx.Update(app => app.PreventAppNap("render"));
        Assert.False(nap.IsReleased);
    }
}
