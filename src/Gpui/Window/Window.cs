using System.Diagnostics.CodeAnalysis;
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
    private readonly List<TextStyleRefinement> _textStyleStack = [];
    private readonly List<float> _opacityStack = [];
    private readonly HashSet<EntityId> _renderedViews = [];
    private readonly Stack<EntityId> _renderingViews = new();
    private readonly List<Action<Window, App>> _nextFrameCallbacks = [];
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
        Bounds<Pixels> bounds = options.WindowBounds?.Bounds ?? CenteredDefaultBounds(app);
        PlatformWindow = app.PlatformCore.OpenWindow(id, new WindowParams(bounds, options));
        ScaleFactor = PlatformWindow.ScaleFactor;
        ViewportSize = PlatformWindow.ContentSize;
        MousePosition = PlatformWindow.MousePosition;
        Modifiers = PlatformWindow.Modifiers;
        IsActive = PlatformWindow.IsActive;
        HookPlatformCallbacks();
        if (options.Titlebar?.Title is { } title)
        {
            PlatformWindow.SetTitle(title);
        }
    }

    private static Bounds<Pixels> CenteredDefaultBounds(App app)
    {
        var size = new Size<Pixels>(1024, 700);
        if (app.PlatformCore.PrimaryDisplay is { } display)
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

    public bool IsActive { get; private set; }

    public bool IsDirty => _dirty;

    public AnyView RootView => _rootView ?? throw new InvalidOperationException("The window has no root view.");

    /// <summary>The scene painted by the last completed frame.</summary>
    public Scene RenderedScene => _renderedFrame.Scene;

    public int FrameCount { get; private set; }

    internal void SetRootView(AnyView view) => _rootView = view;

    public void SetTitle(string title) => PlatformWindow.SetTitle(title);

    public void Activate() => PlatformWindow.Activate();

    public void Minimize() => PlatformWindow.Minimize();

    public void Zoom() => PlatformWindow.Zoom();

    public void ToggleFullscreen() => PlatformWindow.ToggleFullscreen();

    public void Resize(Size<Pixels> size) => PlatformWindow.Resize(size);

    /// <summary>Closes the window after the current effect cycle.</summary>
    public void Close() => _app.DeferCore(app => app.RemoveWindow(Id));

    // ---- Invalidation ----------------------------------------------------------------------

    /// <summary>Schedules a redraw.</summary>
    public void Invalidate()
    {
        if (!_dirty)
        {
            _dirty = true;
            if (!_drawing)
            {
                PlatformWindow.RequestFrame();
            }
        }
    }

    /// <summary>Alias for <see cref="Invalidate"/>, as GPUI's <c>window.refresh()</c>.</summary>
    public void Refresh() => Invalidate();

    internal void InvalidateIfRendered(EntityId entity)
    {
        if (_renderedViews.Contains(entity))
        {
            Invalidate();
        }
    }

    internal void RecordRenderedView(EntityId entity) => _nextFrame.RenderedViews.Add(entity);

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

    /// <summary>Redraws again right after the current frame, for animations.</summary>
    public void RequestAnimationFrame() => _requestAnimationFrame = true;

    private bool _requestAnimationFrame;

    // ---- Drawing ---------------------------------------------------------------------------

    private enum DrawPhase : byte
    {
        None,
        Layout,
        Prepaint,
        Paint,
    }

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
        try
        {
            _app.Updating(DrawCore);
        }
        finally
        {
            _drawing = false;
        }
        FrameCount++;
        PlatformWindow.Draw(_renderedFrame.Scene);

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
            Invalidate();
        }
    }

    private void DrawCore()
    {
        ScaleFactor = PlatformWindow.ScaleFactor;
        ViewportSize = PlatformWindow.ContentSize;
        _nextFrame.Clear();
        _nextHitboxId = 0;
        LayoutEngine.Clear();
        _elementIdStack.Clear();
        _elementOffsetStack.Clear();
        _contentMaskStack.Clear();
        _textStyleStack.Clear();
        _opacityStack.Clear();

        Element root = _rootView!.IntoElement();
        var available = new SizeOf<AvailableSpace>(AvailableSpace.Definite(ViewportSize.Width), AvailableSpace.Definite(ViewportSize.Height));

        _phase = DrawPhase.Layout;
        root.LayoutAsRoot(available, this, _app);

        _phase = DrawPhase.Prepaint;
        root.PrepaintInternal(this, _app);

        // Hover state for this frame's paint comes from the new hitboxes.
        _nextFrame.ComputeHitTest(MousePosition);

        _phase = DrawPhase.Paint;
        PushDispatchNode(null, null); // the window's root node: the dispatch path when nothing is focused
        root.PaintInternal(this, _app);
        PopDispatchNode();
        _phase = DrawPhase.None;

        _nextFrame.Scene.Finish();
        ResolveFocusPath(_nextFrame);
        (_renderedFrame, _nextFrame) = (_nextFrame, _renderedFrame);
        _renderedViews.Clear();
        _renderedViews.UnionWith(_renderedFrame.RenderedViews);
        _app.TextSystemCore.FinishFrame();
        UpdateCursorStyle();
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

    public LayoutId RequestLayout(in Style style, ReadOnlySpan<LayoutId> children) => LayoutEngine.RequestLayout(style, RemSize, children);

    public LayoutId RequestMeasuredLayout(in Style style, IMeasurable measurable) => LayoutEngine.RequestMeasuredLayout(style, RemSize, measurable);

    /// <summary>The element's bounds in window coordinates, including any element offset (e.g. scrolling).</summary>
    public Bounds<Pixels> LayoutBounds(LayoutId id)
    {
        Bounds<Pixels> bounds = LayoutEngine.LayoutBounds(id);
        return bounds with { Origin = bounds.Origin + ElementOffset };
    }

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
    public TextStyle TextStyle()
    {
        TextStyle style = Gpui.TextStyle.Default;
        foreach (TextStyleRefinement refinement in _textStyleStack)
        {
            style = style.Refined(refinement);
        }
        return style;
    }

    public void WithTextStyle(TextStyleRefinement? refinement, Action body)
    {
        if (refinement is null || refinement.IsEmpty)
        {
            body();
            return;
        }
        _textStyleStack.Add(refinement);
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
    public Hitbox InsertHitbox(Bounds<Pixels> bounds, HitboxBehavior behavior)
    {
        AssertPhase(DrawPhase.Prepaint, nameof(InsertHitbox));
        ContentMask<Pixels> mask = ContentMask;
        var hitbox = new Hitbox(new HitboxId(_nextHitboxId++), bounds.Intersect(mask.Bounds), mask, behavior);
        _nextFrame.Hitboxes.Add(hitbox);
        return hitbox;
    }

    internal bool IsHitboxHovered(HitboxId id) => CurrentFrameForQueries.HitTest.Hovered(id);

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
        float left = MathF.Round(bounds.Left.Value * s);
        float top = MathF.Round(bounds.Top.Value * s);
        float right = MathF.Round(bounds.Right.Value * s);
        float bottom = MathF.Round(bounds.Bottom.Value * s);
        return new Bounds<ScaledPixels>(new(new(left), new(top)), new(new(right - left), new(bottom - top)));
    }

    private ContentMask<ScaledPixels> ScaledContentMask() => new(SnapBounds(ContentMask.Bounds));

    private Edges<ScaledPixels> SnapBorderWidths(Edges<Pixels> widths)
    {
        float s = ScaleFactor;
        static float Snap(float v) => v <= 0 ? 0 : MathF.Max(1, MathF.Round(v));
        return new(new(Snap(widths.Top.Value * s)), new(Snap(widths.Right.Value * s)), new(Snap(widths.Bottom.Value * s)), new(Snap(widths.Left.Value * s)));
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
            Background = quad.Background.Opacity(opacity),
            BorderColor = quad.BorderColor.Opacity(opacity),
            CornerRadii = quad.CornerRadii.Scale(ScaleFactor).ClampRadiiForQuadSize(bounds.Size),
            BorderWidths = SnapBorderWidths(quad.BorderWidths),
        };
        bool hasBackground = !scaled.Background.IsTransparent;
        bool hasBorder = !scaled.BorderColor.IsTransparent && scaled.BorderWidths != default;
        if (hasBackground || hasBorder)
        {
            Scene.Insert(scaled);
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
            Scene.Insert(new Shadow
            {
                BlurRadius = blur,
                Bounds = shape.Dilate(blur * 3f),
                ContentMask = mask,
                Color = shadow.Color.Opacity(opacity),
                ShapeBounds = shape,
                ShapeCornerRadii = cornerRadii.Scale(s),
                Inset = false,
            });
        }
    }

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
            Pixels spread = shadow.SpreadRadius;
            var holeRadii = new Corners<Pixels>(
                Pixels.Max(cornerRadii.TopLeft - spread, 0), Pixels.Max(cornerRadii.TopRight - spread, 0),
                Pixels.Max(cornerRadii.BottomRight - spread, 0), Pixels.Max(cornerRadii.BottomLeft - spread, 0));
            Scene.Insert(new Shadow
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
        float s = ScaleFactor;
        float height = style.Wavy ? style.Thickness.Value * 3f : style.Thickness.Value;
        var bounds = new Bounds<Pixels>(origin, new Size<Pixels>(width, height));
        Scene.Insert(new Underline
        {
            Bounds = bounds.Scale(s),
            ContentMask = ScaledContentMask(),
            Color = (style.Color ?? Hsla.Black).Opacity(ElementOpacity),
            Thickness = style.Thickness.Scale(s),
            WaveThickness = style.Thickness.Scale(s),
            Wavy = style.Wavy,
        });
    }

    /// <summary>Paints a glyph whose baseline origin is <paramref name="origin"/>.</summary>
    public void PaintGlyph(Point<Pixels> origin, FontId fontId, GlyphId glyphId, Pixels fontSize, Hsla color)
    {
        float s = ScaleFactor;
        float gx = origin.X.Value * s;
        float gy = origin.Y.Value * s;
        float qx = RoundHalfTowardZero(gx * TextSystem.SubpixelVariantsX) / TextSystem.SubpixelVariantsX;
        float qy = RoundHalfTowardZero(gy * TextSystem.SubpixelVariantsY) / TextSystem.SubpixelVariantsY;
        byte variantX = (byte)((qx - MathF.Truncate(qx)) * TextSystem.SubpixelVariantsX);
        byte variantY = (byte)((qy - MathF.Truncate(qy)) * TextSystem.SubpixelVariantsY);
        var glyph = new RenderGlyphParams(fontId, glyphId, fontSize, variantX, variantY, s, IsEmoji: false);
        IPlatformTextSystem text = _app.TextSystemCore.Platform;
        Bounds<DevicePixels> rasterBounds = text.GlyphRasterBounds(glyph);
        if (rasterBounds.Size.Width.Value <= 0 || rasterBounds.Size.Height.Value <= 0)
        {
            return;
        }
        AtlasTile? tile = PlatformWindow.SpriteAtlas.GetOrInsertWith(AtlasKey.ForGlyph(glyph), key => text.RasterizeGlyph(key.Glyph, text.GlyphRasterBounds(key.Glyph)));
        if (tile is not { } t)
        {
            return;
        }
        var bounds = new Bounds<ScaledPixels>(
            new(new(MathF.Truncate(qx) + rasterBounds.Origin.X.Value), new(MathF.Truncate(qy) + rasterBounds.Origin.Y.Value)),
            new(new(t.Bounds.Size.Width.Value), new(t.Bounds.Size.Height.Value)));
        Scene.Insert(new MonochromeSprite
        {
            Tile = t,
            Bounds = bounds,
            ContentMask = ScaledContentMask(),
            Color = color.Opacity(ElementOpacity),
            Transformation = TransformationMatrix.Unit,
        });
    }

    /// <summary>Paints a color (emoji) glyph whose baseline origin is <paramref name="origin"/>.</summary>
    public void PaintEmoji(Point<Pixels> origin, FontId fontId, GlyphId glyphId, Pixels fontSize)
    {
        float s = ScaleFactor;
        float gx = RoundHalfTowardZero(origin.X.Value * s);
        float gy = RoundHalfTowardZero(origin.Y.Value * s);
        var glyph = new RenderGlyphParams(fontId, glyphId, fontSize, 0, 0, s, IsEmoji: true);
        IPlatformTextSystem text = _app.TextSystemCore.Platform;
        Bounds<DevicePixels> rasterBounds = text.GlyphRasterBounds(glyph);
        AtlasTile? tile = PlatformWindow.SpriteAtlas.GetOrInsertWith(AtlasKey.ForGlyph(glyph), key => text.RasterizeGlyph(key.Glyph, text.GlyphRasterBounds(key.Glyph)));
        if (tile is not { } t)
        {
            return;
        }
        Scene.Insert(new PolychromeSprite
        {
            Tile = t,
            Opacity = ElementOpacity,
            Bounds = new(new(new(gx + rasterBounds.Origin.X.Value), new(gy + rasterBounds.Origin.Y.Value)), new(new(t.Bounds.Size.Width.Value), new(t.Bounds.Size.Height.Value))),
            ContentMask = ScaledContentMask(),
        });
    }

    /// <summary>Fills a path built with <see cref="PathBuilder"/>.</summary>
    public void PaintPath(PathBuilder path, Background color)
    {
        float s = ScaleFactor;
        using var vertices = new SpanOwner<System.Numerics.Vector2>(path.Vertices.Count);
        Span<System.Numerics.Vector2> scaled = vertices.Span;
        ReadOnlySpan<System.Numerics.Vector2> source = path.Vertices.AsReadOnlySpan();
        for (int i = 0; i < source.Length; i++)
        {
            scaled[i] = source[i] * s;
        }
        Scene.InsertPath(scaled, path.ContourEnds.AsReadOnlySpan(), color.Opacity(ElementOpacity), path.FillRule, ScaledContentMask());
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
