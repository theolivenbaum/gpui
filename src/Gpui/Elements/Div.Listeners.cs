namespace Gpui;

/// <summary>
/// Less common listener registrations of GPUI's <c>InteractiveElement</c> (interactivity.rs): any-button
/// mouse listeners, capture-phase mouse and key listeners, modifier changes, per-element tooltip delay.
/// </summary>
public partial class Div
{
    private TimeSpan? _tooltipShowDelay;

    private Div AddMouseRegistration(Action<Hitbox, Window> register)
    {
        (_extraMouseRegistrations ??= []).Add(register);
        return this;
    }

    private Div AddKeyRegistration(Action<Window> register)
    {
        (_extraKeyRegistrations ??= []).Add(register);
        return this;
    }

    private Div OnMouse<TEvent>(DispatchPhase wanted, Action<TEvent, Window, App> handler) where TEvent : PlatformInput =>
        AddMouseRegistration((hitbox, window) => window.OnMouseEvent<TEvent>((e, phase, w, cx) =>
        {
            if (phase == wanted && hitbox.IsHovered(w))
            {
                handler(e, w, cx);
            }
        }));

    /// <summary>Called when any mouse button goes down over this element (GPUI's <c>on_any_mouse_down</c>).</summary>
    public Div OnAnyMouseDown(Action<MouseDownEvent, Window, App> handler) => OnMouse(DispatchPhase.Bubble, handler);

    /// <summary>Called when any mouse button is released over this element (GPUI's <c>on_any_mouse_up</c>).</summary>
    public Div OnAnyMouseUp(Action<MouseUpEvent, Window, App> handler) => OnMouse(DispatchPhase.Bubble, handler);

    /// <summary>Called in the capture phase, before descendants, when any button goes down over this element (GPUI's <c>capture_any_mouse_down</c>).</summary>
    public Div CaptureAnyMouseDown(Action<MouseDownEvent, Window, App> handler) => OnMouse(DispatchPhase.Capture, handler);

    /// <summary>Called in the capture phase when any button is released over this element (GPUI's <c>capture_any_mouse_up</c>).</summary>
    public Div CaptureAnyMouseUp(Action<MouseUpEvent, Window, App> handler) => OnMouse(DispatchPhase.Capture, handler);

    private Div OnKey<TEvent>(DispatchPhase wanted, Action<TEvent, Window, App> handler) where TEvent : PlatformInput =>
        AddKeyRegistration(window => window.OnKeyEvent<TEvent>((e, phase, w, cx) =>
        {
            if (phase == wanted)
            {
                handler(e, w, cx);
            }
        }));

    /// <summary>Called for key downs in the capture phase, before focused descendants see them (GPUI's <c>capture_key_down</c>).</summary>
    public Div CaptureKeyDown(Action<KeyDownEvent, Window, App> handler) => OnKey(DispatchPhase.Capture, handler);

    /// <summary>Called for key ups in the capture phase (GPUI's <c>capture_key_up</c>).</summary>
    public Div CaptureKeyUp(Action<KeyUpEvent, Window, App> handler) => OnKey(DispatchPhase.Capture, handler);

    /// <summary>Called when the modifier keys change while this element is in the focus path (GPUI's <c>on_modifiers_changed</c>).</summary>
    public Div OnModifiersChanged(Action<ModifiersChangedEvent, Window, App> handler) => OnKey(DispatchPhase.Bubble, handler);

    /// <summary>How long the mouse must rest here before the tooltip shows (GPUI's <c>tooltip_show_delay</c>); <see cref="TooltipShowDelay"/> by default.</summary>
    public Div TooltipDelay(TimeSpan delay)
    {
        _tooltipShowDelay = delay;
        return this;
    }
}
