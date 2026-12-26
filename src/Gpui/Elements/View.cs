namespace Gpui;

/// <summary>
/// A renderable that takes part in GPUI's reactive graph (Rust's <c>View</c> trait): a component with
/// props, rendered once per frame like <see cref="IRenderOnce"/>, that can also have an identity.
/// When <see cref="EntityId"/> is set, that entity is the view's identity: the view gets its own element
/// id space (<see cref="ElementId"/> of the entity, so <see cref="Window.UseState{TState}"/> and element
/// ids inside it never collide across siblings keyed on different entities), and notifying the entity
/// re-renders the view. With no id it behaves like a stateless component, isolated by its type name.
/// </summary>
/// <remarks>
/// Two views keyed on the same entity must not be rendered as siblings: their element state would
/// collide. Nesting is fine, the id is scoped by the parent path.
/// </remarks>
public interface IView : IIntoElement
{
    /// <summary>The entity that identifies this view, if any (typically the backing entity of its props).</summary>
    EntityId? EntityId { get; }

    /// <summary>Renders the view's element tree.</summary>
    IIntoElement Render(Window window, App cx);

    Element IIntoElement.IntoElement() => new ViewComponent(this);
}

/// <summary>
/// The element for an <see cref="IView"/> (GPUI's <c>ViewElement</c> for views that aren't
/// <c>Entity&lt;T: Render&gt;</c>): with an entity id it is a reactive boundary recorded as a rendered
/// view of that entity, otherwise a component isolated under its type name.
/// </summary>
internal sealed class ViewComponent(IView view) : Element
{
    private readonly EntityId? _entityId = view.EntityId;
    private Element? _child;

    public override ElementId? Id => _entityId is { } id ? ElementId.ForView(id) : (ElementId?)null;

    private ElementId TypeId => view.GetType().FullName ?? view.GetType().Name;

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        if (_entityId is { } entity)
        {
            window.RecordRenderedView(entity);
            window.PushRenderingView(entity);
            try
            {
                _child = view.Render(window, cx).IntoElement();
                return _child.RequestLayoutInternal(window, cx);
            }
            finally
            {
                window.PopRenderingView();
            }
        }
        LayoutId layoutId = default;
        window.WithId(TypeId, () =>
        {
            _child = view.Render(window, cx).IntoElement();
            layoutId = _child.RequestLayoutInternal(window, cx);
        });
        return layoutId;
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        if (_entityId is { } entity)
        {
            window.PushRenderingView(entity);
            try
            {
                _child!.PrepaintInternal(window, cx);
            }
            finally
            {
                window.PopRenderingView();
            }
            return;
        }
        window.WithId(TypeId, () => _child!.PrepaintInternal(window, cx));
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        if (_entityId is { } entity)
        {
            window.PushRenderingView(entity);
            try
            {
                _child!.PaintInternal(window, cx);
            }
            finally
            {
                window.PopRenderingView();
            }
            return;
        }
        window.WithId(TypeId, () => _child!.PaintInternal(window, cx));
    }
}
