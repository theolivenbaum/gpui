namespace Gpui;

/// <summary>Listeners for mouse events outside the div, plus small fluent helpers.</summary>
public partial class Div
{
    private List<Action<MouseDownEvent, Window, App>>? _mouseDownOutListeners;
    private List<(MouseButton Button, Action<MouseUpEvent, Window, App> Handler)>? _mouseUpOutListeners;

    private bool? _tabStop;

    private void ResetOutsideListeners()
    {
        _tabStop = null;
        _mouseDownOutListeners = null;
        _mouseUpOutListeners = null;
    }

    private bool HasOutsideListeners => _mouseDownOutListeners is not null || _mouseUpOutListeners is not null;

    /// <summary>
    /// Called (in the capture phase) when any mouse button goes down outside this element's bounds.
    /// Port of <c>on_mouse_down_out</c>; use it to dismiss popovers.
    /// </summary>
    public Div OnMouseDownOut(Action<MouseDownEvent, Window, App> handler)
    {
        (_mouseDownOutListeners ??= []).Add(handler);
        return this;
    }

    /// <summary>Called (in the capture phase) when <paramref name="button"/> is released while this element isn't hovered.</summary>
    public Div OnMouseUpOut(MouseButton button, Action<MouseUpEvent, Window, App> handler)
    {
        (_mouseUpOutListeners ??= []).Add((button, handler));
        return this;
    }

    /// <summary>Applies <paramref name="f"/> with the value if it isn't null (GPUI's <c>when_some</c>).</summary>
    public Div WhenSome<TValue>(TValue? value, Func<Div, TValue, Div> f) where TValue : struct =>
        value is { } v ? f(this, v) : this;

    /// <summary>Applies <paramref name="f"/> with the value if it isn't null (GPUI's <c>when_some</c>).</summary>
    public Div WhenSome<TValue>(TValue? value, Func<Div, TValue, Div> f) where TValue : class =>
        value is { } v ? f(this, v) : this;

    /// <summary>
    /// Whether this div's own focus handle (from <see cref="TabIndex"/>) is a tab stop. Port of
    /// <c>tab_stop</c>; a <see cref="TabGroup"/> orders its children either way.
    /// </summary>
    public Div TabStop(bool tabStop)
    {
        _tabStop = tabStop;
        return this;
    }

    /// <summary>Applies <paramref name="f"/> unconditionally (GPUI's <c>map</c>), for inline branching.</summary>
    public Div Map(Func<Div, Div> f) => f(this);

    private void RegisterOutsideListeners(Hitbox hitbox, Window window)
    {
        if (_mouseDownOutListeners is { } downs)
        {
            window.OnMouseEvent<MouseDownEvent>((e, phase, w, cx) =>
            {
                if (phase == DispatchPhase.Capture && !hitbox.Bounds.Contains(w.MousePosition))
                {
                    foreach (var handler in downs)
                    {
                        handler(e, w, cx);
                    }
                }
            });
        }
        if (_mouseUpOutListeners is { } ups)
        {
            window.OnMouseEvent<MouseUpEvent>((e, phase, w, cx) =>
            {
                if (phase == DispatchPhase.Capture && !hitbox.IsHovered(w))
                {
                    foreach (var (button, handler) in ups)
                    {
                        if (button == e.Button)
                        {
                            handler(e, w, cx);
                        }
                    }
                }
            });
        }
    }
}
