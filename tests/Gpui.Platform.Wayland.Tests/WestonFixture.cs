using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// A private Weston compositor for one test class: its own XDG_RUNTIME_DIR (mode 700) and socket,
/// kiosk shell (toplevels fill the output), pixman renderer and the debug extension for
/// screenshots. Readiness comes from Weston's systemd-notify module, not from sleeping.
/// </summary>
public abstract class WestonFixture : CompositorFixture
{

    public const int OutputWidth = 640;
    public const int OutputHeight = 480;

    private Process? _process;
    private Process? _xvfb;


    /// <summary>
    /// Weston's headless backend has no wl_seat; its X11 backend (nested in Xvfb) has one with a
    /// pointer and keyboard that xdotool can drive.
    /// </summary>
    protected abstract bool WithSeat { get; }

    /// <summary>The Xvfb keymap's xkb variant (Weston's X11 backend uses the X server's keymap), or null for the default.</summary>
    protected virtual string? XkbVariant => null;

    /// <summary>The shell module: kiosk (toplevels fill the output) unless a fixture needs floating windows.</summary>
    protected virtual string Shell => "kiosk-shell.so";

    /// <summary>The headless output's integer scale.</summary>
    public virtual int Scale => 1;

    public override string LogPath => Path.Combine(RuntimeDir, "weston.log");

    private string? _lastTest;

    /// <summary>
    /// Without a seat, Weston 13's kiosk shell keeps a dangling pointer to the active surface tree
    /// after that window is destroyed (<c>desktop_surface_removed</c> only resets it through the
    /// seat's focus), and the next window's first commit can crash the compositor. Seatless
    /// fixtures therefore start a fresh Weston for each test after the first.
    /// </summary>
    public override void PrepareForTest()
    {
        string? test = TestContext.Current.Test?.UniqueID;
        if (WithSeat || !OperatingSystem.IsLinux() || test == _lastTest)
        {
            return;
        }
        if (_lastTest is not null)
        {
            StopWeston();
            StartAsync().GetAwaiter().GetResult();
            SkipIfUnavailable();
        }
        _lastTest = test;
    }

    private void StopWeston()
    {
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(5000);
        }
        _process?.Dispose();
        _process = null;
    }

    public override async ValueTask InitializeAsync()
    {
        if (!OperatingSystem.IsLinux())
        {
            SkipReason = "Wayland tests run on Linux only.";
            return;
        }
        if (FindOnPath("weston") is null)
        {
            SkipReason = "weston is not installed.";
            return;
        }
        if (WithSeat && FindOnPath("Xvfb") is null)
        {
            SkipReason = "Xvfb is not installed (needed for a Weston seat).";
            return;
        }
        await StartAsync();
    }

    [SupportedOSPlatform("linux")]
    private async Task StartAsync()
    {
        RuntimeDir = Directory.CreateTempSubdirectory("gpui-wl-").FullName;
        File.SetUnixFileMode(RuntimeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string socketName = "wl-" + Guid.NewGuid().ToString("N")[..12];
        SocketPath = Path.Combine(RuntimeDir, socketName);
        string notifyPath = Path.Combine(RuntimeDir, "notify.sock");

        using var notify = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
        notify.Bind(new UnixDomainSocketEndPoint(notifyPath));

        string[] westonArgs =
        [
            WithSeat ? "--backend=x11-backend.so" : "--backend=headless-backend.so",
            "--renderer=pixman", $"--width={OutputWidth}", $"--height={OutputHeight}",
            $"--socket={socketName}", "--idle-time=0", $"--shell={Shell}",
            "--no-config", "--debug",
            "--modules=systemd-notify.so", $"--log={LogPath}",
            .. (Scale != 1 ? (string[])[$"--scale={Scale}"] : []),
        ];
        var psi = new ProcessStartInfo("weston") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        if (WithSeat)
        {
            // Xvfb picks a free display and writes its number to stdout (-displayfd 1) once it accepts clients.
            var xvfb = new ProcessStartInfo("Xvfb") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            // -noreset: an X server resets (and forgets setxkbmap's keymap) when its last client leaves.
            foreach (string arg in (string[])["-displayfd", "1", "-noreset", "-screen", "0", "800x600x24", "-nolisten", "tcp"])
            {
                xvfb.ArgumentList.Add(arg);
            }
            _xvfb = Process.Start(xvfb)!;
            _xvfb.ErrorDataReceived += (_, _) => { };
            _xvfb.BeginErrorReadLine();
            using var xcts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string? number;
            try
            {
                number = await _xvfb.StandardOutput.ReadLineAsync(xcts.Token);
            }
            catch (OperationCanceledException)
            {
                number = null;
            }
            if (string.IsNullOrWhiteSpace(number))
            {
                SkipReason = "Xvfb did not start.";
                return;
            }
            XDisplay = ":" + number.Trim();
            if (XkbVariant is { } variant)
            {
                if (FindOnPath("setxkbmap") is null)
                {
                    SkipReason = "setxkbmap is not installed.";
                    return;
                }
                var (exit, output) = await RunToolAsync("setxkbmap", ["-display", XDisplay, "-layout", "us", "-variant", variant]);
                if (exit != 0)
                {
                    SkipReason = "setxkbmap failed: " + output;
                    return;
                }
            }
            psi.Environment["DISPLAY"] = XDisplay;
        }
        foreach (string arg in westonArgs)
        {
            psi.ArgumentList.Add(arg);
        }
        psi.Environment["XDG_RUNTIME_DIR"] = RuntimeDir;
        psi.Environment["NOTIFY_SOCKET"] = notifyPath;

        psi.Environment.Remove("WAYLAND_DISPLAY");
        psi.Environment.Remove("WAYLAND_SOCKET");
        _process = Process.Start(psi)!;
        _process.OutputDataReceived += (_, _) => { };
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var buffer = new byte[256];
        try
        {
            while (true)
            {
                int n = await notify.ReceiveAsync(buffer, SocketFlags.None, cts.Token);
                if (Encoding.ASCII.GetString(buffer, 0, n).Contains("READY=1", StringComparison.Ordinal))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            SkipReason = $"Weston did not become ready. Log:\n{ReadLog()}";
            return;
        }
    }

    public override ValueTask DisposeAsync()
    {
        StopWeston();
        if (_xvfb is { HasExited: false })
        {
            _xvfb.Kill();
            _xvfb.WaitForExit(5000);
        }
        _xvfb?.Dispose();
        return base.DisposeAsync();
    }
}

/// <summary>Weston's headless backend: outputs and shells, no input devices.</summary>
public sealed class HeadlessWeston : WestonFixture
{
    protected override bool WithSeat => false;
}

/// <summary>
/// Weston's desktop shell on the headless backend: floating toplevels that can be maximized, and (like
/// every Weston 13 shell) no xdg-decoration, so windows draw client-side decorations.
/// </summary>
public sealed class DesktopWeston : WestonFixture
{
    protected override bool WithSeat => false;

    protected override string Shell => "desktop-shell.so";
}

/// <summary>The desktop shell with a seat (X11 backend in Xvfb): interactive moves and resizes driven by xdotool.</summary>
public sealed class DesktopSeatWeston : WestonFixture
{
    protected override bool WithSeat => true;

    protected override string Shell => "desktop-shell.so";
}

/// <summary>A headless output at scale 2, for HiDPI buffers.</summary>
public sealed class HiDpiWeston : WestonFixture
{
    protected override bool WithSeat => false;

    public override int Scale => 2;
}

/// <summary>Weston's X11 backend inside Xvfb: a real wl_seat driven with xdotool.</summary>
public sealed class SeatWeston : WestonFixture
{
    protected override bool WithSeat => true;
}

/// <summary>A seat whose keymap is US international (dead keys on ' ` ^ ~ "), set on the Xvfb server Weston nests in.</summary>
public sealed class DeadKeySeatWeston : WestonFixture
{
    protected override bool WithSeat => true;

    protected override string? XkbVariant => "intl";
}
