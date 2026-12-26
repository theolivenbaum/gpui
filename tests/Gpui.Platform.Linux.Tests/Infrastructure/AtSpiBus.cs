// Calls here are bounded by the bus's own timeouts; the test token adds nothing.
#pragma warning disable xUnit1051
using System.Diagnostics;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;

namespace Gpui.Platform.Linux.Tests.Infrastructure;

/// <summary>
/// A real AT-SPI2 stack: a private session bus with at-spi2-core's <c>at-spi-bus-launcher</c> on
/// it, which starts the accessibility bus (a second dbus-daemon) and <c>at-spi2-registryd</c> on it,
/// as a desktop session does. Tests skip when at-spi2-core isn't installed.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class AtSpiBus : IDisposable
{
    private readonly DBusDaemon _session;
    private readonly Process? _launcher;
    private readonly string? _runtimeDir;

    private AtSpiBus(DBusDaemon session, Process? launcher, string? runtimeDir, string? accessibilityAddress, string? unavailable)
    {
        _session = session;
        _launcher = launcher;
        _runtimeDir = runtimeDir;
        AccessibilityBusAddress = accessibilityAddress;
        UnavailableReason = unavailable;
    }

    public string? SessionBusAddress => _session.Address;

    public string? AccessibilityBusAddress { get; }

    public string? UnavailableReason { get; }

    public static string? FindLauncher() =>
        LauncherPaths.FirstOrDefault(File.Exists);

    private static readonly string[] LauncherPaths = ["/usr/libexec/at-spi-bus-launcher", "/usr/lib/at-spi2-core/at-spi-bus-launcher", "/usr/lib/at-spi-bus-launcher"];

    public static AtSpiBus Start()
    {
        DBusDaemon session = DBusDaemon.Start();
        string? launcherPath = FindLauncher();
        if (session.Address is null || launcherPath is null)
        {
            return new AtSpiBus(session, null, null, null, session.UnavailableReason ?? "at-spi2-core is not installed (apt install at-spi2-core)");
        }
        // The launcher puts the accessibility bus socket in $XDG_RUNTIME_DIR/at-spi.
        string runtime = Directory.CreateTempSubdirectory("gpui-atspi-").FullName;
        File.SetUnixFileMode(runtime, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var info = new ProcessStartInfo(launcherPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.ArgumentList.Add("--launch-immediately");
        info.Environment["DBUS_SESSION_BUS_ADDRESS"] = session.Address;
        info.Environment["XDG_RUNTIME_DIR"] = runtime;
        info.Environment.Remove("AT_SPI_BUS_ADDRESS");
        // IsEnabled is backed by GSettings (toolkit-accessibility): keep it in memory, so tests neither
        // read the user's setting nor change it.
        info.Environment["GSETTINGS_BACKEND"] = "memory";
        Process launcher = Process.Start(info)!;
        launcher.OutputDataReceived += (_, _) => { };
        launcher.ErrorDataReceived += (_, _) => { };
        launcher.BeginOutputReadLine();
        launcher.BeginErrorReadLine();
        string? address = null;
        string? error = null;
        try
        {
            using DBusConnection bus = DBusConnection.ConnectAsync(session.Address).GetAwaiter().GetResult();
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (address is null)
            {
                try
                {
                    DBusMessage reply = bus.CallAsync("org.a11y.Bus", "/org/a11y/bus", "org.a11y.Bus", "GetAddress").GetAwaiter().GetResult();
                    address = (string)reply.Body[0];
                }
                catch (DBusException) when (DateTime.UtcNow < deadline && !launcher.HasExited)
                {
                    Thread.Sleep(20);
                }
            }
        }
        catch (DBusException e)
        {
            error = "at-spi-bus-launcher did not start: " + e.Message;
        }
        if (address is not null && !WaitForRegistry(address, launcher, out string? registryError))
        {
            error = registryError;
            address = null;
        }
        return new AtSpiBus(session, launcher, runtime, address, error);
    }

    // The launcher hands out the bus address before at-spi2-registryd owns org.a11y.atspi.Registry on it;
    // an app that registers in that gap is never in the desktop's tree.
    private static bool WaitForRegistry(string address, Process launcher, out string? error)
    {
        error = null;
        try
        {
            using DBusConnection bus = DBusConnection.ConnectAsync(address).GetAwaiter().GetResult();
            // Ask the bus to activate the registry instead of waiting for something else to: on some systems
            // (no session manager, no desktop asking for accessibility) nothing else starts it.
            try
            {
                bus.CallAsync("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "StartServiceByName", "su", "org.a11y.atspi.Registry", 0u).GetAwaiter().GetResult();
            }
            catch (DBusException)
            {
                // Not activatable here: fall through and wait, as before.
            }
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (true)
            {
                DBusMessage reply = bus.CallAsync("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameHasOwner", "s", "org.a11y.atspi.Registry").GetAwaiter().GetResult();
                if ((bool)reply.Body[0])
                {
                    return true;
                }
                if (DateTime.UtcNow > deadline || launcher.HasExited)
                {
                    error = "at-spi2-registryd did not start on the accessibility bus";
                    return false;
                }
                Thread.Sleep(20);
            }
        }
        catch (DBusException e)
        {
            error = "the accessibility bus did not answer: " + e.Message;
            return false;
        }
    }

    /// <summary>The session and accessibility bus addresses, skipping the test without them.</summary>
    public (string Session, string Accessibility) Require()
    {
        Assert.SkipWhen(AccessibilityBusAddress is null, UnavailableReason ?? "no accessibility bus");
        return (SessionBusAddress!, AccessibilityBusAddress!);
    }

    /// <summary>Sets <c>org.a11y.Status.IsEnabled</c>, as a desktop's accessibility switch does.</summary>
    public async Task SetEnabledAsync(bool enabled)
    {
        await using DBusConnection bus = await DBusConnection.ConnectAsync(SessionBusAddress!);
        await bus.CallAsync("org.a11y.Bus", "/org/a11y/bus", "org.freedesktop.DBus.Properties", "Set", "ssv", "org.a11y.Status", "IsEnabled", DBusVariant.Bool(enabled));
    }

    public void Dispose()
    {
        if (_launcher is not null)
        {
            // The launcher's accessibility bus and registry are named after our runtime directory.
            KillProcessesMentioning(_runtimeDir!);
            try
            {
                _launcher.Kill(entireProcessTree: true);
                _launcher.WaitForExit(5000);
            }
            catch (InvalidOperationException)
            {
            }
            _launcher.Dispose();
        }
        _session.Dispose();
        if (_runtimeDir is not null)
        {
            try
            {
                Directory.Delete(_runtimeDir, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void KillProcessesMentioning(string text)
    {
        foreach (string dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out int pid))
            {
                continue;
            }
            try
            {
                if (File.ReadAllText(Path.Combine(dir, "cmdline")).Contains(text, StringComparison.Ordinal))
                {
                    using Process process = Process.GetProcessById(pid);
                    process.Kill();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
    }
}

/// <summary>One AT-SPI stack and one Xvfb server per test class.</summary>
[SupportedOSPlatform("linux")]
public sealed class AtSpiFixture : IDisposable
{
    private readonly Lazy<AtSpiBus> _bus = new(AtSpiBus.Start);
    private readonly XvfbFixture _xvfb = new();

    public AtSpiBus Bus => _bus.Value;

    public XvfbServer Server => _xvfb.Server;

    public void Dispose()
    {
        if (_bus.IsValueCreated)
        {
            _bus.Value.Dispose();
        }
        _xvfb.Dispose();
    }
}

/// <summary>An accessible object: the bus name of the application that owns it and its object path.</summary>
public readonly record struct AtSpiRef(string Bus, string Path)
{
    public static AtSpiRef From(object value)
    {
        var fields = (object[])value;
        return new AtSpiRef((string)fields[0], ((DBusObjectPath)fields[1]).Value);
    }

    public bool IsNull => Path == "/org/a11y/atspi/null";
}

/// <summary>
/// A minimal AT-SPI client over our D-Bus connection: what a screen reader asks an application,
/// starting from the registry's desktop.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class AtSpiClient : IAsyncDisposable
{
    public const string Accessible = "org.a11y.atspi.Accessible";

    private AtSpiClient(DBusConnection bus) => Bus = bus;

    public DBusConnection Bus { get; }

    public static AtSpiRef Desktop => new("org.a11y.atspi.Registry", "/org/a11y/atspi/accessible/root");

    public static async Task<AtSpiClient> ConnectAsync(string accessibilityBusAddress) => new(await DBusConnection.ConnectAsync(accessibilityBusAddress));

    private Task<DBusMessage> Call(AtSpiRef target, string iface, string member, string signature = "", params object[] body) =>
        Bus.CallAsync(DBusMessage.MethodCall(target.Bus, target.Path, iface, member, signature, body), TimeSpan.FromSeconds(10));

    /// <summary>Calls any method on an accessible.</summary>
    public Task<DBusMessage> CallAsync(AtSpiRef target, string iface, string member, string signature = "", params object[] body) =>
        Call(target, iface, member, signature, body);

    public async Task<object> PropertyAsync(AtSpiRef target, string iface, string name) =>
        ((DBusVariant)(await Call(target, "org.freedesktop.DBus.Properties", "Get", "ss", iface, name)).Body[0]).Value;

    public async Task<string> NameAsync(AtSpiRef target) => (string)await PropertyAsync(target, Accessible, "Name");

    public async Task<AtSpiRef> ParentAsync(AtSpiRef target) => AtSpiRef.From(await PropertyAsync(target, Accessible, "Parent"));

    public async Task<AtSpiRef[]> ChildrenAsync(AtSpiRef target) =>
        [.. ((object[])(await Call(target, Accessible, "GetChildren")).Body[0]).Select(AtSpiRef.From)];

    public async Task<uint> RoleAsync(AtSpiRef target) => (uint)(await Call(target, Accessible, "GetRole")).Body[0];

    public async Task<string> RoleNameAsync(AtSpiRef target) => (string)(await Call(target, Accessible, "GetRoleName")).Body[0];

    public async Task<string[]> InterfacesAsync(AtSpiRef target) => [.. ((object[])(await Call(target, Accessible, "GetInterfaces")).Body[0]).Cast<string>()];

    /// <summary>The state set as AtspiStateType bit numbers.</summary>
    public async Task<HashSet<int>> StatesAsync(AtSpiRef target)
    {
        object[] words = (object[])(await Call(target, Accessible, "GetState")).Body[0];
        ulong bits = (uint)words[0] | ((ulong)(uint)words[1] << 32);
        return [.. Enumerable.Range(0, 64).Where(bit => (bits & (1UL << bit)) != 0)];
    }

    public async Task<(int X, int Y, int W, int H)> ExtentsAsync(AtSpiRef target, uint coordType)
    {
        object[] rect = (object[])(await Call(target, "org.a11y.atspi.Component", "GetExtents", "u", coordType)).Body[0];
        return ((int)rect[0], (int)rect[1], (int)rect[2], (int)rect[3]);
    }

    public async Task<AtSpiRef> AccessibleAtPointAsync(AtSpiRef target, int x, int y, uint coordType) =>
        AtSpiRef.From((await Call(target, "org.a11y.atspi.Component", "GetAccessibleAtPoint", "iiu", x, y, coordType)).Body[0]);

    public async Task<bool> GrabFocusAsync(AtSpiRef target) => (bool)(await Call(target, "org.a11y.atspi.Component", "GrabFocus")).Body[0];

    public async Task<string[]> ActionNamesAsync(AtSpiRef target) =>
        [.. ((object[])(await Call(target, "org.a11y.atspi.Action", "GetActions")).Body[0]).Select(a => (string)((object[])a)[0])];

    public async Task<bool> DoActionAsync(AtSpiRef target, string name)
    {
        int index = Array.IndexOf(await ActionNamesAsync(target), name);
        Assert.True(index >= 0, $"{target.Path} has no action '{name}'.");
        return (bool)(await Call(target, "org.a11y.atspi.Action", "DoAction", "i", index)).Body[0];
    }

    public async Task<string> TextAsync(AtSpiRef target) => (string)(await Call(target, "org.a11y.atspi.Text", "GetText", "ii", 0, -1)).Body[0];

    /// <summary>Depth-first search below <paramref name="root"/> for an object whose name is <paramref name="name"/>.</summary>
    public async Task<AtSpiRef?> FindByNameAsync(AtSpiRef root, string name)
    {
        foreach (AtSpiRef child in await ChildrenAsync(root))
        {
            if (await NameAsync(child) == name)
            {
                return child;
            }
            if (await FindByNameAsync(child, name) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>The desktop's application owned by <paramref name="busName"/>, waiting for the registry to list it.</summary>
    public async Task<AtSpiRef> WaitForApplicationAsync(string busName)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            foreach (AtSpiRef app in await ChildrenAsync(Desktop))
            {
                if (app.Bus == busName)
                {
                    return app;
                }
            }
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"The registry never listed {busName}.");
            }
            await Task.Delay(10);
        }
    }

    /// <summary>Records the AT-SPI object events signalled on the bus from now on.</summary>
    public async Task<EventLog> RecordEventsAsync() => await EventLog.StartAsync(Bus);

    public ValueTask DisposeAsync() => Bus.DisposeAsync();

    /// <summary>AT-SPI events received: (path, member, detail, detail1, any_data).</summary>
    public sealed class EventLog : IDisposable
    {
        private readonly List<(string Path, string Member, string Detail, int Detail1, object Data)> _events = [];
        private IDisposable? _subscription;

        public static async Task<EventLog> StartAsync(DBusConnection bus)
        {
            var log = new EventLog();
            log._subscription = await bus.SubscribeAsync(new DBusSignalMatch(Interface: "org.a11y.atspi.Event.Object"), message =>
            {
                lock (log._events)
                {
                    log._events.Add((message.Path!, message.Member!, (string)message.Body[0], (int)message.Body[1], ((DBusVariant)message.Body[3]).Value));
                }
            });
            return log;
        }

        public (string Path, string Member, string Detail, int Detail1, object Data)[] Events
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

        public void WaitFor(Func<(string Path, string Member, string Detail, int Detail1, object Data), bool> match, string description) =>
            X11TestApp.Poll(() => Events.Any(match), description);

        public void Dispose() => _subscription?.Dispose();
    }
}
