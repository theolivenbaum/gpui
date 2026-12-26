using Gpui.Util.Collections;

namespace Gpui;

public enum ElementIdKind : byte
{
    Name,
    Integer,
    NamedInteger,
    View,
    Focus,
}

/// <summary>
/// Identifies an element among its siblings so state (hover, scroll, focus) persists across frames.
/// Converts implicitly from strings and integers.
/// </summary>
public readonly record struct ElementId(ElementIdKind Kind, string? Name, ulong Value)
{
    public static implicit operator ElementId(string name) => new(ElementIdKind.Name, name, 0);

    public static implicit operator ElementId(int value) => new(ElementIdKind.Integer, null, (ulong)value);

    public static implicit operator ElementId(ulong value) => new(ElementIdKind.Integer, null, value);

    public static ElementId Named(string name, ulong index) => new(ElementIdKind.NamedInteger, name, index);

    internal static ElementId ForView(EntityId id) => new(ElementIdKind.View, null, id.Value);

    internal ulong Hash()
    {
        FxHasher hasher = default;
        hasher.Add((uint)Kind);
        if (Name is not null)
        {
            hasher.Add(Name);
        }
        hasher.Add(Value);
        return hasher.Finish();
    }

    public override string ToString() => Kind switch
    {
        ElementIdKind.Name => Name!,
        ElementIdKind.Integer => Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ElementIdKind.NamedInteger => $"{Name}-{Value}",
        ElementIdKind.View => $"view-{Value}",
        ElementIdKind.Focus => $"focus-{Value}",
    };
}

/// <summary>The path of element ids from the window root, hashed. Keys element state across frames.</summary>
public readonly record struct GlobalElementId(ulong Value);

/// <summary>Anything that can become an element: elements themselves, strings, components.</summary>
public interface IIntoElement
{
    Element IntoElement();
}

/// <summary>A view: an entity that renders an element tree from its state.</summary>
public interface IRender<TSelf> where TSelf : class, IRender<TSelf>
{
    IIntoElement Render(Window window, Context<TSelf> cx);
}

/// <summary>A component: a value that renders once into elements (Rust's <c>RenderOnce</c>).</summary>
public interface IRenderOnce : IIntoElement
{
    IIntoElement Render(Window window, App cx);

    Element IIntoElement.IntoElement() => new Component(this);
}

internal enum ElementPhase : byte
{
    Start,
    RequestedLayout,
    Prepainted,
    Painted,
}

/// <summary>
/// The base of all elements. Elements are created fresh every frame by <c>Render</c>, so they
/// keep per-frame state (layout ids, child layouts) in fields, and cross-frame state in
/// <see cref="Window.WithElementState{TState, TResult}"/>.
/// </summary>
/// <remarks>
/// Lifecycle per frame: <see cref="RequestLayout"/> (build the layout tree), then
/// <see cref="Prepaint"/> (bounds known: insert hitboxes, position children), then
/// <see cref="Paint"/> (emit scene primitives and register event listeners).
/// </remarks>
public abstract class Element : IIntoElement
{
    private ElementPhase _phase;
    private LayoutId _layoutId;
    private GlobalElementId? _globalId;
    private InspectorElementId? _inspectorId;

    /// <summary>The element's id among its siblings, if it has state worth keeping.</summary>
    public virtual ElementId? Id => null;

    /// <summary>
    /// Where this element was constructed, to tell elements apart in the inspector and navigate to their code
    /// (GPUI's <c>Element::source_location</c>). Elements built with caller information (e.g. <c>Div()</c>) report it.
    /// </summary>
    public virtual SourceLocation? SourceLocation => null;

    /// <summary>This frame's inspector id, while the window's inspector is open and the element has a <see cref="SourceLocation"/>.</summary>
    protected InspectorElementId? InspectorId => _inspectorId;

    public Element IntoElement() => this;

    protected abstract LayoutId RequestLayout(GlobalElementId? id, Window window, App cx);

    protected abstract void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx);

    protected abstract void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx);

    /// <summary>
    /// The element's accessible role, or null to leave it out of the accessibility tree (its
    /// descendants' nodes then attach to the nearest ancestor that has one). Only elements with an
    /// <see cref="Id"/> get a node. Port of <c>Element::a11y_role</c>.
    /// </summary>
    public virtual Role? A11yRole => null;

    /// <summary>
    /// Fills in the element's accessibility node (label, states, actions). Called during prepaint,
    /// before <see cref="Prepaint"/>, only when <see cref="A11yRole"/> is set and the tree is being
    /// built. Port of <c>Element::write_a11y_info</c>.
    /// </summary>
    protected internal virtual void WriteA11yInfo(A11yNode node, Window window)
    {
    }

    /// <summary>
    /// Adds nodes no element backs (e.g. the runs of a custom text field) under this element's node,
    /// after <see cref="Prepaint"/>. Port of <c>Element::a11y_synthetic_children</c>.
    /// </summary>
    protected internal virtual void A11ySyntheticChildren(A11ySubtreeBuilder builder)
    {
    }

    /// <summary>The layout id from this frame's <see cref="RequestLayout"/>.</summary>
    public LayoutId LayoutId => _phase >= ElementPhase.RequestedLayout ? _layoutId : throw new InvalidOperationException("Layout was not requested.");

    public LayoutId RequestLayoutInternal(Window window, App cx)
    {
        if (_phase != ElementPhase.Start)
        {
            throw new InvalidOperationException($"{GetType().Name}: layout requested twice in one frame.");
        }
        ElementId? id = Id;
        if (id is { } elementId)
        {
            window.PushElementId(elementId);
        }
        try
        {
            _globalId = id is null ? null : window.CurrentGlobalId;
            _inspectorId = window.IsInspectorOpen && SourceLocation is { } source
                ? window.BuildInspectorElementId(new InspectorElementPath(window.CurrentGlobalId, source))
                : null;
            _layoutId = RequestLayout(_globalId, window, cx);
        }
        finally
        {
            if (id is not null)
            {
                window.PopElementId();
            }
        }
        _phase = ElementPhase.RequestedLayout;
        return _layoutId;
    }

    public void PrepaintInternal(Window window, App cx)
    {
        if (_phase != ElementPhase.RequestedLayout)
        {
            throw new InvalidOperationException($"{GetType().Name}: prepaint before layout.");
        }
        Bounds<Pixels> bounds = window.LayoutBounds(_layoutId);
        // Port-only: a sticky div moves itself and its subtree (hitboxes included) by its sticky offset.
        bool pushedSticky = IsStickyPositioned && window.PushElementOffset(StickyOffset(bounds, window));
        if (pushedSticky)
        {
            bounds = window.LayoutBounds(_layoutId);
        }
        ElementId? id = Id;
        if (id is { } elementId)
        {
            window.PushElementId(elementId);
        }
        bool pushedA11y = false;
        try
        {
            if (window.A11yActiveThisFrame && _globalId is { } globalId && A11yRole is { } role && role != Role.GenericContainer
                && window.A11yPushNode(globalId, role, bounds) is { } node)
            {
                pushedA11y = true;
                node.CreatorView = window.CurrentView;
                node.CreatorElementId = id;
                node.CreatorSourceLocation = SourceLocation;
                WriteA11yInfo(node, window);
            }
            Prepaint(_globalId, bounds, window, cx);
            _bounds = bounds;
            if (pushedA11y)
            {
                A11ySyntheticChildren(window.A11ySubtree(_globalId!.Value));
            }
        }
        finally
        {
            if (pushedA11y)
            {
                window.A11yPopNode();
            }
            if (id is not null)
            {
                window.PopElementId();
            }
            if (pushedSticky)
            {
                window.PopElementOffset();
            }
        }
        _phase = ElementPhase.Prepainted;
    }

    private Bounds<Pixels> _bounds;

    /// <summary>Port-only: set during request layout by elements with <c>position: sticky</c> (<see cref="Div"/>).</summary>
    private protected bool IsStickyPositioned;

    /// <summary>Port-only: the offset a sticky element moves by, given its in-flow bounds.</summary>
    private protected virtual Point<Pixels> StickyOffset(Bounds<Pixels> bounds, Window window) => default;

    /// <summary>Port-only: whether this element is <c>position: sticky</c> this frame (painted after its in-flow siblings).</summary>
    internal bool IsSticky => IsStickyPositioned;

    /// <summary>Clears per-frame state so a pooled element can be reused. Overrides call base.</summary>
    protected virtual void Reset()
    {
        _phase = ElementPhase.Start;
        _layoutId = default;
        _globalId = null;
        _inspectorId = null;
        _bounds = default;
        IsStickyPositioned = false;
    }

    /// <summary>Resets the element and pushes it on its type's pool. Only pooled types override this.</summary>
    internal virtual void ReturnToPool()
    {
    }

    /// <summary>Bounds computed during prepaint (including any element offset).</summary>
    public Bounds<Pixels> Bounds => _bounds;

    public void PaintInternal(Window window, App cx)
    {
        if (_phase != ElementPhase.Prepainted)
        {
            throw new InvalidOperationException($"{GetType().Name}: paint before prepaint.");
        }
        ElementId? id = Id;
        if (id is { } elementId)
        {
            window.PushElementId(elementId);
        }
        try
        {
            Paint(_globalId, _bounds, window, cx);
        }
        finally
        {
            if (id is not null)
            {
                window.PopElementId();
            }
        }
        _phase = ElementPhase.Painted;
    }

    /// <summary>Lays out this element as the root of its own layout pass and returns its size.</summary>
    public Size<Pixels> LayoutAsRoot(SizeOf<AvailableSpace> availableSpace, Window window, App cx)
    {
        LayoutId layoutId = RequestLayoutInternal(window, cx);
        window.LayoutEngine.ComputeLayout(layoutId, availableSpace, window, cx);
        return window.LayoutEngine.LayoutBounds(layoutId, window.ScaleFactor).Size;
    }

    /// <summary>Prepaints with this element's layout origin moved to <paramref name="origin"/>.</summary>
    public void PrepaintAt(Point<Pixels> origin, Window window, App cx)
    {
        Bounds<Pixels> layoutBounds = window.LayoutEngine.LayoutBounds(_layoutId, window.ScaleFactor);
        window.WithElementOffset(origin - layoutBounds.Origin, () => PrepaintInternal(window, cx));
    }

    /// <summary>Lays out, prepaints and paints this element at <paramref name="origin"/> as an independent tree.</summary>
    public void Draw(Point<Pixels> origin, SizeOf<AvailableSpace> availableSpace, Window window, App cx)
    {
        LayoutAsRoot(availableSpace, window, cx);
        PrepaintAt(origin, window, cx);
        PaintInternal(window, cx);
    }
}

/// <summary>Wraps a <see cref="IRenderOnce"/> component, rendering it during layout.</summary>
internal sealed class Component(IRenderOnce component) : Element
{
    private Element? _child;

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        _child = component.Render(window, cx).IntoElement();
        return _child.RequestLayoutInternal(window, cx);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) => _child!.PrepaintInternal(window, cx);

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) => _child!.PaintInternal(window, cx);
}

/// <summary>An element that takes no space and paints nothing.</summary>
public sealed class Empty : Element
{
    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx) =>
        window.RequestLayout(Style.Default with { Display = Display.None }, []);

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
    }
}

internal interface IViewRenderer
{
    IIntoElement Render(AnyEntity entity, Window window, App app);
}

/// <summary>A type-erased view: an entity plus how to render it. Usable as an element.</summary>
public sealed class AnyView : IIntoElement
{
    internal AnyView(AnyEntity entity, IViewRenderer renderer)
    {
        Entity = entity;
        Renderer = renderer;
    }

    public AnyEntity Entity { get; }

    internal IViewRenderer Renderer { get; }

    public static AnyView From<TView>(Entity<TView> view) where TView : class, IRender<TView> =>
        new(view.ToAny(), ViewRenderer<TView>.Instance);

    public Element IntoElement() => ViewElement.Create(Entity, Renderer, null);

    /// <summary>
    /// Embeds this view laid out at <paramref name="style"/>, reusing the output of the previous
    /// frame unless the view was notified since it was rendered (or <see cref="Window.Refresh"/>
    /// was called, or its bounds, content mask, text style, rem size or scale changed). Caching
    /// needs a size from the style: the view is not measured from its contents.
    /// </summary>
    public Element Cached(StyleRefinement style) => ViewElement.Create(Entity, Renderer, style);

    internal sealed class ViewRenderer<TView> : IViewRenderer where TView : class, IRender<TView>
    {
        public static readonly ViewRenderer<TView> Instance = new();

        public IIntoElement Render(AnyEntity entity, Window window, App app) =>
            app.UpdateEntity(entity.Downcast<TView>(), (view, cx) => view.Render(window, cx));
    }
}

/// <summary>
/// Renders a view's element tree and records that the window shows it. A cached view (with a
/// style) is laid out from the style alone and renders in prepaint, or replays its previous output.
/// Port of GPUI's <c>ViewElement</c> (view.rs, window/replay.rs).
/// </summary>
internal sealed class ViewElement : Element
{
    private AnyEntity _entity;
    private IViewRenderer? _renderer;
    private StyleRefinement? _cachedStyle;
    private Element? _child;

    /// <summary>Rents a view element from the frame's arena (no allocation in steady state).</summary>
    public static ViewElement Create(AnyEntity entity, IViewRenderer renderer, StyleRefinement? cachedStyle)
    {
        ViewElement element = ElementArena.Rent<ViewElement>();
        element._entity = entity;
        element._renderer = renderer;
        element._cachedStyle = cachedStyle;
        return element;
    }

    public override ElementId? Id => ElementId.ForView(_entity.Id);

    protected override void Reset()
    {
        base.Reset();
        _entity = default;
        _renderer = null;
        _cachedStyle = null;
        _child = null;
    }

    internal override void ReturnToPool()
    {
        Reset();
        ElementArena.Pool<ViewElement>.Items.Push(this);
    }

    private Element RenderView(Window window, App cx) => _renderer!.Render(_entity, window, cx).IntoElement();

    // Each phase is timed for the profiler (GPUI's `begin_view`/`end_view` around the view phases).
    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        WindowProfiler profiler = window.Profiler;
        TimeSpan start = profiler.BeginView();
        try
        {
            return RequestLayoutView(window, cx);
        }
        finally
        {
            profiler.EndView(start, _entity.EntityType.Name, ViewPhase.RequestLayout);
        }
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        WindowProfiler profiler = window.Profiler;
        TimeSpan start = profiler.BeginView();
        try
        {
            PrepaintView(id, bounds, window, cx);
        }
        finally
        {
            profiler.EndView(start, _entity.EntityType.Name, ViewPhase.Prepaint);
        }
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        WindowProfiler profiler = window.Profiler;
        TimeSpan start = profiler.BeginView();
        try
        {
            PaintView(id, window, cx);
        }
        finally
        {
            profiler.EndView(start, _entity.EntityType.Name, ViewPhase.Paint);
        }
    }

    private LayoutId RequestLayoutView(Window window, App cx)
    {
        EntityId entity = _entity.Id;
        window.RecordRenderedView(entity);
        if (_cachedStyle is not null)
        {
            _child = null;
            Style style = Style.Default;
            style.Refine(_cachedStyle);
            return window.RequestLayout(style, []);
        }
        window.PushRenderingView(entity);
        try
        {
            _child = RenderView(window, cx);
        }
        finally
        {
            window.PopRenderingView();
        }
        return _child.RequestLayoutInternal(window, cx);
    }

    private void PrepaintView(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        EntityId entity = _entity.Id;
        window.PushRenderingView(entity);
        try
        {
            if (_cachedStyle is null)
            {
                _child!.PrepaintInternal(window, cx);
                return;
            }
            GlobalElementId globalId = id!.Value;
            var key = new ViewCacheKey(bounds, window.ContentMask, window.TextStyle(), window.RemSize, window.ScaleFactor, window.PaintTransform);
            CachedViewState? state = window.GetElementState<CachedViewState>(globalId);
            ulong previousDraw = window.DrawGeneration - 1;
            if (state is not null
                && state.PrepaintDraw == previousDraw
                && state.PaintDraw == previousDraw
                && state.Key == key
                && !window.IsViewDirty(entity)
                && !window.IsRefreshing
                && window.OuterGroupsMatch(state.PaintStart.GroupBindings, state.PaintEnd.GroupBindings, state.GroupDepth))
            {
                PrepaintIndex reuseStart = window.CurrentPrepaintIndex();
                window.LayoutEngine.KeepScopes(state.LayoutScopes);
                window.ReusePrepaint(state.PrepaintStart, state.PrepaintEnd);
                state.PrepaintStart = reuseStart;
                state.PrepaintEnd = window.CurrentPrepaintIndex();
                state.PrepaintDraw = window.DrawGeneration;
                window.SetElementState(globalId, state);
                return;
            }

            state ??= new CachedViewState();
            // The state is stored first, so it isn't inside the range the view records.
            window.SetElementState(globalId, state);
            PrepaintIndex start = window.CurrentPrepaintIndex();
            List<ulong> touched = window.LayoutEngine.TouchedScopes;
            int scopesStart = touched.Count;
            Element child;
            window.ShiftLayoutScopeDepth(1);
            try
            {
                child = RenderView(window, cx);
                child.LayoutAsRoot(new SizeOf<AvailableSpace>(AvailableSpace.Definite(bounds.Size.Width), AvailableSpace.Definite(bounds.Size.Height)), window, cx);
                // The bounds include the current element offset, which prepaint applies again.
                child.PrepaintAt(bounds.Origin - window.ElementOffset, window, cx);
            }
            finally
            {
                window.ShiftLayoutScopeDepth(-1);
            }
            state.LayoutScopes.Clear();
            for (int i = scopesStart; i < touched.Count; i++)
            {
                state.LayoutScopes.Add(touched[i]);
            }
            _child = child;
            state.Key = key;
            state.GroupDepth = window.PrepaintGroupDepth;
            state.PrepaintStart = start;
            state.PrepaintEnd = window.CurrentPrepaintIndex();
            state.PrepaintDraw = window.DrawGeneration;
        }
        finally
        {
            window.PopRenderingView();
        }
    }

    private void PaintView(GlobalElementId? id, Window window, App cx)
    {
        window.PushRenderingView(_entity.Id);
        try
        {
            if (_cachedStyle is null)
            {
                _child!.PaintInternal(window, cx);
                return;
            }
            GlobalElementId globalId = id!.Value;
            CachedViewState state = window.GetElementState<CachedViewState>(globalId)!;
            // Stored again during paint so a cached ancestor replaying its paint finds this view's
            // state in its range and moves the recorded indices along with it.
            window.SetElementState(globalId, state);
            PaintIndex start = window.CurrentPaintIndex();
            if (_child is { } child)
            {
                if (state.PaintDraw == window.DrawGeneration)
                {
                    // Another element with this global id (the same view shown twice without ids
                    // telling them apart) painted earlier in this frame. GPUI records both into one
                    // shared frame record and flattens that record again here, so the earlier
                    // occurrence's output is painted a second time; reproduce that.
                    window.RepaintCurrentFrameRange(state.PaintStart, state.PaintEnd);
                }
                child.PaintInternal(window, cx);
                state.PaintOpacity = window.ElementOpacity;
            }
            else
            {
                bool groupHoverChanged = window.ReusePaint(state.PaintStart, state.PaintEnd, state.GroupDepth);
                state.GroupDepth = window.PaintGroupDepth;
                if (groupHoverChanged || state.PaintOpacity != window.ElementOpacity)
                {
                    // The replayed output was painted at another inherited opacity, or with an outer
                    // group hovered differently: draw it again next frame (GPUI requests an
                    // animation frame here).
                    window.MarkViewNotified(_entity.Id);
                }
            }
            state.PaintStart = start;
            state.PaintEnd = window.CurrentPaintIndex();
            state.PaintDraw = window.DrawGeneration;
        }
        finally
        {
            window.PopRenderingView();
        }
    }
}

public static class ViewExtensions
{
    /// <summary>Uses a view entity as a child element.</summary>
    public static AnyView AsView<TView>(this Entity<TView> view) where TView : class, IRender<TView> => AnyView.From(view);

    /// <summary>
    /// Uses a view entity as a cached child element laid out at <paramref name="style"/> (GPUI's
    /// <c>Entity::cached</c>): its output is reused until it's notified. See <see cref="AnyView.Cached"/>.
    /// </summary>
    public static Element Cached<TView>(this Entity<TView> view, StyleRefinement style) where TView : class, IRender<TView> =>
        ViewElement.Create(view.ToAny(), AnyView.ViewRenderer<TView>.Instance, style);
}
