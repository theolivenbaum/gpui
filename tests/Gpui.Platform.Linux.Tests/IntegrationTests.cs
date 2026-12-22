using System.Runtime.Versioning;
using System.Text;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>Monitors through RandR 1.5, including virtual monitors added with <c>xrandr --setmonitor</c>.</summary>
[SupportedOSPlatform("linux")]
public sealed class DisplayTests(XvfbFixture fixture) : IClassFixture<XvfbFixture>
{
    private XvfbServer Server => fixture.Server;

    [Fact]
    public void ReportsRandRMonitors()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        IPlatformDisplay[] displays = app.Invoke(a => a.Displays.ToArray());
        Assert.NotEmpty(displays);
        Assert.Equal(new Size<Pixels>(1024, 768), app.Invoke(a => a.PrimaryDisplay!.Bounds.Size));

        if (XvfbServer.FindOnPath("xrandr") is null)
        {
            Assert.Skip("xrandr is not installed.");
        }
        try
        {
            Server.RunTool("xrandr", "--setmonitor", "LEFT", "512/135x768/203+0+0", "none");
            Server.RunTool("xrandr", "--setmonitor", "RIGHT", "512/135x768/203+512+0", "none");
        }
        catch (InvalidOperationException e)
        {
            Assert.Skip($"This server doesn't support virtual monitors: {e.Message}");
        }
        try
        {
            app.WaitUntil(a => a.Displays.Any(d => d.Bounds.Origin.X.Value == 512), "the new monitors are listed");
            IPlatformDisplay right = app.Invoke(a => a.Displays.First(d => d.Bounds.Origin.X.Value == 512));
            Assert.Equal(new Bounds<Pixels>(new Point<Pixels>(512, 0), new Size<Pixels>(512, 768)), right.Bounds);
            Assert.Equal("RIGHT", ((X11Display)right).Name);
            Assert.True(app.Invoke(a => a.Displays.Select(d => d.Id).Distinct().Count() == a.Displays.Count));
        }
        finally
        {
            Server.RunTool("xrandr", "--delmonitor", "LEFT");
            Server.RunTool("xrandr", "--delmonitor", "RIGHT");
        }
    }

    [Fact]
    public void NewWindowsOpenOnTheRequestedDisplay()
    {
        if (XvfbServer.FindOnPath("xrandr") is null)
        {
            Assert.Skip("xrandr is not installed.");
        }
        using X11TestApp app = X11TestApp.Start(Server);
        try
        {
            Server.RunTool("xrandr", "--setmonitor", "LEFT", "512/135x768/203+0+0", "none");
            Server.RunTool("xrandr", "--setmonitor", "RIGHT", "512/135x768/203+512+0", "none");
        }
        catch (InvalidOperationException e)
        {
            Assert.Skip($"This server doesn't support virtual monitors: {e.Message}");
        }
        try
        {
            app.WaitUntil(a => a.Displays.Any(d => d.Bounds.Origin.X.Value == 512), "the new monitors are listed");
            IPlatformDisplay right = app.Invoke(a => a.Displays.First(d => d.Bounds.Origin.X.Value == 512));
            // No bounds: the default size is centered on the requested monitor.
            var window = app.OpenWindow(() => new FillView(0x123456), new WindowOptions { DisplayId = right.Id });
            Bounds<Pixels> bounds = app.Invoke(a => window.X11(a).Bounds);
            Assert.Equal(right.Bounds.Center, bounds.Center);
            using var x = new XClient(Server.Display!);
            Assert.Equal(((int)bounds.Origin.X.Value, (int)bounds.Origin.Y.Value), x.RootPosition(window.XWindow));
        }
        finally
        {
            Server.RunTool("xrandr", "--delmonitor", "LEFT");
            Server.RunTool("xrandr", "--delmonitor", "RIGHT");
        }
    }

    [Fact]
    public void DisplayBoundsAreInLogicalPixels()
    {
        using X11TestApp app = X11TestApp.Start(Server, new X11PlatformOptions { ScaleFactor = 2 });
        Assert.Equal(new Size<Pixels>(512, 384), app.Invoke(a => a.PrimaryDisplay!.Bounds.Size));
        Assert.Equal(2f, app.Invoke(a => a.PrimaryDisplay!.ScaleFactor));
    }

    [Fact]
    public void DpiFactorIsQuantizedLikeGtk()
    {
        Assert.Equal(1f, X11Platform.DpiFactor(1920, 1080, 509, 286)); // 96 dpi
        Assert.Equal(2f, X11Platform.DpiFactor(3840, 2160, 509, 286)); // 192 dpi
        Assert.Equal(1.5f, X11Platform.DpiFactor(2880, 1620, 509, 286)); // 144 dpi
    }
}

/// <summary>XDND drops from a drag source written against the protocol spec.</summary>
[SupportedOSPlatform("linux")]
public sealed unsafe class DragAndDropTests(XvfbFixture fixture) : IClassFixture<XvfbFixture>
{
    private XvfbServer Server => fixture.Server;

    [Fact]
    public void DroppingFilesDeliversFileDropEvents()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new ProbeView());
        var drops = new List<FileDropEvent>();
        app.Invoke(a =>
        {
            PlatformWindowCallbacks callbacks = window.X11(a).Callbacks;
            Func<PlatformInput, DispatchEventResult> inner = callbacks.Input!;
            callbacks.Input = input =>
            {
                if (input is FileDropEvent drop)
                {
                    drops.Add(drop);
                }
                return inner(input);
            };
        });

        using var x = new XClient(Server.Display!);
        nint d = x.Display;
        nuint target = window.XWindow;
        nuint source = x.CreateWindow(0, 0, 1, 1, 0, map: false);
        nuint xdndSelection = x.Atom("XdndSelection"), uriList = x.Atom("text/uri-list"), copy = x.Atom("XdndActionCopy");
        Xlib.XSetSelectionOwner(d, xdndSelection, source, 0);
        x.Sync();
        const string uris = "file:///tmp/hello%20world.txt\r\nfile:///home/user/b.png\r\n";

        x.SendClientMessage(target, target, "XdndEnter", 0, (nint)source, 5 << 24, (nint)uriList);
        x.SendClientMessage(target, target, "XdndPosition", 0, (nint)source, 0, (100 << 16) | 120, 0, (nint)copy);
        XEvent status = ServeUntil(x, source, xdndSelection, uris, "XdndStatus");
        Assert.Equal((nint)target, status.Data0);
        Assert.Equal(1, status.Data1 & 1);
        // Keep answering the target's conversion request until it has the paths.
        X11TestApp.Poll(() =>
        {
            ServeUntil(x, source, xdndSelection, uris, null);
            return app.Invoke(_ => drops.Any(e => e.Phase == FileDropPhase.Entered));
        }, "the drop entered with its paths");

        x.SendClientMessage(target, target, "XdndPosition", 0, (nint)source, 0, (150 << 16) | 160, 0, (nint)copy);
        ServeUntil(x, source, xdndSelection, uris, "XdndStatus");
        x.SendClientMessage(target, target, "XdndDrop", 0, (nint)source, 0, 0);
        XEvent finished = ServeUntil(x, source, xdndSelection, uris, "XdndFinished");
        Assert.Equal(1, finished.Data1 & 1);
        Assert.Equal((nint)copy, finished.Data2);

        app.WaitUntil(_ => drops.Any(e => e.Phase == FileDropPhase.Submit), "the drop was submitted");
        FileDropEvent[] events = app.Invoke(_ => drops.ToArray());
        FileDropEvent entered = events.First(e => e.Phase == FileDropPhase.Entered);
        Assert.Equal(["/tmp/hello world.txt", "/home/user/b.png"], entered.Paths);
        Assert.Equal(new Point<Pixels>(100, 120), entered.Position);
        FileDropEvent submit = events.Last();
        Assert.Equal(FileDropPhase.Submit, submit.Phase);
        Assert.Equal(new Point<Pixels>(150, 160), submit.Position);
        Assert.Equal(entered.Paths, submit.Paths);
        x.Destroy(source);
    }

    private sealed class DropTargetView : IRender<DropTargetView>
    {
        public readonly List<string> Dropped = [];

        public IIntoElement Render(Window window, Context<DropTargetView> cx) =>
            Div().SizeFull().Child(Div().Size(Px(200)).OnDrop<ExternalPaths>((paths, _, _) => Dropped.AddRange(paths.Paths)));
    }

    [Fact]
    public void DroppedFilesReachAnElementsDropListener()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new DropTargetView());
        window.WaitForFrameAfter(0);
        using var x = new XClient(Server.Display!);
        nuint target = window.XWindow;
        nuint source = x.CreateWindow(0, 0, 1, 1, 0, map: false);
        nuint xdndSelection = x.Atom("XdndSelection"), uriList = x.Atom("text/uri-list"), copy = x.Atom("XdndActionCopy");
        Xlib.XSetSelectionOwner(x.Display, xdndSelection, source, 0);
        x.Sync();
        const string uris = "file:///tmp/clip.mp4\r\n";
        x.SendClientMessage(target, target, "XdndEnter", 0, (nint)source, 5 << 24, (nint)uriList);
        x.SendClientMessage(target, target, "XdndPosition", 0, (nint)source, 0, (40 << 16) | 50, 0, (nint)copy);
        ServeUntil(x, source, xdndSelection, uris, "XdndStatus");
        X11TestApp.Poll(() =>
        {
            ServeUntil(x, source, xdndSelection, uris, null);
            return app.Invoke(a => a.ActiveDragValue<ExternalPaths>() is not null);
        }, "the drop entered as an ExternalPaths drag");
        x.SendClientMessage(target, target, "XdndDrop", 0, (nint)source, 0, 0);
        ServeUntil(x, source, xdndSelection, uris, "XdndFinished");
        X11TestApp.Poll(() => window.Read(v => v.Dropped.Count) > 0, "the element's drop listener ran");
        Assert.Equal(["/tmp/clip.mp4"], window.Read(v => v.Dropped.ToArray()));
        Assert.False(app.Invoke(a => a.HasActiveDrag));
        x.Destroy(source);
    }

    [Fact]
    public void LeavingCancelsTheDrop()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        var window = app.OpenWindow(() => new ProbeView());
        var phases = new List<FileDropPhase>();
        app.Invoke(a =>
        {
            PlatformWindowCallbacks callbacks = window.X11(a).Callbacks;
            Func<PlatformInput, DispatchEventResult> inner = callbacks.Input!;
            callbacks.Input = input =>
            {
                if (input is FileDropEvent drop)
                {
                    phases.Add(drop.Phase);
                }
                return inner(input);
            };
        });
        using var x = new XClient(Server.Display!);
        nuint target = window.XWindow;
        nuint source = x.CreateWindow(0, 0, 1, 1, 0, map: false);
        x.SendClientMessage(target, target, "XdndEnter", 0, (nint)source, 5 << 24, (nint)x.Atom("text/uri-list"));
        x.SendClientMessage(target, target, "XdndLeave", 0, (nint)source);
        app.WaitUntil(_ => phases.Contains(FileDropPhase.Exited), "the drop exited");
        x.Destroy(source);
    }

    /// <summary>Acts as the drag source: answers selection requests for the URI list until a message of <paramref name="type"/> arrives.</summary>
    private static XEvent ServeUntil(XClient x, nuint source, nuint selection, string uris, string? type)
    {
        nint d = x.Display;
        nuint wanted = type is null ? 0 : x.Atom(type);
        DateTime deadline = DateTime.UtcNow + X11TestApp.DefaultTimeout;
        XEvent evt;
        while (DateTime.UtcNow < deadline)
        {
            while (Xlib.XPending(d) > 0)
            {
                Xlib.XNextEvent(d, &evt);
                if (evt.Type == Xlib.ClientMessage && evt.Window == source && evt.MessageType == wanted)
                {
                    return evt;
                }
                if (evt.Type == Xlib.SelectionRequest && evt.RequestSelection == selection)
                {
                    byte[] data = Encoding.UTF8.GetBytes(uris);
                    fixed (byte* p = data)
                    {
                        Xlib.XChangeProperty(d, evt.RequestRequestor, evt.RequestProperty, evt.RequestTarget, 8, Xlib.PropModeReplace, p, data.Length);
                    }
                    XEvent reply = default;
                    reply.Type = Xlib.SelectionNotify;
                    reply.Window = evt.RequestRequestor;
                    reply.NotifySelection = selection;
                    reply.NotifyTarget = evt.RequestTarget;
                    reply.NotifyProperty = evt.RequestProperty;
                    reply.NotifyTime = evt.RequestTime;
                    Xlib.XSendEvent(d, evt.RequestRequestor, 0, 0, &reply);
                    x.Sync();
                }
            }
            if (type is null)
            {
                return default;
            }
            Thread.Sleep(2);
        }
        throw new TimeoutException($"No {type} arrived.");
    }
}

/// <summary>File dialogs through zenity/kdialog, exercised with stand-in scripts.</summary>
[SupportedOSPlatform("linux")]
public sealed class FileDialogTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gpui-dialogs").FullName;

    private FileDialogTool FakeTool(FileDialogToolKind kind, string output, int exitCode = 0)
    {
        string path = Path.Combine(_dir, kind.ToString());
        File.WriteAllText(path, $"#!/bin/sh\nprintf '%s\\n' \"$@\" > \"{path}.args\"\nprintf '{output}'\nexit {exitCode}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new FileDialogTool(kind, path);
    }

    private string[] Args(FileDialogTool tool) => File.ReadAllLines(tool.Path + ".args");

    [Fact]
    public async Task ZenityOpenMultiple()
    {
        FileDialogTool tool = FakeTool(FileDialogToolKind.Zenity, "/a/one.txt\\n/b/two.txt\\n");
        IReadOnlyList<string>? paths = await LinuxFileDialogs.PromptForPaths(new PathPromptOptions(Multiple: true, Prompt: "Pick"), tool);
        Assert.Equal(["/a/one.txt", "/b/two.txt"], paths);
        string[] args = Args(tool);
        Assert.Contains("--file-selection", args);
        Assert.Contains("--multiple", args);
        Assert.Contains("--title=Pick", args);
    }

    [Fact]
    public async Task CancelReturnsNull()
    {
        FileDialogTool tool = FakeTool(FileDialogToolKind.Zenity, "", exitCode: 1);
        Assert.Null(await LinuxFileDialogs.PromptForPaths(new PathPromptOptions(), tool));
        Assert.Null(await LinuxFileDialogs.PromptForNewPath("/tmp", "x.txt", tool));
    }

    [Fact]
    public async Task KDialogDirectoriesAndSave()
    {
        FileDialogTool tool = FakeTool(FileDialogToolKind.KDialog, "/chosen/dir\\n");
        Assert.Equal(["/chosen/dir"], await LinuxFileDialogs.PromptForPaths(new PathPromptOptions(Files: false, Directories: true), tool));
        Assert.Contains("--getexistingdirectory", Args(tool));
        Assert.Equal("/chosen/dir", await LinuxFileDialogs.PromptForNewPath("/tmp", "new.txt", tool));
        Assert.Equal(["--getsavefilename", "/tmp/new.txt"], Args(tool));
    }

    [Fact]
    public async Task ZenityPromptMapsButtons()
    {
        PromptButton[] answers = [PromptButton.Ok("Save"), "Discard", PromptButton.Cancel()];
        FileDialogTool ok = FakeTool(FileDialogToolKind.Zenity, "");
        Assert.Equal(0, await LinuxFileDialogs.Prompt(ok, PromptLevel.Warning, "Unsaved", "Save first?", answers));
        string[] args = Args(ok);
        Assert.Contains("--question", args);
        Assert.Contains("--ok-label=Save", args);
        Assert.Contains("--cancel-label=Cancel", args);
        Assert.Contains("--extra-button=Discard", args);

        FileDialogTool extra = FakeTool(FileDialogToolKind.Zenity, "Discard\\n", exitCode: 1);
        Assert.Equal(1, await LinuxFileDialogs.Prompt(extra, PromptLevel.Info, "Unsaved", null, answers));
        FileDialogTool closed = FakeTool(FileDialogToolKind.Zenity, "", exitCode: 1);
        Assert.Equal(2, await LinuxFileDialogs.Prompt(closed, PromptLevel.Info, "Unsaved", null, answers));

        FileDialogTool single = FakeTool(FileDialogToolKind.Zenity, "");
        Assert.Equal(0, await LinuxFileDialogs.Prompt(single, PromptLevel.Critical, "Failed", null, [PromptButton.Ok()]));
        Assert.Contains("--error", Args(single));
    }

    [Fact]
    public async Task NoToolMeansNull() => Assert.Null(await LinuxFileDialogs.PromptForPaths(new PathPromptOptions(), null));

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
