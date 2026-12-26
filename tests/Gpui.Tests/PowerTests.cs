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

/// <summary>Rust's <c>observe_displays</c>: added, removed and changed displays, and windows on changed ones.</summary>
public class DisplayObservationTests
{
    [Fact]
    public void DisplayEventsReportRemovalsThenAdditionsAndChanges()
    {
        var cx = new TestAppContext(0);
        var events = new List<DisplayEvent>();
        using Subscription subscription = cx.Update(app => app.ObserveDisplays((e, _) => events.Add(e)));
        var primary = (TestDisplay)cx.Platform.Displays[0];
        TestWindowHandle<Empty> window = cx.OpenWindow((_, app) => app.New(() => new Empty()));
        int windowDisplayChanges = 0;
        using Subscription windowObserver = cx.Update(app => window.Window.ObserveWindowDisplay((_, _) => windowDisplayChanges++));

        // Nothing changed: nothing is reported.
        cx.Platform.SimulateDisplaysChanged();
        Assert.Empty(events);

        var second = new TestDisplay { Id = new DisplayId(2), Bounds = new(new(1920, 0), new(1280, 1024)) };
        cx.Platform.Displays = [primary, second];
        cx.Platform.SimulateDisplaysChanged();
        Assert.Equal([new DisplayEvent.Added(new DisplayId(2))], events);
        Assert.Equal(0, windowDisplayChanges);

        events.Clear();
        primary.RefreshInterval = TimeSpan.FromSeconds(1 / 60.0);
        second.Bounds = new(new(1920, 0), new(1920, 1200));
        cx.Platform.Displays = [primary];
        cx.Platform.SimulateDisplaysChanged();
        Assert.Equal([new DisplayEvent.Removed(new DisplayId(2)), new DisplayEvent.Changed(new DisplayId(1), DisplayChanges.RefreshInterval)], events);
        // The window is on the changed display.
        Assert.Equal(1, windowDisplayChanges);
    }

    private sealed class Empty : IRender<Empty>
    {
        public IIntoElement Render(Window window, Context<Empty> cx) => Div();
    }
}

/// <summary>Rust's <c>Window::capslock</c>: taken from modifier changes and, on activation, from the platform window.</summary>
public class CapslockTests
{
    private sealed class Empty : IRender<Empty>
    {
        public IIntoElement Render(Window window, Context<Empty> cx) => Div();
    }

    [Fact]
    public void TheWindowFollowsModifierChanges()
    {
        var cx = new TestAppContext(0);
        TestWindowHandle<Empty> window = cx.OpenWindow((_, app) => app.New(() => new Empty()));
        Assert.False(window.Window.Capslock.On);
        cx.Update(_ => window.Window.DispatchEvent(new ModifiersChangedEvent(Modifiers.Shift, new Capslock(true))));
        Assert.True(window.Window.Capslock.On);
        Assert.Equal(Modifiers.Shift, window.Window.Modifiers);
        cx.Update(_ => window.Window.DispatchEvent(new ModifiersChangedEvent(Modifiers.None)));
        Assert.False(window.Window.Capslock.On);
    }
}

/// <summary>Rust's <c>platform_info</c> and <c>path_for_auxiliary_executable</c>.</summary>
public class PlatformInfoTests
{
    [Fact]
    public void PlatformInfoAndAuxiliaryExecutables()
    {
        var cx = new TestAppContext(0);
        PlatformInfo info = cx.Update(app => app.PlatformInfo);
        Assert.Equal(PlatformTarget.Native, info.Target);
        Assert.Equal(OperatingSystem.IsLinux() ? OperatingSystemKind.Linux : info.Os, info.Os);
        string helper = cx.Update(app => app.PathForAuxiliaryExecutable("helper"));
        Assert.Equal(Path.GetDirectoryName(Environment.ProcessPath), Path.GetDirectoryName(helper));
        Assert.Equal(OperatingSystem.IsWindows() ? "helper.exe" : "helper", Path.GetFileName(helper));
        Assert.Throws<ArgumentException>(() => cx.Update(app => app.PathForAuxiliaryExecutable("../escape")));
        Assert.Throws<ArgumentException>(() => cx.Update(app => app.PathForAuxiliaryExecutable("")));
    }
}
