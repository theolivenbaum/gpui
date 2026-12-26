using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Renderer.Software;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>
/// An xdg_toplevel presenting software-rendered frames through wl_shm buffers. Frames are paced by
/// wl_surface.frame callbacks: GPUI is asked for a new frame only once the compositor has consumed
/// the previous one. With <c>GPUI_RENDERER=vulkan</c> frames go through a <c>VK_KHR_wayland_surface</c>
/// swapchain instead (<see cref="WaylandVulkanPresenter"/>). Port of <c>wayland/window.rs</c> without
/// client-side decorations.
/// </summary>
/// <remarks>
/// TODO(port): client-side decorations (resize edges, window menu) when the compositor has no
/// xdg-decoration; popups and layer-shell windows; damage tracking; changing the background
/// appearance after creation (GPUI has no API for it yet).
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed unsafe class WaylandWindow : IPlatformWindow, IActivationTokenTarget
{
    /// <summary>The GPUI window this native window belongs to.</summary>
    internal WindowId Id { get; init; }

    private const int MaxBuffers = 4;

    private readonly WaylandPlatform _platform;
    private readonly GCHandle _self;
    private readonly SoftwareRenderer _renderer;
    private readonly Framebuffer _framebuffer = new();
    private readonly List<ShmBuffer> _buffers = [];
    private readonly HashSet<nint> _outputs = [];
    private Pixels? _clientInset;
    private nint _exported;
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
    // Set when the renderer's atlas was replaced: the next frame request renders cached views again.
    private bool _forceRender;
    private bool _needsCommit;
    private bool _disposed;
    private int _preferredBufferScale;
    private int _bufferScale = 1;
    private int _appliedBufferScale = 1;
    private uint _fractionalScale120;
    private Size<Pixels> _appliedViewport;
    private CursorStyle _cursor = CursorStyle.Arrow;
    private IPlatformInputHandler? _inputHandler;
    private WaylandVulkanPresenter? _vulkan;
    private string? _appId;
    private WindowBackgroundAppearance _background;
    private nint _kdeBlur;
    private nint _backgroundEffect;
    private readonly List<nint> _activationTokens = [];
    private nint _layerSurface;
    private readonly Gpui.LayerShell.Anchor _layerAnchor;
    private (uint Width, uint Height) _layerRequestedSize;

    public WaylandWindow(WaylandPlatform platform, WindowParams options)
    {
        _platform = platform;
        _renderer = new SoftwareRenderer(executor: platform.RenderExecutor);
        _self = GCHandle.Alloc(this);
        _size = new Size<Pixels>(Math.Max(1, MathF.Round(options.Bounds.Size.Width.Value)), Math.Max(1, MathF.Round(options.Bounds.Size.Height.Value)));
        _resizable = options.Options.IsResizable;
        _appId = options.Options.AppId;
        _background = options.Options.WindowBackground;

        _surface = Proxy.Create(platform.Compositor, Op.CompositorCreateSurface, Protocol.Surface, WlArgument.NewId);
        Proxy.AddListener(_surface, Listeners.Surface, _self);

        if (platform.FractionalScaleManager != 0 && platform.Viewporter != 0)
        {
            _fractional = Proxy.Create(platform.FractionalScaleManager, Op.FractionalScaleManagerGetFractionalScale, Protocol.FractionalScale,
                WlArgument.NewId, WlArgument.Ptr(_surface));
            Proxy.AddListener(_fractional, Listeners.FractionalScale, _self);
            _viewport = Proxy.Create(platform.Viewporter, Op.ViewporterGetViewport, Protocol.Viewport, WlArgument.NewId, WlArgument.Ptr(_surface));
        }

        if (options.Options.Kind == WindowKind.LayerShell)
        {
            // A layer surface instead of an xdg toplevel (Rust's WaylandSurfaceState::LayerShell).
            Gpui.LayerShell.LayerShellOptions layer = options.Options.LayerShell ?? new Gpui.LayerShell.LayerShellOptions();
            if (platform.LayerShell == 0)
            {
                Proxy.Destroy(_viewport, Op.ViewportDestroy);
                Proxy.Destroy(_fractional, Op.FractionalScaleDestroy);
                Proxy.Destroy(_surface, Op.SurfaceDestroy);
                _viewport = _fractional = _surface = 0;
                _self.Free();
                throw new Gpui.LayerShell.LayerShellNotSupportedException();
            }
            _layerAnchor = layer.Anchor;
            byte[] ns = System.Text.Encoding.UTF8.GetBytes(layer.Namespace + "\0");
            fixed (byte* nsPtr = ns)
            {
                // SAFETY: nsPtr is a NUL-terminated string alive for the call; libwayland copies it.
                _layerSurface = Proxy.Create(platform.LayerShell, Op.LayerShellGetLayerSurface, Protocol.LayerSurface,
                    WlArgument.NewId, WlArgument.Ptr(_surface), WlArgument.Ptr(0), WlArgument.UInt(WaylandLayer(layer.Layer)), WlArgument.Ptr((nint)nsPtr));
            }
            Proxy.AddListener(_layerSurface, Listeners.LayerSurface, _self);
            Proxy.Send(_layerSurface, Op.LayerSurfaceSetAnchor, WlArgument.UInt((uint)layer.Anchor));
            Proxy.Send(_layerSurface, Op.LayerSurfaceSetKeyboardInteractivity, WlArgument.UInt(WaylandKeyboardInteractivity(layer.KeyboardInteractivity)));
            if (layer.Margin is { } margin)
            {
                Proxy.Send(_layerSurface, Op.LayerSurfaceSetMargin, WlArgument.Int((int)margin.Top.Value), WlArgument.Int((int)margin.Right.Value),
                    WlArgument.Int((int)margin.Bottom.Value), WlArgument.Int((int)margin.Left.Value));
            }
            if (layer.ExclusiveZone is { } zone)
            {
                Proxy.Send(_layerSurface, Op.LayerSurfaceSetExclusiveZone, WlArgument.Int((int)zone.Value));
            }
            if (layer.ExclusiveEdge is { } edge)
            {
                ApplyExclusiveEdge(edge);
            }
            // The requested size may be zero on an axis left to the compositor; the drawable size is at least 1.
            RequestLayerSize(options.Bounds.Size);
        }
        else if (options.Options.Kind == WindowKind.AnchoredPopup)
        {
            CreatePopup(options.Options);
        }
        else
        {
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
            AdoptParent(options.Options.Kind);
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
        }

        UpdateBlur();
        if (platform.XdgExporter != 0 && _toplevel != 0)
        {
            // xdg-foreign: a handle the portal can make its dialogs transient for.
            _exported = Proxy.Create(platform.XdgExporter, Op.XdgExporterExportToplevel, Protocol.XdgExported, WlArgument.NewId, WlArgument.Ptr(_surface));
            Proxy.AddListener(_exported, Listeners.XdgExported, _self);
        }
        if (platform.UseVulkan)
        {
            _vulkan = WaylandVulkanPresenter.TryCreate(platform.Display, _surface);
            _vulkan?.SetSubpixelLayout(SubpixelLayoutIsBgr);
            if (_vulkan is not null && IsTransparent)
            {
                _vulkan.ClearColor = 0;
            }
        }

        // The initial commit carries no buffer; the compositor answers with the first configure,
        // and only then may we attach one. Hidden toplevels don't exist on Wayland, so Show=false
        // is not honored.
        Proxy.Send(_surface, Op.SurfaceCommit);
        platform.Flush();
    }

    internal nint Surface => _surface;

    // ---- xdg_popup (Rust's WaylandPopupSurfaceState) ----------------------------------------

    private nint _popup;
    private Gpui.Popup.PopupOptions? _popupOptions;
    private WaylandWindow? _popupParent;
    private uint _repositionToken;

    /// <summary>The xdg_popup, for <see cref="WindowKind.AnchoredPopup"/> windows (tests).</summary>
    internal nint PopupHandle => _popup;

    /// <summary>Whether the popup asked for an input grab (tests).</summary>
    internal bool PopupGrabbed { get; private set; }

    /// <summary>Where the compositor placed the popup, relative to its parent's window geometry (xdg_popup.configure).</summary>
    internal Point<Pixels> PopupPosition { get; private set; }

    /// <summary>
    /// An <c>xdg_popup</c> placed by an <c>xdg_positioner</c> relative to the parent window (Rust's popup branch of
    /// <c>WaylandWindow::new</c>): a layer-shell parent takes a null xdg parent and adopts it with
    /// <c>get_popup</c>; a grab uses the latest press serial, and none is requested before any press.
    /// </summary>
    private void CreatePopup(WindowOptions options)
    {
        Gpui.Popup.PopupOptions popup = options.Popup ?? throw new ArgumentException("An AnchoredPopup window needs WindowOptions.Popup.", nameof(options));
        WaylandWindow parent = _platform.WindowById(popup.Parent) ?? throw new InvalidOperationException("popup parent window not found");
        _popupOptions = popup;
        _popupParent = parent;
        // Popups have no decorations to draw: no inset, an opaque region when the background is opaque.
        ServerSideDecorations = true;
        _xdgSurface = Proxy.Create(_platform.WmBase, Op.XdgWmBaseGetXdgSurface, Protocol.XdgSurface, WlArgument.NewId, WlArgument.Ptr(_surface));
        Proxy.AddListener(_xdgSurface, Listeners.XdgSurface, _self);
        nint positioner = BuildPositioner(popup, _size, parent.ParentGeometry);
        if (parent._layerSurface != 0)
        {
            _popup = Proxy.Create(_xdgSurface, Op.XdgSurfaceGetPopup, Protocol.XdgPopup, WlArgument.NewId, WlArgument.Ptr(0), WlArgument.Ptr(positioner));
            Proxy.Send(parent._layerSurface, Op.LayerSurfaceGetPopup, WlArgument.Ptr(_popup));
        }
        else
        {
            _popup = Proxy.Create(_xdgSurface, Op.XdgSurfaceGetPopup, Protocol.XdgPopup, WlArgument.NewId, WlArgument.Ptr(parent._xdgSurface), WlArgument.Ptr(positioner));
        }
        Proxy.Destroy(positioner, Op.XdgPositionerDestroy);
        Proxy.AddListener(_popup, Listeners.XdgPopup, _self);
        // Non-blocking: the parent keeps its input so it can dismiss the popup on clicks in its own window.
        _parent = parent;
        parent._children[this] = false;
        // A grab must reference a press, or the compositor declines it and dismisses the popup at once.
        if (popup.Grab && _platform.LatestPressSerial is var serial and not 0 && _platform.Seat != 0)
        {
            Proxy.Send(_popup, Op.XdgPopupGrab, WlArgument.Ptr(_platform.Seat), WlArgument.UInt(serial));
            PopupGrabbed = true;
        }
    }

    // ---- parents and children (Rust's `parent`/`children`) -----------------------------------

    private WaylandWindow? _parent;
    private readonly Dictionary<WaylandWindow, bool> _children = [];
    private nint _dialog;
    private bool _closed;

    /// <summary>The xdg_dialog_v1 marking this dialog modal, when the compositor has xdg-dialog (tests).</summary>
    internal nint DialogHandle => _dialog;

    /// <summary>The toplevel this one was made transient for (tests).</summary>
    internal WaylandWindow? Parent => _parent;

    /// <summary>
    /// Rust's toplevel branch: a window belongs to the window that had keyboard focus; floating windows and dialogs are
    /// made transient for it (<c>xdg_toplevel.set_parent</c>), and a dialog is marked modal through xdg-dialog when the
    /// compositor has it and blocks its parent's input until it goes away.
    /// </summary>
    private void AdoptParent(WindowKind kind)
    {
        WaylandWindow? parent = _platform.KeyboardFocusedWindow;
        _parent = parent;
        if (kind is WindowKind.Floating or WindowKind.Dialog && parent is { _toplevel: not 0 })
        {
            Proxy.Send(_toplevel, Op.XdgToplevelSetParent, WlArgument.Ptr(parent._toplevel));
        }
        if (kind == WindowKind.Dialog)
        {
            if (_platform.WmDialog != 0)
            {
                _dialog = Proxy.Create(_platform.WmDialog, Op.WmDialogGetXdgDialog, Protocol.Dialog, WlArgument.NewId, WlArgument.Ptr(_toplevel));
                Proxy.Send(_dialog, Op.DialogSetModal);
            }
            if (parent is not null)
            {
                parent._children[this] = true;
            }
        }
    }

    /// <summary>A dialog of this window is open: its input is dropped (Rust's <c>is_blocked</c>).</summary>
    internal bool IsBlocked
    {
        get
        {
            foreach (bool blocking in _children.Values)
            {
                if (blocking)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>Rust's <c>close</c>: the window's children close with it, then its close callback runs once.</summary>
    internal void Close()
    {
        if (_closed)
        {
            return;
        }
        _closed = true;
        foreach (WaylandWindow child in _children.Keys.ToArray())
        {
            if (!child.IsDisposed)
            {
                child.Close();
            }
        }
        Callbacks.Close?.Invoke();
    }

    /// <summary>The parent's window geometry, which popup anchor rects are relative to (Rust's <c>window_geometry</c>).</summary>
    private Bounds<Pixels> ParentGeometry
    {
        get
        {
            (int x, int y, int width, int height) = WindowGeometry is { Width: > 0 } geometry ? geometry : InsetByTiling(_size, Inset, _tiling);
            return new Bounds<Pixels>(new Point<Pixels>(x, y), new Size<Pixels>(width, height));
        }
    }

    /// <summary>Rust's <c>build_popup_positioner</c>: the anchor rect, translated to the parent's geometry and clamped into it.</summary>
    private nint BuildPositioner(Gpui.Popup.PopupOptions options, Size<Pixels> size, Bounds<Pixels> parentGeometry)
    {
        nint positioner = Proxy.Create(_platform.WmBase, Op.XdgWmBaseCreatePositioner, Protocol.XdgPositioner, WlArgument.NewId);
        // A zero or negative size is a protocol error.
        Proxy.Send(positioner, Op.XdgPositionerSetSize, WlArgument.Int((int)MathF.Max(1, size.Width.Value)), WlArgument.Int((int)MathF.Max(1, size.Height.Value)));
        Bounds<Pixels> rect = options.AnchorRect;
        float ox = rect.Origin.X.Value - parentGeometry.Origin.X.Value, oy = rect.Origin.Y.Value - parentGeometry.Origin.Y.Value;
        float gw = parentGeometry.Size.Width.Value, gh = parentGeometry.Size.Height.Value;
        // A rect outside the geometry or with a zero size is a protocol error: keep at least one pixel inside.
        float left = MathF.Max(MathF.Min(ox, gw - 1), 0), top = MathF.Max(MathF.Min(oy, gh - 1), 0);
        float right = MathF.Max(MathF.Min(ox + rect.Size.Width.Value, gw), left + 1);
        float bottom = MathF.Max(MathF.Min(oy + rect.Size.Height.Value, gh), top + 1);
        Proxy.Send(positioner, Op.XdgPositionerSetAnchorRect, WlArgument.Int((int)left), WlArgument.Int((int)top),
            WlArgument.Int((int)(right - left)), WlArgument.Int((int)(bottom - top)));
        Proxy.Send(positioner, Op.XdgPositionerSetAnchor, WlArgument.UInt(PositionerAnchor(options.Anchor)));
        Proxy.Send(positioner, Op.XdgPositionerSetGravity, WlArgument.UInt(PositionerGravity(options.Gravity)));
        Proxy.Send(positioner, Op.XdgPositionerSetConstraintAdjustment, WlArgument.UInt((uint)options.ConstraintAdjustment));
        Proxy.Send(positioner, Op.XdgPositionerSetOffset, WlArgument.Int((int)options.Offset.X.Value), WlArgument.Int((int)options.Offset.Y.Value));
        return positioner;
    }

    /// <summary>xdg_positioner.anchor (Rust's <c>wayland_anchor</c>).</summary>
    internal static uint PositionerAnchor(Gpui.Popup.PopupAnchor anchor) => anchor switch
    {
        Gpui.Popup.PopupAnchor.Center => 0,
        Gpui.Popup.PopupAnchor.Top => 1,
        Gpui.Popup.PopupAnchor.Bottom => 2,
        Gpui.Popup.PopupAnchor.Left => 3,
        Gpui.Popup.PopupAnchor.Right => 4,
        Gpui.Popup.PopupAnchor.TopLeft => 5,
        Gpui.Popup.PopupAnchor.BottomLeft => 6,
        Gpui.Popup.PopupAnchor.TopRight => 7,
        Gpui.Popup.PopupAnchor.BottomRight => 8,
    };

    /// <summary>xdg_positioner.gravity (Rust's <c>wayland_gravity</c>).</summary>
    internal static uint PositionerGravity(Gpui.Popup.PopupGravity gravity) => gravity switch
    {
        Gpui.Popup.PopupGravity.Center => 0,
        Gpui.Popup.PopupGravity.Top => 1,
        Gpui.Popup.PopupGravity.Bottom => 2,
        Gpui.Popup.PopupGravity.Left => 3,
        Gpui.Popup.PopupGravity.Right => 4,
        Gpui.Popup.PopupGravity.TopLeft => 5,
        Gpui.Popup.PopupGravity.BottomLeft => 6,
        Gpui.Popup.PopupGravity.TopRight => 7,
        Gpui.Popup.PopupGravity.BottomRight => 8,
    };

    /// <summary>xdg_popup.configure: only the size matters, the position is the compositor's; xdg_surface.configure applies it.</summary>
    internal void OnPopupConfigure(int x, int y, int width, int height)
    {
        PopupPosition = new Point<Pixels>(x, y);
        _pendingTiling = default;
        _pendingVisibility = WindowVisibility.Visible;
        _pendingConfigure = (width, height, false, false, false);
    }

    /// <summary>xdg_popup.popup_done: the compositor dismissed the popup (a click elsewhere); it closes without asking.</summary>
    internal void OnPopupDone() => _platform.Enqueue(new PendingEvent(this, PendingEventKind.Closed));

    /// <summary>A popup's placement is the compositor's: resizing re-runs the positioner (xdg_popup v3 reposition).</summary>
    private void RepositionPopup(Size<Pixels> size)
    {
        if (_popupOptions is not { } options || _popupParent is not { } parent || !Configured || Wl.wl_proxy_get_version(_popup) < 3)
        {
            return;
        }
        nint positioner = BuildPositioner(options, size, parent.ParentGeometry);
        Proxy.Send(_popup, Op.XdgPopupReposition, WlArgument.Ptr(positioner), WlArgument.UInt(++_repositionToken));
        Proxy.Destroy(positioner, Op.XdgPositionerDestroy);
        _platform.Flush();
    }

    internal bool IsDisposed => _disposed;

    /// <summary>True after the first xdg_surface.configure has been acknowledged.</summary>
    internal bool Configured { get; private set; }

    internal bool ServerSideDecorations { get; private set; }

    /// <summary>The xdg-foreign handle of this toplevel, once the compositor sent it.</summary>
    internal string? ExportedHandle { get; private set; }

    internal void OnExportedHandle(string handle) => ExportedHandle = handle;

    /// <summary>The portal's identifier for this window (<c>wayland:&lt;xdg-foreign handle&gt;</c>), or "" without one.</summary>
    internal string PortalParentWindow => ExportedHandle is { } handle ? "wayland:" + handle : "";

    /// <summary>The last input region set (null: the whole surface), in surface coordinates (tests).</summary>
    internal IReadOnlyList<Bounds<Pixels>>? InputRegion { get; private set; }

    /// <summary>
    /// Limits pointer input to <paramref name="region"/> (Rust's <c>set_input_region</c>); committed
    /// right away so the very next click can pass through.
    /// </summary>
    public void SetInputRegion(IReadOnlyList<Bounds<Pixels>>? region)
    {
        if (_disposed)
        {
            return;
        }
        InputRegion = region;
        if (region is null)
        {
            Proxy.Send(_surface, Op.SurfaceSetInputRegion, WlArgument.Ptr(0));
        }
        else
        {
            nint wlRegion = Proxy.Create(_platform.Compositor, Op.CompositorCreateRegion, Protocol.Region, WlArgument.NewId);
            foreach (Bounds<Pixels> rect in region)
            {
                Proxy.Send(wlRegion, Op.RegionAdd, WlArgument.Int((int)rect.Origin.X.Value), WlArgument.Int((int)rect.Origin.Y.Value),
                    WlArgument.Int((int)rect.Size.Width.Value), WlArgument.Int((int)rect.Size.Height.Value));
            }
            Proxy.Send(_surface, Op.SurfaceSetInputRegion, WlArgument.Ptr(wlRegion));
            Proxy.Destroy(wlRegion, Op.RegionDestroy);
        }
        if (Configured)
        {
            Proxy.Send(_surface, Op.SurfaceCommit);
        }
        _platform.Flush();
    }

    /// <summary>Times the bell was rung through xdg-system-bell (tests).</summary>
    internal int BellsRung { get; private set; }

    /// <summary>Rings the compositor's bell for this toplevel (xdg_system_bell_v1.ring), when it has one.</summary>
    public void PlaySystemBell()
    {
        if (_platform.SystemBell != 0 && !_disposed)
        {
            Proxy.Send(_platform.SystemBell, Op.SystemBellRing, WlArgument.Ptr(_surface));
            BellsRung++;
            _platform.Flush();
        }
    }

    /// <summary>
    /// Client-side decorations draw shadows and rounded corners outside the window's geometry, so the
    /// buffer has alpha then, as it does for non-opaque backgrounds (Rust's <c>is_transparent</c>).
    /// </summary>
    internal bool IsTransparent => !ServerSideDecorations || _background != WindowBackgroundAppearance.Opaque;

    private ShmFormat Format => IsTransparent ? ShmFormat.Argb8888 : ShmFormat.Xrgb8888;

    /// <summary>The invisible border around client-side decorations (0 with server-side ones), Rust's <c>inset</c>.</summary>
    internal Pixels Inset => ServerSideDecorations ? new Pixels(0) : _clientInset ?? new Pixels(0);

    /// <summary>The xdg window geometry last sent: the surface minus the inset on untiled edges (tests).</summary>
    internal (int X, int Y, int Width, int Height) WindowGeometry { get; private set; }

    /// <summary>Whether an opaque region covers the window (only opaque, server-decorated windows promise one).</summary>
    internal bool HasOpaqueRegion { get; private set; }

    /// <summary>The surface bounds minus <paramref name="inset"/> on each untiled edge (Rust's <c>inset_by_tiling</c>).</summary>
    internal static (int X, int Y, int Width, int Height) InsetByTiling(Size<Pixels> size, Pixels inset, Tiling tiling)
    {
        float x = 0, y = 0, width = size.Width.Value, height = size.Height.Value, i = inset.Value;
        if (!tiling.Top)
        {
            y += i;
            height -= i;
        }
        if (!tiling.Bottom)
        {
            height -= i;
        }
        if (!tiling.Left)
        {
            x += i;
            width -= i;
        }
        if (!tiling.Right)
        {
            width -= i;
        }
        return ((int)x, (int)y, Math.Max(1, (int)width), Math.Max(1, (int)height));
    }

    /// <summary>
    /// A configure's size is the window geometry; the surface adds the inset on untiled edges
    /// (Rust's <c>windowed_size</c>). Maximized and fullscreen sizes are tiled, so they're the surface.
    /// </summary>
    internal static Size<Pixels> WindowedSize(int width, int height, Pixels inset, Tiling tiling)
    {
        float w = width, h = height, i = inset.Value;
        h += (tiling.Top ? 0 : i) + (tiling.Bottom ? 0 : i);
        w += (tiling.Left ? 0 : i) + (tiling.Right ? 0 : i);
        return new Size<Pixels>(w, h);
    }

    /// <summary>Sends the window geometry and the opaque region for the current size, inset and tiling (Rust's <c>update_window</c>).</summary>
    private void UpdateGeometry()
    {
        if (_disposed || !Configured)
        {
            return;
        }
        var geometry = InsetByTiling(_size, Inset, _tiling);
        if (geometry != WindowGeometry && _xdgSurface != 0)
        {
            WindowGeometry = geometry;
            Proxy.Send(_xdgSurface, Op.XdgSurfaceSetWindowGeometry, WlArgument.Int(geometry.X), WlArgument.Int(geometry.Y),
                WlArgument.Int(geometry.Width), WlArgument.Int(geometry.Height));
        }
        bool opaque = !IsTransparent;
        if (opaque)
        {
            nint region = Proxy.Create(_platform.Compositor, Op.CompositorCreateRegion, Protocol.Region, WlArgument.NewId);
            Proxy.Send(region, Op.RegionAdd, WlArgument.Int(geometry.X), WlArgument.Int(geometry.Y), WlArgument.Int(geometry.Width), WlArgument.Int(geometry.Height));
            Proxy.Send(_surface, Op.SurfaceSetOpaqueRegion, WlArgument.Ptr(region));
            Proxy.Destroy(region, Op.RegionDestroy);
        }
        else if (HasOpaqueRegion)
        {
            Proxy.Send(_surface, Op.SurfaceSetOpaqueRegion, WlArgument.Ptr(0));
        }
        HasOpaqueRegion = opaque;
        _renderer.ClearColor = IsTransparent ? 0 : 0xFFFFFFFF;
        if (_vulkan is { } vulkan)
        {
            vulkan.ClearColor = IsTransparent ? 0 : 0xFFFFFFFF;
        }
    }

    /// <summary>The invisible resize border client-side decorations draw around the window (Rust's <c>set_client_inset</c>).</summary>
    public void SetClientInset(Pixels inset)
    {
        if (_clientInset != inset)
        {
            _clientInset = inset;
            UpdateGeometry();
            RequestFrame();
        }
    }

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
        : Gpui.WindowBounds.Windowed(InnerBounds());

    /// <summary>The windowed bounds without the client-side inset (Rust's <c>inner_window_bounds</c>).</summary>
    private Bounds<Pixels> InnerBounds()
    {
        float i = Inset.Value;
        return new Bounds<Pixels>(new Point<Pixels>(i, i), new Size<Pixels>(Math.Max(1, _size.Width.Value - (2 * i)), Math.Max(1, _size.Height.Value - (2 * i))));
    }

    public Size<Pixels> ContentSize => _size;

    public float ScaleFactor => _fractionalScale120 != 0 ? _fractionalScale120 / 120f : _bufferScale;

    public WindowAppearance Appearance => _platform.WindowAppearance;

    public Point<Pixels> MousePosition { get; internal set; }

    public Modifiers Modifiers { get; internal set; }

    public Capslock Capslock { get; internal set; }

    public bool IsActive { get; internal set; }

    public bool IsHovered { get; internal set; }

    public IPlatformAtlas SpriteAtlas => _vulkan?.Atlas ?? _renderer.Atlas;

    /// <summary>True while frames are presented through Vulkan.</summary>
    internal bool UsesVulkan => _vulkan is not null;

    /// <summary>Activation tokens requested and not yet answered (tests).</summary>
    internal int PendingActivationTokens => _activationTokens.Count;

    /// <summary>Tokens this window passed to xdg_activation_v1.activate (tests).</summary>
    internal int ActivationRequests { get; private set; }

    internal bool HasBlur => _kdeBlur != 0 || _backgroundEffect != 0;

    internal bool HasInputHandler => _inputHandler is not null;

    internal IPlatformInputHandler? InputHandler => _inputHandler;

    /// <summary>This window in the platform's AT-SPI bridge (after <see cref="A11yInit"/>).</summary>
    internal Gpui.Platform.Linux.Accessibility.AtSpiWindow? A11y { get; private set; }

    public void A11yInit(A11yCallbacks callbacks)
    {
        A11y = _platform.Accessibility.AddWindow(callbacks);
        // Wayland doesn't tell clients where their windows are: screen coordinates are window coordinates.
        A11y.SetScreenOrigin(0, 0);
        A11y.SetWindowActive(IsActive);
    }

    public void A11yTreeUpdate(A11yTreeUpdate update) => A11y?.Update(update);

    public void SetTitle(string title)
    {
        if (_toplevel != 0)
        {
            Proxy.SendString(_toplevel, Op.XdgToplevelSetTitle, title);
        }
    }

    /// <summary>
    /// Asks for focus through xdg-activation (Rust's <c>activate</c>): a token naming the latest press
    /// and the surface it went to, then <c>activate</c> with it once the compositor hands it out.
    /// Without a recent press the compositor may only mark the window as wanting attention.
    /// </summary>
    public void Activate() => RequestActivationToken(withLatestPress: true);

    /// <summary>
    /// Asks the compositor to mark an inactive window as wanting attention (Rust's <c>request_attention</c>): an
    /// activation token with no press's serial, which KWin and Mutter (and Sway) treat as a request for attention rather
    /// than focus, so the window doesn't take focus from where the user is typing. Does nothing while active.
    /// </summary>
    public void RequestAttention()
    {
        if (!IsActive)
        {
            RequestActivationToken(withLatestPress: false);
        }
    }

    /// <summary>Whether the last activation token requested named a press's serial (tests).</summary>
    internal bool LastActivationTokenHadSerial { get; private set; }

    private void RequestActivationToken(bool withLatestPress)
    {
        nint activation = _platform.Activation;
        if (activation == 0 || _disposed)
        {
            return;
        }
        nint token = Proxy.Create(activation, Op.ActivationGetActivationToken, Protocol.ActivationToken, WlArgument.NewId);
        Proxy.AddListener(token, Listeners.ActivationToken, _self);
        _activationTokens.Add(token);
        if (_appId is not null)
        {
            Proxy.SendString(token, Op.ActivationTokenSetAppId, _appId);
        }
        LastActivationTokenHadSerial = false;
        if (withLatestPress && _platform.ActivationContext is { } press && _platform.Seat != 0)
        {
            Proxy.Send(token, Op.ActivationTokenSetSerial, WlArgument.UInt(press.Serial), WlArgument.Ptr(_platform.Seat));
            Proxy.Send(token, Op.ActivationTokenSetSurface, WlArgument.Ptr(press.Surface));
            LastActivationTokenHadSerial = true;
        }
        else
        {
            Proxy.Send(token, Op.ActivationTokenSetSurface, WlArgument.Ptr(_surface));
        }
        Proxy.Send(token, Op.ActivationTokenCommit);
        _platform.Flush();
    }

    /// <summary>Activates with a token from elsewhere (the launcher's <c>XDG_ACTIVATION_TOKEN</c>).</summary>
    internal void ActivateWithToken(string token)
    {
        if (_platform.Activation != 0 && !_disposed)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(token + "\0");
            fixed (byte* p = bytes)
            {
                // SAFETY: p is NUL-terminated and alive for the call; libwayland copies it.
                Proxy.Send(_platform.Activation, Op.ActivationActivate, WlArgument.Ptr((nint)p), WlArgument.Ptr(_surface));
            }
            ActivationRequests++;
            _platform.Flush();
        }
    }

    public void OnActivationTokenDone(nint token, string value)
    {
        _activationTokens.Remove(token);
        Proxy.Destroy(token, Op.ActivationTokenDestroy);
        ActivateWithToken(value);
    }

    /// <summary>Asks the compositor to draw decorations or not (zxdg_toplevel_decoration_v1.set_mode).</summary>
    public void RequestDecorations(WindowDecorations decorations)
    {
        if (_decoration != 0)
        {
            Proxy.Send(_decoration, Op.ToplevelDecorationSetMode, WlArgument.UInt(decorations == WindowDecorations.Client ? 1u : 2u));
            _platform.Flush();
        }
        else
        {
            // No xdg-decoration: the client always draws its own.
            ServerSideDecorations = false;
        }
        UpdateGeometry();
        RequestFrame();
    }

    private (int X, int Y, int Width, int Height) _blurArea;
    private Corners<Pixels> _blurRadii;
    private Corners<Pixels> _clientCornerRadii;

    /// <summary>The rectangles of the last blur region sent (tests).</summary>
    internal List<(int X, int Y, int Width, int Height)> BlurRegion { get; } = [];

    /// <summary>
    /// The corner radii the app draws its window with, so the blur matches the window's shape (Rust's
    /// <c>set_client_corner_radii</c>; Wayland only).
    /// </summary>
    public void SetClientCornerRadii(Corners<Pixels> radii)
    {
        if (radii != _clientCornerRadii)
        {
            _clientCornerRadii = radii;
            UpdateBlur();
            RequestFrame();
        }
    }

    /// <summary>
    /// Covers <paramref name="area"/> with its corners rounded by <paramref name="radii"/> (clamped to half the area) in
    /// one-pixel rows for the corners and one rectangle between them, as Rust's <c>add_rounded_rect</c>: a corner row is
    /// inset by the pixels whose centers lie outside the circle.
    /// </summary>
    internal static void AddRoundedRect((int X, int Y, int Width, int Height) area, Corners<Pixels> radii, Action<int, int, int, int> addRectangle)
    {
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }
        int Clamp(Pixels radius) => Math.Min(Math.Min(Math.Max((int)radius.Value, 0), area.Width / 2), area.Height / 2);
        int topLeft = Clamp(radii.TopLeft), topRight = Clamp(radii.TopRight);
        int bottomLeft = Clamp(radii.BottomLeft), bottomRight = Clamp(radii.BottomRight);
        static int CornerInset(int radius, int row)
        {
            if (row >= radius)
            {
                return 0;
            }
            double y = radius - (row + 0.5);
            double x = Math.Sqrt(((double)radius * radius) - (y * y));
            return (int)Math.Ceiling(radius - x - 0.5);
        }
        foreach ((int leftRadius, int rightRadius, bool bottom) in ((int, int, bool)[])[(topLeft, topRight, false), (bottomLeft, bottomRight, true)])
        {
            for (int row = 0; row < Math.Max(leftRadius, rightRadius); row++)
            {
                int leftInset = CornerInset(leftRadius, row);
                int rightInset = CornerInset(rightRadius, row);
                int width = area.Width - leftInset - rightInset;
                if (width <= 0)
                {
                    continue;
                }
                int y = bottom ? area.Y + area.Height - row - 1 : area.Y + row;
                addRectangle(area.X + leftInset, y, width, 1);
            }
        }
        int topHeight = Math.Max(topLeft, topRight);
        int bottomHeight = Math.Max(bottomLeft, bottomRight);
        int height = area.Height - topHeight - bottomHeight;
        if (height > 0)
        {
            addRectangle(area.X, area.Y + topHeight, area.Width, height);
        }
    }

    /// <summary>
    /// Blurred backgrounds: ext-background-effect-v1 when present, else KDE's blur protocol (as Rust's
    /// update_window). The blur region follows the window size.
    /// </summary>
    private void UpdateBlur()
    {
        if (_disposed)
        {
            return;
        }
        if (_background != WindowBackgroundAppearance.Blurred)
        {
            // No longer blurred: drop the blur (Rust's update_window).
            if (_backgroundEffect != 0)
            {
                Proxy.Destroy(_backgroundEffect, Op.BackgroundEffectSurfaceDestroy);
                _backgroundEffect = 0;
                _blurArea = default;
            }
            else if (_platform.KdeBlurManager != 0 && _kdeBlur != 0)
            {
                Proxy.Send(_platform.KdeBlurManager, Op.KdeBlurManagerUnset, WlArgument.Ptr(_surface));
                Proxy.Destroy(_kdeBlur, Op.KdeBlurRelease);
                _kdeBlur = 0;
            }
            return;
        }
        if (_platform.BackgroundEffectManager != 0)
        {
            if (_backgroundEffect == 0)
            {
                _backgroundEffect = Proxy.Create(_platform.BackgroundEffectManager, Op.BackgroundEffectManagerGetBackgroundEffect,
                    Protocol.BackgroundEffectSurface, WlArgument.NewId, WlArgument.Ptr(_surface));
            }
            // Rust's update_window: the window area without the client inset, its corners rounded as the app drew them.
            (int X, int Y, int Width, int Height) area = InsetByTiling(_size, Inset, _tiling);
            if (_blurArea != area || _blurRadii != _clientCornerRadii)
            {
                _blurArea = area;
                _blurRadii = _clientCornerRadii;
                nint region = Proxy.Create(_platform.Compositor, Op.CompositorCreateRegion, Protocol.Region, WlArgument.NewId);
                BlurRegion.Clear();
                AddRoundedRect(area, _clientCornerRadii, (x, y, w, h) =>
                {
                    BlurRegion.Add((x, y, w, h));
                    Proxy.Send(region, Op.RegionAdd, WlArgument.Int(x), WlArgument.Int(y), WlArgument.Int(w), WlArgument.Int(h));
                });
                Proxy.Send(_backgroundEffect, Op.BackgroundEffectSurfaceSetBlurRegion, WlArgument.Ptr(region));
                Proxy.Destroy(region, Op.RegionDestroy);
            }
        }
        else if (_platform.KdeBlurManager != 0 && _kdeBlur == 0)
        {
            // A null region blurs the whole surface.
            _kdeBlur = Proxy.Create(_platform.KdeBlurManager, Op.KdeBlurManagerCreate, Protocol.KdeBlur, WlArgument.NewId, WlArgument.Ptr(_surface));
            Proxy.Send(_kdeBlur, Op.KdeBlurCommit);
        }
    }

    public WindowBackgroundAppearance BackgroundAppearance => _background;

    /// <summary>
    /// Changes the background (Rust's <c>set_background_appearance</c>): the buffer format and opaque region follow
    /// <see cref="IsTransparent"/>, and the blur is added or removed.
    /// </summary>
    public void SetBackgroundAppearance(WindowBackgroundAppearance appearance)
    {
        if (_background == appearance)
        {
            return;
        }
        _background = appearance;
        UpdateGeometry();
        _blurArea = default;
        UpdateBlur();
        RequestFrame();
    }

    /// <summary>Sets the toplevel's app id (Rust's <c>set_app_id</c>).</summary>
    public void SetAppId(string appId)
    {
        if (_toplevel != 0)
        {
            Proxy.SendString(_toplevel, Op.XdgToplevelSetAppId, appId);
        }
        _appId = appId;
    }

    /// <summary>Wayland windows can hand drags to the compositor (Rust's <c>can_start_external_drag</c>).</summary>
    public bool CanStartExternalDrag => true;

    /// <summary>Starts a <c>wl_data_device</c> drag offering the files as <c>text/uri-list</c> (Rust's <c>start_external_drag</c>).</summary>
    public bool StartExternalDrag(ExternalDragPayload payload) => payload switch
    {
        ExternalDragPayload.Files files => !files.Paths.IsEmpty && _platform.Clipboard.StartDrag(this, [.. files.Paths.Paths.Select(p => p.Path)]),
        _ => false,
    };

    /// <summary>Hidden while the toplevel has the <c>suspended</c> state (xdg-shell v6), as in Rust.</summary>
    public WindowVisibility Visibility { get; private set; } = WindowVisibility.Visible;

    private WindowVisibility _pendingVisibility = WindowVisibility.Visible;

    public void Minimize()
    {
        if (_toplevel != 0)
        {
            Proxy.Send(_toplevel, Op.XdgToplevelSetMinimized);
        }
    }

    private Tiling _tiling;
    private Tiling _pendingTiling;
    private Size<Pixels>? _restoreSize;

    public bool IsMaximized => _maximized;

    public Decorations Decorations => ServerSideDecorations ? Decorations.Server : Decorations.Client(_tiling);

    public void StartWindowMove()
    {
        if (_platform.Seat != 0 && _toplevel != 0)
        {
            Proxy.Send(_toplevel, Op.XdgToplevelMove, WlArgument.Ptr(_platform.Seat), WlArgument.UInt(_platform.LastInputSerial));
            _platform.Flush();
        }
    }

    public void StartWindowResize(ResizeEdge edge)
    {
        if (_platform.Seat == 0 || _toplevel == 0)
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
        if (_platform.Seat != 0 && _toplevel != 0)
        {
            Proxy.Send(_toplevel, Op.XdgToplevelShowWindowMenu, WlArgument.Ptr(_platform.Seat), WlArgument.UInt(_platform.LastInputSerial),
                WlArgument.Int((int)position.X.Value), WlArgument.Int((int)position.Y.Value));
            _platform.Flush();
        }
    }

    public void TitlebarDoubleClick() => Zoom();

    public void Zoom()
    {
        if (_toplevel != 0)
        {
            Proxy.Send(_toplevel, _maximized ? Op.XdgToplevelUnsetMaximized : Op.XdgToplevelSetMaximized);
        }
    }

    public void ToggleFullscreen()
    {
        if (_toplevel == 0)
        {
            return;
        }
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
        if (_layerSurface != 0)
        {
            // Layer surfaces wait for the compositor's configure before the drawable size changes.
            RequestLayerSize(size);
            Proxy.Send(_surface, Op.SurfaceCommit);
            _platform.Flush();
            return;
        }
        if (_maximized || _fullscreen)
        {
            return;
        }
        if (_popup != 0)
        {
            // The configure reply drives the buffer resize.
            RepositionPopup(size);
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
            UpdateGeometry();
            _platform.Enqueue(new PendingEvent(this, PendingEventKind.Resize));
        }
    }

    private void SetSizeLimits(Size<Pixels> min, Size<Pixels>? max)
    {
        if (_toplevel == 0)
        {
            return;
        }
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
        _inputHandler = handler;
        _platform.UpdateIme();
    }

    /// <summary>Dispatches input and, for unhandled key presses, types the key's character (Rust's handle_input).</summary>
    internal void HandleInput(PlatformInput input)
    {
        if (IsBlocked)
        {
            return;
        }
        DispatchEventResult? result = Callbacks.Input?.Invoke(input);
        if (result is { Propagate: false })
        {
            return;
        }
        // Only shift may be held when typing text.
        if (input is KeyDownEvent keyDown && (keyDown.Keystroke.Modifiers & ~Modifiers.Shift) == 0
            && keyDown.Keystroke.KeyChar is { } keyChar && _inputHandler is { } handler)
        {
            handler.ReplaceTextInRange(null, keyChar);
        }
    }

    /// <summary>Applies input method or Compose output to the input handler (Rust's ImeInput::dispatch).</summary>
    internal void HandleIme(ImeInput ime)
    {
        if (IsBlocked || _inputHandler is not { } handler)
        {
            return;
        }
        switch (ime.Kind)
        {
            case ImeInputKind.InsertText:
                handler.ReplaceTextInRange(null, ime.Text);
                break;
            case ImeInputKind.SetMarkedText:
                handler.ReplaceAndMarkTextInRange(null, ime.Text, ime.Selection);
                break;
            case ImeInputKind.UnmarkText:
                handler.UnmarkText();
                break;
            case ImeInputKind.DeleteSurrounding:
                if (ime.Selection is { } surrounding)
                {
                    handler.ReplaceTextInRange(surrounding, "");
                }
                break;
            case ImeInputKind.DeleteText:
                if (handler.MarkedTextRange() is { } marked)
                {
                    handler.ReplaceTextInRange(marked, "");
                }
                break;
        }
    }

    /// <summary>
    /// Where the input method's candidate window goes (Rust's <c>ime_candidate_bounds</c>): the start of
    /// the composing text on the caret's line, else the caret.
    /// </summary>
    internal Bounds<Pixels>? ImeCandidateBounds()
    {
        if (_inputHandler is not { } handler || handler.SelectedTextRange() is not { } selection)
        {
            return null;
        }
        if (handler.MarkedTextRange() is { } marked)
        {
            int markedStart = marked.Start.Value;
            int lineStart = markedStart;
            int caret = selection.Range.End.Value;
            if (handler.BoundsForRange(new Range(caret, caret)) is { } caretBounds)
            {
                for (int i = caret - 1; i >= markedStart; i--)
                {
                    if (handler.BoundsForRange(new Range(i, i)) is { } b && Math.Abs(b.Origin.Y.Value - caretBounds.Origin.Y.Value) > 0.1f)
                    {
                        lineStart = i + 1;
                        break;
                    }
                }
            }
            return handler.BoundsForRange(new Range(lineStart, lineStart));
        }
        int offset = selection.Reversed ? selection.Range.Start.Value : selection.Range.End.Value;
        return handler.BoundsForRange(new Range(offset, offset));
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
            // A pending forced render (after a device recovery) goes with the next frame request, as in Rust.
            bool force = _forceRender;
            _forceRender = false;
            Callbacks.RequestFrame?.Invoke(new RequestFrameOptions { ForceRender = force });
            if (!_disposed)
            {
                _platform.AfterFrame(this);
            }
        }
        if (_needsCommit && !_disposed)
        {
            // An acknowledged configure must be followed by a commit even when GPUI had nothing to draw.
            Proxy.Send(_surface, Op.SurfaceCommit);
            _needsCommit = false;
        }
    }

    /// <summary>Renders <paramref name="scene"/> with the software renderer offscreen (Rust's <c>render_to_image</c>).</summary>
    public BgraImage RenderToImage(Scene scene) => _vulkan is not null
        ? throw new NotSupportedException("render_to_image needs the software renderer (the scene's sprites live in the Vulkan atlas)")
        : _renderer.RenderToImage(scene, new Size<DevicePixels>(Math.Max(1, (int)MathF.Round(_size.Width.Value * ScaleFactor)), Math.Max(1, (int)MathF.Round(_size.Height.Value * ScaleFactor))));

    public void Draw(Scene scene)
    {
        if (!Configured || _disposed)
        {
            return;
        }
        float scale = ScaleFactor;
        int width = Math.Max(1, (int)MathF.Round(_size.Width.Value * scale));
        int height = Math.Max(1, (int)MathF.Round(_size.Height.Value * scale));
        if (_vulkan is { } vulkan)
        {
            ApplyBufferScale();
            // Ask for the next frame callback before Vulkan commits, so it belongs to that commit.
            _frameCallback = Proxy.Create(_surface, Op.SurfaceFrame, Protocol.Callback, WlArgument.NewId);
            Proxy.AddListener(_frameCallback, Listeners.FrameCallback, _self);
            if (vulkan.TryDraw(scene, width, height, out bool repaint) && !repaint)
            {
                _needsCommit = false;
                CommittedFrames++;
                return;
            }
            Wl.wl_proxy_destroy(_frameCallback);
            _frameCallback = 0;
            if (repaint)
            {
                // The device was recreated in place with a new atlas: nothing was committed; render everything again
                // with it (cached views too, whose replayed sprites point at the old atlas).
                _frameRequested = true;
                _forceRender = true;
                return;
            }
            // This scene's sprites live in the Vulkan atlas: render again next frame with the software atlas.
            vulkan.Dispose();
            _vulkan = null;
            _forceRender = true;
            _frameRequested = true;
            return;
        }
        if (_framebuffer.Width != width || _framebuffer.Height != height)
        {
            _framebuffer.Resize(width, height);
        }
        _renderer.Draw(scene, _framebuffer);

        // Damage only what changed since the frame the compositor shows (computed before a buffer is
        // reused, since the last committed one may be the free one).
        (int X, int Y, int Width, int Height)? damage = LastCommittedBuffer is { } previous && previous.Width == width && previous.Height == height
            && previous.Format == Format && _appliedBufferScale == (_viewport != 0 && _fractionalScale120 != 0 ? 1 : _bufferScale)
            ? ChangedRegion(previous.Pixels, _framebuffer.Pixels, width, height)
            : (0, 0, width, height);
        if (damage is null && !_needsCommit)
        {
            // Nothing changed: keep the last buffer, but still pace the next frame on the compositor's
            // frame callback (a commit without attach), so continuous redraws don't spin.
            SkippedFrames++;
            _frameCallback = Proxy.Create(_surface, Op.SurfaceFrame, Protocol.Callback, WlArgument.NewId);
            Proxy.AddListener(_frameCallback, Listeners.FrameCallback, _self);
            Proxy.Send(_surface, Op.SurfaceCommit);
            return;
        }

        ShmBuffer? buffer = AcquireBuffer(width, height);
        if (buffer is null)
        {
            // Every buffer is still held by the compositor; try again on the next frame.
            _frameRequested = true;
            return;
        }
        _framebuffer.Pixels.CopyTo(buffer.Pixels);

        ApplyBufferScale();

        Proxy.Send(_surface, Op.SurfaceAttach, WlArgument.Ptr(buffer.Proxy), WlArgument.Int(0), WlArgument.Int(0));
        LastDamage = damage ?? default;
        if (damage is { } rect)
        {
            if (Wl.wl_proxy_get_version(_surface) >= 4)
            {
                Proxy.Send(_surface, Op.SurfaceDamageBuffer, WlArgument.Int(rect.X), WlArgument.Int(rect.Y), WlArgument.Int(rect.Width), WlArgument.Int(rect.Height));
            }
            else
            {
                Proxy.Send(_surface, Op.SurfaceDamage, WlArgument.Int(0), WlArgument.Int(0), WlArgument.Int(int.MaxValue), WlArgument.Int(int.MaxValue));
            }
        }
        _frameCallback = Proxy.Create(_surface, Op.SurfaceFrame, Protocol.Callback, WlArgument.NewId);
        Proxy.AddListener(_frameCallback, Listeners.FrameCallback, _self);
        Proxy.Send(_surface, Op.SurfaceCommit);
        buffer.Busy = true;
        _needsCommit = false;
        LastCommittedBuffer = buffer;
        CommittedFrames++;
    }

    /// <summary>The buffer region damaged by the last commit (tests).</summary>
    internal (int X, int Y, int Width, int Height) LastDamage { get; private set; }

    /// <summary>Frames GPUI drew that matched the shown one, so nothing was committed (tests).</summary>
    internal int SkippedFrames { get; private set; }

    /// <summary>
    /// The bounding box of the pixels that differ between two frames, or null if none do. Rows compare
    /// with vectorized span equality; only differing rows are scanned for their first and last change.
    /// </summary>
    internal static (int X, int Y, int Width, int Height)? ChangedRegion(ReadOnlySpan<uint> before, ReadOnlySpan<uint> after, int width, int height)
    {
        int top = -1, bottom = -1, left = width, right = -1;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<uint> a = before.Slice(y * width, width);
            ReadOnlySpan<uint> b = after.Slice(y * width, width);
            int first = a.CommonPrefixLength(b);
            if (first == width)
            {
                continue;
            }
            int last = width - 1;
            while (last > first && a[last] == b[last])
            {
                last--;
            }
            if (top < 0)
            {
                top = y;
            }
            bottom = y;
            left = Math.Min(left, first);
            right = Math.Max(right, last);
        }
        return top < 0 ? null : (left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>Sets the buffer scale (integer scale) or viewport destination (fractional) for the next commit.</summary>
    private void ApplyBufferScale()
    {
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
    }

    private ShmBuffer? AcquireBuffer(int width, int height)
    {
        ShmBuffer? free = null;
        for (int i = _buffers.Count - 1; i >= 0; i--)
        {
            ShmBuffer candidate = _buffers[i];
            if (candidate.Width != width || candidate.Height != height || candidate.Format != Format)
            {
                // Stale size or format: the compositor keeps its own mapping, so it can go even while busy.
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
        var created = ShmBuffer.Create(_platform.Shm, width, height, Format);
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
        bool maximized = false, fullscreen = false, activated = false, suspended = false;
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
                case 9: suspended = true; break;
                default: break;
            }
        }
        _pendingVisibility = suspended ? WindowVisibility.Hidden : WindowVisibility.Visible;
        _pendingTiling = maximized || fullscreen ? Tiling.Tiled : new Tiling(top, left, right, bottom);
        _pendingConfigure = (width, height, maximized, fullscreen, activated);
    }

    internal void OnXdgSurfaceConfigure(uint serial)
    {
        Proxy.Send(_xdgSurface, Op.XdgSurfaceAckConfigure, WlArgument.UInt(serial));
        var (width, height, maximized, fullscreen, _) = _pendingConfigure;
        bool wasTiled = _maximized || _fullscreen;
        if (!wasTiled && (maximized || fullscreen) && Configured)
        {
            _restoreSize = _size;
        }
        _maximized = maximized;
        _fullscreen = fullscreen;
        _tiling = _pendingTiling;
        if (_pendingVisibility != Visibility)
        {
            Visibility = _pendingVisibility;
            _platform.Enqueue(new PendingEvent(this, PendingEventKind.VisibilityChanged));
        }
        Size<Pixels> size;
        if (maximized || fullscreen)
        {
            size = new Size<Pixels>(width > 0 ? width : _size.Width, height > 0 ? height : _size.Height);
        }
        else if (width > 0 && height > 0)
        {
            // Floating sizes are window geometry, which excludes the inset.
            size = WindowedSize(width, height, Inset, _tiling);
        }
        else
        {
            // 0 means "you choose": the size before maximizing, else ours (Rust's windowed_size fallback).
            size = wasTiled && _restoreSize is { } restore ? restore : _size;
        }
        bool first = !Configured;
        Configured = true;
        _needsCommit = true;
        if (first || size != _size)
        {
            _size = size;
            _platform.Enqueue(new PendingEvent(this, PendingEventKind.Resize));
            UpdateBlur();
        }
        UpdateGeometry();
    }

    internal void OnToplevelClose() => _platform.Enqueue(new PendingEvent(this, PendingEventKind.CloseRequested));

    // ---- layer shell (Rust's WaylandLayerSurfaceState) ------------------------------------

    /// <summary>The layer surface, for <see cref="WindowKind.LayerShell"/> windows (tests).</summary>
    internal nint LayerSurfaceHandle => _layerSurface;

    /// <summary>The last size requested with <c>set_size</c>, in surface units; zero on an axis left to the compositor.</summary>
    internal (uint Width, uint Height) LayerRequestedSize => _layerRequestedSize;

    private static uint WaylandLayer(Gpui.LayerShell.Layer layer) => layer switch
    {
        Gpui.LayerShell.Layer.Background => 0,
        Gpui.LayerShell.Layer.Bottom => 1,
        Gpui.LayerShell.Layer.Top => 2,
        Gpui.LayerShell.Layer.Overlay => 3,
    };

    private static uint WaylandKeyboardInteractivity(Gpui.LayerShell.KeyboardInteractivity value) => value switch
    {
        Gpui.LayerShell.KeyboardInteractivity.None => 0,
        Gpui.LayerShell.KeyboardInteractivity.Exclusive => 1,
        Gpui.LayerShell.KeyboardInteractivity.OnDemand => 2,
    };

    private void RequestLayerSize(Size<Pixels> size)
    {
        _layerRequestedSize = ((uint)Math.Max(0, size.Width.Value), (uint)Math.Max(0, size.Height.Value));
        Proxy.Send(_layerSurface, Op.LayerSurfaceSetSize, WlArgument.UInt(_layerRequestedSize.Width), WlArgument.UInt(_layerRequestedSize.Height));
    }

    /// <summary>
    /// The size a configure gives the surface (Rust's <c>configured_size</c>): per axis, the requested size, else the
    /// compositor's suggestion, else the current size.
    /// </summary>
    internal static Size<Pixels> LayerConfiguredSize((uint Width, uint Height) requested, uint width, uint height, Size<Pixels> current)
    {
        static Pixels Resolve(uint requested, uint suggested, Pixels current) => (requested, suggested) switch
        {
            (0, 0) => current,
            (0, _) => new Pixels(suggested),
            _ => new Pixels(requested),
        };
        return new Size<Pixels>(Resolve(requested.Width, width, current.Width), Resolve(requested.Height, height, current.Height));
    }

    /// <summary>
    /// An exclusive edge must be a single edge the surface is anchored to, or the compositor raises a fatal protocol
    /// error; anything else is ignored (with a warning, as in Rust). Returns whether it applied.
    /// </summary>
    private bool ApplyExclusiveEdge(Gpui.LayerShell.Anchor edge)
    {
        if (System.Numerics.BitOperations.PopCount((uint)edge) == 1 && (_layerAnchor & edge) == edge && Wl.wl_proxy_get_version(_layerSurface) >= 5)
        {
            Proxy.Send(_layerSurface, Op.LayerSurfaceSetExclusiveEdge, WlArgument.UInt((uint)edge));
            return true;
        }
        Console.Error.WriteLine($"ignoring exclusive edge {edge}: must be a single edge of the surface anchor {_layerAnchor}");
        return false;
    }

    public void SetExclusiveZone(Pixels zone)
    {
        if (_layerSurface != 0)
        {
            Proxy.Send(_layerSurface, Op.LayerSurfaceSetExclusiveZone, WlArgument.Int((int)zone.Value));
            // Commit to apply it now rather than with the next frame.
            Proxy.Send(_surface, Op.SurfaceCommit);
            _platform.Flush();
        }
    }

    public void SetExclusiveEdge(Gpui.LayerShell.Anchor edge)
    {
        if (_layerSurface != 0 && ApplyExclusiveEdge(edge))
        {
            Proxy.Send(_surface, Op.SurfaceCommit);
            _platform.Flush();
        }
    }

    internal void OnLayerSurfaceConfigure(uint serial, uint width, uint height)
    {
        Proxy.Send(_layerSurface, Op.LayerSurfaceAckConfigure, WlArgument.UInt(serial));
        Size<Pixels> size = LayerConfiguredSize(_layerRequestedSize, width, height, _size);
        size = new Size<Pixels>(Math.Max(1, size.Width.Value), Math.Max(1, size.Height.Value));
        bool first = !Configured;
        Configured = true;
        _needsCommit = true;
        if (first || size != _size)
        {
            _size = size;
            _platform.Enqueue(new PendingEvent(this, PendingEventKind.Resize));
            UpdateBlur();
        }
        UpdateGeometry();
    }

    /// <summary>Unlike an xdg toplevel's close, this isn't a request: the surface is gone.</summary>
    internal void OnLayerSurfaceClosed() => _platform.Enqueue(new PendingEvent(this, PendingEventKind.Closed));

    /// <summary>The compositor chose a decoration mode; it applies with the next configure, which follows.</summary>
    internal void OnDecorationConfigure(uint mode)
    {
        bool server = mode == 2;
        if (server != ServerSideDecorations)
        {
            ServerSideDecorations = server;
            // Transparency and the inset change with the mode (Rust calls appearance_changed here).
            _platform.Enqueue(new PendingEvent(this, PendingEventKind.AppearanceChanged));
            UpdateGeometry();
        }
    }

    internal void OnSurfaceEnter(nint output)
    {
        _outputs.Add(output);
        UpdateScale();
        UpdateDisplay();
    }

    internal void OnSurfaceLeave(nint output)
    {
        _outputs.Remove(output);
        UpdateScale();
        UpdateDisplay();
    }

    /// <summary>The output the window is on: of those it entered, the one with the largest scale (Rust's <c>primary_output_scale</c>).</summary>
    internal nint DisplayOutput { get; private set; }

    /// <summary>
    /// Picks the window's display among the entered outputs, keeping the current one unless another has a larger scale,
    /// and keeping the one the surface last left while it is on no output; reports a change (Rust's display_changed).
    /// </summary>
    private void UpdateDisplay()
    {
        nint previous = DisplayOutput;
        WaylandOutput? current = _outputs.Count == 0 || _outputs.Contains(previous)
            ? _platform.Outputs.FirstOrDefault(o => o.ProxyHandle == previous)
            : null;
        foreach (WaylandOutput output in _platform.Outputs)
        {
            if (_outputs.Contains(output.ProxyHandle) && (current is null || output.Scale > current.Scale))
            {
                current = output;
            }
        }
        DisplayOutput = current?.ProxyHandle ?? 0;
        UpdateSubpixelLayout(current);
        if (DisplayOutput != previous)
        {
            _platform.Enqueue(new PendingEvent(this, PendingEventKind.DisplayChanged));
        }
    }

    /// <summary>Whether subpixel text is laid out for a BGR panel: the window's display reports horizontal BGR (Rust's <c>update_subpixel_layout</c>).</summary>
    internal bool SubpixelLayoutIsBgr { get; private set; }

    private void UpdateSubpixelLayout(WaylandOutput? display)
    {
        SubpixelLayoutIsBgr = display?.Subpixel == WaylandOutput.SubpixelHorizontalBgr;
        _renderer.SubpixelLayoutIsBgr = SubpixelLayoutIsBgr;
        _vulkan?.SetSubpixelLayout(SubpixelLayoutIsBgr);
    }

    /// <summary>
    /// Subpixel text needs a renderer that can blend per channel: the software renderer always can, Vulkan with
    /// dual-source blending (Rust: the GPU context's <c>supports_dual_source_blending</c>).
    /// </summary>
    public bool IsSubpixelRenderingSupported => _vulkan?.SupportsSubpixelRendering ?? true;

    /// <summary>
    /// What renders the window (Rust's <c>gpu_specs</c>): the Vulkan device, or GPUI's software renderer (software
    /// emulated by definition; Rust has no software renderer to report).
    /// </summary>
    public GpuSpecs? GpuSpecs => _vulkan?.GpuSpecs ?? SoftwareRendererSpecs;

    internal static readonly GpuSpecs SoftwareRendererSpecs = new(true, "GPUI software renderer", "Gpui.Renderer.Software", "");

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
        A11y?.Dispose();
        _platform.ForgetWindow(this);
        if (_parent is { } parent && parent._children.Remove(this) && !parent.IsDisposed)
        {
            // An unblocked parent shows its own cursor again.
            _platform.ApplyCursor(parent);
        }
        foreach (WaylandWindow child in _children.Keys)
        {
            child._parent = null;
        }
        _children.Clear();
        _vulkan?.Dispose();
        _vulkan = null;
        foreach (nint token in _activationTokens)
        {
            Proxy.Destroy(token, Op.ActivationTokenDestroy);
        }
        _activationTokens.Clear();
        Proxy.Destroy(_backgroundEffect, Op.BackgroundEffectSurfaceDestroy);
        Proxy.Destroy(_kdeBlur, Op.KdeBlurRelease);
        _backgroundEffect = _kdeBlur = 0;
        if (_frameCallback != 0)
        {
            Wl.wl_proxy_destroy(_frameCallback);
            _frameCallback = 0;
        }
        Proxy.Destroy(_exported, Op.XdgExportedDestroy);
        _exported = 0;
        Proxy.Destroy(_decoration, Op.ToplevelDecorationDestroy);
        Proxy.Destroy(_viewport, Op.ViewportDestroy);
        Proxy.Destroy(_fractional, Op.FractionalScaleDestroy);
        // The dialog goes before its toplevel, so the compositor can unapply its effects explicitly (as Rust).
        Proxy.Destroy(_dialog, Op.DialogDestroy);
        _dialog = 0;
        Proxy.Destroy(_toplevel, Op.XdgToplevelDestroy);
        Proxy.Destroy(_popup, Op.XdgPopupDestroy);
        _popup = 0;
        Proxy.Destroy(_xdgSurface, Op.XdgSurfaceDestroy);
        Proxy.Destroy(_layerSurface, Op.LayerSurfaceDestroy);
        Proxy.Destroy(_surface, Op.SurfaceDestroy);
        _decoration = _viewport = _fractional = _toplevel = _xdgSurface = _layerSurface = _surface = 0;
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
