using System.Diagnostics;
using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.Tests.Infrastructure;

/// <summary>
/// A private <c>dbus-daemon</c> with a minimal config (no service activation, everything allowed),
/// listening on a socket in a temporary directory. Tests skip when dbus-daemon isn't installed.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class DBusDaemon : IDisposable
{
    private readonly Process? _process;
    private readonly string? _directory;

    private DBusDaemon(Process? process, string? directory, string? address, string? unavailable)
    {
        _process = process;
        _directory = directory;
        Address = address;
        UnavailableReason = unavailable;
    }

    public string? Address { get; }

    public string? UnavailableReason { get; }

    public static DBusDaemon Start()
    {
        string? daemon = XvfbServer.FindOnPath("dbus-daemon");
        if (daemon is null)
        {
            return new DBusDaemon(null, null, null, "dbus-daemon is not installed");
        }
        string directory = Directory.CreateTempSubdirectory("gpui-dbus-").FullName;
        string socket = Path.Combine(directory, "bus");
        string config = Path.Combine(directory, "bus.conf");
        File.WriteAllText(config, $"""
            <!DOCTYPE busconfig PUBLIC "-//freedesktop//DTD D-Bus Bus Configuration 1.0//EN"
             "http://www.freedesktop.org/standards/dbus/1.0/busconfig.dtd">
            <busconfig>
              <type>session</type>
              <listen>unix:path={socket}</listen>
              <auth>EXTERNAL</auth>
              <policy context="default">
                <allow send_destination="*" eavesdrop="true"/>
                <allow eavesdrop="true"/>
                <allow own="*"/>
              </policy>
            </busconfig>
            """);
        var info = new ProcessStartInfo(daemon)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in (string[])["--config-file=" + config, "--nofork", "--print-address=1"])
        {
            info.ArgumentList.Add(arg);
        }
        Process process = Process.Start(info)!;
        // --print-address writes the address once the socket listens.
        Task<string?> read = process.StandardOutput.ReadLineAsync();
        if (!read.Wait(TimeSpan.FromSeconds(10)) || string.IsNullOrEmpty(read.Result))
        {
            process.Kill();
            return new DBusDaemon(process, directory, null, "dbus-daemon did not start: " + process.StandardError.ReadToEnd());
        }
        return new DBusDaemon(process, directory, read.Result!.Trim(), null);
    }

    public string RequireBus()
    {
        Assert.SkipWhen(Address is null, UnavailableReason ?? "no bus");
        return Address!;
    }

    public void Dispose()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill();
                _process.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
        }
        _process?.Dispose();
        if (_directory is not null)
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}

/// <summary>One private bus per test class.</summary>
[SupportedOSPlatform("linux")]
public sealed class DBusDaemonFixture : IDisposable
{
    private readonly Lazy<DBusDaemon> _daemon = new(DBusDaemon.Start);

    public DBusDaemon Daemon => _daemon.Value;

    public void Dispose()
    {
        if (_daemon.IsValueCreated)
        {
            _daemon.Value.Dispose();
        }
    }
}
