using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Renderer.Software;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>
/// An xdg_toplevel presenting software-rendered frames through wl_shm buffers. Frames are paced by
/// wl_surface.frame callbacks: GPUI is asked for a new frame only once the compositor has consumed
/// the previous one. Port of <c>wayland/window.rs</c> without the GPU renderer and client-side decorations.
/// </summary>
/// <remarks>
/// TODO(port): a Vulkan renderer; xdg-activation for <see cref="Activate"/>; client-side decorations
/// (resize edges, window menu) when the compositor has no xdg-decoration; popups and layer-shell windows;
/// text-input-v3 IME; damage tracking.
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed unsafe class WaylandWindow : IPlatformWindow
{
    private const int MaxBuffers = 4;

    private readonly WaylandPlatform _platform;
    private readonly GCHandle _self;
    private readonly SoftwareRenderer _renderer = new();
    private readonly Framebuffer _framebuffer = new();
    private readonly List<ShmBuffer> _buffers = [];
    private readonly HashSet<nint> _outputs = [];
    private readonly ShmFormat _format;
    private readonly bool _resizable;
    private nint _surface;
    private nint _xdgSurface;
    private nint _toplevel;
    private nint _decoration;
    private nint _viewport;
    private nint _fractional;
    private nint _frameCallback;
    private Size<Pixels> _size;
    private (int Width, int Height, bool Maximized, bool Fullscreen, bool Activated) _pendingConfigure;
    private bool _maximized;
    private bool _fullscreen;
    private bool _frameRequested;
    private bool _needsCommit;
    private bool _disposed;
    private int _preferredBufferScale;
    private int _bufferScale = 1;
    private int _appliedBufferScale = 1;
    private uint _fractionalScale120;
    private Size<Pixels> _appliedViewport;
    private CursorStyle _cursor = CursorStyle.Arrow;

    public WaylandWindow(WaylandPlatform platform, WindowParams options)
    {
        _platform = platform;
        _self = GCHandle.Alloc(this);
        _size = new Size<Pixels>(Math.Max(1, MathF.Round(options.Bounds.Size.Width.Value)), Math.Max(1, MathF.Round(options.Bounds.Size.Height.Value)));
        _format = options.Options.WindowBackground == WindowBackgroundAppearance.Opaque ? ShmFormat.Xrgb8888 : ShmFormat.Argb8888;
        if (_format == ShmFormat.Argb8888)
        {
            _renderer.ClearColor = 0;
        }
        _resizable = options.Options.IsResizable;

        _surface = Proxy.Create(platform.Compositor, Op.CompositorCreateSurface, Protocol.Surface, WlArgument.NewId);
        Proxy.AddListener(_surface, Listeners.Surface, _self);

        if (platform.FractionalScaleManager != 0 && platform.Viewporter != 0)
        {
            _fractional = Proxy.Create(platform.FractionalScaleManager, Op.FractionalScaleManagerGetFractionalScale, Protocol.FractionalScale,
                WlArgument.NewId, WlArgument.Ptr(_surface));
            Proxy.AddListener(_fractional, Listeners.FractionalScale, _self);
            _viewport = Proxy.Create(platform.Viewporter, Op.ViewporterGetViewport, Protocol.Viewport, WlArgument.NewId, WlArgument.Ptr(_surface));
        }

        _xdgSurface = Proxy.Create(platform.WmBase, Op.XdgWmBaseGetXdgSurface, Protocol.XdgSurface, WlArgument.NewId, WlArgument.Ptr(_surface));
        Proxy.AddListener(_xdgSurface, Listeners.XdgSurface, _self);
        _toplevel = Proxy.Create(_xdgSurface, Op.XdgSurfaceGetToplevel, Protocol.XdgToplevel, WlArgument.NewId);
        Proxy.AddListener(_toplevel, Listeners.XdgToplevel, _self);

        if (options.Options.Titlebar?.Title is { } title)
        {
            SetTitle(title);
        }
        if (options.Options.AppId is { } appId)
        {
            Proxy.SendString(_toplevel, Op.XdgToplevelSetAppId, appId);
        }
        if (!_resizable)
        {
            SetSizeLimits(_size, _size);
        }
        else if (options.Options.WindowMinSize is { } minSize)
        {
            SetSizeLimits(minSize, null);
        }

        if (platform.DecorationManager != 0)
        {
            _decoration = Proxy.Create(platform.DecorationManager, Op.DecorationManagerGetToplevelDecoration, Protocol.ToplevelDecoration,
                WlArgument.NewId, WlArgument.Ptr(_toplevel));
            Proxy.AddListener(_decoration, Listeners.ToplevelDecoration, _self);
            uint mode = options.Options.WindowDecorations == WindowDecorations.Client ? 1u : 2u;
            Proxy.Send(_decoration, Op.ToplevelDecorationSetMode, WlArgument.UInt(mode));
        }

        if (options.Options.WindowBounds is { Kind: WindowBoundsKind.Maximized })
        {
            Proxy.Send(_toplevel, Op.XdgToplevelSetMaximized);
        }
        else if (options.Options.WindowBounds is { Kind: WindowBoundsKind.Fullscreen })
        {
            Proxy.Send(_toplevel, Op.XdgToplevelSetFullscreen, WlArgument.Ptr(0));
        }

        // The initial commit carries no buffer; the compositor answers with the first configure,
        // and only then may we attach one. Hidden toplevels don't exist on Wayland, so Show=false
        // is not honored.
        Proxy.Send(_surface, Op.SurfaceCommit);
        platform.Flush();
    }

    internal nint Surface => _surface;

    internal bool IsDisposed => _disposed;

    /// <summary>True after the first xdg_surface.configure has been acknowledged.</summary>
    internal bool Configured { get; private set; }

    internal bool ServerSideDecorations { get; private set; }

    /// <summary>The last buffer committed to the compositor (tests read its pixels).</summary>
    internal ShmBuffer? LastCommittedBuffer { get; private set; }

    internal int CommittedFrames { get; private set; }

    /// <summary>True between a commit and the compositor's wl_surface.frame done for it.</summary>
    internal bool FrameCallbackPending => _frameCallback != 0;

    internal int BufferCount => _buffers.Count;

    /// <summary>The cursor GPUI asked for; applied while the pointer is over this window.</summary>
    internal CursorStyle CursorStyle => _cursor;

    public PlatformWindowCallbacks Callbacks { get; } = new();

    public Bounds<Pixels> Bounds => new(default, _size);

    public WindowBounds WindowBounds => _fullscreen ? Gpui.WindowBounds.Fullscreen(Bounds)
        : _maximized ? Gpui.WindowBounds.Maximized(Bounds)
        : Gpui.WindowBounds.Windowed(Bounds);

    public Size<Pixels> ContentSize => _size;

    public float ScaleFactor => _fractionalScale120 != 0 ? _fractionalScale120 / 120f : _bufferScale;

    public WindowAppearance Appearance => _platform.WindowAppearance;

    public Point<Pixels> MousePosition { get; internal set; }

    public Modifiers Modifiers { get; internal set; }

    public bool IsActive { get; internal set; }

    public bool IsHovered { get; internal set; }

    public IPlatformAtlas SpriteAtlas => _renderer.Atlas;

    public void SetTitle(string title)
    {
        if (_toplevel != 0)
        {
            Proxy.SendString(_toplevel, Op.XdgToplevelSetTitle, title);
        }
    }

    public void Activate()
    {
        // TODO(port): xdg_activation_v1 with a token from the last input serial.
    }

    public void Minimize() => Proxy.Send(_toplevel, Op.XdgToplevelSetMinimized);

    private Tiling _tiling;

    public bool IsMaximized => _maximized;

    public Decorations Decorations => ServerSideDecorations ? Decorations.Server : Decorations.Client(_tiling);

    public void StartWindowMove()
    {
        if (_platform.Seat != 0)
        {
            Proxy.Send(_toplevel, Op.XdgToplevelMove, WlArgument.Ptr(_platform.Seat), WlArgument.UInt(_platform.LastInputSerial));
            _platform.Flush();
        }
    }

    public void StartWindowResize(ResizeEdge edge)
    {
        if (_platform.Seat == 0)
        {
            return;
        }
        // xdg_toplevel.resize_edge
        uint edges = edge switch
        {
            ResizeEdge.Top => 1,
            ResizeEdge.Bottom => 2,
            ResizeEdge.Left => 4,
            ResizeEdge.TopLeft => 5,
            ResizeEdge.BottomLeft => 6,
            ResizeEdge.Right => 8,
            ResizeEdge.TopRight => 9,
            ResizeEdge.BottomRight => 10,
        };
        Proxy.Send(_toplevel, Op.XdgToplevelResize, WlArgument.Ptr(_platform.Seat), WlArgument.UInt(_platform.LastInputSerial), WlArgument.UInt(edges));
        _platform.Flush();
    }

    public void ShowWindowMenu(Point<Pixels> position)
    {
        if (_platform.Seat != 0)
        {
            Proxy.Send(_toplevel, Op.XdgToplevelShowWindowMenu, WlArgument.Ptr(_platform.Seat), WlArgument.UInt(_platform.LastInputSerial),
                WlArgument.Int((int)position.X.Value), WlArgument.Int((int)position.Y.Value));
            _platform.Flush();
        }
    }

    public void TitlebarDoubleClick() => Zoom();

    public void Zoom() => Proxy.Send(_toplevel, _maximized ? Op.XdgToplevelUnsetMaximized : Op.XdgToplevelSetMaximized);

    public void ToggleFullscreen()
    {
        if (_fullscreen)
        {
            Proxy.Send(_toplevel, Op.XdgToplevelUnsetFullscreen);
        }
        else
        {
            Proxy.Send(_toplevel, Op.XdgToplevelSetFullscreen, WlArgument.Ptr(0));
        }
    }

    /// <summary>Floating toplevels pick their own size; the next frame uses it.</summary>
    public void Resize(Size<Pixels> size)
    {
        if (_maximized || _fullscreen)
        {
            return;
        }
        var rounded = new Size<Pixels>(Math.Max(1, MathF.Round(size.Width.Value)), Math.Max(1, MathF.Round(size.Height.Value)));
        if (rounded != _size)
        {
            _size = rounded;
            if (!_resizable)
            {
                SetSizeLimits(_size, _size);
            }
            _platform.Enqueue(new PendingEvent(this, PendingEventKind.Resize));
        }
    }

    private void SetSizeLimits(Size<Pixels> min, Size<Pixels>? max)
    {
        Proxy.Send(_toplevel, Op.XdgToplevelSetMinSize, WlArgument.Int((int)min.Width.Value), WlArgument.Int((int)min.Height.Value));
        if (max is { } m)
        {
            Proxy.Send(_toplevel, Op.XdgToplevelSetMaxSize, WlArgument.Int((int)m.Width.Value), WlArgument.Int((int)m.Height.Value));
        }
    }

    public void SetCursorStyle(CursorStyle style)
    {
        if (style != _cursor)
        {
            _cursor = style;
            _platform.ApplyCursor(this);
        }
    }

    public void RequestFrame() => _frameRequested = true;

    public void SetInputHandler(IPlatformInputHandler? handler)
    {
        // TODO(port): zwp_text_input_v3 for IME composition.
    }

    /// <summary>True when the event loop should not block: a frame can be produced or a configure needs committing.</summary>
    internal bool HasPresentWork => Configured && !_disposed && ((_frameRequested && _frameCallback == 0) || _needsCommit);

    /// <summary>Called by the event loop: asks GPUI for a frame when one was requested and the compositor is ready for it.</summary>
    internal void PresentIfRequested()
    {
        if (!Configured || _disposed)
        {
            return;
        }
        if (_frameRequested && _frameCallback == 0)
        {
            _frameRequested = false;
            Callbacks.RequestFrame?.Invoke();
        }
        if (_needsCommit && !_disposed)
        {
            // An acknowledged configure must be followed by a commit even when GPUI had nothing to draw.
            Proxy.Send(_surface, Op.SurfaceCommit);
            _needsCommit = false;
        }
    }

    public void Draw(Scene scene)
    {
        if (!Configured || _disposed)
        {
            return;
        }
        float scale = ScaleFactor;
        int width = Math.Max(1, (int)MathF.Round(_size.Width.Value * scale));
        int height = Math.Max(1, (int)MathF.Round(_size.Height.Value * scale));
        if (_framebuffer.Width != width || _framebuffer.Height != height)
        {
            _framebuffer.Resize(width, height);
        }
        _renderer.Draw(scene, _framebuffer);

        ShmBuffer? buffer = AcquireBuffer(width, height);
        if (buffer is null)
        {
            // Every buffer is still held by the compositor; try again on the next frame.
            _frameRequested = true;
            return;
        }
        _framebuffer.Pixels.CopyTo(buffer.Pixels);

        if (_viewport != 0 && _fractionalScale120 != 0)
        {
            if (_appliedBufferScale != 1 && Wl.wl_proxy_get_version(_surface) >= 3)
            {
                Proxy.Send(_surface, Op.SurfaceSetBufferScale, WlArgument.Int(1));
                _appliedBufferScale = 1;
            }
            if (_appliedViewport != _size)
            {
                Proxy.Send(_viewport, Op.ViewportSetDestination, WlArgument.Int((int)_size.Width.Value), WlArgument.Int((int)_size.Height.Value));
                _appliedViewport = _size;
            }
        }
        else if (_appliedBufferScale != _bufferScale && Wl.wl_proxy_get_version(_surface) >= 3)
        {
            Proxy.Send(_surface, Op.SurfaceSetBufferScale, WlArgument.Int(_bufferScale));
            _appliedBufferScale = _bufferScale;
        }

        Proxy.Send(_surface, Op.SurfaceAttach, WlArgument.Ptr(buffer.Proxy), WlArgument.Int(0), WlArgument.Int(0));
        if (Wl.wl_proxy_get_version(_surface) >= 4)
        {
            Proxy.Send(_surface, Op.SurfaceDamageBuffer, WlArgument.Int(0), WlArgument.Int(0), WlArgument.Int(width), WlArgument.Int(height));
        }
        else
        {
            Proxy.Send(_surface, Op.SurfaceDamage, WlArgument.Int(0), WlArgument.Int(0), WlArgument.Int(int.MaxValue), WlArgument.Int(int.MaxValue));
        }
        _frameCallback = Proxy.Create(_surface, Op.SurfaceFrame, Protocol.Callback, WlArgument.NewId);
        Proxy.AddListener(_frameCallback, Listeners.FrameCallback, _self);
        Proxy.Send(_surface, Op.SurfaceCommit);
        buffer.Busy = true;
        _needsCommit = false;
        LastCommittedBuffer = buffer;
        CommittedFrames++;
    }

    private ShmBuffer? AcquireBuffer(int width, int height)
    {
        ShmBuffer? free = null;
        for (int i = _buffers.Count - 1; i >= 0; i--)
        {
            ShmBuffer candidate = _buffers[i];
            if (candidate.Width != width || candidate.Height != height)
            {
                // Stale size: the compositor keeps its own mapping, so it can go even while busy.
                if (candidate == LastCommittedBuffer)
                {
                    LastCommittedBuffer = null;
                }
                candidate.Dispose();
                _buffers.RemoveAt(i);
            }
            else if (!candidate.Busy)
            {
                free ??= candidate;
            }
        }
        if (free is not null)
        {
            return free;
        }
        if (_buffers.Count >= MaxBuffers)
        {
            return null;
        }
        var created = ShmBuffer.Create(_platform.Shm, width, height, _format);
        _buffers.Add(created);
        return created;
    }

    // ---- protocol events (called during dispatch; only record state and queue work) -----------

    internal void OnFrameDone(nint callback, uint time)
    {
        Wl.wl_proxy_destroy(callback);
        if (callback == _frameCallback)
        {
            _frameCallback = 0;
        }
    }

    internal void OnToplevelConfigure(int width, int height, ReadOnlySpan<uint> states)
    {
        bool maximized = false, fullscreen = false, activated = false;
        bool left = false, right = false, top = false, bottom = false;
        foreach (uint state in states)
        {
            switch (state)
            {
                case 1: maximized = true; break;
                case 2: fullscreen = true; break;
                case 4: activated = true; break;
                case 5: left = true; break;
                case 6: right = true; break;
                case 7: top = true; break;
                case 8: bottom = true; break;
                default: break;
            }
        }
        _tiling = maximized || fullscreen ? Tiling.Tiled : new Tiling(top, left, right, bottom);
        _pendingConfigure = (width, height, maximized, fullscreen, activated);
    }

    internal void OnXdgSurfaceConfigure(uint serial)
    {
        Proxy.Send(_xdgSurface, Op.XdgSurfaceAckConfigure, WlArgument.UInt(serial));
        var (width, height, maximized, fullscreen, _) = _pendingConfigure;
        _maximized = maximized;
        _fullscreen = fullscreen;
        // 0 means "you choose": keep our size.
        var size = new Size<Pixels>(width > 0 ? width : _size.Width, height > 0 ? height : _size.Height);
        bool first = !Configured;
        Configured = true;
        _needsCommit = true;
        if (first || size != _size)
        {
            _size = size;
            _platform.Enqueue(new PendingEvent(this, PendingEventKind.Resize));
        }
    }

    internal void OnToplevelClose() => _platform.Enqueue(new PendingEvent(this, PendingEventKind.CloseRequested));

    internal void OnDecorationConfigure(uint mode) => ServerSideDecorations = mode == 2;

    internal void OnSurfaceEnter(nint output)
    {
        _outputs.Add(output);
        UpdateScale();
    }

    internal void OnSurfaceLeave(nint output)
    {
        _outputs.Remove(output);
        UpdateScale();
    }

    internal void OnPreferredBufferScale(int scale)
    {
        _preferredBufferScale = Math.Max(1, scale);
        UpdateScale();
    }

    internal void OnFractionalScale(uint scale120)
    {
        if (_viewport == 0)
        {
            return;
        }
        if (scale120 != _fractionalScale120)
        {
            _fractionalScale120 = scale120;
            _platform.Enqueue(new PendingEvent(this, PendingEventKind.Resize));
        }
    }

    /// <summary>Recomputes the integer buffer scale: the compositor's preference (wl_surface v6), else the largest entered output's.</summary>
    internal void UpdateScale()
    {
        int scale = _preferredBufferScale;
        if (scale == 0)
        {
            scale = 1;
            foreach (WaylandOutput output in _platform.Outputs)
            {
                if (_outputs.Contains(output.ProxyHandle))
                {
                    scale = Math.Max(scale, output.Scale);
                }
            }
        }
        if (scale != _bufferScale)
        {
            _bufferScale = scale;
            if (_fractionalScale120 == 0)
            {
                _platform.Enqueue(new PendingEvent(this, PendingEventKind.Resize));
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _platform.ForgetWindow(this);
        if (_frameCallback != 0)
        {
            Wl.wl_proxy_destroy(_frameCallback);
            _frameCallback = 0;
        }
        Proxy.Destroy(_decoration, Op.ToplevelDecorationDestroy);
        Proxy.Destroy(_viewport, Op.ViewportDestroy);
        Proxy.Destroy(_fractional, Op.FractionalScaleDestroy);
        Proxy.Destroy(_toplevel, Op.XdgToplevelDestroy);
        Proxy.Destroy(_xdgSurface, Op.XdgSurfaceDestroy);
        Proxy.Destroy(_surface, Op.SurfaceDestroy);
        _decoration = _viewport = _fractional = _toplevel = _xdgSurface = _surface = 0;
        foreach (ShmBuffer buffer in _buffers)
        {
            buffer.Dispose();
        }
        _buffers.Clear();
        LastCommittedBuffer = null;
        _platform.Flush();
        // Destroyed proxies get no more events, so nothing can reach this handle after this point.
        _self.Free();
    }
}
