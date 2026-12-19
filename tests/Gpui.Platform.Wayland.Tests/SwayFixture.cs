using System.Diagnostics;
using System.Runtime.Versioning;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// A private headless Sway (wlroots) for one test class. Weston 13 lacks the protocols these tests
/// need (primary selection, xdg-activation, text-input-v3 with input-method-v2, xdg-decoration,
/// fractional-scale-v1, cursor-shape-v1); Sway has all of them. The headless backend has a seat but no
/// input devices: <see cref="SeatClient"/> adds a virtual keyboard and an input method.
/// Readiness: Sway's config runs <c>exec</c> once the compositor is up, which writes the socket name
/// into a FIFO this fixture reads.
/// </summary>
public class SwayFixture : CompositorFixture
{
    public const int OutputWidth = 640;
    public const int OutputHeight = 480;

    private Process? _process;

    /// <summary>The headless output's scale (fractional scales go through wp_fractional_scale_v1).</summary>
    public virtual string Scale => "1";

    public override string LogPath => Path.Combine(RuntimeDir, "sway.log");

    public override async ValueTask InitializeAsync()
    {
        if (!OperatingSystem.IsLinux())
        {
            SkipReason = "Wayland tests run on Linux only.";
            return;
        }
        if (FindOnPath("sway") is null)
        {
            SkipReason = "sway is not installed (apt-get install sway) — needed for protocols Weston 13 lacks.";
            return;
        }
        await StartAsync();
    }

    [SupportedOSPlatform("linux")]
    private async Task StartAsync()
    {
        RuntimeDir = Directory.CreateTempSubdirectory("gpui-sway-").FullName;
        File.SetUnixFileMode(RuntimeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string fifo = Path.Combine(RuntimeDir, "ready");
        string config = Path.Combine(RuntimeDir, "config");
        await File.WriteAllTextAsync(config, $"""
            output HEADLESS-1 resolution {OutputWidth}x{OutputHeight} position 0 0 scale {Scale}
            xwayland disable
            default_border none
            focus_follows_mouse no
            focus_on_window_activation focus
            for_window [app_id="floating"] floating enable
            exec sh -c 'echo "$WAYLAND_DISPLAY" > "{fifo}"'
            """);
        var mkfifo = Process.Start(new ProcessStartInfo("mkfifo", [fifo]) { UseShellExecute = false })!;
        await mkfifo.WaitForExitAsync();

        var psi = new ProcessStartInfo("sway", ["-c", config, "-d"])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.Environment["XDG_RUNTIME_DIR"] = RuntimeDir;
        psi.Environment["WLR_BACKENDS"] = "headless";
        psi.Environment["WLR_RENDERER"] = "pixman";
        psi.Environment["WLR_LIBINPUT_NO_DEVICES"] = "1";
        psi.Environment.Remove("WAYLAND_DISPLAY");
        psi.Environment.Remove("WAYLAND_SOCKET");
        psi.Environment.Remove("DISPLAY");
        psi.Environment.Remove("SWAYSOCK");
        _process = Process.Start(psi)!;
        var log = new StreamWriter(LogPath) { AutoFlush = true };
        _process.OutputDataReceived += (_, e) => { lock (log) { log.WriteLine(e.Data); } };
        _process.ErrorDataReceived += (_, e) => { lock (log) { log.WriteLine(e.Data); } };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        // Opening a FIFO for reading blocks until the writer opens it, so read on the thread pool.
        Task<string> read = Task.Run(() => File.ReadAllText(fifo).Trim());
        try
        {
            await read.WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch (TimeoutException)
        {
        }
        if (!read.IsCompletedSuccessfully || read.Result.Length == 0)
        {
            SkipReason = $"Sway did not become ready. Log:\n{ReadLog()}";
            if (!read.IsCompleted)
            {
                // Unblock the reader.
                await File.WriteAllTextAsync(fifo, "");
            }
            return;
        }
        SocketPath = Path.Combine(RuntimeDir, read.Result);
    }

    public override ValueTask DisposeAsync()
    {
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(5000);
        }
        _process?.Dispose();
        return base.DisposeAsync();
    }
}

/// <summary>Sway at scale 1.5: wp_fractional_scale_v1 reports 180/120.</summary>
public sealed class FractionalSway : SwayFixture
{
    public override string Scale => "1.5";
}
