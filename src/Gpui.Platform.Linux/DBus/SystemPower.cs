using System.Threading.Channels;

namespace Gpui.Platform.Linux.DBus;

/// <summary>
/// System sleep/wake and the power profile, over the system bus as Rust's Linux platform reads them: logind's
/// <c>PrepareForSleep</c> signal (<c>listen_for_system_power_events</c>) and power-profiles-daemon's
/// <c>ActiveProfile</c> (<c>power.rs</c>'s <c>monitor_power_mode</c>).
/// </summary>
public static class SystemPower
{
    public const string LogindService = "org.freedesktop.login1";
    public const string LogindPath = "/org/freedesktop/login1";
    public const string LogindManager = "org.freedesktop.login1.Manager";

    /// <summary>The power-profiles-daemon names, the UPower one (0.20+) first, as Rust's <c>POWER_PROFILES_SERVICES</c>.</summary>
    public static readonly IReadOnlyList<(string Service, string Path)> PowerProfilesServices =
    [
        ("org.freedesktop.UPower.PowerProfiles", "/org/freedesktop/UPower/PowerProfiles"),
        ("net.hadess.PowerProfiles", "/net/hadess/PowerProfiles"),
    ];

    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";

    /// <summary>The system bus address: <c>$DBUS_SYSTEM_BUS_ADDRESS</c>, else the standard socket.</summary>
    public static string SystemBusAddress =>
        Environment.GetEnvironmentVariable("DBUS_SYSTEM_BUS_ADDRESS") is { Length: > 0 } address ? address : "unix:path=/var/run/dbus/system_bus_socket";

    /// <summary>A power-profiles-daemon profile as GPUI's mode (Rust's <c>power_mode</c>).</summary>
    public static PowerMode PowerModeFor(string profile) => profile switch
    {
        "power-saver" => PowerMode.LowPower,
        "balanced" => PowerMode.Balanced,
        "performance" => PowerMode.HighPower,
        _ => PowerMode.Unknown,
    };

    /// <summary>
    /// Calls <paramref name="prepareForSleep"/> (on a reader thread) with logind's <c>PrepareForSleep</c> argument: true
    /// before sleeping, false after waking. Null when the bus can't be reached. Dispose the result to stop.
    /// </summary>
    public static async Task<IAsyncDisposable?> WatchSleepAsync(string address, Action<bool> prepareForSleep)
    {
        DBusConnection bus;
        try
        {
            bus = await DBusConnection.ConnectAsync(address).ConfigureAwait(false);
        }
        catch (Exception e) when (e is DBusException or IOException or System.Net.Sockets.SocketException)
        {
            return null;
        }
        try
        {
            IDisposable subscription = await bus.SubscribeAsync(new DBusSignalMatch(LogindService, LogindPath, LogindManager, "PrepareForSleep"), signal =>
            {
                if (signal.Signature == "b")
                {
                    prepareForSleep((bool)signal.Body[0]);
                }
            }).ConfigureAwait(false);
            return new Watch(bus, subscription, null);
        }
        catch (DBusException)
        {
            await bus.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>
    /// Follows the active power profile (Rust's <c>monitor_power_mode</c>): subscribes to property and owner changes of
    /// both daemon names first, then reads <c>ActiveProfile</c> from the first name that answers, again after each
    /// change, and calls <paramref name="changed"/> (on a pool thread) when the mode differs from the last one reported,
    /// starting with the first read. Null when the bus can't be reached. Dispose the result to stop.
    /// </summary>
    public static async Task<IAsyncDisposable?> MonitorPowerModeAsync(string address, Action<PowerMode> changed)
    {
        DBusConnection bus;
        try
        {
            bus = await DBusConnection.ConnectAsync(address).ConfigureAwait(false);
        }
        catch (Exception e) when (e is DBusException or IOException or System.Net.Sockets.SocketException)
        {
            return null;
        }
        var changes = Channel.CreateUnbounded<bool>(new UnboundedChannelOptions { SingleReader = true });
        var subscriptions = new List<IDisposable>();
        try
        {
            foreach ((string service, string path) in PowerProfilesServices)
            {
                subscriptions.Add(await bus.SubscribeAsync(new DBusSignalMatch(null, path, PropertiesInterface, "PropertiesChanged"),
                    _ => changes.Writer.TryWrite(true)).ConfigureAwait(false));
                subscriptions.Add(await bus.SubscribeAsync(new DBusSignalMatch("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameOwnerChanged", service),
                    _ => changes.Writer.TryWrite(true)).ConfigureAwait(false));
            }
        }
        catch (DBusException)
        {
            foreach (IDisposable subscription in subscriptions)
            {
                subscription.Dispose();
            }
            await bus.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        var stop = new CancellationTokenSource();
        Task loop = Task.Run(async () =>
        {
            PowerMode? previous = null;
            try
            {
                while (true)
                {
                    PowerMode mode = await ReadModeAsync(bus).ConfigureAwait(false);
                    if (previous != mode)
                    {
                        previous = mode;
                        changed(mode);
                    }
                    await changes.Reader.ReadAsync(stop.Token).ConfigureAwait(false);
                    // Coalesce a burst of signals into one read.
                    while (changes.Reader.TryRead(out _))
                    {
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (DBusException)
            {
                // The bus went away: the mode is unknown from now on, as Rust reports when its streams close.
                if (previous is not PowerMode.Unknown)
                {
                    changed(PowerMode.Unknown);
                }
            }
        });
        return new Watch(bus, new Subscriptions(subscriptions), (stop, loop));
    }

    private static async Task<PowerMode> ReadModeAsync(DBusConnection bus)
    {
        foreach ((string service, string path) in PowerProfilesServices)
        {
            try
            {
                DBusMessage reply = await bus.CallAsync(service, path, PropertiesInterface, "Get", "ss", service, "ActiveProfile").ConfigureAwait(false);
                if (reply.Body.Count > 0 && reply.Body[0] is DBusVariant { Innermost: string profile })
                {
                    return PowerModeFor(profile);
                }
            }
            catch (DBusException e) when (e.ErrorName != DBusException.Disconnected)
            {
                // Not running under this name (or no such property): try the next one.
            }
        }
        return PowerMode.Unknown;
    }

    private sealed class Subscriptions(List<IDisposable> all) : IDisposable
    {
        public void Dispose()
        {
            foreach (IDisposable subscription in all)
            {
                subscription.Dispose();
            }
        }
    }

    private sealed class Watch(DBusConnection bus, IDisposable subscription, (CancellationTokenSource Stop, Task Loop)? loop) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            subscription.Dispose();
            if (loop is { } running)
            {
                await running.Stop.CancelAsync().ConfigureAwait(false);
                await running.Loop.ConfigureAwait(false);
                running.Stop.Dispose();
            }
            await bus.DisposeAsync().ConfigureAwait(false);
        }
    }
}
