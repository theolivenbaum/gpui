namespace Gpui;

/// <summary>
/// Where an element was constructed in source code (Rust's <c>&amp;'static panic::Location</c>, captured with
/// <c>#[track_caller]</c>; here with <c>[CallerFilePath]</c>/<c>[CallerLineNumber]</c>), used by the inspector to
/// tell elements apart and to navigate to their code.
/// </summary>
public readonly record struct SourceLocation(string File, int Line)
{
    public override string ToString() => $"{File}:{Line}";
}

/// <summary>
/// <see cref="GlobalElementId"/> of the nearest ancestor with an id (or the element itself), qualified by the
/// source location of the element's construction (GPUI's <c>InspectorElementPath</c>).
/// </summary>
public sealed record InspectorElementPath(GlobalElementId GlobalId, SourceLocation SourceLocation);

/// <summary>
/// A unique identifier for an element that can be inspected (GPUI's <c>InspectorElementId</c>): its path plus an
/// instance number that disambiguates elements with the same path (siblings built by the same line).
/// </summary>
public sealed record InspectorElementId(InspectorElementPath Path, int InstanceId)
{
    public override string ToString() => $"{Path.SourceLocation} #{InstanceId}";
}

/// <summary>Reads and replaces an inspector state of type <typeparamref name="TState"/> (null when there is none yet).</summary>
public delegate TResult InspectorStateUpdate<TState, TResult>(ref TState? state, Window window) where TState : class;

/// <summary>Renders one kind of inspector state of the selected element (built by a factory registered with <see cref="App.RegisterInspectorElement{T}"/>).</summary>
public delegate IIntoElement InspectorElementRenderer<in T>(InspectorElementId id, T state, Window window, App cx);

/// <summary>
/// The inspector of a window (GPUI's <c>Inspector</c>): which element is hovered or selected, whether it is
/// picking, and the inspector states elements keep for the selected element (e.g. <see cref="DivInspectorState"/>).
/// Opened with <see cref="Window.ToggleInspector"/>; rendered at the right edge of the window by the renderer set
/// with <see cref="App.SetInspectorRenderer"/>.
/// </summary>
public sealed class Inspector : IRender<Inspector>
{
    private InspectedElement? _activeElement;
    private readonly Dictionary<Type, Func<InspectorElementId, object, Window, App, IIntoElement>> _renderers = [];

    internal Inspector()
    {
    }

    /// <summary>How many hit hitboxes picking skips (scrolled with the wheel), or null when not picking.</summary>
    internal float? PickDepth { get; set; } = 0;

    /// <summary>The hovered (while picking) or selected element.</summary>
    public InspectorElementId? ActiveElementId => _activeElement?.Id;

    /// <summary>Starts element picking: the element under the mouse is highlighted and a click selects it.</summary>
    public void StartPicking() => PickDepth = 0;

    /// <summary>Whether the inspector is picking an element (mouse input goes to the inspector, not the app).</summary>
    public bool IsPicking => PickDepth is not null;

    internal void Select(InspectorElementId id, Window window)
    {
        SetActiveElementId(id, window);
        PickDepth = null;
    }

    internal void Hover(InspectorElementId id, Window window)
    {
        if (IsPicking && SetActiveElementId(id, window))
        {
            PickDepth = 0;
        }
    }

    internal bool SetActiveElementId(InspectorElementId id, Window window)
    {
        bool changed = id != ActiveElementId;
        if (changed)
        {
            _activeElement = new InspectedElement(id);
            window.Refresh();
        }
        return changed;
    }

    internal TResult WithActiveElementState<TState, TResult>(Window window, InspectorStateUpdate<TState, TResult> update) where TState : class
    {
        TState? state = null;
        if (_activeElement is not { } active)
        {
            return update(ref state, window);
        }
        if (active.States.Remove(typeof(TState), out object? stored))
        {
            state = (TState)stored;
        }
        TResult result = update(ref state, window);
        if (state is not null)
        {
            active.States[typeof(TState)] = state;
        }
        return result;
    }

    /// <summary>The inspector state of type <typeparamref name="TState"/> the selected element recorded, if any.</summary>
    public TState? ActiveElementState<TState>() where TState : class =>
        _activeElement is { } active && active.States.TryGetValue(typeof(TState), out object? state) ? (TState)state : null;

    /// <summary>
    /// Renders every inspector state of the active element that has a renderer registered with
    /// <see cref="App.RegisterInspectorElement{T}"/> (GPUI's <c>render_inspector_states</c>).
    /// </summary>
    public List<IIntoElement> RenderInspectorStates(Window window, Context<Inspector> cx)
    {
        var elements = new List<IIntoElement>();
        if (_activeElement is not { } active)
        {
            return elements;
        }
        foreach ((Type type, object state) in active.States)
        {
            if (!_renderers.TryGetValue(type, out var renderer))
            {
                if (cx.App.InspectorElementFactory(type) is not { } factory)
                {
                    continue;
                }
                renderer = factory(window, cx.App);
                _renderers[type] = renderer;
            }
            elements.Add(renderer(active.Id, state, window, cx.App));
        }
        return elements;
    }

    public IIntoElement Render(Window window, Context<Inspector> cx) =>
        cx.App.InspectorRenderer is { } renderer ? renderer(this, window, cx) : new Empty();

    private sealed class InspectedElement(InspectorElementId id)
    {
        public InspectorElementId Id { get; } = id;

        public Dictionary<Type, object> States { get; } = [];
    }
}

/// <summary>
/// The interactivity state a <see cref="Div"/> shows in the inspector and lets it edit (GPUI's
/// <c>DivInspectorState</c>): its base style (edits apply from the next frame drawn), its bounds and the size of
/// its children.
/// </summary>
public sealed class DivInspectorState
{
    /// <summary>The inspected element's base style, used both for inspecting and modifying it.</summary>
    public required StyleRefinement BaseStyle { get; init; }

    /// <summary>The element's bounds.</summary>
    public Bounds<Pixels> Bounds { get; set; }

    /// <summary>The size of the element's children, or its own size if it has none.</summary>
    public Size<Pixels> ContentSize { get; set; }
}

public sealed partial class App
{
    private readonly Dictionary<Type, Func<Window, App, Func<InspectorElementId, object, Window, App, IIntoElement>>> _inspectorElementFactories = [];

    /// <summary>Renders the inspector panel (set with <see cref="SetInspectorRenderer"/>).</summary>
    internal Func<Inspector, Window, Context<Inspector>, IIntoElement>? InspectorRenderer { get; private set; }

    /// <summary>Sets the renderer of the inspector panel (GPUI's <c>set_inspector_renderer</c>); without one it renders nothing.</summary>
    public void SetInspectorRenderer(Func<Inspector, Window, Context<Inspector>, IIntoElement> renderer) => InspectorRenderer = renderer;

    /// <summary>
    /// Registers how to render an inspector state of type <typeparamref name="T"/> (GPUI's
    /// <c>register_inspector_element</c>): <paramref name="factory"/> runs once per inspector to build the renderer.
    /// </summary>
    public void RegisterInspectorElement<T>(Func<Window, App, InspectorElementRenderer<T>> factory) =>
        _inspectorElementFactories[typeof(T)] = (window, app) =>
        {
            InspectorElementRenderer<T> renderer = factory(window, app);
            return (id, state, w, a) => renderer(id, (T)state, w, a);
        };

    internal Func<Window, App, Func<InspectorElementId, object, Window, App, IIntoElement>>? InspectorElementFactory(Type type) =>
        _inspectorElementFactories.GetValueOrDefault(type);
}
