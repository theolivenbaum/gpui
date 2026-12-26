using System.Diagnostics;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>A private Wayland compositor for one test class (Weston or Sway), and helpers to run clients against it.</summary>
public abstract class CompositorFixture : IAsyncLifetime
{
    /// <summary>Set when the compositor can't run here; tests then skip with this message.</summary>
    public string? SkipReason { get; protected set; }

    public string RuntimeDir { get; protected set; } = "";

    /// <summary>Absolute socket path; libwayland accepts it as a display name.</summary>
    public string SocketPath { get; protected set; } = "";

    /// <summary>The Xvfb display a nested compositor runs on, if any.</summary>
    public string? XDisplay { get; protected set; }

    public abstract string LogPath { get; }

    public abstract ValueTask InitializeAsync();

    public string ReadLog() => File.Exists(LogPath) ? File.ReadAllText(LogPath) : "(no log)";

    public void SkipIfUnavailable()
    {
        if (SkipReason is not null)
        {
            Assert.Skip(SkipReason);
        }
    }

    /// <summary>Called by <c>Connect</c> before a test connects; a fixture may reset the compositor here.</summary>
    public virtual void PrepareForTest()
    {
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

    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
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
