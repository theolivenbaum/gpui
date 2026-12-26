using System.Diagnostics;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;

namespace Gpui.Platform.Linux;

/// <summary>
/// The app-level services Rust's <c>LinuxPlatform</c> shares between its X11, Wayland and headless connections:
/// restarting, the app path, credentials (Secret Service) and URL scheme registration (unimplemented, as in Rust).
/// </summary>
[SupportedOSPlatform("linux")]
public static class LinuxAppServices
{
    // Waits for this process to exit, then starts the app. Values are positional parameters, not interpolated.
    internal const string RestartScript = """
        while kill -0 "$0" 2>/dev/null; do
            sleep 0.1
        done

        app_path="$1"
        shift
        "$app_path" "$@"
        """;

    /// <summary>
    /// Starts a shell that relaunches <paramref name="binaryPath"/> (else the running executable) with
    /// <paramref name="arguments"/> once this process exits, then calls <paramref name="quit"/> (Rust's <c>restart</c>).
    /// Failures are logged and leave the app running. Deviation: Rust also moves the shell to its own process group.
    /// </summary>
    public static void Restart(string? binaryPath, IReadOnlyList<string> arguments, Action quit)
    {
        string? appPath = binaryPath ?? Environment.ProcessPath;
        if (appPath is null)
        {
            Trace.TraceError("Failed to get app path");
            return;
        }
        var start = new ProcessStartInfo("/usr/bin/env") { UseShellExecute = false };
        start.ArgumentList.Add("bash");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(RestartScript);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(appPath);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        try
        {
            using Process? process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Trace.TraceError($"failed to spawn restart script: {e.Message}");
            return;
        }
        quit();
    }

    /// <summary>The running executable (Rust's <c>app_path</c> on Linux).</summary>
    public static string AppPath() => Environment.ProcessPath ?? throw new InvalidOperationException("the path of the current executable is unknown");

    /// <summary>The Secret Service on the session bus.</summary>
    public static SecretService Keyring { get; } = new();

    /// <summary>Rust's Linux <c>register_url_scheme</c> is unimplemented and fails.</summary>
    public static Task RegisterUrlScheme(string scheme) => Task.FromException(new NotSupportedException("register_url_scheme unimplemented"));
}
