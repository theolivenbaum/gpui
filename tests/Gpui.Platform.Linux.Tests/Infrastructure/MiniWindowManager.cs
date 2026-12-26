using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests.Infrastructure;

/// <summary>
/// A tiny EWMH window manager for tests: it redirects map/configure requests, implements
/// _NET_WM_STATE (maximize, fullscreen), WM_CHANGE_STATE (iconify) and _NET_ACTIVE_WINDOW the way
/// real WMs do, and records the client messages it receives. It doesn't reparent or decorate.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed unsafe class MiniWindowManager : IDisposable
{
    private readonly XClient _x;
    private readonly Thread _thread;
    private readonly int _screenWidth, _screenHeight;
    private readonly Dictionary<nuint, (int X, int Y, int W, int H)> _restore = [];
    private volatile bool _stop;
    private readonly nuint _check;

    /// <param name="supportsFrameExtents">Advertise _GTK_FRAME_EXTENTS in _NET_SUPPORTED (what client-side decorations need).</param>
    /// <param name="supportsMoveResizeWindow">Advertise _NET_MOVERESIZE_WINDOW (recorded, not applied).</param>
    public MiniWindowManager(XvfbServer server, bool supportsFrameExtents = false, bool supportsMoveResizeWindow = false)
    {
        _x = new XClient(server.Display!);
        _screenWidth = server.Width;
        _screenHeight = server.Height;
        nint d = _x.Display;
        Xlib.XSelectInput(d, _x.Root, Xlib.SubstructureRedirectMask | Xlib.SubstructureNotifyMask);
        _check = Xlib.XCreateSimpleWindow(d, _x.Root, -1, -1, 1, 1, 0, 0, 0);
        SetWindowProperty(_x.Root, "_NET_SUPPORTING_WM_CHECK", _check);
        SetWindowProperty(_check, "_NET_SUPPORTING_WM_CHECK", _check);
        nuint[] supported = supportsFrameExtents
            ? [_x.Atom("_NET_WM_STATE"), _x.Atom("_NET_WM_MOVERESIZE"), _x.Atom("_GTK_FRAME_EXTENTS"), _x.Atom("_GTK_SHOW_WINDOW_MENU")]
            : [_x.Atom("_NET_WM_STATE"), _x.Atom("_NET_WM_MOVERESIZE")];
        if (supportsMoveResizeWindow)
        {
            supported = [.. supported, _x.Atom("_NET_MOVERESIZE_WINDOW")];
        }
        fixed (nuint* p = supported)
        {
            Xlib.XChangeProperty(d, _x.Root, _x.Atom("_NET_SUPPORTED"), Xlib.XA_ATOM, 32, Xlib.PropModeReplace, (byte*)p, supported.Length);
        }
        _x.Sync();
        _thread = new Thread(Run) { IsBackground = true, Name = "Mini WM" };
        _thread.Start();
    }

    /// <summary>Names of the client messages received, with their target window.</summary>
    public ConcurrentQueue<(string Type, nuint Window, nint[] Data)> Messages { get; } = new();

    public ConcurrentDictionary<nuint, bool> Iconified { get; } = new();

    private void SetWindowProperty(nuint window, string name, nuint value)
    {
        nuint* data = stackalloc nuint[1];
        data[0] = value;
        Xlib.XChangeProperty(_x.Display, window, _x.Atom(name), Xlib.XA_WINDOW, 32, Xlib.PropModeReplace, (byte*)data, 1);
    }

    private void Run()
    {
        nint d = _x.Display;
        int fd = Xlib.XConnectionNumber(d);
        XEvent evt;
        while (!_stop)
        {
            lock (_x)
            {
                while (Xlib.XPending(d) > 0)
                {
                    Xlib.XNextEvent(d, &evt);
                    Handle(evt);
                }
            }
            var pollFd = new LibC.PollFd { Fd = fd, Events = LibC.POLLIN };
            LibC.poll(&pollFd, 1, 20);
        }
    }

    private void Handle(in XEvent evt)
    {
        nint d = _x.Display;
        switch (evt.Type)
        {
            case Xlib.MapRequest:
            {
                // XMapRequestEvent: parent at 32, window at 40.
                nuint window = evt.ConfigureWindow;
                nuint[] state = _x.AtomProperty(window, "_NET_WM_STATE");
                bool maximized = state.Contains(_x.Atom("_NET_WM_STATE_MAXIMIZED_VERT")) && state.Contains(_x.Atom("_NET_WM_STATE_MAXIMIZED_HORZ"));
                bool fullscreen = state.Contains(_x.Atom("_NET_WM_STATE_FULLSCREEN"));
                if (maximized || fullscreen)
                {
                    var a = _x.Attributes(window);
                    _restore[window] = (a.X, a.Y, a.Width, a.Height);
                    Xlib.XMoveResizeWindow(d, window, 0, 0, (uint)_screenWidth, (uint)_screenHeight);
                }
                Xlib.XMapWindow(d, window);
                Iconified[window] = false;
                Xlib.XFlush(d);
                break;
            }
            case Xlib.ConfigureRequest:
            {
                // XConfigureRequestEvent: window 40, x 48, y 52, width 56, height 60, value_mask 88.
                nuint window = evt.ConfigureWindow;
                var a = _x.Attributes(window);
                XEvent copy = evt;
                ulong mask = *(ulong*)((byte*)&copy + 88);
                int x = (mask & 1) != 0 ? evt.ConfigureX : a.X;
                int y = (mask & 2) != 0 ? evt.ConfigureY : a.Y;
                int w = (mask & 4) != 0 ? evt.ConfigureWidth : a.Width;
                int h = (mask & 8) != 0 ? evt.ConfigureHeight : a.Height;
                Xlib.XMoveResizeWindow(d, window, x, y, (uint)Math.Max(1, w), (uint)Math.Max(1, h));
                Xlib.XFlush(d);
                break;
            }
            case Xlib.ClientMessage:
                HandleClientMessage(evt);
                break;
            default:
                break;
        }
    }

    private void HandleClientMessage(in XEvent evt)
    {
        nint d = _x.Display;
        string type = _x.AtomName(evt.MessageType) ?? "";
        Messages.Enqueue((type, evt.Window, [evt.Data0, evt.Data1, evt.Data2, evt.Data3, evt.Data4]));
        nuint window = evt.Window;
        switch (type)
        {
            case "_NET_WM_STATE":
            {
                var state = new List<nuint>(_x.AtomProperty(window, "_NET_WM_STATE"));
                foreach (nint atom in (nint[])[evt.Data1, evt.Data2])
                {
                    if (atom == 0)
                    {
                        continue;
                    }
                    bool present = state.Contains((nuint)atom);
                    bool add = evt.Data0 switch
                    {
                        0 => false,
                        1 => true,
                        _ => !present,
                    };
                    state.Remove((nuint)atom);
                    if (add)
                    {
                        state.Add((nuint)atom);
                    }
                }
                bool maximized = state.Contains(_x.Atom("_NET_WM_STATE_MAXIMIZED_VERT")) && state.Contains(_x.Atom("_NET_WM_STATE_MAXIMIZED_HORZ"));
                bool fullscreen = state.Contains(_x.Atom("_NET_WM_STATE_FULLSCREEN"));
                var a = _x.Attributes(window);
                if (maximized || fullscreen)
                {
                    if (!_restore.ContainsKey(window))
                    {
                        _restore[window] = (a.X, a.Y, a.Width, a.Height);
                    }
                    Xlib.XMoveResizeWindow(d, window, 0, 0, (uint)_screenWidth, (uint)_screenHeight);
                }
                else if (_restore.Remove(window, out var restore))
                {
                    Xlib.XMoveResizeWindow(d, window, restore.X, restore.Y, (uint)restore.W, (uint)restore.H);
                }
                nuint[] values = [.. state];
                fixed (nuint* p = values)
                {
                    Xlib.XChangeProperty(d, window, _x.Atom("_NET_WM_STATE"), Xlib.XA_ATOM, 32, Xlib.PropModeReplace, (byte*)p, values.Length);
                }
                Xlib.XFlush(d);
                break;
            }
            case "WM_CHANGE_STATE" when evt.Data0 == 3: // IconicState
                Xlib.XUnmapWindow(d, window);
                Iconified[window] = true;
                Xlib.XFlush(d);
                break;
            case "_NET_ACTIVE_WINDOW":
                Xlib.XRaiseWindow(d, window);
                Xlib.XSetInputFocus(d, window, Xlib.RevertToParent, 0);
                Xlib.XFlush(d);
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// What a WM does for an interactive resize with _NET_WM_SYNC_REQUEST: send the request with
    /// <paramref name="value"/>, then configure the window. Runs on the WM's connection (from the test thread).
    /// </summary>
    public void RequestSyncAndResize(nuint window, long value, int width, int height)
    {
        lock (_x)
        {
            XEvent evt = default;
            evt.Type = Xlib.ClientMessage;
            evt.Window = window;
            evt.MessageType = _x.Atom("WM_PROTOCOLS");
            evt.Format = 32;
            evt.Data0 = (nint)_x.Atom("_NET_WM_SYNC_REQUEST");
            evt.Data1 = 0;
            evt.Data2 = (nint)(uint)(value & 0xFFFFFFFF);
            evt.Data3 = (nint)(int)(value >> 32);
            Xlib.XSendEvent(_x.Display, window, 0, 0, &evt);
            var a = _x.Attributes(window);
            Xlib.XMoveResizeWindow(_x.Display, window, a.X, a.Y, (uint)width, (uint)height);
            _x.Sync();
        }
    }

    /// <summary>Sets GTK's _GTK_EDGE_CONSTRAINTS on <paramref name="window"/>, as Mutter does.</summary>
    public void SetEdgeConstraints(nuint window, uint constraints)
    {
        lock (_x)
        {
            nuint* data = stackalloc nuint[1];
            data[0] = constraints;
            Xlib.XChangeProperty(_x.Display, window, _x.Atom("_GTK_EDGE_CONSTRAINTS"), Xlib.XA_CARDINAL, 32, Xlib.PropModeReplace, (byte*)data, 1);
            _x.Sync();
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(TimeSpan.FromSeconds(5));
        Xlib.XDeleteProperty(_x.Display, _x.Root, _x.Atom("_NET_SUPPORTED"));
        Xlib.XDestroyWindow(_x.Display, _check);
        Xlib.XDeleteProperty(_x.Display, _x.Root, _x.Atom("_NET_SUPPORTING_WM_CHECK"));
        _x.Dispose();
    }
}
