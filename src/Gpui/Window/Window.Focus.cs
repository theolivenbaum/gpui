namespace Gpui;

/// <summary>Focus paths before and after a focus change, leaf last (GPUI's <c>WindowFocusEvent</c>).</summary>
public readonly struct WindowFocusEvent(FocusId[] previous, FocusId[] current)
{
    public ReadOnlySpan<FocusId> PreviousFocusPath => previous;

    public ReadOnlySpan<FocusId> CurrentFocusPath => current;

    /// <summary>The handle or a descendant gained focus.</summary>
    public bool IsFocusIn(FocusId id) => !PreviousFocusPath.Contains(id) && CurrentFocusPath.Contains(id);

    /// <summary>The handle or a descendant lost focus.</summary>
    public bool IsFocusOut(FocusId id) => PreviousFocusPath.Contains(id) && !CurrentFocusPath.Contains(id);

    internal FocusId? PreviousFocused => previous.Length > 0 ? previous[0] : null;

    internal FocusId? CurrentFocused => current.Length > 0 ? current[0] : null;
}

/// <summary>Passed to <see cref="Window.OnFocusOut"/>: the element that was focused before.</summary>
public readonly record struct FocusOutEvent(FocusId Blurred);

public sealed partial class Window
{
    private readonly List<(ulong Id, Func<WindowFocusEvent, Window, App, bool> Listener)> _focusListeners = [];
    private readonly List<(ulong Id, Action<Window, App> Listener)> _focusLostListeners = [];
    private ulong _nextFocusListenerId;
    // The focus path (leaf first, as Frame.FocusPath) that listeners last saw, and whether the window was active.
    private FocusId[] _dispatchedFocusPath = [];
    private bool _dispatchedWindowActive;

    /// <summary>
    /// Whether the last input was from the keyboard (GPUI's <c>last_input_was_keyboard</c>): a key press switches
    /// to keyboard modality, which shows <c>FocusVisible</c> styles and suppresses hover until the pointer moves,
    /// presses or releases a button, or drags files in.
    /// </summary>
    public bool LastInputWasKeyboard => _lastInputModality == InputModality.Keyboard;

    private InputModality _lastInputModality = InputModality.Mouse;

    private enum InputModality : byte
    {
        Mouse,
        Keyboard,
        Touch,
    }

    /// <summary>Adds a focus listener; it is removed when it returns false.</summary>
    internal Subscription AddFocusListener(Func<WindowFocusEvent, Window, App, bool> listener)
    {
        ulong id = _nextFocusListenerId++;
        _focusListeners.Add((id, listener));
        return new Subscription(() => _focusListeners.RemoveAll(l => l.Id == id));
    }

    /// <summary>Calls <paramref name="listener"/> when <paramref name="handle"/> itself becomes focused.</summary>
    public Subscription OnFocus(FocusHandle handle, Action<Window, App> listener)
    {
        FocusId id = handle.Id;
        return AddFocusListener((e, w, cx) =>
        {
            if (e.PreviousFocused != id && e.CurrentFocused == id)
            {
                listener(w, cx);
            }
            return true;
        });
    }

    /// <summary>Calls <paramref name="listener"/> when <paramref name="handle"/> or a descendant gains focus it didn't have.</summary>
    public Subscription OnFocusIn(FocusHandle handle, Action<Window, App> listener)
    {
        FocusId id = handle.Id;
        return AddFocusListener((e, w, cx) =>
        {
            if (e.IsFocusIn(id))
            {
                listener(w, cx);
            }
            return true;
        });
    }

    /// <summary>Calls <paramref name="listener"/> when <paramref name="handle"/> itself loses focus.</summary>
    public Subscription OnBlur(FocusHandle handle, Action<Window, App> listener)
    {
        FocusId id = handle.Id;
        return AddFocusListener((e, w, cx) =>
        {
            if (e.PreviousFocused == id && e.CurrentFocused != id)
            {
                listener(w, cx);
            }
            return true;
        });
    }

    /// <summary>Calls <paramref name="listener"/> when focus leaves <paramref name="handle"/> and its descendants.</summary>
    public Subscription OnFocusOut(FocusHandle handle, Action<FocusOutEvent, Window, App> listener)
    {
        FocusId id = handle.Id;
        return AddFocusListener((e, w, cx) =>
        {
            if (e.IsFocusOut(id) && e.PreviousFocused is { } blurred)
            {
                listener(new FocusOutEvent(blurred), w, cx);
            }
            return true;
        });
    }

    /// <summary>Calls <paramref name="listener"/> when nothing in the window is focused any more.</summary>
    public Subscription OnFocusLost(Action<Window, App> listener)
    {
        ulong id = _nextFocusListenerId++;
        _focusLostListeners.Add((id, listener));
        return new Subscription(() => _focusLostListeners.RemoveAll(l => l.Id == id));
    }

    /// <summary>
    /// Tells focus listeners how the focus path changed since they were last told. Runs after each frame,
    /// once the new focus path is known. Port of GPUI's <c>dispatch_focus_events</c>.
    /// </summary>
    private void DispatchFocusEvents()
    {
        List<FocusId> current = _renderedFrame.FocusPath;
        bool active = IsActive;
        if (active == _dispatchedWindowActive && System.Runtime.InteropServices.CollectionsMarshal.AsSpan(current).SequenceEqual(_dispatchedFocusPath))
        {
            return;
        }
        FocusId[] previous = _dispatchedFocusPath;
        bool previousActive = _dispatchedWindowActive;
        FocusId[] now = [.. current];
        _dispatchedFocusPath = now;
        _dispatchedWindowActive = active;

        if (previous.Length > 0 && now.Length == 0)
        {
            foreach ((_, Action<Window, App> listener) in _focusLostListeners.ToArray())
            {
                listener(this, _app);
            }
        }
        var e = new WindowFocusEvent(previousActive ? previous : [], active ? now : []);
        foreach ((ulong id, Func<WindowFocusEvent, Window, App, bool> listener) in _focusListeners.ToArray())
        {
            if (!listener(e, this, _app))
            {
                _focusListeners.RemoveAll(l => l.Id == id);
            }
        }
    }
}
