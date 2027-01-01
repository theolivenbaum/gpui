using Gpui.Platform.Android.Accessibility;
using Gpui.Platform.Android.Rendering;
using Gpui.Renderer.Software;

namespace Gpui.Platform.Android;

/// <summary>
/// A GPUI window on Android: it fills the activity, which draws edge to edge, so its bounds are the surface's and
/// <see cref="Insets"/> reports the system bars, display cutout and soft keyboard (announced through
/// <see cref="PlatformWindowCallbacks.InsetsChanged"/>). It draws with the platform's preferred
/// renderer (<see cref="AndroidRendererChoice"/>) while it holds the surface, and keeps a software renderer whose atlas
/// serves frames painted while there is no surface (before <c>surfaceCreated</c>, while stopped) and after a Vulkan
/// failure.
/// </summary>
public sealed class AndroidWindow : IPlatformWindow
{
    private readonly AndroidPlatform _platform;
    private readonly SoftwareRenderer _software = new();
    private IAndroidPresenter? _presenter;
    private bool _vulkanFailed;
    private nint _surface;
    private int _deviceWidth;
    private int _deviceHeight;
    private Size<Pixels> _size;
    private float _scale;
    private bool _frameRequested = true;
    private bool _forceRender;
    private bool _visible;
    private bool _active;
    private bool _disposed;

    internal AndroidWindow(AndroidPlatform platform, WindowParams options)
    {
        _platform = platform;
        _scale = platform.Density;
        (int width, int height) = platform.SurfaceSize;
        (_deviceWidth, _deviceHeight) = (width, height);
        _size = new Size<Pixels>(width / _scale, height / _scale);
        _visible = platform.IsVisible;
        _active = platform.IsResumed;
        Title = options.Options.Titlebar?.Title?.ToString();
    }

    public PlatformWindowCallbacks Callbacks { get; } = new();

    public Bounds<Pixels> Bounds => new(default, _size);

    public WindowBounds WindowBounds => Gpui.WindowBounds.Fullscreen(Bounds);

    public Size<Pixels> ContentSize => _size;

    public float ScaleFactor => _scale;

    public WindowAppearance Appearance => _platform.WindowAppearance;

    public Point<Pixels> MousePosition { get; private set; } = new(-1, -1);

    public Modifiers Modifiers { get; private set; }

    public bool IsActive => _active;

    public bool IsHovered => MousePosition.X.Value >= 0;

    public IPlatformAtlas SpriteAtlas => _presenter?.Atlas ?? _software.Atlas;

    public WindowVisibility Visibility => _visible && _surface != 0 ? WindowVisibility.Visible : WindowVisibility.Hidden;

    public WindowInsets Insets => new(_platform.SafeArea, _platform.ImeInset, _platform.CornerRadii);

    public GpuSpecs? GpuSpecs => _presenter?.GpuSpecs;

    public string? Title { get; private set; }

    /// <summary>The renderer drawing frames now, or null without a surface.</summary>
    public AndroidRendererKind? Renderer => _presenter?.Kind;

    /// <summary>Frames presented to the surface.</summary>
    public int FramesPresented { get; private set; }

    internal IPlatformInputHandler? InputHandler { get; private set; }

    /// <summary>The window's accessibility tree for the view's <c>AccessibilityNodeProvider</c> (null until GPUI connects it).</summary>
    public AndroidA11yAdapter? Accessibility { get; private set; }

    /// <summary>The surface's size in physical pixels.</summary>
    internal (int Width, int Height) DeviceSize => (_deviceWidth, _deviceHeight);

    public void SetTitle(string title) => Title = title;

    public void Activate()
    {
    }

    public void Minimize() => _platform.Host.MoveToBack();

    public void Zoom()
    {
    }

    public void ToggleFullscreen()
    {
    }

    /// <summary>The activity decides the window's size.</summary>
    public void Resize(Size<Pixels> size)
    {
    }

    public void SetCursorStyle(CursorStyle style)
    {
    }

    public void RequestFrame()
    {
        _frameRequested = true;
        if (ReferenceEquals(_platform.Top, this))
        {
            _platform.RequestVsync();
        }
    }

    public void SetInputHandler(IPlatformInputHandler? handler)
    {
        InputHandler = handler;
        _platform.SetInputHandler(this, handler);
    }

    public void ShowSoftKeyboard() => _platform.SetSoftKeyboardVisible(this, true);

    public void HideSoftKeyboard() => _platform.SetSoftKeyboardVisible(this, false);

    public void A11yInit(A11yCallbacks callbacks) => Accessibility = new AndroidA11yAdapter(_platform, this, callbacks);

    public void A11yTreeUpdate(A11yTreeUpdate update) => Accessibility?.Update(update);

    public void SetTextInputConfiguration(TextInputConfiguration configuration) => _platform.SetTextInputConfiguration(this, configuration);

    public void TextInputStateChanged(TextInputStateChange change) => _platform.TextInputStateChanged(this, change);

    // ---- Frames -------------------------------------------------------------------------------------------------

    /// <summary>At vsync: asks GPUI for a frame if one was requested. True if another frame is wanted.</summary>
    internal bool PresentIfRequested()
    {
        if (!_frameRequested || _surface == 0 || !_visible || _disposed)
        {
            return false;
        }
        _frameRequested = false;
        bool force = _forceRender;
        _forceRender = false;
        Callbacks.RequestFrame?.Invoke(new RequestFrameOptions { ForceRender = force });
        return _frameRequested;
    }

    public void Draw(Scene scene)
    {
        if (_disposed || _surface == 0 || !_visible)
        {
            // Nowhere to show it: draw everything again once the surface is back.
            _forceRender = true;
            return;
        }
        IAndroidPresenter presenter = _presenter ??= CreatePresenter();
        long start = _platform.TraceFrames ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        PresentResult result = presenter.Present(scene, _deviceWidth, _deviceHeight);
        if (_platform.TraceFrames)
        {
            Console.WriteLine($"gpui: frame {FramesPresented + 1} {presenter.Kind} {_deviceWidth}x{_deviceHeight} {result} in {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:0.0} ms");
        }
        switch (result)
        {
            case PresentResult.Presented:
                FramesPresented++;
                _platform.AfterFrame(this);
                break;
            case PresentResult.Repaint:
                // A new atlas: render cached views again too, whose replayed sprites point at the old one.
                ForceRedraw();
                break;
            case PresentResult.Failed:
                _vulkanFailed = true;
                _presenter = null;
                presenter.Dispose();
                ForceRedraw();
                break;
        }
    }

    private IAndroidPresenter CreatePresenter()
    {
        if (_platform.PreferredRenderer == AndroidRendererKind.Vulkan && !_vulkanFailed)
        {
            if (_platform.Surfaces.CreateVulkan(_surface, out string? error) is { } vulkan)
            {
                // Frames painted before this used the software atlas.
                ForceRedraw();
                return vulkan;
            }
            _vulkanFailed = true;
            Console.Error.WriteLine($"gpui: Vulkan unavailable ({error}); using the software renderer.");
        }
        return _platform.Surfaces.CreateSoftware(_surface, _software);
    }

    private void ForceRedraw()
    {
        _forceRender = true;
        RequestFrame();
    }

    // ---- Surface and lifecycle (called by the platform) ---------------------------------------------------------

    internal void Attach(nint surface, int width, int height)
    {
        _surface = surface;
        _visible = _platform.IsVisible;
        SurfaceResized(width, height);
        Callbacks.VisibilityChange?.Invoke(Visibility);
        ForceRedraw();
    }

    /// <summary>Releases the surface (it is being destroyed, or another window took it).</summary>
    internal void Detach()
    {
        if (_surface == 0)
        {
            return;
        }
        IAndroidPresenter? presenter = _presenter;
        _presenter = null;
        _surface = 0;
        presenter?.Dispose();
        Callbacks.VisibilityChange?.Invoke(Visibility);
    }

    internal void SurfaceResized(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }
        (_deviceWidth, _deviceHeight) = (width, height);
        UpdateSize();
    }

    /// <summary>Recomputes the logical size from the surface and the density; tells GPUI if it changed.</summary>
    internal void UpdateSize()
    {
        float scale = _platform.Density;
        var size = new Size<Pixels>(_deviceWidth / scale, _deviceHeight / scale);
        if (size == _size && scale == _scale)
        {
            return;
        }
        (_size, _scale) = (size, scale);
        Callbacks.Resize?.Invoke(size, scale);
        RequestFrame();
    }

    internal void NotifyInsetsChanged()
    {
        Callbacks.InsetsChanged?.Invoke(Insets);
        RequestFrame();
    }

    internal void SetVisible(bool visible)
    {
        if (_visible == visible)
        {
            return;
        }
        _visible = visible;
        Callbacks.VisibilityChange?.Invoke(Visibility);
        if (visible)
        {
            ForceRedraw();
        }
    }

    internal void SetActive(bool active)
    {
        if (_active == active)
        {
            return;
        }
        _active = active;
        Callbacks.ActiveStatusChange?.Invoke(active);
    }

    internal DispatchEventResult? Dispatch(PlatformInput input)
    {
        if (_disposed)
        {
            return null;
        }
        switch (input)
        {
            case MouseExitEvent exit:
                MousePosition = new Point<Pixels>(-1, -1);
                Modifiers = exit.Modifiers;
                break;
            case MouseEvent mouse:
                MousePosition = mouse.Position;
                Modifiers = mouse.Modifiers;
                break;
            case KeyDownEvent key:
                Modifiers = key.Keystroke.Modifiers;
                break;
            case ModifiersChangedEvent changed:
                Modifiers = changed.Modifiers;
                break;
            default:
                break;
        }
        return Callbacks.Input?.Invoke(input);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Accessibility?.Close();
        Detach();
        _platform.Remove(this);
    }
}
