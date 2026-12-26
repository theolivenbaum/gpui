using Gpui.Scheduler;

namespace Gpui.Testing;

/// <summary>A deterministic in-memory platform for tests: no OS windows, a fake text system, a virtual clock.</summary>
public sealed partial class TestPlatform(TestDispatcher dispatcher, IPlatformTextSystem? textSystem = null) : IPlatform
{
    // One entry per clipboard, as Rust's TestPlatform keys them by ClipboardKind (every kind exists here).
    private readonly Dictionary<ClipboardKind, ClipboardItem> _clipboards = [];

    public TestDispatcher TestDispatcher { get; } = dispatcher;

    /// <summary>The menu callbacks the app installed, as a native platform would keep them.</summary>
    public AppMenuCallbacks? AppMenuCallbacks { get; private set; }

    /// <summary>The menus last installed.</summary>
    public IReadOnlyList<Menu>? InstalledMenus { get; private set; }

    public void SetAppMenuCallbacks(AppMenuCallbacks callbacks) => AppMenuCallbacks = callbacks;

    public void InstallMenus(IReadOnlyList<Menu> menus, Keymap keymap) => InstalledMenus = menus;

    public IDispatcher Dispatcher => TestDispatcher;

    public IPlatformTextSystem TextSystem { get; } = textSystem ?? new TestTextSystem();

    private readonly List<TestWindow> _openWindows = [];

    /// <summary>The simulated windows that are open, in opening order. A window leaves the list when it closes.</summary>
    public IReadOnlyList<TestWindow> OpenWindows => _openWindows;

    /// <summary>
    /// The simulated window for <paramref name="window"/>, or null once it closed (Rust's <c>TestPlatform::window</c>).
    /// Looking a window up doesn't touch the app, so it works during an update; a <see cref="TestWindow"/> kept for
    /// inspection doesn't keep a closed window discoverable.
    /// </summary>
    public TestWindow? Window(WindowId window)
    {
        foreach (TestWindow candidate in _openWindows)
        {
            if (candidate.Id == window)
            {
                return candidate;
            }
        }
        return null;
    }

    /// <inheritdoc cref="Window(WindowId)"/>
    public TestWindow? Window<TView>(WindowHandle<TView> window) where TView : class => Window(window.Id);

    /// <summary>The open simulated window for <paramref name="window"/>; throws if it closed.</summary>
    public TestWindow ExpectWindow(WindowId window) =>
        Window(window) ?? throw new InvalidOperationException($"simulated test window not found: WindowId({window.Value})");

    internal void Unregister(TestWindow window) => _openWindows.Remove(window);

    /// <summary>Delivers one tick to each window with a scheduled frame (Rust's <c>dispatch_pending_frames</c>); returns whether any ran.</summary>
    public bool DispatchPendingFrames()
    {
        bool delivered = false;
        foreach (TestWindow window in _openWindows.ToArray())
        {
            delivered |= window.SimulateScheduledFrame();
        }
        return delivered;
    }

    /// <summary>Makes each window's headless renderer as it opens (see <see cref="TestAppBuilder.WithRendererFactory"/>).</summary>
    public Func<TestWindowRenderer?>? RendererFactory { get; set; }

    public List<string> OpenedUrls { get; } = [];

    public bool QuitRequested { get; private set; }

    public void Run(Action onFinishLaunching) => onFinishLaunching();

    /// <summary>The OS and target the platform reports (Rust's <c>set_platform_info</c>); the host's by default.</summary>
    public PlatformInfo PlatformInfo { get; set; } = PlatformInfo.Current;

    /// <summary>As the reported OS's backend decides (Rust's TestPlatform: not on macOS).</summary>
    public bool QuitsAfterLastWindowByDefault => !PlatformInfo.IsMac;

    /// <summary>Hands a quit request to the app, which processes it on the foreground executor (set by <see cref="TestAppContext"/>).</summary>
    internal Action? QuitRequestHandler { get; set; }

    public void Quit()
    {
        QuitRequested = true;
        QuitRequestHandler?.Invoke();
    }

    public void Activate(bool ignoringOtherApps)
    {
    }

    /// <summary>The connected displays; after changing them (or a display's properties) call <see cref="SimulateDisplaysChanged"/>.</summary>
    public IReadOnlyList<IPlatformDisplay> Displays { get; set; } = [new TestDisplay()];

    public IPlatformDisplay? PrimaryDisplay => Displays.Count > 0 ? Displays[0] : null;

    private Action? _displaysChanged;

    public void OnDisplaysChanged(Action callback) => _displaysChanged = callback;

    /// <summary>Tells GPUI the displays may have changed, as the platform would.</summary>
    public void SimulateDisplaysChanged() => _displaysChanged?.Invoke();

    public IPlatformWindow OpenWindow(WindowId id, WindowParams options)
    {
        var window = new TestWindow(options) { Platform = this, Id = id };
        if (RendererFactory?.Invoke() is { } renderer)
        {
            window.SpriteAtlas = renderer.Atlas;
            window.HeadlessRenderer = renderer.Render;
        }
        _openWindows.Add(window);
        return window;
    }

    public WindowAppearance WindowAppearance => WindowAppearance.Light;

    public void WriteClipboard(ClipboardKind kind, ClipboardItem item) => _clipboards[kind] = item;

    public ClipboardItem? ReadClipboard(ClipboardKind kind) => _clipboards.GetValueOrDefault(kind);

    public void OpenUrl(string url) => OpenedUrls.Add(url);

    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options) => Task.FromResult<IReadOnlyList<string>?>(null);

    public Task<string?> PromptForNewPath(string directory, string? suggestedName) => Task.FromResult<string?>(null);

    public KeyboardLayout KeyboardLayout { get; set; } = new("gpui.keyboard.example", "gpui.keyboard.example");

    private Action? _keyboardLayoutChanged;
    private Action? _textScaleFactorChanged;
    private Action? _buttonLayoutChanged;

    public void OnKeyboardLayoutChange(Action callback) => _keyboardLayoutChanged = callback;

    public void OnTextScaleFactorChange(Action callback) => _textScaleFactorChanged = callback;

    public void OnButtonLayoutChange(Action callback) => _buttonLayoutChanged = callback;

    public float TextScaleFactor { get; private set; } = 1f;

    public WindowButtonLayout? ButtonLayout { get; private set; }

    public List<string> RevealedPaths { get; } = [];

    public List<string> OpenedPaths { get; } = [];

    public void RevealPath(string path) => RevealedPaths.Add(path);

    public void OpenWithSystem(string path) => OpenedPaths.Add(path);

    /// <summary>Switches the keyboard layout and tells the app, as an OS layout switch would.</summary>
    public void SimulateKeyboardLayoutChange(KeyboardLayout layout)
    {
        KeyboardLayout = layout;
        _keyboardLayoutChanged?.Invoke();
    }

    public void SimulateTextScaleFactorChange(float factor)
    {
        TextScaleFactor = factor;
        _textScaleFactorChanged?.Invoke();
    }

    public void SimulateButtonLayoutChange(WindowButtonLayout? layout)
    {
        ButtonLayout = layout;
        _buttonLayoutChanged?.Invoke();
    }
}

public sealed class TestDisplay : IPlatformDisplay
{
    public DisplayId Id { get; init; } = new(1);

    public Bounds<Pixels> Bounds { get; set; } = new(default, new Size<Pixels>(1920, 1080));

    public Bounds<Pixels> VisibleBounds => Bounds;

    public float ScaleFactor => 1f;

    public TimeSpan? RefreshInterval { get; set; }
}

/// <summary>A window that records what it was asked to do and keeps the last scene.</summary>
public sealed partial class TestWindow(WindowParams options) : IPlatformWindow
{
    private Bounds<Pixels> _bounds = options.Bounds;

    public PlatformWindowCallbacks Callbacks { get; } = new();

    public Bounds<Pixels> Bounds => _bounds;

    private bool _maximized = options.Options.WindowBounds?.Kind == WindowBoundsKind.Maximized;
    private bool _fullscreen = options.Options.WindowBounds?.Kind == WindowBoundsKind.Fullscreen;

    /// <summary>The window's state and its (restore) bounds; maximized and fullscreen are tracked, the size doesn't change.</summary>
    public WindowBounds WindowBounds =>
        _fullscreen ? Gpui.WindowBounds.Fullscreen(_bounds) : _maximized ? Gpui.WindowBounds.Maximized(_bounds) : Gpui.WindowBounds.Windowed(_bounds);

    /// <summary>Whether the window is maximized: opened so, or toggled by <see cref="Zoom"/>.</summary>
    public bool IsMaximized => _maximized;

    /// <summary>Whether the window is fullscreen: opened so, or toggled by <see cref="ToggleFullscreen"/>.</summary>
    public bool IsFullscreen => _fullscreen;

    /// <summary>How many times the app minimized the window (Rust's <c>minimize_count</c>).</summary>
    public int MinimizeCount { get; private set; }

    /// <summary>Where the app last opened the native window menu (Rust's <c>window_menu_position</c>).</summary>
    public Point<Pixels>? WindowMenuPosition { get; private set; }

    public void ShowWindowMenu(Point<Pixels> position) => WindowMenuPosition = position;

    /// <summary>The capslock state from the last simulated modifiers change.</summary>
    public Capslock Capslock { get; private set; }

    public Size<Pixels> ContentSize => _bounds.Size;

    public float ScaleFactor { get; set; } = 1f;

    public WindowAppearance Appearance => WindowAppearance.Light;

    public Point<Pixels> MousePosition { get; set; }

    public Modifiers Modifiers { get; set; }

    public bool IsActive { get; set; } = true;

    public bool IsHovered { get; set; }

    public IPlatformAtlas SpriteAtlas { get; set; } = new TestAtlas();

    public string? Title { get; private set; }

    public CursorStyle CursorStyle { get; private set; }

    public int FrameRequests { get; private set; }

    public Scene? LastScene { get; private set; }

    public int DrawCount { get; private set; }

    /// <summary>Invoked with every presented scene, e.g. to rasterize it with the software renderer.</summary>
    public Action<Scene, TestWindow>? OnDraw { get; set; }

    public void SetTitle(string title) => Title = title;

    public void Activate() => IsActive = true;

    public void Minimize() => MinimizeCount++;

    /// <summary>Toggles the maximized state (Rust's test window <c>zoom</c>).</summary>
    public void Zoom() => _maximized = !_maximized;

    public void ToggleFullscreen() => _fullscreen = !_fullscreen;

    /// <summary>Simulates the user resizing the window: changes the size and tells GPUI now (Rust's <c>simulate_resize</c>).</summary>
    public void SimulateResize(Size<Pixels> size)
    {
        _bounds = _bounds with { Size = size };
        Callbacks.Resize?.Invoke(size, ScaleFactor);
    }

    /// <summary>
    /// The app asks for a new size (<see cref="Window.Resize"/>): like the native backends, the window changes and GPUI
    /// hears about it from the foreground executor, not inside the caller's update (upstream f5fe999).
    /// </summary>
    public void Resize(Size<Pixels> size) => ChangeBounds(_bounds with { Size = size });

    /// <summary>The app asks to move and resize the window (Rust's <c>set_bounds</c>), notified like <see cref="Resize"/>.</summary>
    /// <remarks>Ignored while maximized or fullscreen, as on Windows and X11.</remarks>
    public void SetBounds(Bounds<Pixels> bounds, DisplayId? displayId)
    {
        if (!_maximized && !_fullscreen)
        {
            ChangeBounds(bounds);
        }
    }

    private void ChangeBounds(Bounds<Pixels> bounds)
    {
        Bounds<Pixels> previous = _bounds;
        _bounds = bounds;
        bool sizeChanged = previous.Size != bounds.Size;
        bool originChanged = previous.Origin != bounds.Origin;
        if ((!sizeChanged && !originChanged) || Platform is not { } platform)
        {
            return;
        }
        platform.TestDispatcher.DispatchOnMainThread(new Scheduler.Runnable(_ =>
        {
            if (IsClosed)
            {
                return;
            }
            if (sizeChanged)
            {
                Callbacks.Resize?.Invoke(_bounds.Size, ScaleFactor);
            }
            else
            {
                Callbacks.Moved?.Invoke();
            }
        }, null), Scheduler.Priority.Medium);
    }

    public void SetCursorStyle(CursorStyle style) => CursorStyle = style;

    /// <summary>Asks for a display tick, as GPUI does when the window is dirty; the test delivers it (<see cref="SimulateScheduledFrame"/>).</summary>
    public void RequestFrame()
    {
        FrameRequests++;
        FrameScheduled = true;
    }

    /// <summary>Whether a display tick is pending, even if no redraw is needed (Rust's <c>frame_scheduled</c>).</summary>
    public bool FrameScheduled { get; private set; }

    /// <summary>
    /// Delivers a platform tick even without a pending request (Rust's <c>simulate_frame_request</c>). Default options
    /// exercise normal pacing. Returns whether the frame callback ran, not whether it drew. Call between updates.
    /// </summary>
    public bool SimulateFrameRequest(RequestFrameOptions options)
    {
        if (Callbacks.RequestFrame is not { } callback || IsClosed)
        {
            return false;
        }
        FrameScheduled = false;
        callback(options);
        return true;
    }

    /// <summary>
    /// Delivers one pending tick, bypassing only the inactive-window interval (Rust's <c>simulate_scheduled_frame</c>).
    /// Returns whether a tick was delivered. Doesn't run queued tasks or advance virtual time.
    /// </summary>
    public bool SimulateScheduledFrame() => FrameScheduled && SimulateFrameRequest(new RequestFrameOptions { BypassInactiveThrottling = true });

    /// <summary>Redraws and presents now, even without a pending request (Rust's <c>force_frame</c>).</summary>
    public void ForceFrame() => SimulateFrameRequest(new RequestFrameOptions { ForceRender = true, RequirePresentation = true });

    public int WindowMoves { get; private set; }

    public ResizeEdge? LastResizeEdge { get; private set; }

    public void StartWindowMove() => WindowMoves++;

    public void StartWindowResize(ResizeEdge edge) => LastResizeEdge = edge;

    /// <summary>The last input region GPUI set (null: the whole window).</summary>
    public IReadOnlyList<Bounds<Pixels>>? InputRegion { get; private set; }

    public int SystemBells { get; private set; }

    public void SetInputRegion(IReadOnlyList<Bounds<Pixels>>? region) => InputRegion = region;

    public void PlaySystemBell() => SystemBells++;

    public void Draw(Scene scene)
    {
        LastScene = scene;
        DrawCount++;
        OnDraw?.Invoke(scene, this);
    }

    /// <summary>What the window passed to <see cref="A11yInit"/>.</summary>
    public A11yCallbacks? A11yCallbacks { get; private set; }

    /// <summary>Every accessibility tree update the window sent, copied.</summary>
    public List<TestA11yUpdate> A11yUpdates { get; } = [];

    public void A11yInit(A11yCallbacks callbacks) => A11yCallbacks = callbacks;

    public void A11yTreeUpdate(A11yTreeUpdate update) =>
        A11yUpdates.Add(new TestA11yUpdate([.. update.Nodes.Select(n => n.Clone())], [.. update.Removed], update.Focus, update.FocusChanged, update.IsFullTree));

    /// <summary>Connects assistive technology, as a screen reader starting would; returns the initial tree.</summary>
    public TestA11yUpdate SimulateA11yActivation()
    {
        A11yTreeUpdate initial = (A11yCallbacks ?? throw new InvalidOperationException("The window has no accessibility adapter.")).Activation();
        return new TestA11yUpdate([.. initial.Nodes], [.. initial.Removed], initial.Focus, initial.FocusChanged, initial.IsFullTree);
    }

    public void SimulateA11yDeactivation() => A11yCallbacks!.Deactivation();

    /// <summary>Requests an action, as assistive technology would (it runs on the foreground executor).</summary>
    public void SimulateA11yAction(A11yActionRequest request) => A11yCallbacks!.Action(request);

    /// <summary>The text input handler GPUI registered, as IME would see it.</summary>
    public IPlatformInputHandler? InputHandler { get; private set; }

    public void SetInputHandler(IPlatformInputHandler? handler) => InputHandler = handler;

    /// <summary>Delivers input as the OS would.</summary>
    /// <remarks>
    /// The first mouse move hovers the window and a <see cref="MouseExitEvent"/> leaves it, through the same callback as
    /// on native platforms (upstream 0eaaee3); presses and scrolls don't, as a native window is entered by moving the
    /// pointer. Moving into a second window doesn't leave the first: send the exit.
    /// </remarks>
    public DispatchEventResult SimulateInput(PlatformInput input)
    {
        TrackInput(input);
        switch (input)
        {
            case MouseMoveEvent:
                SetHovered(true);
                Platform?.RestoreCursorVisibility();
                break;
            case MouseExitEvent:
                SetHovered(false);
                break;
            default:
                break;
        }
        return Callbacks.Input?.Invoke(input) ?? new DispatchEventResult(true, false);
    }

    /// <summary>Remembers the pointer and modifier state a native window can query from the OS at any time (Rust's <c>track_input</c>).</summary>
    private void TrackInput(PlatformInput input)
    {
        switch (input)
        {
            case MouseEvent mouse:
                MousePosition = mouse.Position;
                Modifiers = mouse.Modifiers;
                break;
            case ModifiersChangedEvent changed:
                Modifiers = changed.Modifiers;
                Capslock = changed.Capslock;
                break;
            default:
                break;
        }
    }

    private void SetHovered(bool hovered)
    {
        if (IsHovered == hovered)
        {
            return;
        }
        IsHovered = hovered;
        Callbacks.HoverStatusChange?.Invoke(hovered);
    }

    /// <summary>Whether the window closed; a closed window is no longer found through <see cref="TestPlatform.Window(WindowId)"/>.</summary>
    public bool IsClosed { get; private set; }

    public void Dispose()
    {
        if (!IsClosed)
        {
            IsClosed = true;
            Platform?.Unregister(this);
        }
    }
}

/// <summary>An atlas that hands out tiles without storing pixels.</summary>
public sealed class TestAtlas : IPlatformAtlas
{
    private readonly Dictionary<AtlasKey, AtlasTile?> _tiles = [];
    private uint _next;

    public AtlasTile? GetOrInsertWith(in AtlasKey key, Func<AtlasKey, RasterizedTile?> build)
    {
        if (!_tiles.TryGetValue(key, out AtlasTile? tile))
        {
            RasterizedTile? raster = build(key);
            tile = raster is null ? null : new AtlasTile(new AtlasTextureId(0, key.TextureKind), new TileId(_next++), 0, new Bounds<DevicePixels>(default, raster.Size));
            _tiles.Add(key, tile);
        }
        return tile;
    }

    public void Remove(in AtlasKey key) => _tiles.Remove(key);

    /// <summary>The in-place updates applied, in order: the key and the region rewritten.</summary>
    public List<(AtlasKey Key, Bounds<DevicePixels> Region)> Updates { get; } = [];

    public bool UpdateTile(in AtlasKey key, Bounds<DevicePixels> region, ReadOnlySpan<byte> pixels, int sourceStride)
    {
        if (!_tiles.TryGetValue(key, out AtlasTile? tile) || tile is not { } t || region.IsEmpty
            || !new Bounds<DevicePixels>(default, t.Bounds.Size).Intersect(region).Equals(region))
        {
            return false;
        }
        Updates.Add((key, region));
        return true;
    }

    /// <summary>Whether a tile for <paramref name="key"/> is cached.</summary>
    public bool Contains(in AtlasKey key) => _tiles.ContainsKey(key);
}

/// <summary>
/// A fake monospace text system: every character is a 0.6em-wide glyph (id = code point),
/// ascent 0.8em, descent 0.2em; glyphs rasterize to solid boxes. Deterministic and font-free.
/// </summary>
public sealed class TestTextSystem : IPlatformTextSystem
{
    private const uint UnitsPerEm = 1000;

    public void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts)
    {
    }

    public IReadOnlyList<string> AllFontNames() => ["Test"];

    public FontId FontId(Font font) => new(font.Weight.Value >= 600 ? 1u : 0u);

    public FontMetrics FontMetrics(FontId fontId) =>
        new(UnitsPerEm, 800, -200, 0, -100, 50, 700, 500, new Bounds<Pixels>(new Point<Pixels>(0, -200), new Size<Pixels>(600, 1000)));

    public Bounds<Pixels> TypographicBounds(FontId fontId, GlyphId glyphId) => new(new Point<Pixels>(0, -200), new Size<Pixels>(600, 1000));

    public Size<Pixels> Advance(FontId fontId, GlyphId glyphId) => new(600, 0);

    public GlyphId? GlyphForChar(FontId fontId, int codepoint) => new GlyphId((uint)codepoint);

    public Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph)
    {
        if (glyph.GlyphId.Value is ' ' or '\t')
        {
            return default;
        }
        float size = glyph.FontSize.Value * glyph.ScaleFactor;
        int w = Math.Max(1, (int)MathF.Round(size * 0.5f));
        int h = Math.Max(1, (int)MathF.Round(size * 0.7f));
        return new Bounds<DevicePixels>(new Point<DevicePixels>(0, -h), new Size<DevicePixels>(w, h));
    }

    public RasterizedTile? RasterizeGlyph(in RenderGlyphParams glyph, Bounds<DevicePixels> rasterBounds)
    {
        int w = rasterBounds.Size.Width.Value;
        int h = rasterBounds.Size.Height.Value;
        if (w <= 0 || h <= 0)
        {
            return null;
        }
        // Subpixel tiles have B, G, R and an unused byte per pixel; solid boxes cover all three channels.
        byte[] bytes = new byte[w * h * (glyph.SubpixelRendering ? 4 : 1)];
        Array.Fill(bytes, (byte)255);
        return new RasterizedTile(rasterBounds.Size, bytes);
    }

    public LineLayout LayoutLine(ReadOnlySpan<char> text, Pixels fontSize, ReadOnlySpan<FontRun> runs)
    {
        Pixels advance = fontSize * 0.6f;
        var shapedRuns = new List<ShapedRun>(runs.Length);
        int offset = 0;
        foreach (FontRun run in runs)
        {
            var glyphs = new List<ShapedGlyph>(run.Length);
            int end = Math.Min(text.Length, offset + run.Length);
            for (int i = offset; i < end; i++)
            {
                if (char.IsLowSurrogate(text[i]))
                {
                    continue;
                }
                int codepoint = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
                glyphs.Add(new ShapedGlyph(new GlyphId((uint)codepoint), new Point<Pixels>(advance * glyphs.Count + (advance * CountBefore(shapedRuns)), 0), i, false));
            }
            shapedRuns.Add(new ShapedRun(run.FontId, [.. glyphs]));
            offset = end;
        }
        int count = CountBefore(shapedRuns);
        return new LineLayout
        {
            FontSize = fontSize,
            Width = advance * count,
            Ascent = fontSize * 0.8f,
            Descent = fontSize * 0.2f,
            Runs = [.. shapedRuns],
            Length = text.Length,
        };
    }

    private static int CountBefore(List<ShapedRun> runs)
    {
        int n = 0;
        foreach (ShapedRun run in runs)
        {
            n += run.Glyphs.Length;
        }
        return n;
    }
}

/// <summary>A copy of one accessibility tree update a <see cref="TestWindow"/> received.</summary>
public sealed record TestA11yUpdate(IReadOnlyList<A11yNode> Nodes, IReadOnlyList<A11yNodeId> Removed, A11yNodeId Focus, bool FocusChanged, bool IsFullTree)
{
    public A11yNode? Node(A11yNodeId id) => Nodes.FirstOrDefault(n => n.Id == id);
}
