// Calls here are bounded by the bus's own timeouts; the test token adds nothing.
#pragma warning disable xUnit1051
using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;
using Gpui.Scheduler;

namespace Gpui.Platform.Linux.Tests;

/// <summary>
/// Sleep/wake from logind, the power profile from power-profiles-daemon (ports of Rust's power.rs tests) and idle-sleep
/// inhibition through the portal, against fake services on a private bus standing in for the system and session buses.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class SystemPowerTests(DBusDaemonFixture fixture) : IClassFixture<DBusDaemonFixture>
{
    private string Bus => fixture.Daemon.RequireBus();

    /// <summary>A power-profiles-daemon under <paramref name="service"/>: answers <c>Properties.Get ActiveProfile</c>.</summary>
    private sealed class FakeProfiles : IAsyncDisposable
    {
        private readonly DBusConnection _bus;
        private readonly string _service, _path;

        private FakeProfiles(DBusConnection bus, string service, string path)
        {
            _bus = bus;
            _service = service;
            _path = path;
        }

        public volatile string Profile = "balanced";

        public static async Task<FakeProfiles> StartAsync(string address, string service, string path, string profile)
        {
            DBusConnection bus = await DBusConnection.ConnectAsync(address);
            var fake = new FakeProfiles(bus, service, path) { Profile = profile };
            bus.MethodCallHandler = fake.HandleAsync;
            Assert.Equal(1u, await bus.RequestNameAsync(service));
            return fake;
        }

        private Task HandleAsync(DBusMessage call) =>
            call is { Interface: "org.freedesktop.DBus.Properties", Member: "Get" } && call.Path == _path && (string)call.Body[1] == "ActiveProfile"
                ? _bus.SendAsync(call.CreateReply("v", DBusVariant.String(Profile)))
                : _bus.SendAsync(call.CreateError(DBusException.UnknownMethod, call.Member));

        /// <summary>Switches the profile and emits <c>PropertiesChanged</c>, as the daemon does.</summary>
        public Task ChangeAsync(string profile)
        {
            Profile = profile;
            return _bus.SendAsync(DBusMessage.Signal(_path, "org.freedesktop.DBus.Properties", "PropertiesChanged", "sa{sv}as",
                _service, new Dictionary<string, DBusVariant> { ["ActiveProfile"] = DBusVariant.String(profile) }, Array.Empty<string>()));
        }

        public ValueTask DisposeAsync() => _bus.DisposeAsync();
    }

    [Theory]
    [InlineData("power-saver", PowerMode.LowPower)]
    [InlineData("balanced", PowerMode.Balanced)]
    [InlineData("performance", PowerMode.HighPower)]
    [InlineData("bogus", PowerMode.Unknown)]
    public void ProfilesMapLikeRust(string profile, PowerMode expected) => Assert.Equal(expected, SystemPower.PowerModeFor(profile));

    [Fact]
    public async Task ThePowerModeIsReadAndFollowedAcrossDaemonNames()
    {
        var seen = new ConcurrentQueue<PowerMode>();
        // The legacy name only: the UPower name isn't running, so the reader falls back to it.
        FakeProfiles legacy = await FakeProfiles.StartAsync(Bus, "net.hadess.PowerProfiles", "/net/hadess/PowerProfiles", "power-saver");
        await using IAsyncDisposable? watch = await SystemPower.MonitorPowerModeAsync(Bus, seen.Enqueue);
        Assert.NotNull(watch);
        X11TestApp.Poll(() => seen.Count == 1, "the initial mode");
        await legacy.ChangeAsync("performance");
        X11TestApp.Poll(() => seen.Count == 2, "the change");
        // The UPower name taking over is an owner change: it's read again, and preferred.
        FakeProfiles upower = await FakeProfiles.StartAsync(Bus, "org.freedesktop.UPower.PowerProfiles", "/org/freedesktop/UPower/PowerProfiles", "balanced");
        X11TestApp.Poll(() => seen.Count == 3, "the new owner's mode");
        // Re-reading an unchanged mode reports nothing; the legacy name's profile no longer counts.
        await upower.ChangeAsync("balanced");
        await legacy.ChangeAsync("power-saver");
        // The UPower name leaving falls back to the legacy one's power-saver; that one leaving makes the mode unknown.
        await upower.DisposeAsync();
        X11TestApp.Poll(() => seen.Count == 4, "the legacy name's mode");
        await legacy.DisposeAsync();
        X11TestApp.Poll(() => seen.Count == 5, "the mode after the daemons left");
        Assert.Equal([PowerMode.LowPower, PowerMode.HighPower, PowerMode.Balanced, PowerMode.LowPower, PowerMode.Unknown], seen);
    }

    [Fact]
    public async Task TheLinuxPlatformReportsSleepWakeAndModeChangesOnTheMainThread()
    {
        await using FakeProfiles profiles = await FakeProfiles.StartAsync(Bus, "org.freedesktop.UPower.PowerProfiles", "/org/freedesktop/UPower/PowerProfiles", "power-saver");
        await using DBusConnection logind = await DBusConnection.ConnectAsync(Bus);
        Assert.Equal(1u, await logind.RequestNameAsync(SystemPower.LogindService));
        using var linux = new LinuxPlatform(new Gpui.Text.OpenTypeTextSystem(), WindowingModes.All, Bus, Bus);
        var dispatcher = (MainThreadDispatcher)linux.Dispatcher;
        var events = new List<string>();
        linux.OnSystemSleep(() => events.Add("sleep"));
        linux.OnSystemWake(() => events.Add("wake"));
        linux.OnPowerModeChange(() => events.Add("mode " + linux.PowerMode));
        Pump(dispatcher, () => events.Contains("mode LowPower"));

        await profiles.ChangeAsync("performance");
        Pump(dispatcher, () => events.Contains("mode HighPower"));
        await logind.SendAsync(DBusMessage.Signal(SystemPower.LogindPath, SystemPower.LogindManager, "PrepareForSleep", "b", true));
        await logind.SendAsync(DBusMessage.Signal(SystemPower.LogindPath, SystemPower.LogindManager, "PrepareForSleep", "b", false));
        Pump(dispatcher, () => events.Contains("wake"));
        Assert.Equal(["mode LowPower", "mode HighPower", "sleep", "wake"], events);
        Assert.Equal(PowerMode.HighPower, linux.PowerMode);
    }

    [Fact]
    public async Task IdleSleepIsInhibitedThroughThePortalUntilTheGuardIsDisposed()
    {
        await using FakePortal portal = await FakePortal.StartAsync(Bus);
        using var linux = new LinuxPlatform(new Gpui.Text.OpenTypeTextSystem(), WindowingModes.All, Bus, Bus);
        ActivityGuard guard = await linux.PreventIdleSleep("building");
        DBusMessage call = portal.WaitForCall("Inhibit");
        Assert.Equal(("", XdgDesktopPortal.InhibitSuspend), ((string)call.Body[0], (uint)call.Body[1]));
        Assert.Equal("building", ((DBusVariant)((Dictionary<object, object>)call.Body[2])["reason"]).Value);
        Assert.DoesNotContain(portal.Calls, c => c.Member == "Close");
        guard.Dispose();
        DBusMessage close = portal.WaitForCall("Close");
        Assert.StartsWith("/org/freedesktop/portal/desktop/request/", close.Path);

        portal.Respond = _ => (2, []);
        await Assert.ThrowsAsync<InvalidOperationException>(() => linux.PreventIdleSleep("refused"));
    }

    private static void Pump(MainThreadDispatcher dispatcher, Func<bool> done)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            dispatcher.DrainMainThreadQueue(TimeSpan.FromMilliseconds(50));
            dispatcher.WaitForWork(TimeSpan.FromMilliseconds(20));
        }
    }
}
