using System.Diagnostics;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>
/// A real XIM server (uim-xim) on a private Xvfb. Rust's X11 client drops its XIM connection when the server goes away
/// and keeps handling keys without it; the port does the same through Xlib's destroy callback, falling back to Xlib's
/// local input method.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class InputMethodServerTests(XvfbFixture fixture) : IClassFixture<XvfbFixture>
{
    private XvfbServer Server => fixture.Server;

    private static bool HasLocale(string name)
    {
        var info = new ProcessStartInfo("locale", "-a") { UseShellExecute = false, RedirectStandardOutput = true };
        using Process? process = Process.Start(info);
        if (process is null)
        {
            return false;
        }
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output.Split('\n').Any(l => l.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static Process? StartUimXim(string display)
    {
        if (XvfbServer.FindOnPath("uim-xim") is not { } path)
        {
            return null;
        }
        var info = new ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.Environment["DISPLAY"] = display;
        // uim-xim only advertises named locales (en_US, ja_JP, ...), so it must run in one.
        info.Environment["LC_ALL"] = "en_US.UTF-8";
        Process process = Process.Start(info)!;
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    [Fact]
    public void TypingSurvivesTheInputMethodServerGoingAway()
    {
        if (Server.Display is null)
        {
            Assert.Skip(Server.UnavailableReason!);
        }
        if (!HasLocale("en_US.utf8"))
        {
            Assert.Skip("The en_US.UTF-8 locale isn't installed (localedef -i en_US -f UTF-8 en_US.UTF-8), and uim-xim needs it.");
        }
        using Process? server = StartUimXim(Server.Display);
        if (server is null)
        {
            Assert.Skip("uim-xim is not installed (apt install uim-xim); skipping the XIM server test.");
        }
        using var x = new XClient(Server.Display);
        X11TestApp.Poll(() => x.AtomProperty(x.Root, "XIM_SERVERS").Length > 0, "uim-xim registered as an XIM server");

        using X11TestApp app = X11TestApp.Start(Server, new X11PlatformOptions { InputMethodModifiers = "@im=uim" });
        Assert.True(app.Invoke(_ => app.Platform.InputMethodIsServer), "the app connects to uim-xim");
        var window = app.OpenWindow(() => new ProbeView());
        app.WaitUntil(a => window.X11(a).IsActive, "the window has keyboard focus");
        var handler = new RecordingInputHandler();
        app.Invoke(a => window.X11(a).SetInputHandler(handler));
        x.MoveTo(200, 150);

        x.Type("ab");
        app.WaitUntil(_ => handler.Text == "ab", "text typed through the server arrives");

        server.Kill();
        server.WaitForExit();
        // Xlib notices when the server's window goes away, or at the latest when a key is forwarded to it (a key
        // typed then may be lost, as in Rust).
        int polls = 0;
        X11TestApp.Poll(() =>
        {
            if (app.Invoke(_ => app.Platform.InputMethodIsServer))
            {
                if (polls++ % 40 == 39)
                {
                    x.Type("z");
                }
                return false;
            }
            return true;
        }, "the app notices the server went away");

        x.Type("cd");
        app.WaitUntil(_ => handler.Text.StartsWith("ab", StringComparison.Ordinal) && handler.Text.EndsWith("cd", StringComparison.Ordinal),
            "text typed after the server went away arrives");
        Assert.False(app.HasExited);
    }
}
