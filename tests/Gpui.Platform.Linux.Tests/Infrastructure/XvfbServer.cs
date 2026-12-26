using System.Diagnostics;

namespace Gpui.Platform.Linux.Tests.Infrastructure;

/// <summary>
/// A private Xvfb server. Xvfb picks a free display number and reports it on stdout once it accepts
/// connections (<c>-displayfd</c>), so there is no race on display numbers or readiness.
/// </summary>
public sealed class XvfbServer : IDisposable
{
    private readonly Process? _process;

    private XvfbServer(Process? process, string? display, string? unavailableReason)
    {
        _process = process;
        Display = display;
        UnavailableReason = unavailableReason;
    }

    /// <summary>The display name, e.g. ":3", or null if the server couldn't start.</summary>
    public string? Display { get; }

    public string? UnavailableReason { get; }

    public int Width { get; private init; }

    public int Height { get; private init; }

    public static XvfbServer Start(int width = 1024, int height = 768, params string[] extraArgs)
    {
        if (!OperatingSystem.IsLinux())
        {
            return new XvfbServer(null, null, "X11 tests run on Linux only.");
        }
        string? xvfb = FindOnPath("Xvfb");
        if (xvfb is null)
        {
            return new XvfbServer(null, null, "Xvfb is not installed (apt install xvfb); skipping X11 end-to-end tests.");
        }
        var info = new ProcessStartInfo(xvfb)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in (string[])["-displayfd", "1", "-screen", "0", $"{width}x{height}x24", "-nolisten", "tcp", "-noreset", .. extraArgs])
        {
            info.ArgumentList.Add(arg);
        }
        Process process = Process.Start(info) ?? throw new InvalidOperationException("Could not start Xvfb.");
        // Drain stderr so a chatty server never blocks on a full pipe.
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        string? line;
        try
        {
            line = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            line = null;
        }
        if (line is null || !int.TryParse(line.Trim(), out int number))
        {
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
            }
            process.Dispose();
            return new XvfbServer(null, null, "Xvfb did not report a display number.");
        }
        return new XvfbServer(process, ":" + number, null) { Width = width, Height = height };
    }

    public static string? FindOnPath(string name)
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>Skips the calling test if the server isn't running.</summary>
    public string RequireDisplay()
    {
        if (Display is null)
        {
            Assert.Skip(UnavailableReason ?? "Xvfb is unavailable.");
        }
        return Display!;
    }

    /// <summary>Runs an X client tool (xclip, xrandr...) against this display.</summary>
    public ProcessStartInfo Tool(string name, params string[] args)
    {
        string path = FindOnPath(name) ?? throw new InvalidOperationException($"{name} is not installed.");
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.Environment["DISPLAY"] = Display;
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        return info;
    }

    /// <summary>Runs a tool to completion and returns its stdout (throws on a non-zero exit).</summary>
    public string RunTool(string name, params string[] args)
    {
        using Process process = Process.Start(Tool(name, args))!;
        process.StandardInput.Close();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill();
            throw new TimeoutException($"{name} did not exit.");
        }
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{name} {string.Join(' ', args)} exited with {process.ExitCode}: {stderr.Result}");
        }
        return stdout.Result;
    }

    public void Dispose()
    {
        if (_process is { HasExited: false })
        {
            _process.Kill();
            _process.WaitForExit(TimeSpan.FromSeconds(5));
        }
        _process?.Dispose();
    }
}

/// <summary>Class fixture: one Xvfb server per test class.</summary>
public class XvfbFixture : IDisposable
{
    private readonly Lazy<XvfbServer> _server;

    public XvfbFixture() => _server = new Lazy<XvfbServer>(() => XvfbServer.Start(1024, 768, ExtraArgs));

    protected virtual string[] ExtraArgs => [];

    public XvfbServer Server => _server.Value;

    public void Dispose()
    {
        if (_server.IsValueCreated)
        {
            _server.Value.Dispose();
        }
        GC.SuppressFinalize(this);
    }
}
