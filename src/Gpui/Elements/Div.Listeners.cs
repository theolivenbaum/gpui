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

    /// <summary>
    /// Enter or Space pressed and released on the focused element clicks it (GPUI's keyboard activation): the key up
    /// clicks only when the key down was the last key event and focus didn't move in between. Needs an id.
    /// </summary>
    private void RegisterKeyboardClick(Bounds<Pixels> bounds, Window window)
    {
        if (_clickListeners is not { } clicks || _state is not { } state || _focusHandle is not { } focus || !focus.IsFocused(window))
        {
            return;
        }
        Bounds<Pixels> clickBounds = _hitbox?.Bounds ?? bounds;
        window.OnKeyEvent<KeyDownEvent>((e, phase, w, _) =>
        {
            if (phase == DispatchPhase.Bubble && !w.DefaultPrevented)
            {
                Keystroke stroke = e.Keystroke;
                bool activation = stroke.Key is "enter" or "space" && stroke.Modifiers == Modifiers.None;
                // A repeat belongs to the press that started it, which may have been on an element that has since
                // lost focus (upstream #759).
                if (activation && e.IsHeld)
                {
                    return;
                }
                state.PendingKeyboardDown = activation ? w.FocusGeneration : null;
            }
        });
        window.OnKeyEvent<KeyUpEvent>((e, phase, w, cx) =>
        {
            if (phase != DispatchPhase.Bubble || w.DefaultPrevented)
            {
                return;
            }
            Keystroke stroke = e.Keystroke;
            KeyboardButton? button = stroke.Key switch
            {
                "enter" => KeyboardButton.Enter,
                "space" => KeyboardButton.Space,
                _ => null,
            };
            if (button is { } pressed && stroke.Modifiers == Modifiers.None)
            {
                ulong? pending = state.PendingKeyboardDown;
                state.PendingKeyboardDown = null;
                if (pending != w.FocusGeneration)
                {
                    return;
                }
                var click = new ClickEvent(new KeyboardClickEvent(pressed, clickBounds));
                foreach (var handler in clicks)
                {
                    handler(click, w, cx);
                }
            }
            else
            {
                // Releasing any other key mid-press means this isn't a clean activation.
                state.PendingKeyboardDown = null;
            }
        });
    }

    /// <summary>
    /// Called for every mouse move while a drag of <typeparamref name="T"/> is active, inside or outside this element, as
    /// long as the element is painted (GPUI's <c>on_drag_move</c>): for resize handles and other non-drop drags.
    /// </summary>
    public Div OnDragMove<T>(Action<DragMoveEvent<T>, Window, App> handler) where T : class =>
        AddMouseRegistration((hitbox, window) => window.OnMouseEvent<MouseMoveEvent>((e, phase, w, cx) =>
        {
            if (phase == DispatchPhase.Capture && cx.ActiveDragValue<T>() is { } value)
            {
                handler(new DragMoveEvent<T>(e, hitbox.Bounds, value), w, cx);
            }
        }));

    /// <summary>Called when files being dragged from another app leave the window over this element (GPUI's <c>on_file_drop_exit</c>).</summary>
    public Div OnFileDropExit(Action<FileDropEvent, Window, App> handler) =>
        AddMouseRegistration((hitbox, window) => window.OnMouseEvent<FileDropEvent>((e, phase, w, cx) =>
        {
            if (phase == DispatchPhase.Bubble && e.Phase == FileDropPhase.Exited && hitbox.IsHoveredIgnoringLastInput(w))
            {
                handler(e, w, cx);
            }
        }));
}

/// <summary>A mouse move during a drag of <typeparamref name="T"/> (GPUI's <c>DragMoveEvent</c>).</summary>
public sealed record DragMoveEvent<T>(MouseMoveEvent Event, Bounds<Pixels> Bounds, T Drag) where T : class;
