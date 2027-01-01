using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Gpui.Util.Collections;
using Gpui.Util.Pooling;

namespace Gpui;

/// <summary>
/// A window: owns the platform window, runs the layout → prepaint → paint cycle for its root
/// view, and dispatches input to the elements painted in the last frame.
/// </summary>
public sealed partial class Window : IDisposable
{
    private readonly App _app;
    private Frame _renderedFrame = new();
    private Frame _nextFrame = new();
    private readonly List<GlobalElementId> _elementIdStack = [];
    private readonly List<Point<Pixels>> _elementOffsetStack = [];
    private readonly List<ContentMask<Pixels>> _contentMaskStack = [];
    private readonly List<TextStyle> _textStyleStack = [];
    private readonly List<float> _opacityStack = [];
    private readonly HashSet<EntityId> _renderedViews = [];
    private readonly Stack<EntityId> _renderingViews = new();
    private readonly List<Action<Window, App>> _nextFrameCallbacks = [];

    // This window's line layouts, so cached views' layout ranges stay valid while other windows draw.
    private readonly TextSystem.LayoutCache _textLayouts = new();
    private ulong _nextHitboxId;
    private bool _dirty = true;
    private bool _drawing;
    private DrawPhase _phase;
    private AnyView? _rootView;
    private bool _disposed;

    internal Window(WindowId id, WindowOptions options, App app)
    {
        Id = id;
        Options = options;
        _app = app;
        Bounds<Pixels> bounds = options.WindowBounds?.Bounds ?? CenteredDefaultBounds(app, options.DisplayId);
        PlatformWindow = app.PlatformCore.OpenWindow(id, new WindowParams(bounds, options));
        ScaleFactor = PlatformWindow.ScaleFactor;
        ViewportSize = PlatformWindow.ContentSize;
        MousePosition = PlatformWindow.MousePosition;
        Modifiers = PlatformWindow.Modifiers;
        Capslock = PlatformWindow.Capslock;
        IsActive = PlatformWindow.IsActive;
        HookPlatformCallbacks();
        if (options.Titlebar?.Title is { } title)
        {
            PlatformWindow.SetTitle(title);
            _a11yTitle = title;
        }
        InitA11y();
    }

    /// <summary>The default size centered on the requested display (Rust's <c>default_bounds</c> picks it the same way), else the primary.</summary>
    private static Bounds<Pixels> CenteredDefaultBounds(App app, DisplayId? displayId)
    {
        var size = new Size<Pixels>(1024, 700);
        IPlatformDisplay? requested = displayId is { } id ? app.PlatformCore.Displays.FirstOrDefault(d => d.Id == id) : null;
        if ((requested ?? app.PlatformCore.PrimaryDisplay) is { } display)
        {
            return Bounds<Pixels>.CenteredAt(display.VisibleBounds.Center, size);
        }
        return new Bounds<Pixels>(default, size);
    }

    public WindowId Id { get; }

    public WindowOptions Options { get; }

    public App App => _app;

    public IPlatformWindow PlatformWindow { get; }

    public LayoutEngine LayoutEngine { get; } = new();

    public float ScaleFactor { get; private set; }

    public Size<Pixels> ViewportSize { get; private set; }

    /// <summary>The size of one rem. Defaults to 16px.</summary>
    public Pixels RemSize { get; set; } = 16;

    public Point<Pixels> MousePosition { get; private set; }

    public Modifiers Modifiers { get; private set; }

    /// <summary>The capslock state (Rust's <c>capslock</c>): from modifier changes, and the platform's when the window activates.</summary>
    public Capslock Capslock { get; private set; }

    public bool IsActive { get; private set; }

    /// <summary>Whether the window is light or dark, as the platform reports it.</summary>
    public WindowAppearance Appearance => PlatformWindow.Appearance;

    public bool IsDirty => _dirty;

    public AnyView RootView => _rootView ?? throw new InvalidOperationException("The window has no root view.");

    /// <summary>The scene painted by the last completed frame.</summary>
    public Scene RenderedScene => _renderedFrame.Scene;

    public int FrameCount { get; private set; }

    internal void SetRootView(AnyView view) => _rootView = view;

    public void SetTitle(string title)
    {
        PlatformWindow.SetTitle(title);
        SetA11yTitle(title);
    }

    public void Activate() => PlatformWindow.Activate();

    public void Minimize() => PlatformWindow.Minimize();

    public void Zoom() => PlatformWindow.Zoom();

    public void ToggleFullscreen() => PlatformWindow.ToggleFullscreen();

    public void Resize(Size<Pixels> size) => PlatformWindow.Resize(size);

    /// <summary>Requests new bounds (origin and size), in the terms of <see cref="IPlatformWindow.Bounds"/> (Rust's <c>set_bounds</c>).</summary>
    public void SetBounds(Bounds<Pixels> bounds, DisplayId? displayId = null) => PlatformWindow.SetBounds(bounds, displayId);

    /// <summary>Closes the window after the current effect cycle.</summary>
    public void Close() => _app.DeferCore(app => app.RemoveWindow(Id));

    // ---- Invalidation ----------------------------------------------------------------------

    /// <summary>Schedules a redraw.</summary>
    public void Invalidate()
    {
        NoteInvalidation();
        if (!_dirty)
        {
            _dirty = true;
            if (!_drawing)
            {
                PlatformWindow.RequestFrame();
            }
        }
    }

    /// <summary>
    /// Schedules a redraw that renders every view again, cached ones included (GPUI's
    /// <c>window.refresh()</c>). Use <see cref="Invalidate"/> or notify a view to let cached views
    /// that didn't change reuse their last output.
    /// </summary>
    public void Refresh()
    {
        _refreshRequested = true;
        Invalidate();
    }

    internal void InvalidateIfRendered(EntityId entity)
    {
        if (_renderedViews.Contains(entity))
        {
            MarkViewNotified(entity);
        }
        else if (!_drawing && _trackedEntities.Contains(entity))
        {
            // Read during the last draw: redraw. Cached views that read it are still reused
            // unless they're notified themselves, as in GPUI. Notifications during a draw don't
            // dirty the window again (GPUI only invalidates outside its draw phases).
            Invalidate();
        }
    }

    /// <summary>Records that <paramref name="entity"/> is rendered inside the view being rendered.</summary>
    internal void RecordRenderedView(EntityId entity) =>
        _nextFrame.AddViewEdge(entity, _renderingViews.Count > 0 ? _renderingViews.Peek() : null);

    internal void PushRenderingView(EntityId view) => _renderingViews.Push(view);

    internal void PopRenderingView() => _renderingViews.Pop();

    internal T WithRenderingView<T>(EntityId view, Func<T> render)
    {
        _renderingViews.Push(view);
        try
        {
            return render();
        }
        finally
        {
            _renderingViews.Pop();
        }
    }

    /// <summary>Runs <paramref name="callback"/> after the next frame is presented.</summary>
    public void OnNextFrame(Action<Window, App> callback)
    {
        _nextFrameCallbacks.Add(callback);
        Invalidate();
    }

    /// <summary>
    /// Redraws again right after the current frame, for animations. The view being drawn renders
    /// again then, even if it's cached (GPUI notifies the current view on the next frame).
    /// </summary>
    public void RequestAnimationFrame()
    {
        _requestAnimationFrame = true;
        if (_renderingViews.Count > 0)
        {
            _animationFrameViews.Add(_renderingViews.Peek());
        }
    }

    private bool _requestAnimationFrame;
    private readonly List<EntityId> _animationFrameViews = [];

    // ---- Drawing ---------------------------------------------------------------------------

    private enum DrawPhase : byte
    {
        None,
        Layout,
        Prepaint,
        Paint,
    }

    // Cached so each frame doesn't allocate a delegate per phase.
    private Action? _drawCore;
    private Action? _dispatchFocusEvents;

    /// <summary>Lays out, prepaints and paints the root view into a new frame and presents it.</summary>
    public void Draw()
    {
        if (_disposed || _rootView is null)
        {
            return;
        }
        if (_drawing)
        {
            throw new InvalidOperationException("Window.Draw re-entered.");
        }
        _drawing = true;
        _dirty = false;
        _requestAnimationFrame = false;
        _animationFrameViews.Clear();
        WindowProfiler profiler = Profiler;
        (TimeSpan? dirtyAt, ulong invalidations) = TakeInvalidations();
        profiler.BeginDraw();
        try
        {
            _app.Updating(_drawCore ??= DrawCore);
        }
        finally
        {
            _drawing = false;
            profiler.EndDraw(dirtyAt, invalidations);
        }
        FrameCount++;
        TimeSpan presentStart = profiler.Now;
        SyncChangedImages();
        PlatformWindow.Draw(_renderedFrame.Scene);
        profiler.RecordPresent(presentStart, profiler.Now, IsActive, _requestAnimationFrame, sceneAnimating: false);

        _app.Updating(_dispatchFocusEvents ??= DispatchFocusEvents);
        RevealFocusedInputAfterFrame();

        if (_nextFrameCallbacks.Count > 0)
        {
            Action<Window, App>[] callbacks = [.. _nextFrameCallbacks];
            _nextFrameCallbacks.Clear();
            _app.Updating(() =>
            {
                foreach (Action<Window, App> callback in callbacks)
                {
                    callback(this, _app);
                }
            });
        }
        if (_requestAnimationFrame)
        {
            foreach (EntityId view in _animationFrameViews)
            {
                _notifiedViews.Add(view);
            }
            _animationFrameViews.Clear();
            Invalidate();
        }
    }

    private void DrawCore()
    {
        ScaleFactor = PlatformWindow.ScaleFactor;
        ViewportSize = PlatformWindow.ContentSize;
        BeginRevealFrame();
        _nextFrame.Clear();
        _requestedAutoscroll = null;
        // Hitbox ids keep increasing across frames: reused cached output keeps its hitboxes' ids.
        _drawGeneration++;
        _refreshing = _refreshRequested;
        _refreshRequested = false;
        BeginGlyphFrame();
        BeginInspectorFrame();
        ComputeDirtyViews();
        BeginA11yFrame();
        if (!ReferenceEquals(_glyphCacheAtlas, PlatformWindow.SpriteAtlas))
        {
            _glyphCacheAtlas = PlatformWindow.SpriteAtlas;
            _glyphCache.Clear();
        }
        LayoutEngine.BeginFrame(ScaleFactor);
        _layoutScopeDepth = 0;
        _elementIdStack.Clear();
        _elementOffsetStack.Clear();
        _contentMaskStack.Clear();
        _textStyleStack.Clear();
        _opacityStack.Clear();
        _paintTransformStack.Clear();
        _effectDepth = 0;
        _groupHitboxes.Clear();
        _prepaintGroups.Clear();
        _imageCacheStack.Clear();

        ElementArena? previousArena = ElementArena.Enter(_nextFrame.Elements);
        Window? previousDrawing = _app.DrawingWindow;
        _app.DrawingWindow = this;
        TextSystem.LayoutCache? previousLayouts = _app.TextSystemCore.EnterWindowCache(_textLayouts);
        try
        {
            DrawElements();
            LayoutEngine.EndFrame();
            _app.TextSystemCore.FinishFrame();
        }
        finally
        {
            _app.TextSystemCore.ExitWindowCache(previousLayouts);
            _app.DrawingWindow = previousDrawing;
            ElementArena.Exit(previousArena);
        }

        EndA11yFrame();
        _dirtyViews.Clear();
        _refreshing = false;
        _nextFrame.Scene.Finish();
        ResolveFocusPath(_nextFrame);
        (_renderedFrame, _nextFrame) = (_nextFrame, _renderedFrame);
        EndInspectorFrame();
        TrackAccessedEntities();
        _renderedViews.Clear();
        // Not UnionWith: on an empty set it rebuilds the backing arrays from the source set.
        foreach (EntityId view in _renderedFrame.RenderedViews)
        {
            _renderedViews.Add(view);
        }
        UpdateCursorStyle();
        SyncPlatformInputHandler();
    }

    private void DrawElements()
    {
        Element root = _rootView!.IntoElement();
        // An open inspector takes a strip on the right (GPUI's `root_size`).
        Pixels rootWidth = Pixels.Max(ViewportSize.Width - InspectorWidth, 0);
        var available = new SizeOf<AvailableSpace>(AvailableSpace.Definite(rootWidth), AvailableSpace.Definite(ViewportSize.Height));

        WindowProfiler profiler = Profiler;
        TimeSpan requestLayoutStart = profiler.Now;
        _phase = DrawPhase.Layout;
        root.LayoutAsRoot(available, this, _app);

        TimeSpan prepaintStart = profiler.Now;
        _phase = DrawPhase.Prepaint;
        root.PrepaintInternal(this, _app);
        Element? inspector = PrepaintInspector();
        PrepaintDeferredDraws();
        int overlayDeferredStart = _nextFrame.DeferredDraws.Count;
        PrepaintOverlay();
        PrepaintDeferredDraws(overlayDeferredStart);

        // Hover state for this frame's paint comes from the new hitboxes.
        _nextFrame.ComputeHitTest(MousePosition, TouchHoveredElements);

        TimeSpan paintStart = profiler.Now;
        _phase = DrawPhase.Paint;
        PushDispatchNode(null, null); // the window's root node: the dispatch path when nothing is focused
        root.PaintInternal(this, _app);
        PaintInspector(inspector);
        PaintDeferredDraws(0, overlayDeferredStart);
        PaintOverlay();
        PaintDeferredDraws(overlayDeferredStart, _nextFrame.DeferredDraws.Count);
        PaintInspectorHitbox();
        PopDispatchNode();
        _phase = DrawPhase.None;
        profiler.RecordDrawPhases(new DrawPhases(prepaintStart - requestLayoutStart, paintStart - prepaintStart, profiler.Now - paintStart));
    }

    // ---- Deferred draws ---------------------------------------------------------------------

    /// <summary>
    /// Queues an already laid-out element to be prepainted and painted after the main tree,
    /// above it and without the current content mask. Called by <see cref="Deferred"/>.
    /// </summary>
    public void DeferDraw(Element element, int priority) => DeferDrawCore(element, priority);

    /// <summary>Like <see cref="DeferDraw"/>, returning the draw's index for <see cref="SetDeferredDispatchParent"/>.</summary>
    internal int DeferDrawCore(Element element, int priority)
    {
        AssertPhase(DrawPhase.Prepaint, nameof(DeferDraw));
        _nextFrame.DeferredDraws.Add(new DeferredDraw
        {
            Element = element,
            Priority = priority,
            Offset = ElementOffset,
            TextStyle = TextStyle(),
            IdStack = [.. _elementIdStack],
            View = _renderingViews.Count > 0 ? _renderingViews.Peek() : null,
            ParentDispatchNode = -1,
        });
        return _nextFrame.DeferredDraws.Count - 1;
    }

    /// <summary>Records the dispatch node being painted as the parent of deferred draw <paramref name="index"/> (paint phase).</summary>
    internal void SetDeferredDispatchParent(int index)
    {
        if ((uint)index < (uint)_nextFrame.DeferredDraws.Count && _nextFrame.DispatchStack.Count > 0)
        {
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_nextFrame.DeferredDraws)[index].ParentDispatchNode = _nextFrame.DispatchStack[^1];
        }
    }

    private void PrepaintDeferredDraws(int start = 0)
    {
        // Deferred elements may defer more, so loop until drained.
        for (int i = start; i < _nextFrame.DeferredDraws.Count; i++)
        {
            PrepaintDeferredDraw(i);
        }
    }

    private readonly List<int> _paintOrder = [];
    private Comparison<int>? _deferredOrder;

    /// <summary>Paints deferred draws <paramref name="start"/>..<paramref name="end"/>, lowest priority first (stable).</summary>
    private void PaintDeferredDraws(int start, int end)
    {
        _paintOrder.Clear();
        for (int i = start; i < end; i++)
        {
            _paintOrder.Add(i);
        }
        _paintOrder.Sort(_deferredOrder ??= (a, b) => _nextFrame.DeferredDraws[a].Priority != _nextFrame.DeferredDraws[b].Priority
            ? _nextFrame.DeferredDraws[a].Priority.CompareTo(_nextFrame.DeferredDraws[b].Priority)
            : a.CompareTo(b));
        foreach (int i in _paintOrder)
        {
            PaintDeferredDraw(i);
        }
        _paintOrder.Clear();
    }

    private void RestoreDeferredContext(GlobalElementId[] idStack, TextStyle textStyle, Action body)
    {
        GlobalElementId[] savedIds = [.. _elementIdStack];
        TextStyle[] savedText = [.. _textStyleStack];
        ContentMask<Pixels>[] savedMasks = [.. _contentMaskStack];
        PaintTransformState[] savedTransforms = [.. _paintTransformStack];
        _paintTransformStack.Clear();
        _effectDepth = 0;
        _elementIdStack.Clear();
        _elementIdStack.AddRange(idStack);
        _textStyleStack.Clear();
        _textStyleStack.Add(textStyle);
        _contentMaskStack.Clear();
        try
        {
            body();
        }
        finally
        {
            _elementIdStack.Clear();
            _elementIdStack.AddRange(savedIds);
            _textStyleStack.Clear();
            _textStyleStack.AddRange(savedText);
            _contentMaskStack.Clear();
            _contentMaskStack.AddRange(savedMasks);
            _paintTransformStack.Clear();
            _effectDepth = 0;
            _paintTransformStack.AddRange(savedTransforms);
        }
    }

    // ---- Element ids and state -------------------------------------------------------------

    internal GlobalElementId CurrentGlobalId => _elementIdStack.Count > 0 ? _elementIdStack[^1] : default;

    internal void PushElementId(ElementId id)
    {
        FxHasher hasher = default;
        hasher.Add(CurrentGlobalId.Value);
        hasher.Add(id.Hash());
        _elementIdStack.Add(new GlobalElementId(hasher.Finish()));
    }

    internal void PopElementId() => _elementIdStack.RemoveAt(_elementIdStack.Count - 1);

    /// <summary>
    /// Reads and replaces cross-frame state for the element with <paramref name="id"/>. The
    /// callback gets the previous frame's state (or null) and returns the result and new state.
    /// </summary>
    public TResult WithElementState<TState, TResult>(GlobalElementId id, Func<TState?, (TResult Result, TState State)> update)
        where TState : class
    {
        var key = (id, typeof(TState));
        if (!_nextFrame.ElementStates.TryGetValue(key, out object? state))
        {
            _renderedFrame.ElementStates.TryGetValue(key, out state);
        }
        (TResult result, TState newState) = update((TState?)state);
        _nextFrame.ElementStates[key] = newState;
        _nextFrame.AccessedElementStates.Add(key);
        return result;
    }

    /// <summary>Gets or creates state of type <typeparamref name="TState"/> for <paramref name="id"/>, carrying it into the next frame.</summary>
    public TState ElementState<TState>(GlobalElementId id) where TState : class, new() =>
        WithElementState<TState, TState>(id, state =>
        {
            state ??= new TState();
            return (state, state);
        });

    // ---- Layout ----------------------------------------------------------------------------

    public LayoutId RequestLayout(in Style style, ReadOnlySpan<LayoutId> children) => LayoutEngine.RequestLayout(LayoutScope, style, RemSize, ScaleFactor, children);

    public LayoutId RequestMeasuredLayout(in Style style, IMeasurable measurable) => LayoutEngine.RequestMeasuredLayout(LayoutScope, style, RemSize, ScaleFactor, measurable, this);

    // How many cached views are rendering their own layout tree around the current element.
    private int _layoutScopeDepth;

    /// <summary>
    /// The layout scope of the element requesting a layout: the hash of its element id path, mixed with how many
    /// cached views it renders inside (Rust's <c>PathHash::mix_depth</c>), so a cached view's placeholder box and
    /// its own root, requested under the same path, don't take each other's nodes.
    /// </summary>
    private ulong LayoutScope
    {
        get
        {
            ulong hash = CurrentGlobalId.Value;
            return _layoutScopeDepth == 0 ? hash : hash + ((ulong)_layoutScopeDepth * 0x9e3779b97f4a7c15UL);
        }
    }

    /// <summary>Enters (+1) or leaves (-1) a cached view's own layout tree.</summary>
    internal void ShiftLayoutScopeDepth(int delta) => _layoutScopeDepth += delta;

    /// <summary>The element's bounds in window coordinates, including any element offset (e.g. scrolling).</summary>
    public Bounds<Pixels> LayoutBounds(LayoutId id)
    {
        Bounds<Pixels> bounds = LayoutEngine.LayoutBounds(id, ScaleFactor);
        return bounds with { Origin = bounds.Origin + PixelSnapPoint(ElementOffset) };
    }

    /// <summary>
    /// Port-only: a laid-out element's origin without device-pixel snapping (its layout position plus the current
    /// element offset), for content placed at fractional positions such as <see cref="TextWidthRounding.Fractional"/> text.
    /// </summary>
    public Point<Pixels> UnsnappedLayoutOrigin(LayoutId id) => LayoutEngine.UnsnappedOrigin(id, ScaleFactor) + ElementOffset;

    /// <summary>The resolved padding of a laid-out element (Rust's <c>Window::element_padding</c> for the element being prepainted).</summary>
    public Edges<Pixels> LayoutPadding(LayoutId id) => LayoutEngine.Padding(id, ScaleFactor);

    /// <summary>Rounds a logical length to the nearest device pixel, half toward zero (Rust's <c>pixel_snap</c>).</summary>
    public Pixels PixelSnap(Pixels value) => LayoutEngine.Snap(value.Value, ScaleFactor);

    /// <summary>Snaps both coordinates to device pixels (Rust's <c>pixel_snap_point</c>).</summary>
    public Point<Pixels> PixelSnapPoint(Point<Pixels> point) => new(PixelSnap(point.X), PixelSnap(point.Y));

    /// <summary>Port-only: the padding box of the nearest scrolling div being prepainted (for sticky children).</summary>
    internal Bounds<Pixels>? StickyScrollport;

    /// <summary>Port-only: the content box of the div whose sticky children are being prepainted, if it limits them.</summary>
    internal Bounds<Pixels>? StickyContainingBlock;

    public Point<Pixels> ElementOffset => _elementOffsetStack.Count > 0 ? _elementOffsetStack[^1] : default;

    /// <summary>Shifts the layout bounds of elements prepainted inside <paramref name="body"/>.</summary>
    public void WithElementOffset(Point<Pixels> offset, Action body)
    {
        if (offset == default)
        {
            body();
            return;
        }
        _elementOffsetStack.Add(ElementOffset + offset);
        try
        {
            body();
        }
        finally
        {
            _elementOffsetStack.RemoveAt(_elementOffsetStack.Count - 1);
        }
    }

    // ---- Content masks, text style, opacity -----------------------------------------------
    // Push/Pop pairs are the allocation-free primitives; the With* helpers wrap them for
    // convenience at the cost of a closure. Push returns whether something was pushed.

    public bool PushContentMask(ContentMask<Pixels>? mask)
    {
        if (mask is not { } m)
        {
            return false;
        }
        _contentMaskStack.Add(ContentMask.Intersect(m));
        return true;
    }

    public void PopContentMask() => _contentMaskStack.RemoveAt(_contentMaskStack.Count - 1);

    public bool PushTextStyle(TextStyleRefinement? refinement)
    {
        if (refinement is null || refinement.IsEmpty)
        {
            return false;
        }
        _textStyleStack.Add(TextStyle().Refined(refinement));
        return true;
    }

    public void PopTextStyle() => _textStyleStack.RemoveAt(_textStyleStack.Count - 1);

    public bool PushElementOpacity(float? opacity)
    {
        if (opacity is not { } o)
        {
            return false;
        }
        _opacityStack.Add(ElementOpacity * Math.Clamp(o, 0f, 1f));
        return true;
    }

    public void PopElementOpacity() => _opacityStack.RemoveAt(_opacityStack.Count - 1);

    public bool PushElementOffset(Point<Pixels> offset)
    {
        if (offset == default)
        {
            return false;
        }
        _elementOffsetStack.Add(ElementOffset + offset);
        return true;
    }

    public void PopElementOffset() => _elementOffsetStack.RemoveAt(_elementOffsetStack.Count - 1);

    public ContentMask<Pixels> ContentMask =>
        _contentMaskStack.Count > 0 ? _contentMaskStack[^1] : new ContentMask<Pixels>(new Bounds<Pixels>(default, ViewportSize));

    /// <summary>Clips everything painted inside <paramref name="body"/> to <paramref name="mask"/>.</summary>
    public void WithContentMask(ContentMask<Pixels>? mask, Action body)
    {
        if (mask is not { } m)
        {
            body();
            return;
        }
        _contentMaskStack.Add(ContentMask.Intersect(m));
        try
        {
            body();
        }
        finally
        {
            _contentMaskStack.RemoveAt(_contentMaskStack.Count - 1);
        }
    }

    /// <summary>The inherited text style at this point of the tree.</summary>
    public TextStyle TextStyle() => _textStyleStack.Count > 0 ? _textStyleStack[^1] : Gpui.TextStyle.Default;

    public void WithTextStyle(TextStyleRefinement? refinement, Action body)
    {
        if (refinement is null || refinement.IsEmpty)
        {
            body();
            return;
        }
        // Each level stores the resolved style, so reading it is O(1) and allocation-free.
        _textStyleStack.Add(TextStyle().Refined(refinement));
        try
        {
            body();
        }
        finally
        {
            _textStyleStack.RemoveAt(_textStyleStack.Count - 1);
        }
    }

    public float ElementOpacity => _opacityStack.Count > 0 ? _opacityStack[^1] : 1f;

    public void WithElementOpacity(float? opacity, Action body)
    {
        if (opacity is not { } o)
        {
            body();
            return;
        }
        _opacityStack.Add(ElementOpacity * Math.Clamp(o, 0f, 1f));
        try
        {
            body();
        }
        finally
        {
            _opacityStack.RemoveAt(_opacityStack.Count - 1);
        }
    }

    // ---- Hitboxes and mouse ---------------------------------------------------------------

    /// <summary>Registers a hitbox during prepaint. Its bounds are clipped to the current content mask.</summary>
    public Hitbox InsertHitbox(Bounds<Pixels> bounds, HitboxBehavior behavior) => InsertHitbox(bounds, behavior, HitboxHoverRedraw.Owner, null);

    /// <summary>
    /// <see cref="InsertHitbox(Bounds{Pixels}, HitboxBehavior)"/>, saying whether entering or leaving the hitbox renders
    /// the view that inserted it again.
    /// </summary>
    /// <paramref name="element"/> is the inserting element's id, if it has one (port-only <see cref="TouchHover"/>).
    internal Hitbox InsertHitbox(Bounds<Pixels> bounds, HitboxBehavior behavior, HitboxHoverRedraw redraw, GlobalElementId? element)
    {
        AssertPhase(DrawPhase.Prepaint, nameof(InsertHitbox));
        ContentMask<Pixels> mask = ContentMask;
        var hitbox = new Hitbox(new HitboxId(_nextHitboxId++), bounds.Intersect(mask.Bounds), mask, behavior);
        _nextFrame.Hitboxes.Add(hitbox);
        _nextFrame.HitboxOwners.Add(redraw switch
        {
            HitboxHoverRedraw.Owner => CurrentView,
            HitboxHoverRedraw.None => null,
        });
        _nextFrame.HitboxKeys.Add(element ?? default);
        return hitbox;
    }

    // The hitbox that captured the pointer counts as hovered wherever the pointer is (Rust's HitboxId::is_hovered).
    // GPUI's `HitboxId::is_hovered`: a captured hitbox is always hovered; otherwise nothing is while the last input
    // was the keyboard.
    internal bool IsHitboxHovered(HitboxId id) =>
        _capturedHitbox == id || (!LastInputWasKeyboard && CurrentFrameForQueries.HitTest.Hovered(id));

    /// <summary>Whether <paramref name="id"/> is hovered regardless of the input modality (GPUI's <c>is_hovered_ignoring_last_input</c>).</summary>
    internal bool IsHitboxHoveredIgnoringLastInput(HitboxId id) => _capturedHitbox == id || CurrentFrameForQueries.HitTest.UnderPointer(id);

    internal bool IsHitboxHoveredForScroll(HitboxId id) => CurrentFrameForQueries.HitTest.HoveredForScroll(id);

    // While painting, queries see the frame being built; otherwise the presented one.
    private Frame CurrentFrameForQueries => _phase == DrawPhase.Paint ? _nextFrame : _renderedFrame;

    /// <summary>Registers a listener for mouse events of type <typeparamref name="TEvent"/> during paint.</summary>
    public void OnMouseEvent<TEvent>(Action<TEvent, DispatchPhase, Window, App> handler) where TEvent : PlatformInput
    {
        AssertPhase(DrawPhase.Paint, nameof(OnMouseEvent));
        _nextFrame.MouseListeners.Add(new MouseListener(typeof(TEvent), (e, phase, w, cx) => handler((TEvent)e, phase, w, cx)));
    }

    /// <summary>Sets the cursor shown while <paramref name="hitbox"/> is hovered.</summary>
    public void SetCursorStyle(CursorStyle style, Hitbox hitbox) => _nextFrame.CursorStyles.Add((hitbox.Id, style));

    private void UpdateCursorStyle()
    {
        // A drag's cursor wins over the hovered element's (Rust's reset_cursor_style).
        if (_app.ActiveDragCursorStyle is { } dragCursor)
        {
            PlatformWindow.SetCursorStyle(dragCursor);
            return;
        }
        CursorStyle style = CursorStyle.Arrow;
        List<(HitboxId Hitbox, CursorStyle Style)> styles = _renderedFrame.CursorStyles;
        for (int i = styles.Count - 1; i >= 0; i--)
        {
            if (_renderedFrame.HitTest.Hovered(styles[i].Hitbox))
            {
                style = styles[i].Style;
                break;
            }
        }
        PlatformWindow.SetCursorStyle(style);
    }

    [SuppressMessage("Style", "IDE0060", Justification = "Debug-only check.")]
    private void AssertPhase(DrawPhase expected, string operation)
    {
        if (_phase != expected && _phase != DrawPhase.None)
        {
            throw new InvalidOperationException($"{operation} may only be called during {expected}, not {_phase}.");
        }
    }

    // ---- Painting --------------------------------------------------------------------------

    private Scene Scene => _nextFrame.Scene;

    private Bounds<ScaledPixels> SnapBounds(Bounds<Pixels> bounds)
    {
        float s = ScaleFactor;
        // Rust's `snap_bounds`: each edge rounded half toward zero, never inverted.
        float left = RoundHalfTowardZero(bounds.Left.Value * s);
        float top = RoundHalfTowardZero(bounds.Top.Value * s);
        float right = MathF.Max(RoundHalfTowardZero(bounds.Right.Value * s), left);
        float bottom = MathF.Max(RoundHalfTowardZero(bounds.Bottom.Value * s), top);
        return new Bounds<ScaledPixels>(new(new(left), new(top)), new(new(right - left), new(bottom - top)));
    }

    private ContentMask<Pixels> _scaledMaskSource;
    private float _scaledMaskScale;
    private ContentMask<ScaledPixels> _scaledMask;

    /// <summary>The current content mask snapped to device pixels, memoized: it's needed per primitive.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ContentMask<ScaledPixels> ScaledContentMask()
    {
        if (_paintTransformStack.Count > 0)
        {
            return TransformedContentMask(new ContentMask<ScaledPixels>(SnapBounds(ContentMask.Bounds)));
        }
        ContentMask<Pixels> mask = ContentMask;
        if (mask != _scaledMaskSource || ScaleFactor != _scaledMaskScale || _scaledMask == default)
        {
            _scaledMaskSource = mask;
            _scaledMaskScale = ScaleFactor;
            _scaledMask = new ContentMask<ScaledPixels>(SnapBounds(mask.Bounds));
        }
        return _scaledMask;
    }

    private Edges<ScaledPixels> SnapBorderWidths(Edges<Pixels> widths)
    {
        float s = ScaleFactor;
        static float Snap(float v) => v <= 0 ? 0 : MathF.Max(1, RoundHalfTowardZero(v));
        return new(new(Snap(widths.Top.Value * s)), new(Snap(widths.Right.Value * s)), new(Snap(widths.Bottom.Value * s)), new(Snap(widths.Left.Value * s)));
    }

    /// <summary>
    /// Rust's <c>snap_corner_radii</c>: radii that fit the logical size are clamped to the snapped
    /// size; larger radii are kept, since <c>paint_quad</c> allows radii past the bounds.
    /// </summary>
    private Corners<ScaledPixels> SnapCornerRadii(Corners<Pixels> radii, Size<Pixels> size, Size<ScaledPixels> snapped)
    {
        float s = ScaleFactor;
        float max = MathF.Min(size.Width.Value, size.Height.Value) / 2f;
        float snappedMax = MathF.Min(snapped.Width.Value, snapped.Height.Value) / 2f;
        ScaledPixels Snap(Pixels radius) => new(radius.Value <= max ? MathF.Min(radius.Value * s, snappedMax) : radius.Value * s);
        return new(Snap(radii.TopLeft), Snap(radii.TopRight), Snap(radii.BottomRight), Snap(radii.BottomLeft));
    }

    public void PaintQuad(PaintQuad quad)
    {
        float opacity = ElementOpacity;
        Bounds<ScaledPixels> bounds = SnapBounds(quad.Bounds);
        var scaled = new Quad
        {
            BorderStyle = quad.BorderStyle,
            Bounds = bounds,
            ContentMask = ScaledContentMask(),
            Background = quad.Background.Opacity(opacity).AtDeviceScale(ScaleFactor),
            BorderColor = quad.BorderColor.Opacity(opacity),
            CornerRadii = SnapCornerRadii(quad.CornerRadii, quad.Bounds.Size, bounds.Size),
            BorderWidths = SnapBorderWidths(quad.BorderWidths),
            BorderColors = quad.BorderColors is { } sides
                ? new Edges<Hsla>(sides.Top.Opacity(opacity), sides.Right.Opacity(opacity), sides.Bottom.Opacity(opacity), sides.Left.Opacity(opacity))
                : null,
        };
        bool hasBackground = !scaled.Background.IsTransparent;
        bool hasBorder = scaled.HasVisibleBorderColor && scaled.BorderWidths != default;
        if (hasBackground || hasBorder)
        {
            InsertQuad(scaled);
        }
    }

    public void PaintDropShadows(Bounds<Pixels> bounds, Corners<Pixels> cornerRadii, ReadOnlySpan<BoxShadow> shadows)
    {
        float s = ScaleFactor;
        float opacity = ElementOpacity;
        ContentMask<ScaledPixels> mask = ScaledContentMask();
        foreach (BoxShadow shadow in shadows)
        {
            if (shadow.Inset)
            {
                continue;
            }
            Bounds<ScaledPixels> shape = SnapBounds(bounds.Offset(shadow.Offset).Dilate(shadow.SpreadRadius));
            if (shape.IsEmpty)
            {
                continue;
            }
            ScaledPixels blur = shadow.BlurRadius.Scale(s);
            InsertShadow(new Shadow
            {
                BlurRadius = blur,
                Bounds = shape.Dilate(blur * 3f),
                ContentMask = mask,
                Color = shadow.Color.Opacity(opacity),
                ShapeBounds = shape,
                // CSS grows (or shrinks) each radius with the spread (upstream #928).
                ShapeCornerRadii = SpreadCornerRadii(cornerRadii, shadow.SpreadRadius).Scale(s),
                Inset = false,
                // Port-only: cut the casting box out of the shadow (CSS).
                ExcludesBox = shadow.Clip == BoxShadowClip.OutsideBorderBox,
                ExcludedBounds = shadow.Clip == BoxShadowClip.OutsideBorderBox ? SnapBounds(bounds) : default,
                CornerRadii = shadow.Clip == BoxShadowClip.OutsideBorderBox ? cornerRadii.Scale(s) : default,
            });
        }
    }

    private static Corners<Pixels> SpreadCornerRadii(Corners<Pixels> radii, Pixels spread) => new(
        BoxShadow.SpreadCornerRadius(radii.TopLeft, spread), BoxShadow.SpreadCornerRadius(radii.TopRight, spread),
        BoxShadow.SpreadCornerRadius(radii.BottomRight, spread), BoxShadow.SpreadCornerRadius(radii.BottomLeft, spread));

    public void PaintInsetShadows(Bounds<Pixels> bounds, Corners<Pixels> cornerRadii, ReadOnlySpan<BoxShadow> shadows)
    {
        float s = ScaleFactor;
        float opacity = ElementOpacity;
        ContentMask<ScaledPixels> mask = ScaledContentMask();
        Bounds<ScaledPixels> element = SnapBounds(bounds);
        foreach (BoxShadow shadow in shadows)
        {
            if (!shadow.Inset)
            {
                continue;
            }
            Bounds<Pixels> hole = bounds.Offset(shadow.Offset).Dilate(-shadow.SpreadRadius);
            // The hole's edges are the spread inside the element's (upstream #928: a negative spread grows its radii as
            // CSS does, keeping square corners square).
            Corners<Pixels> holeRadii = SpreadCornerRadii(cornerRadii, -shadow.SpreadRadius);
            InsertShadow(new Shadow
            {
                BlurRadius = shadow.BlurRadius.Scale(s),
                Bounds = element,
                ContentMask = mask,
                CornerRadii = cornerRadii.Scale(s),
                Color = shadow.Color.Opacity(opacity),
                ShapeBounds = SnapBounds(hole),
                ShapeCornerRadii = holeRadii.Scale(s),
                Inset = true,
            });
        }
    }

    public void PaintUnderline(Point<Pixels> origin, Pixels width, UnderlineStyle style)
    {
        // Rust's `underline`/`underline_bounds`: the origin and width snap to device pixels and a
        // straight underline's thickness to whole device pixels (at least one); a wavy one is three
        // times its unrounded thickness tall, so its wave scales with the requested thickness.
        float s = ScaleFactor;
        float waveThickness = MathF.Max(style.Thickness.Value, 0) * s;
        float stroke = SnapStroke(style.Thickness.Value * s);
        float height = style.Wavy ? waveThickness * 3f : stroke;
        InsertUnderline(new Underline
        {
            Bounds = new Bounds<ScaledPixels>(
                new Point<ScaledPixels>(new(RoundHalfTowardZero(origin.X.Value * s)), new(RoundHalfTowardZero(origin.Y.Value * s))),
                new Size<ScaledPixels>(new(SnapStroke(width.Value * s)), new(height))),
            ContentMask = ScaledContentMask(),
            Color = (style.Color ?? default).Opacity(ElementOpacity),
            Thickness = new(stroke),
            WaveThickness = new(waveThickness),
            Wavy = style.Wavy,
        });
    }

    /// <summary>Paints a strikethrough as Rust does: an underline primitive snapped to device pixels.</summary>
    public void PaintStrikethrough(Point<Pixels> origin, Pixels width, StrikethroughStyle style)
    {
        float s = ScaleFactor;
        float stroke = SnapStroke(style.Thickness.Value * s);
        InsertUnderline(new Underline
        {
            Bounds = new Bounds<ScaledPixels>(
                new Point<ScaledPixels>(new(RoundHalfTowardZero(origin.X.Value * s)), new(RoundHalfTowardZero(origin.Y.Value * s))),
                new Size<ScaledPixels>(new(SnapStroke(width.Value * s)), new(stroke))),
            ContentMask = ScaledContentMask(),
            Color = (style.Color ?? default).Opacity(ElementOpacity),
            Thickness = new(stroke),
            WaveThickness = new(MathF.Max(style.Thickness.Value, 0) * s),
            Wavy = false,
        });
    }

    /// <summary>Rust's <c>round_stroke_to_device_pixel</c> on a device length: zero stays zero, anything else is at least 1.</summary>
    private static float SnapStroke(float device) => device == 0 ? 0 : MathF.Max(RoundHalfTowardZero(MathF.Max(device, 0)), 1);

    /// <summary>Paints a glyph whose baseline origin is <paramref name="origin"/>.</summary>
    // Aggressively inlined into its one caller (TextPainter.PaintRange): left to tiered PGO the JIT inlined it in
    // some processes and not others, and frames with text ran 1.5x slower when it didn't.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PaintGlyph(Point<Pixels> origin, FontId fontId, GlyphId glyphId, Pixels fontSize, Hsla color)
    {
        if (_paintTransformStack.Count != 0)
        {
            PaintTransformedGlyph(origin, fontId, glyphId, fontSize, color, Pixels.Zero);
            return;
        }
        float s = ScaleFactor;
        float gx = origin.X.Value * s;
        float gy = origin.Y.Value * s;
        float qx = RoundHalfTowardZero(gx * TextSystem.SubpixelVariantsX) / TextSystem.SubpixelVariantsX;
        float qy = RoundHalfTowardZero(gy * TextSystem.SubpixelVariantsY) / TextSystem.SubpixelVariantsY;
        // Variants only shift a glyph right and down, so negative origins round down too (upstream #930). The fractions
        // are in [0, variants) or NaN, where the native conversion gives what the saturating one does (NaN: 0) without
        // its fix-up instructions.
        byte variantX = (byte)float.ConvertToIntegerNative<int>((qx - MathF.Floor(qx)) * TextSystem.SubpixelVariantsX);
        byte variantY = (byte)float.ConvertToIntegerNative<int>((qy - MathF.Floor(qy)) * TextSystem.SubpixelVariantsY);
        // Port-only: filled text (background-clip: text) is grayscale.
        bool subpixel = _textFill is null && UsesSubpixelRendering(fontId, fontSize);
        var glyph = new RenderGlyphParams(fontId, glyphId, fontSize, variantX, variantY, s, IsEmoji: false, SubpixelRendering: subpixel);
        // The cache entry is read in place and the sprite built where it is inserted from: copying
        // these structs through locals made the JIT spill them in pieces and stall store forwarding
        // on every glyph.
        ref readonly GlyphCacheEntry entry = ref ResolveGlyph(glyph);
        if (!entry.HasTile)
        {
            return;
        }
        if (subpixel)
        {
            // Out of line: inlined, the second sprite build made the JIT spill the grayscale path's
            // locals and frames with text slowed by a quarter.
            PaintSubpixelGlyph(in entry, qx, qy, color);
            return;
        }
        MonochromeSprite sprite = default;
        sprite.Tile = entry.Tile;
        sprite.Bounds = new Bounds<ScaledPixels>(
            new(new(MathF.Floor(qx) + entry.RasterBounds.Origin.X.Value), new(MathF.Floor(qy) + entry.RasterBounds.Origin.Y.Value)),
            new(new(entry.Tile.Bounds.Size.Width.Value), new(entry.Tile.Bounds.Size.Height.Value)));
        sprite.ContentMask = ScaledContentMask();
        sprite.Color = color.Opacity(ElementOpacity);
        sprite.Transformation = TransformationMatrix.Unit;
        if (_textFill is not null)
        {
            sprite.Fill = _textFillId;
            sprite.Color = _textFillColor;
        }
        Scene.Insert(sprite);
    }

    private SpriteFill? _textFill;
    private SpriteFillId _textFillId;
    private Hsla _textFillColor;
    private readonly List<(SpriteFill? Fill, SpriteFillId Id, Hsla Color)> _textFillStack = [];
    private readonly Dictionary<(Background, Bounds<ScaledPixels>), SpriteFill> _spriteFills = [];

    /// <summary>
    /// Port-only: glyphs painted until <see cref="PopTextFill"/> are filled with <paramref name="fill"/> spanning
    /// <paramref name="bounds"/> (CSS <c>background-clip: text</c>), at this element's opacity. Returns false (nothing
    /// pushed) for a transparent fill. Fills are cached, so painting the same one every frame doesn't allocate.
    /// </summary>
    public bool PushTextFill(Background fill, Bounds<Pixels> bounds)
    {
        Background background = fill.Opacity(ElementOpacity).AtDeviceScale(ScaleFactor);
        if (background.IsTransparent)
        {
            return false;
        }
        Bounds<ScaledPixels> scaled = SnapBounds(bounds);
        if (!_spriteFills.TryGetValue((background, scaled), out SpriteFill? sprite))
        {
            if (_spriteFills.Count >= 512)
            {
                _spriteFills.Clear();
            }
            sprite = new SpriteFill(background, scaled);
            _spriteFills.Add((background, scaled), sprite);
        }
        _textFillStack.Add((_textFill, _textFillId, _textFillColor));
        _textFill = sprite;
        _textFillId = Scene.AddSpriteFill(sprite);
        // The coverage correction follows the fill's first color.
        _textFillColor = background.Gradient is { } stops ? stops.Stops[0].Color.Opacity(background.GradientOpacity)
            : background.Tag == BackgroundTag.LinearGradient ? background.Colors[0].Color : background.SolidColor;
        return true;
    }

    /// <summary>Port-only: ends the innermost <see cref="PushTextFill"/>.</summary>
    public void PopTextFill()
    {
        (_textFill, _textFillId, _textFillColor) = _textFillStack[^1];
        _textFillStack.RemoveAt(_textFillStack.Count - 1);
    }

    /// <summary>
    /// Port-only: paints a glyph's CSS text shadow: the grayscale glyph at <paramref name="origin"/> (already offset),
    /// in <paramref name="color"/>, blurred by <paramref name="blurRadius"/> (σ = radius / 2).
    /// </summary>
    public void PaintGlyphShadow(Point<Pixels> origin, FontId fontId, GlyphId glyphId, Pixels fontSize, Hsla color, Pixels blurRadius)
    {
        if (_paintTransformStack.Count != 0)
        {
            PaintTransformedGlyph(origin, fontId, glyphId, fontSize, color, blurRadius);
            return;
        }
        float s = ScaleFactor;
        float qx = RoundHalfTowardZero(origin.X.Value * s * TextSystem.SubpixelVariantsX) / TextSystem.SubpixelVariantsX;
        float qy = RoundHalfTowardZero(origin.Y.Value * s * TextSystem.SubpixelVariantsY) / TextSystem.SubpixelVariantsY;
        byte variantX = (byte)((qx - MathF.Floor(qx)) * TextSystem.SubpixelVariantsX);
        byte variantY = (byte)((qy - MathF.Floor(qy)) * TextSystem.SubpixelVariantsY);
        byte blur = (byte)Math.Clamp((int)MathF.Round(MathF.Max(blurRadius.Value, 0) * s), 0, 255);
        var glyph = new RenderGlyphParams(fontId, glyphId, fontSize, variantX, variantY, s, IsEmoji: false, SubpixelRendering: false, BlurRadius: blur);
        ref readonly GlyphCacheEntry entry = ref ResolveGlyph(glyph);
        if (!entry.HasTile)
        {
            return;
        }
        MonochromeSprite sprite = default;
        sprite.Tile = entry.Tile;
        sprite.Bounds = new Bounds<ScaledPixels>(
            new(new(MathF.Floor(qx) + entry.RasterBounds.Origin.X.Value), new(MathF.Floor(qy) + entry.RasterBounds.Origin.Y.Value)),
            new(new(entry.Tile.Bounds.Size.Width.Value), new(entry.Tile.Bounds.Size.Height.Value)));
        sprite.ContentMask = ScaledContentMask();
        sprite.Color = color.Opacity(ElementOpacity);
        sprite.Transformation = TransformationMatrix.Unit;
        Scene.Insert(sprite);
    }

    /// <summary>
    /// Port-only: a grayscale glyph (or its shadow) under a paint transform, rasterized at the transform's scale and
    /// placed through the rest of it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void PaintTransformedGlyph(Point<Pixels> origin, FontId fontId, GlyphId glyphId, Pixels fontSize, Hsla color, Pixels blurRadius)
    {
        float g = GlyphTransformScale;
        float s = ScaleFactor * g;
        float qx = RoundHalfTowardZero(origin.X.Value * s * TextSystem.SubpixelVariantsX) / TextSystem.SubpixelVariantsX;
        float qy = RoundHalfTowardZero(origin.Y.Value * s * TextSystem.SubpixelVariantsY) / TextSystem.SubpixelVariantsY;
        byte variantX = (byte)((qx - MathF.Floor(qx)) * TextSystem.SubpixelVariantsX);
        byte variantY = (byte)((qy - MathF.Floor(qy)) * TextSystem.SubpixelVariantsY);
        byte blur = (byte)Math.Clamp((int)MathF.Round(MathF.Max(blurRadius.Value, 0) * s), 0, 255);
        var glyph = new RenderGlyphParams(fontId, glyphId, fontSize, variantX, variantY, s, IsEmoji: false, SubpixelRendering: false, BlurRadius: blur);
        ref readonly GlyphCacheEntry entry = ref ResolveGlyph(glyph);
        if (!entry.HasTile)
        {
            return;
        }
        MonochromeSprite sprite = default;
        sprite.Tile = entry.Tile;
        sprite.Bounds = new Bounds<ScaledPixels>(
            new(new(MathF.Floor(qx) + entry.RasterBounds.Origin.X.Value), new(MathF.Floor(qy) + entry.RasterBounds.Origin.Y.Value)),
            new(new(entry.Tile.Bounds.Size.Width.Value), new(entry.Tile.Bounds.Size.Height.Value)));
        sprite.ContentMask = ScaledContentMask();
        sprite.Color = color.Opacity(ElementOpacity);
        // The sprite is in device pixels scaled by g: undo that, then apply the transform.
        sprite.Transformation = PaintTransform.Compose(TransformationMatrix.Scaling(1 / g, 1 / g));
        Scene.Insert(sprite);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void PaintSubpixelGlyph(in GlyphCacheEntry entry, float qx, float qy, Hsla color)
    {
        SubpixelSprite lcd = default;
        lcd.Tile = entry.Tile;
        lcd.Bounds = new Bounds<ScaledPixels>(
            new(new(MathF.Floor(qx) + entry.RasterBounds.Origin.X.Value), new(MathF.Floor(qy) + entry.RasterBounds.Origin.Y.Value)),
            new(new(entry.Tile.Bounds.Size.Width.Value), new(entry.Tile.Bounds.Size.Height.Value)));
        lcd.ContentMask = ScaledContentMask();
        lcd.Color = color.Opacity(ElementOpacity);
        lcd.Transformation = TransformationMatrix.Unit;
        Scene.Insert(lcd);
    }

    /// <summary>Paints a color (emoji) glyph whose baseline origin is <paramref name="origin"/>.</summary>
    public void PaintEmoji(Point<Pixels> origin, FontId fontId, GlyphId glyphId, Pixels fontSize)
    {
        float s = ScaleFactor;
        float gx = RoundHalfTowardZero(origin.X.Value * s);
        float gy = RoundHalfTowardZero(origin.Y.Value * s);
        var glyph = new RenderGlyphParams(fontId, glyphId, fontSize, 0, 0, s, IsEmoji: true);
        Bounds<DevicePixels> rasterBounds = _app.TextSystemCore.GlyphRasterBounds(glyph);
        AtlasTile? tile = PlatformWindow.SpriteAtlas.GetOrInsertWith(AtlasKey.ForGlyph(glyph), _rasterizeGlyph ??= CreateGlyphRasterizer());
        if (tile is not { } t)
        {
            return;
        }
        InsertPolychromeSprite(new PolychromeSprite
        {
            Tile = t,
            Opacity = ElementOpacity,
            Bounds = new(new(new(gx + rasterBounds.Origin.X.Value), new(gy + rasterBounds.Origin.Y.Value)), new(new(t.Bounds.Size.Width.Value), new(t.Bounds.Size.Height.Value))),
            ContentMask = ScaledContentMask(),
        });
    }

    /// <summary>
    /// Paints a path built with <see cref="PathBuilder"/>: fills it by its <see cref="PathBuilder.FillRule"/>, or, for a
    /// stroke builder (<see cref="PathBuilder.Stroke"/>, <see cref="PathBuilder.WithStyle(StrokeOptions)"/>), fills its
    /// <see cref="PathBuilder.StrokeOutline"/>. Applies the builder's transform, then the window's scale factor.
    /// </summary>
    public void PaintPath(PathBuilder path, Background color)
    {
        if (path.IsStroke)
        {
            using PathBuilder outline = path.StrokeOutline();
            PaintPath(outline, color);
            return;
        }
        // Fills close their last contour implicitly, as Rust's PathBuilder::build does.
        path.Close();
        System.Numerics.Matrix3x2 transform = (path.Transformation ?? System.Numerics.Matrix3x2.Identity) * System.Numerics.Matrix3x2.CreateScale(ScaleFactor);
        using var vertices = new SpanOwner<System.Numerics.Vector2>(path.Vertices.Count);
        Span<System.Numerics.Vector2> scaled = vertices.Span;
        ReadOnlySpan<System.Numerics.Vector2> source = path.Vertices.AsReadOnlySpan();
        for (int i = 0; i < source.Length; i++)
        {
            scaled[i] = System.Numerics.Vector2.Transform(source[i], transform);
        }
        InsertPath(scaled, path.ContourEnds.AsReadOnlySpan(), color.Opacity(ElementOpacity).AtDeviceScale(ScaleFactor), path.FillRule, ScaledContentMask());
    }

    // Subpixel text (Rust's `can_use_subpixel_rendering`, read once per frame, and the mode resolved per font and size).
    private bool _canUseSubpixelRendering;
    private (bool CanUse, TextRenderingMode Mode)? _lastGlyphFrame;
    private FontId _subpixelFont;
    private Pixels _subpixelFontSize = new(float.NaN);
    private bool _subpixelForFont;

    /// <summary>
    /// Reads whether this frame can draw subpixel text: the platform window supports it and is opaque, as in Rust.
    /// When that or the app's mode changed since the last frame, every view renders again so no cached view replays
    /// glyphs drawn in the other mode.
    /// </summary>
    private void BeginGlyphFrame()
    {
        _canUseSubpixelRendering = PlatformWindow.IsSubpixelRenderingSupported && PlatformWindow.BackgroundAppearance == WindowBackgroundAppearance.Opaque;
        var key = (_canUseSubpixelRendering, _app.TextRenderingMode);
        if (_lastGlyphFrame is { } last && last != key)
        {
            _refreshing = true;
        }
        _lastGlyphFrame = key;
        _subpixelFontSize = new(float.NaN);
    }

    /// <summary>Whether glyphs of <paramref name="fontId"/> at <paramref name="fontSize"/> draw as subpixel sprites (Rust's <c>prepare_glyph_run</c>).</summary>
    // Inlined into the glyph loop: the cached answer for the last font and size.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool UsesSubpixelRendering(FontId fontId, Pixels fontSize) =>
        _canUseSubpixelRendering
        && (fontId == _subpixelFont && BitConverter.SingleToUInt32Bits(fontSize.Value) == BitConverter.SingleToUInt32Bits(_subpixelFontSize.Value)
            ? _subpixelForFont
            : UsesSubpixelRenderingUncached(fontId, fontSize));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool UsesSubpixelRenderingUncached(FontId fontId, Pixels fontSize)
    {
        _subpixelFont = fontId;
        _subpixelFontSize = fontSize;
        TextRenderingMode mode = _app.TextRenderingMode switch
        {
            TextRenderingMode.PlatformDefault => _app.TextSystemCore.Platform.RecommendedRenderingMode(fontId, fontSize),
            TextRenderingMode.Subpixel => TextRenderingMode.Subpixel,
            TextRenderingMode.Grayscale => TextRenderingMode.Grayscale,
        };
        _subpixelForFont = mode == TextRenderingMode.Subpixel;
        return _subpixelForFont;
    }

    // Cached so painting a glyph doesn't allocate a closure.
    private Func<AtlasKey, RasterizedTile?>? _rasterizeGlyph;

    // Per-window glyph cache, as in Rust: one lookup resolves both raster bounds and atlas tile.
    // TODO(port): invalidate when the atlas evicts tiles (none of the atlases evict yet).
    private readonly Dictionary<RenderGlyphParams, GlyphCacheEntry> _glyphCache = [];
    private IPlatformAtlas? _glyphCacheAtlas;

    /// <summary>A glyph's raster bounds and atlas tile; glyphs with empty raster bounds have no tile.</summary>
    private readonly record struct GlyphCacheEntry(Bounds<DevicePixels> RasterBounds, AtlasTile Tile, bool HasTile);

    /// <summary>The cache entry for <paramref name="glyph"/>, valid until the next glyph is resolved.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref readonly GlyphCacheEntry ResolveGlyph(in RenderGlyphParams glyph)
    {
        ref GlyphCacheEntry cached = ref CollectionsMarshal.GetValueRefOrNullRef(_glyphCache, glyph);
        if (!Unsafe.IsNullRef(ref cached))
        {
            return ref cached;
        }
        return ref AddGlyph(glyph);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private ref readonly GlyphCacheEntry AddGlyph(in RenderGlyphParams glyph)
    {
        Bounds<DevicePixels> rasterBounds = _app.TextSystemCore.GlyphRasterBounds(glyph);
        AtlasTile? tile = rasterBounds.Size.Width.Value <= 0 || rasterBounds.Size.Height.Value <= 0
            ? null
            : PlatformWindow.SpriteAtlas.GetOrInsertWith(AtlasKey.ForGlyph(glyph), _rasterizeGlyph ??= CreateGlyphRasterizer());
        // Rasterizing may not touch this cache, but look the slot up only once it is done anyway.
        ref GlyphCacheEntry added = ref CollectionsMarshal.GetValueRefOrAddDefault(_glyphCache, glyph, out _);
        added = new GlyphCacheEntry(rasterBounds, tile ?? default, tile.HasValue);
        return ref added;
    }

    private Func<AtlasKey, RasterizedTile?> CreateGlyphRasterizer()
    {
        TextSystem textSystem = _app.TextSystemCore;
        return key => textSystem.RasterizeGlyph(key.Glyph);
    }

    private static float RoundHalfTowardZero(float value) => value >= 0 ? MathF.Ceiling(value - 0.5f) : MathF.Floor(value + 0.5f);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        PlatformWindow.Dispose();
        _renderedFrame.Dispose();
        _nextFrame.Dispose();
    }
}
