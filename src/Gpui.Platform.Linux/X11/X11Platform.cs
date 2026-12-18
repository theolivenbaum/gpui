using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Gpui.Scheduler;

namespace Gpui.Platform.Linux.X11;

/// <summary>
/// The X11 platform: one Xlib connection serviced by an event loop on the main thread that also
/// drains GPUI's main-thread queue. Other threads wake the loop through an eventfd.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed unsafe class X11Platform : IPlatform, IDisposable
{
    private readonly MainThreadDispatcher _dispatcher = new();
    private readonly Dictionary<nuint, X11Window> _windows = [];
    private readonly int _wakeFd;
    private readonly Dictionary<CursorStyle, nuint> _cursors = [];
    private ClipboardItem? _clipboard;
    private bool _quit;

    public X11Platform(IPlatformTextSystem textSystem)
    {
        TextSystem = textSystem;
        // SAFETY: a null name opens $DISPLAY; the result is checked before use.
        Display = Xlib.XOpenDisplay(null);
        if (Display == 0)
        {
            throw new InvalidOperationException("Could not open the X display. Is DISPLAY set?");
        }
        Screen = Xlib.XDefaultScreen(Display);
        Root = Xlib.XRootWindow(Display, Screen);
        WmProtocols = Atom("WM_PROTOCOLS");
        WmDeleteWindow = Atom("WM_DELETE_WINDOW");
        NetWmName = Atom("_NET_WM_NAME");
        Utf8String = Atom("UTF8_STRING");
        ScaleFactor = ReadScaleFactor();
        _wakeFd = LibC.eventfd(0, LibC.EFD_NONBLOCK | LibC.EFD_CLOEXEC);
        _dispatcher.Wake += WakeLoop;
        Displays = [new X11Display(this)];
    }

    internal nint Display { get; }
    internal int Screen { get; }
    internal nuint Root { get; }
    internal nuint WmProtocols { get; }
    internal nuint WmDeleteWindow { get; }
    internal nuint NetWmName { get; }
    internal nuint Utf8String { get; }
    internal float ScaleFactor { get; }

    public IDispatcher Dispatcher => _dispatcher;

    public IPlatformTextSystem TextSystem { get; }

    public IReadOnlyList<IPlatformDisplay> Displays { get; }

    public IPlatformDisplay? PrimaryDisplay => Displays[0];

    public WindowAppearance WindowAppearance => WindowAppearance.Light;

    internal nuint Atom(string name)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            // SAFETY: p is a NUL-terminated buffer that lives for the call.
            return Xlib.XInternAtom(Display, p, 0);
        }
    }

    private float ReadScaleFactor()
    {
        if (float.TryParse(Environment.GetEnvironmentVariable("GPUI_SCALE_FACTOR"), System.Globalization.CultureInfo.InvariantCulture, out float forced) && forced > 0)
        {
            return forced;
        }
        // SAFETY: Xlib owns the returned string; it may be null when no resources are set.
        nint resources = Xlib.XResourceManagerString(Display);
        string? text = resources == 0 ? null : Marshal.PtrToStringUTF8(resources);
        if (text is null)
        {
            return 1f;
        }
        foreach (string line in text.Split('\n'))
        {
            if (line.StartsWith("Xft.dpi:", StringComparison.Ordinal) &&
                float.TryParse(line["Xft.dpi:".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture, out float dpi) && dpi > 0)
            {
                return dpi / 96f;
            }
        }
        return 1f;
    }

    private void WakeLoop()
    {
        ulong one = 1;
        // SAFETY: writes 8 bytes from a stack value to our eventfd.
        LibC.write(_wakeFd, &one, sizeof(ulong));
    }

    public void Run(Action onFinishLaunching)
    {
        onFinishLaunching();
        var fds = stackalloc LibC.PollFd[2];
        fds[0] = new LibC.PollFd { Fd = Xlib.XConnectionNumber(Display), Events = LibC.POLLIN };
        fds[1] = new LibC.PollFd { Fd = _wakeFd, Events = LibC.POLLIN };
        XEvent evt;
        while (!_quit)
        {
            while (Xlib.XPending(Display) > 0)
            {
                // SAFETY: evt is a 192-byte stack buffer matching XEvent.
                Xlib.XNextEvent(Display, &evt);
                HandleEvent(evt);
            }
            _dispatcher.DrainMainThreadQueue(TimeSpan.FromMilliseconds(10));

            bool framePending = false;
            foreach (X11Window window in _windows.Values.ToArray())
            {
                framePending |= window.PresentIfRequested();
            }
            Xlib.XFlush(Display);
            if (_quit)
            {
                break;
            }
            if (Xlib.XPending(Display) > 0 || _dispatcher.HasMainThreadWork)
            {
                continue;
            }
            // Frames are paced at roughly 60 Hz; otherwise sleep until X or GPUI has work.
            LibC.poll(fds, 2, framePending ? 16 : -1);
            if ((fds[1].Revents & LibC.POLLIN) != 0)
            {
                ulong value;
                LibC.read(_wakeFd, &value, sizeof(ulong));
            }
        }
    }

    private void HandleEvent(in XEvent evt)
    {
        nuint id = evt.Type == Xlib.ConfigureNotify ? evt.ConfigureWindow : evt.Window;
        if (_windows.TryGetValue(id, out X11Window? window))
        {
            window.HandleEvent(evt);
        }
    }

    public void Quit()
    {
        _quit = true;
        WakeLoop();
    }

    public void Activate(bool ignoringOtherApps)
    {
    }

    public IPlatformWindow OpenWindow(WindowId id, WindowParams options)
    {
        var window = new X11Window(this, options);
        _windows.Add(window.XWindow, window);
        return window;
    }

    internal void ForgetWindow(X11Window window) => _windows.Remove(window.XWindow);

    internal nuint Cursor(CursorStyle style)
    {
        if (!_cursors.TryGetValue(style, out nuint cursor))
        {
            uint shape = style switch
            {
                CursorStyle.Arrow => 68,
                CursorStyle.IBeam or CursorStyle.IBeamCursorForVerticalLayout => 152,
                CursorStyle.PointingHand or CursorStyle.DragLink => 60,
                CursorStyle.Crosshair => 34,
                CursorStyle.ClosedHand or CursorStyle.OpenHand => 52,
                CursorStyle.ResizeLeft or CursorStyle.ResizeRight or CursorStyle.ResizeLeftRight or CursorStyle.ResizeColumn => 108,
                CursorStyle.ResizeUp or CursorStyle.ResizeDown or CursorStyle.ResizeUpDown or CursorStyle.ResizeRow => 116,
                CursorStyle.ResizeUpLeftDownRight => 14,
                CursorStyle.ResizeUpRightDownLeft => 12,
                CursorStyle.OperationNotAllowed => 88,
                CursorStyle.DragCopy => 90,
                CursorStyle.ContextualMenu => 68,
                CursorStyle.None => 68,
            };
            cursor = Xlib.XCreateFontCursor(Display, shape);
            _cursors.Add(style, cursor);
        }
        return cursor;
    }

    // TODO(port): X11 selections (CLIPBOARD/PRIMARY) via the selection protocol; in-process for now.
    public void WriteToClipboard(ClipboardItem item) => _clipboard = item;

    public ClipboardItem? ReadFromClipboard() => _clipboard;

    public void OpenUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-open", url) { UseShellExecute = false })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // xdg-open isn't installed.
        }
    }

    // TODO(port): XDG desktop portal file dialogs.
    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) => Task.FromResult<IReadOnlyList<string>?>(null);

    public Task<string?> PromptForNewPath(string directory, string? suggestedName) => Task.FromResult<string?>(null);

    public void Dispose()
    {
        foreach (X11Window window in _windows.Values.ToArray())
        {
            window.Dispose();
        }
        LibC.close(_wakeFd);
        Xlib.XCloseDisplay(Display);
    }

    private sealed class X11Display(X11Platform platform) : IPlatformDisplay
    {
        public DisplayId Id => new((uint)platform.Screen);

        public Bounds<Pixels> Bounds => new(default, new Size<Pixels>(
            Xlib.XDisplayWidth(platform.Display, platform.Screen) / platform.ScaleFactor,
            Xlib.XDisplayHeight(platform.Display, platform.Screen) / platform.ScaleFactor));

        public Bounds<Pixels> VisibleBounds => Bounds;

        public float ScaleFactor => platform.ScaleFactor;
    }
}
