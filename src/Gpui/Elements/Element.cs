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

    /// <summary>The element's id among its siblings, if it has state worth keeping.</summary>
    public virtual ElementId? Id => null;

    public Element IntoElement() => this;

    protected abstract LayoutId RequestLayout(GlobalElementId? id, Window window, App cx);

    protected abstract void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx);

    protected abstract void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx);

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
        ElementId? id = Id;
        if (id is { } elementId)
        {
            window.PushElementId(elementId);
        }
        try
        {
            Prepaint(_globalId, bounds, window, cx);
            _bounds = bounds;
        }
        finally
        {
            if (id is not null)
            {
                window.PopElementId();
            }
        }
        _phase = ElementPhase.Prepainted;
    }

    private Bounds<Pixels> _bounds;

    /// <summary>Clears per-frame state so a pooled element can be reused. Overrides call base.</summary>
    protected virtual void Reset()
    {
        _phase = ElementPhase.Start;
        _layoutId = default;
        _globalId = null;
        _bounds = default;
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
        return window.LayoutEngine.LayoutBounds(layoutId).Size;
    }

    /// <summary>Prepaints with this element's layout origin moved to <paramref name="origin"/>.</summary>
    public void PrepaintAt(Point<Pixels> origin, Window window, App cx)
    {
        Bounds<Pixels> layoutBounds = window.LayoutEngine.LayoutBounds(_layoutId);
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

    public Element IntoElement() => new ViewElement(this);

    private sealed class ViewRenderer<TView> : IViewRenderer where TView : class, IRender<TView>
    {
        public static readonly ViewRenderer<TView> Instance = new();

        public IIntoElement Render(AnyEntity entity, Window window, App app) =>
            app.UpdateEntity(entity.Downcast<TView>(), (view, cx) => view.Render(window, cx));
    }
}

/// <summary>Renders a view's element tree during layout and records that the window shows it.</summary>
internal sealed class ViewElement(AnyView view) : Element
{
    private Element? _child;

    public override ElementId? Id => ElementId.ForView(view.Entity.Id);

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        window.RecordRenderedView(view.Entity.Id);
        _child = window.WithRenderingView(view.Entity.Id, () => view.Renderer.Render(view.Entity, window, cx).IntoElement());
        return _child.RequestLayoutInternal(window, cx);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) => _child!.PrepaintInternal(window, cx);

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) => _child!.PaintInternal(window, cx);
}

public static class ViewExtensions
{
    /// <summary>Uses a view entity as a child element.</summary>
    public static AnyView AsView<TView>(this Entity<TView> view) where TView : class, IRender<TView> => AnyView.From(view);
}
