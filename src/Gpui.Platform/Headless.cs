using Gpui.Renderer.Software;
using Gpui.Scheduler;

namespace Gpui.Platform;

/// <summary>
/// A real-time platform with no display: windows render with the software renderer into
/// framebuffers, which can be saved as PNG. Useful on CI and for screenshots.
/// </summary>
public sealed class HeadlessPlatform(IPlatformTextSystem textSystem, MainThreadDispatcher? dispatcher = null) : IPlatform
{
    private readonly MainThreadDispatcher _dispatcher = dispatcher ?? new MainThreadDispatcher();
    private readonly List<HeadlessWindow> _windows = [];
    private readonly Dictionary<ClipboardKind, ClipboardItem> _clipboards = [];
    private bool _quit;

    public IDispatcher Dispatcher => _dispatcher;

    public IPlatformTextSystem TextSystem { get; } = textSystem;

    public IReadOnlyList<HeadlessWindow> Windows => _windows;

    public IReadOnlyList<IPlatformDisplay> Displays { get; } = [new HeadlessDisplay()];

    public IPlatformDisplay? PrimaryDisplay => Displays[0];

    public WindowAppearance WindowAppearance => WindowAppearance.Light;

    public string CompositorName => "headless";

    public void Run(Action onFinishLaunching)
    {
        // Run can follow a Quit (see LinuxPlatform).
        _quit = false;
        onFinishLaunching();
        while (!_quit)
        {
            _dispatcher.DrainMainThreadQueue(TimeSpan.FromMilliseconds(16));
            bool pending = false;
            foreach (HeadlessWindow window in _windows.ToArray())
            {
                pending |= window.PresentIfRequested();
            }
            if (!_quit && !_dispatcher.HasMainThreadWork)
            {
                _dispatcher.WaitForWork(pending ? TimeSpan.FromMilliseconds(16) : TimeSpan.FromMilliseconds(250));
            }
        }
    }

    /// <summary>Follows the convention of the OS backend this stands in for: macOS apps keep running without windows.</summary>
    public bool QuitsAfterLastWindowByDefault => !OperatingSystem.IsMacOS();

    public void Quit()
    {
        _quit = true;
        _dispatcher.DispatchOnMainThread(new Runnable(static _ => { }, null), Priority.High);
    }

    public void Activate(bool ignoringOtherApps)
    {
    }

    public IPlatformWindow OpenWindow(WindowId id, WindowParams options)
    {
        var window = new HeadlessWindow(options);
        _windows.Add(window);
        window.Disposed = () => _windows.Remove(window);
        return window;
    }

    /// <summary>Every clipboard is kept in memory, one entry per kind.</summary>
    public void WriteClipboard(ClipboardKind kind, ClipboardItem item) => _clipboards[kind] = item;

    public ClipboardItem? ReadClipboard(ClipboardKind kind) => _clipboards.GetValueOrDefault(kind);

    public void OpenUrl(string url)
    {
    }

    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) => Task.FromResult<IReadOnlyList<string>?>(null);

    public Task<string?> PromptForNewPath(string directory, string? suggestedName) => Task.FromResult<string?>(null);

    private sealed class HeadlessDisplay : IPlatformDisplay
    {
        public DisplayId Id => new(0);

        public Bounds<Pixels> Bounds => new(default, new Size<Pixels>(1920, 1080));

        public Bounds<Pixels> VisibleBounds => Bounds;

        public float ScaleFactor => 1f;
    }
}

/// <summary>A window that renders into an in-memory framebuffer.</summary>
public sealed class HeadlessWindow(WindowParams options) : IPlatformWindow
{
    private readonly SoftwareRenderer _renderer = new();
    private Bounds<Pixels> _bounds = options.Bounds;
    private bool _frameRequested = true;

    public Framebuffer Framebuffer { get; } = new();

    public int FramesPresented { get; private set; }

    /// <summary>
    /// Raised after each presented frame. Opening a window already draws and presents its first frame (Rust's
    /// <c>open_window_sync</c>), so a handler added after <c>OpenWindow</c> sees only later frames, and an idle window
    /// presents none: to act on the first frame use <see cref="WhenPresented"/>.
    /// </summary>
    public event Action<HeadlessWindow>? Presented;

    /// <summary>
    /// Runs <paramref name="callback"/> once, on the main thread: now if a frame was already presented, else after the
    /// next one. Screenshots use it: the frame drawn by <c>OpenWindow</c> is presented before the caller can subscribe
    /// to <see cref="Presented"/>.
    /// </summary>
    public void WhenPresented(Action<HeadlessWindow> callback)
    {
        if (FramesPresented > 0)
        {
            callback(this);
            return;
        }
        void Once(HeadlessWindow window)
        {
            Presented -= Once;
            callback(window);
        }
        Presented += Once;
    }

    public PlatformWindowCallbacks Callbacks { get; } = new();

    public Bounds<Pixels> Bounds => _bounds;

    public WindowBounds WindowBounds => Gpui.WindowBounds.Windowed(_bounds);

    public Size<Pixels> ContentSize => _bounds.Size;

    public float ScaleFactor { get; init; } = float.TryParse(Environment.GetEnvironmentVariable("GPUI_SCALE_FACTOR"), System.Globalization.CultureInfo.InvariantCulture, out float s) && s > 0 ? s : 1f;

    public WindowAppearance Appearance => WindowAppearance.Light;

    public Point<Pixels> MousePosition { get; set; } = new(-1, -1);

    public Modifiers Modifiers => Modifiers.None;

    public bool IsActive => true;

    public bool IsHovered => false;

    public IPlatformAtlas SpriteAtlas => _renderer.Atlas;

    public string? Title { get; private set; }

    public void SetTitle(string title) => Title = title;

    public void Activate()
    {
    }

    public void Minimize()
    {
    }

    public void Zoom()
    {
    }

    public void ToggleFullscreen()
    {
    }

    public void Resize(Size<Pixels> size)
    {
        _bounds = _bounds with { Size = size };
        Callbacks.Resize?.Invoke(size, ScaleFactor);
    }

    public void SetCursorStyle(CursorStyle style)
    {
    }

    public void RequestFrame() => _frameRequested = true;

    internal bool PresentIfRequested()
    {
        if (!_frameRequested)
        {
            return false;
        }
        _frameRequested = false;
        Callbacks.RequestFrame?.Invoke(default);
        return _frameRequested;
    }

    public void Draw(Scene scene)
    {
        Framebuffer.Resize((int)MathF.Round(_bounds.Size.Width.Value * ScaleFactor), (int)MathF.Round(_bounds.Size.Height.Value * ScaleFactor));
        _renderer.Draw(scene, Framebuffer);
        FramesPresented++;
        Presented?.Invoke(this);
    }

    public void SavePng(string path) => PngWriter.Write(path, Framebuffer);

    /// <summary>
    /// Asks to close the window as a user would (a headless window has no title bar): GPUI is asked whether it may
    /// close (<see cref="Window.OnWindowShouldClose"/>) and the window closes only if so. Returns whether it closed.
    /// </summary>
    public bool SimulateCloseRequest()
    {
        if (!(Callbacks.ShouldClose?.Invoke() ?? true))
        {
            return false;
        }
        Callbacks.Close?.Invoke();
        return true;
    }

    public BgraImage RenderToImage(Scene scene) =>
        _renderer.RenderToImage(scene, new Size<DevicePixels>((int)MathF.Round(_bounds.Size.Width.Value * ScaleFactor), (int)MathF.Round(_bounds.Size.Height.Value * ScaleFactor)));

    public void SetInputHandler(IPlatformInputHandler? handler)
    {
    }

    /// <summary>Removes the window from its platform's <see cref="HeadlessPlatform.Windows"/>.</summary>
    internal Action? Disposed { get; set; }

    /// <summary>Whether the window was closed (GPUI disposed it).</summary>
    public bool IsClosed { get; private set; }

    public void Dispose()
    {
        if (IsClosed)
        {
            return;
        }
        IsClosed = true;
        Disposed?.Invoke();
    }
}
