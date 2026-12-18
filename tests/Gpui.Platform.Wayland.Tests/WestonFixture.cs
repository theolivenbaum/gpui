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
public abstract class WestonFixture : IAsyncLifetime
{
    public const int OutputWidth = 640;
    public const int OutputHeight = 480;

    private Process? _process;
    private Process? _xvfb;

    /// <summary>Set when the compositor can't run here; tests then skip with this message.</summary>
    public string? SkipReason { get; private set; }

    public string RuntimeDir { get; private set; } = "";

    /// <summary>Absolute socket path; libwayland accepts it as a display name.</summary>
    public string SocketPath { get; private set; } = "";

    /// <summary>The Xvfb display Weston's X11 backend runs on, when <see cref="WithSeat"/>.</summary>
    public string? XDisplay { get; private set; }

    /// <summary>
    /// Weston's headless backend has no wl_seat; its X11 backend (nested in Xvfb) has one with a
    /// pointer and keyboard that xdotool can drive.
    /// </summary>
    protected abstract bool WithSeat { get; }

    /// <summary>The headless output's integer scale.</summary>
    public virtual int Scale => 1;

    public string LogPath => Path.Combine(RuntimeDir, "weston.log");

    public async ValueTask InitializeAsync()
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
            $"--socket={socketName}", "--idle-time=0", "--shell=kiosk-shell.so", "--no-config", "--debug",
            "--modules=systemd-notify.so", $"--log={LogPath}",
            .. (Scale != 1 ? (string[])[$"--scale={Scale}"] : []),
        ];
        var psi = new ProcessStartInfo("weston") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        if (WithSeat)
        {
            // Xvfb picks a free display and writes its number to stdout (-displayfd 1) once it accepts clients.
            var xvfb = new ProcessStartInfo("Xvfb") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in (string[])["-displayfd", "1", "-screen", "0", "800x600x24", "-nolisten", "tcp"])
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

    public string ReadLog() => File.Exists(LogPath) ? File.ReadAllText(LogPath) : "(no log)";

    public void SkipIfUnavailable()
    {
        if (SkipReason is not null)
        {
            Assert.Skip(SkipReason);
        }
    }

    /// <summary>Runs a Wayland/X client tool against this compositor and returns its exit code and stdout.</summary>
    public async Task<(int ExitCode, string Output)> RunToolAsync(string tool, IEnumerable<string> args, string? stdin = null, double timeoutSeconds = 10)
    {
        var psi = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = stdin is not null };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
        psi.Environment["XDG_RUNTIME_DIR"] = RuntimeDir;
        psi.Environment["WAYLAND_DISPLAY"] = SocketPath;
        if (XDisplay is not null)
        {
            psi.Environment["DISPLAY"] = XDisplay;
        }
        using Process process = Process.Start(psi)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (stdin is not null)
        {
            await process.StandardInput.WriteAsync(stdin);
            process.StandardInput.Close();
        }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            return (-1, "timeout: " + await stderr);
        }
        string output = await stdout;
        return (process.ExitCode, process.ExitCode == 0 ? output : output + await stderr);
    }

    public static string? FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, name))
            .FirstOrDefault(File.Exists);

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(5000);
        }
        _process?.Dispose();
        if (_xvfb is { HasExited: false })
        {
            _xvfb.Kill();
            _xvfb.WaitForExit(5000);
        }
        _xvfb?.Dispose();
        if (RuntimeDir.Length > 0)
        {
            try
            {
                Directory.Delete(RuntimeDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>Weston's headless backend: outputs and shells, no input devices.</summary>
public sealed class HeadlessWeston : WestonFixture
{
    protected override bool WithSeat => false;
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
