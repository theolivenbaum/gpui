using System.Runtime.Versioning;
using Gpui.Renderer.Software;

namespace Gpui.Platform.Linux.X11;

/// <summary>MIT-SHM availability on a connection.</summary>
[SupportedOSPlatform("linux")]
internal sealed class X11ShmSupport
{
    private X11ShmSupport(int completionEventType) => CompletionEventType = completionEventType;

    /// <summary>The event type of ShmCompletion on this connection.</summary>
    public int CompletionEventType { get; }

    public static X11ShmSupport? TryCreate(nint display)
    {
        try
        {
            if (XShm.XShmQueryExtension(display) == 0)
            {
                return null;
            }
            return new X11ShmSupport(XShm.XShmGetEventBase(display) + XShm.ShmCompletion);
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }
}

/// <summary>
/// Gets software-rendered frames onto a window: XShmPutImage from a SysV shared-memory segment when
/// the server supports MIT-SHM and can attach it (a local server), else XPutImage. Keeps the last
/// frame so Expose can repaint without asking GPUI for a new one.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11Surface : IDisposable
{
    /// <summary>How long a present waits for the server to finish reading the previous shared frame.</summary>
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(1);

    private readonly X11Platform _platform;
    private readonly nuint _window;
    private readonly nint _visual;
    private readonly int _depth;
    private readonly nint _gc;
    private readonly XEventPredicate _isCompletion;
    private XImage* _image;
    private XShmSegmentInfo* _segment;
    private nuint _segmentSize;
    private bool _shmFailed;
    private bool _inFlight;
    private Framebuffer? _lastFrame;

    public X11Surface(X11Platform platform, nuint window, nint visual, int depth)
    {
        _platform = platform;
        _window = window;
        _visual = visual;
        _depth = depth;
        _gc = Xlib.XCreateGC(platform.Display, window, 0, 0);
        _shmFailed = platform.Shm is null;
        int completionType = platform.Shm?.CompletionEventType ?? -1;
        _isCompletion = (in XEvent e) => e.Type == completionType && e.Window == window;
    }

    public X11PresentMode Mode => _shmFailed ? X11PresentMode.PutImage : X11PresentMode.SharedMemory;

    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>Presents <paramref name="frame"/>. Its memory must stay valid until the next call (it backs XPutImage re-presents).</summary>
    public void Present(Framebuffer frame)
    {
        _lastFrame = frame;
        if (!_shmFailed && TryPresentShm(frame))
        {
            return;
        }
        PresentPutImage(frame);
    }

    /// <summary>Repaints the last frame, e.g. after Expose. Returns false if there is none.</summary>
    public bool Represent()
    {
        if (_lastFrame is null || _image == null)
        {
            return false;
        }
        if (_segment != null)
        {
            // The segment still holds the last frame.
            WaitForCompletion();
            XShm.XShmPutImage(_platform.Display, _window, _gc, _image, 0, 0, 0, 0, (uint)Width, (uint)Height, 1);
            _inFlight = true;
        }
        else
        {
            PresentPutImage(_lastFrame);
        }
        return true;
    }

    public void OnCompletion() => _inFlight = false;

    private void WaitForCompletion()
    {
        if (_inFlight)
        {
            // Overwriting the segment while the server reads it would tear the previous frame.
            _platform.WaitForEvent(_isCompletion, CompletionTimeout, out _);
            _inFlight = false;
        }
    }

    private bool TryPresentShm(Framebuffer frame)
    {
        WaitForCompletion();
        int width = frame.Width, height = frame.Height;
        if (_segment == null || _image == null || Width != width || Height != height)
        {
            if (!RecreateShm(width, height))
            {
                _shmFailed = true;
                DestroyShm();
                return false;
            }
        }
        // SAFETY: the segment holds at least width*height*4 bytes (checked in RecreateShm) and no
        // put is in flight, so the server isn't reading it.
        frame.Bytes.CopyTo(new Span<byte>(_segment->ShmAddr, width * height * 4));
        XShm.XShmPutImage(_platform.Display, _window, _gc, _image, 0, 0, 0, 0, (uint)width, (uint)height, 1);
        _inFlight = true;
        return true;
    }

    private bool RecreateShm(int width, int height)
    {
        nint display = _platform.Display;
        nuint needed = (nuint)width * (nuint)height * 4;
        DestroyImage();
        if (_segment == null || _segmentSize < needed)
        {
            DestroyShm();
            // Grow geometrically so continuous resizing doesn't reallocate every frame.
            nuint size = Math.Max(needed, _segmentSize + (_segmentSize / 2));
            int id = LibC.shmget(LibC.IPC_PRIVATE, size, LibC.IPC_CREAT | 0x180 /* 0600 */);
            if (id < 0)
            {
                return false;
            }
            void* address = LibC.shmat(id, null, 0);
            if (address == (void*)-1)
            {
                LibC.shmctl(id, LibC.IPC_RMID, null);
                return false;
            }
            var segment = (XShmSegmentInfo*)System.Runtime.InteropServices.NativeMemory.AllocZeroed((nuint)sizeof(XShmSegmentInfo));
            segment->ShmId = id;
            segment->ShmAddr = (byte*)address;
            segment->ReadOnly = 1;
            // SAFETY: the segment info outlives the attachment (freed after XShmDetach). A remote
            // server can't attach; that's reported as an X error, caught by CausesXError.
            bool failed = _platform.CausesXError(() => XShm.XShmAttach(display, segment));
            // Mark the segment for removal now: it stays alive while we and the server are attached,
            // and the kernel reclaims it even if the process crashes.
            LibC.shmctl(id, LibC.IPC_RMID, null);
            _segment = segment;
            _segmentSize = size;
            if (failed)
            {
                return false;
            }
        }
        // SAFETY: the image's data is the attached segment, large enough for width*height*4 bytes.
        _image = XShm.XShmCreateImage(display, _visual, (uint)_depth, Xlib.ZPixmap, _segment->ShmAddr, _segment, (uint)width, (uint)height);
        if (_image == null)
        {
            return false;
        }
        Width = width;
        Height = height;
        return true;
    }

    private void PresentPutImage(Framebuffer frame)
    {
        int width = frame.Width, height = frame.Height;
        nint display = _platform.Display;
        DestroyImage();
        // SAFETY: the framebuffer's array is pinned (allocated with pinned: true) and outlives this
        // image: we keep it as _lastFrame and recreate the image on every present. XImage never frees
        // it: DestroyImage nulls the data pointer before XDestroyImage.
        fixed (byte* data = frame.Bytes)
        {
            _image = Xlib.XCreateImage(display, _visual, (uint)_depth, Xlib.ZPixmap, 0, data, (uint)width, (uint)height, 32, width * 4);
        }
        if (_image == null)
        {
            return;
        }
        Width = width;
        Height = height;
        Xlib.XPutImage(display, _window, _gc, _image, 0, 0, 0, 0, (uint)width, (uint)height);
    }

    private void DestroyImage()
    {
        if (_image != null)
        {
            _image->Data = null;
            Xlib.XDestroyImage(_image);
            _image = null;
        }
    }

    private void DestroyShm()
    {
        if (_segment == null)
        {
            return;
        }
        WaitForCompletion();
        nint display = _platform.Display;
        XShm.XShmDetach(display, _segment);
        Xlib.XSync(display, 0);
        LibC.shmdt(_segment->ShmAddr);
        System.Runtime.InteropServices.NativeMemory.Free(_segment);
        _segment = null;
        _segmentSize = 0;
    }

    public void Dispose()
    {
        DestroyImage();
        DestroyShm();
        Xlib.XFreeGC(_platform.Display, _gc);
    }
}
