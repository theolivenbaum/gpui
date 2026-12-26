using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>ICCCM selection features beyond plain conversions: MULTIPLE and the clipboard manager handover.</summary>
[SupportedOSPlatform("linux")]
public sealed unsafe class ClipboardProtocolTests(XvfbFixture fixture) : IClassFixture<XvfbFixture>
{
    private XvfbServer Server => fixture.Server;

    private static XEvent WaitForEvent(XClient x, int type, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        XEvent evt;
        while (DateTime.UtcNow < deadline)
        {
            while (Xlib.XPending(x.Display) > 0)
            {
                Xlib.XNextEvent(x.Display, &evt);
                if (evt.Type == type)
                {
                    return evt;
                }
            }
            var pollFd = new LibC.PollFd { Fd = Xlib.XConnectionNumber(x.Display), Events = LibC.POLLIN };
            LibC.poll(&pollFd, 1, 20);
        }
        throw new TimeoutException($"No event of type {type} arrived.");
    }

    private static void SetAtoms(XClient x, nuint window, string property, string type, nuint[] values)
    {
        fixed (nuint* p = values)
        {
            Xlib.XChangeProperty(x.Display, window, x.Atom(property), x.Atom(type), 32, Xlib.PropModeReplace, (byte*)p, values.Length);
        }
        x.Sync();
    }

    [Fact]
    public void MultipleConvertsEachPairAndMarksFailures()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        app.Invoke(a => a.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("multi ✓")));
        using var x = new XClient(Server.Display!);
        nuint window = x.CreateWindow(0, 0, 1, 1, 0, map: false);
        nuint[] pairs = [x.Atom("UTF8_STRING"), x.Atom("P_TEXT"), x.Atom("TARGETS"), x.Atom("P_TARGETS"), x.Atom("image/png"), x.Atom("P_IMAGE")];
        SetAtoms(x, window, "P_PAIRS", "ATOM_PAIR", pairs);
        Xlib.XConvertSelection(x.Display, x.Atom("CLIPBOARD"), x.Atom("MULTIPLE"), x.Atom("P_PAIRS"), window, Xlib.CurrentTime);
        x.Sync();
        XEvent notify = WaitForEvent(x, Xlib.SelectionNotify, TimeSpan.FromSeconds(5));
        Assert.Equal(x.Atom("P_PAIRS"), notify.NotifyProperty);
        Assert.Equal("multi ✓", x.StringProperty(window, "P_TEXT"));
        Assert.Contains(x.Atom("UTF8_STRING"), x.AtomProperty(window, "P_TARGETS"));
        Assert.Null(x.Property(window, "P_IMAGE", out _, out _));
        byte[] written = x.Property(window, "P_PAIRS", out nuint type, out _)!;
        Assert.Equal(x.Atom("ATOM_PAIR"), type);
        nuint[] result = MemoryMarshal.Cast<byte, nuint>(written).ToArray();
        Assert.Equal([pairs[0], pairs[1], pairs[2], pairs[3], 0, pairs[5]], result);
        x.Destroy(window);
    }

    [Fact]
    public void TargetsAdvertiseMultipleAndSaveTargets()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        app.Invoke(a => a.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("t")));
        using var x = new XClient(Server.Display!);
        nuint window = x.CreateWindow(0, 0, 1, 1, 0, map: false);
        Xlib.XConvertSelection(x.Display, x.Atom("CLIPBOARD"), x.Atom("TARGETS"), x.Atom("P_T"), window, Xlib.CurrentTime);
        x.Sync();
        WaitForEvent(x, Xlib.SelectionNotify, TimeSpan.FromSeconds(5));
        nuint[] targets = x.AtomProperty(window, "P_T");
        Assert.Contains(x.Atom("MULTIPLE"), targets);
        Assert.Contains(x.Atom("SAVE_TARGETS"), targets);
        x.Destroy(window);
    }

    /// <summary>A clipboard manager like xfce4-clipman's: on SAVE_TARGETS it copies UTF8_STRING, then reports back.</summary>
    private sealed class FakeClipboardManager : IDisposable
    {
        private readonly XClient _x;
        private readonly Thread _thread;
        private readonly nuint _window;
        private volatile bool _stop;

        public FakeClipboardManager(XvfbServer server)
        {
            _x = new XClient(server.Display!);
            _window = _x.CreateWindow(0, 0, 1, 1, 0, map: false);
            Xlib.XSetSelectionOwner(_x.Display, _x.Atom("CLIPBOARD_MANAGER"), _window, Xlib.CurrentTime);
            _x.Sync();
            _thread = new Thread(Run) { IsBackground = true, Name = "Fake clipboard manager" };
            _thread.Start();
        }

        public string? Saved { get; private set; }

        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private void Run()
        {
            try
            {
                XEvent request = default;
                while (!_stop)
                {
                    try
                    {
                        request = WaitForEvent(_x, Xlib.SelectionRequest, TimeSpan.FromMilliseconds(200));
                        break;
                    }
                    catch (TimeoutException)
                    {
                    }
                }
                if (_stop || request.RequestTarget != _x.Atom("SAVE_TARGETS"))
                {
                    return;
                }
                Xlib.XConvertSelection(_x.Display, _x.Atom("CLIPBOARD"), _x.Atom("UTF8_STRING"), _x.Atom("MGR_DATA"), _window, Xlib.CurrentTime);
                _x.Sync();
                XEvent data = WaitForEvent(_x, Xlib.SelectionNotify, TimeSpan.FromSeconds(5));
                if (data.NotifyProperty != 0)
                {
                    Saved = _x.StringProperty(_window, "MGR_DATA");
                }
                XEvent reply = default;
                reply.Type = Xlib.SelectionNotify;
                reply.SendEvent = 1;
                reply.Window = request.RequestRequestor;
                reply.NotifySelection = request.RequestSelection;
                reply.NotifyTarget = request.RequestTarget;
                reply.NotifyProperty = request.RequestProperty;
                reply.NotifyTime = request.RequestTime;
                Xlib.XSendEvent(_x.Display, request.RequestRequestor, 0, 0, &reply);
                _x.Sync();
                Done.TrySetResult();
            }
            catch (Exception e)
            {
                Done.TrySetException(e);
            }
        }

        public void Dispose()
        {
            _stop = true;
            _thread.Join(TimeSpan.FromSeconds(10));
            Xlib.XSetSelectionOwner(_x.Display, _x.Atom("CLIPBOARD_MANAGER"), 0, Xlib.CurrentTime);
            _x.Destroy(_window);
            _x.Dispose();
        }
    }

    [Fact]
    public async Task ExitHandsTheClipboardToTheClipboardManager()
    {
        Server.RequireDisplay();
        TimeSpan previous = X11Clipboard.HandoverTimeout;
        // Rust waits 100 ms; give the in-test manager (a thread in a busy test run) longer.
        X11Clipboard.HandoverTimeout = TimeSpan.FromSeconds(5);
        try
        {
            using var manager = new FakeClipboardManager(Server);
            X11TestApp app = X11TestApp.Start(Server);
            app.Invoke(a => a.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("keep me ✓")));
            app.Dispose();
            await manager.Done.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal("keep me ✓", manager.Saved);
        }
        finally
        {
            X11Clipboard.HandoverTimeout = previous;
        }
    }

    [Fact]
    public void ExitDoesNotWaitWithoutAManagerOrWithoutOwnership()
    {
        using X11TestApp app = X11TestApp.Start(Server);
        app.Invoke(a => a.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("x")));
        Assert.False(app.Invoke(_ => app.Platform.Clipboard.HandOverToClipboardManager()));
    }

    /// <summary>A selection owner offering several image representations, as browsers and image editors do.</summary>
    private sealed class FakeImageOwner : IDisposable
    {
        private readonly XClient _x;
        private readonly Thread _thread;
        private readonly nuint _window;
        private readonly (string Mime, byte[] Bytes)[] _images;
        private volatile bool _stop;

        public FakeImageOwner(XvfbServer server, params (string Mime, byte[] Bytes)[] images)
        {
            _images = images;
            _x = new XClient(server.Display!);
            _window = _x.CreateWindow(0, 0, 1, 1, 0, map: false);
            Xlib.XSetSelectionOwner(_x.Display, _x.Atom("CLIPBOARD"), _window, Xlib.CurrentTime);
            _x.Sync();
            _thread = new Thread(Run) { IsBackground = true, Name = "Fake image owner" };
            _thread.Start();
        }

        /// <summary>The targets requested, in order.</summary>
        public List<string> Requests { get; } = [];

        private void Run()
        {
            while (!_stop)
            {
                XEvent request;
                try
                {
                    request = WaitForEvent(_x, Xlib.SelectionRequest, TimeSpan.FromMilliseconds(100));
                }
                catch (TimeoutException)
                {
                    continue;
                }
                string target = _x.AtomName(request.RequestTarget) ?? "";
                lock (Requests)
                {
                    Requests.Add(target);
                }
                nuint property = request.RequestProperty;
                if (target == "TARGETS")
                {
                    nuint[] targets = [_x.Atom("TARGETS"), .. _images.Select(i => _x.Atom(i.Mime))];
                    fixed (nuint* p = targets)
                    {
                        Xlib.XChangeProperty(_x.Display, request.RequestRequestor, property, Xlib.XA_ATOM, 32, Xlib.PropModeReplace, (byte*)p, targets.Length);
                    }
                }
                else if (_images.FirstOrDefault(i => i.Mime == target) is { Bytes: { } bytes })
                {
                    fixed (byte* p = bytes)
                    {
                        Xlib.XChangeProperty(_x.Display, request.RequestRequestor, property, request.RequestTarget, 8, Xlib.PropModeReplace, p, bytes.Length);
                    }
                }
                else
                {
                    property = 0;
                }
                XEvent reply = default;
                reply.Type = Xlib.SelectionNotify;
                reply.SendEvent = 1;
                reply.Window = request.RequestRequestor;
                reply.NotifySelection = request.RequestSelection;
                reply.NotifyTarget = request.RequestTarget;
                reply.NotifyProperty = property;
                reply.NotifyTime = request.RequestTime;
                Xlib.XSendEvent(_x.Display, request.RequestRequestor, 0, 0, &reply);
                _x.Sync();
            }
        }

        public void Dispose()
        {
            _stop = true;
            _thread.Join(TimeSpan.FromSeconds(10));
            _x.Destroy(_window);
            _x.Dispose();
        }
    }

    // Rust's advertised_images/read_representations: offered image types (any concrete image/* name) are ranked by the
    // app's ClipboardImagePreferences, and an empty representation falls back to the next.
    [Fact]
    public void ImageReadsFollowTheClipboardImagePreferences()
    {
        Server.RequireDisplay();
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3];
        byte[] jxl = [0xFF, 0x0A, 7, 8, 9];
        using X11TestApp app = X11TestApp.Start(Server);
        using (new FakeImageOwner(Server, ("image/png", png), ("image/jxl", jxl)))
        {
            Image? image = app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard))?.Image;
            Assert.Equal(ImageFormat.Png, image?.Format);
            Assert.Equal(png, image?.Bytes);

            ImageFormat jxlFormat = ImageFormat.FromMimeType("image/jxl")!.Value;
            app.Invoke(a => a.SetClipboardImagePreferences(new ClipboardImagePreferences([jxlFormat])));
            image = app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard))?.Image;
            Assert.Equal(jxlFormat, image?.Format);
            Assert.Equal(jxl, image?.Bytes);
        }
        using (FakeImageOwner owner = new(Server, ("image/png", png), ("image/jxl", [])))
        {
            // The preferred representation arrives empty: the next one is read.
            Image? image = app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard))?.Image;
            Assert.Equal(ImageFormat.Png, image?.Format);
            Assert.Equal(png, image?.Bytes);
            lock (owner.Requests)
            {
                Assert.Equal(["TARGETS", "image/jxl", "image/png"], owner.Requests);
            }
        }
    }
}
