namespace Gpui;

public sealed partial class Window
{
    private bool _propagateEvent;
    private MouseDownEvent? _pendingMouseDown;
    private FocusId? _focusedId;

    public FocusId? FocusedId => _focusedId;

    private void HookPlatformCallbacks()
    {
        PlatformWindowCallbacks callbacks = PlatformWindow.Callbacks;
        callbacks.RequestFrame = () =>
        {
            if (_dirty && !_disposed)
            {
                Draw();
            }
        };
        callbacks.Input = input => _app.Updating(() => DispatchEvent(input));
        callbacks.Resize = (size, scale) =>
        {
            ViewportSize = size;
            ScaleFactor = scale;
            Invalidate();
        };
        callbacks.ActiveStatusChange = active =>
        {
            IsActive = active;
            Invalidate();
        };
        callbacks.HoverStatusChange = _ => Invalidate();
        callbacks.ShouldClose = () => true;
        callbacks.Close = () => _app.Updating(() => _app.RemoveWindow(Id));
        callbacks.AppearanceChanged = Invalidate;
    }

    /// <summary>Stops the current event from reaching further listeners.</summary>
    public void StopPropagation() => _propagateEvent = false;

    /// <summary>Feeds an input event to the window, as the platform does. Public for tests and simulators.</summary>
    public DispatchEventResult DispatchEvent(PlatformInput input)
    {
        _propagateEvent = true;
        switch (input)
        {
            case MouseEvent mouse:
                MousePosition = mouse.Position;
                Modifiers = mouse.Modifiers;
                DispatchMouseEvent(mouse);
                break;
            case FileDropEvent drop:
                MousePosition = drop.Position;
                DispatchMouseEvent(drop);
                break;
            case KeyDownEvent keyDown:
                Modifiers = keyDown.Keystroke.Modifiers;
                DispatchKeyEvent(keyDown);
                break;
            case KeyUpEvent keyUp:
                Modifiers = keyUp.Keystroke.Modifiers;
                DispatchKeyEvent(keyUp);
                break;
            case ModifiersChangedEvent changed:
                Modifiers = changed.Modifiers;
                DispatchKeyEvent(changed);
                break;
            default:
                break;
        }
        return new DispatchEventResult(_propagateEvent, false);
    }

    private void DispatchMouseEvent(PlatformInput input)
    {
        var previous = new HitTest();
        previous.CopyFrom(_renderedFrame.HitTest);
        _renderedFrame.ComputeHitTest(MousePosition);
        if (!previous.SameAs(_renderedFrame.HitTest))
        {
            // Hover changed: elements with hover styles need to repaint.
            Invalidate();
            UpdateCursorStyle();
        }

        if (input is MouseDownEvent down)
        {
            _pendingMouseDown = down;
        }

        List<MouseListener> listeners = _renderedFrame.MouseListeners;
        MouseListener[] snapshot = [.. listeners];
        Type type = input.GetType();
        foreach (MouseListener listener in snapshot)
        {
            if (listener.EventType.IsAssignableFrom(type))
            {
                listener.Handler(input, DispatchPhase.Capture, this, _app);
                if (!_propagateEvent)
                {
                    return;
                }
            }
        }
        for (int i = snapshot.Length - 1; i >= 0; i--)
        {
            MouseListener listener = snapshot[i];
            if (listener.EventType.IsAssignableFrom(type))
            {
                listener.Handler(input, DispatchPhase.Bubble, this, _app);
                if (!_propagateEvent)
                {
                    break;
                }
            }
        }
        if (input is MouseUpEvent)
        {
            _pendingMouseDown = null;
        }
    }

    /// <summary>The mouse-down that started the current press, for click detection.</summary>
    internal MouseDownEvent? PendingMouseDown => _pendingMouseDown;

    // ---- Focus -----------------------------------------------------------------------------

    public void Focus(FocusHandle handle)
    {
        if (_focusedId == handle.Id)
        {
            return;
        }
        _focusedId = handle.Id;
        ResolveFocusPath(_renderedFrame);
        Invalidate();
    }

    public void Blur()
    {
        _focusedId = null;
        _renderedFrame.FocusPath.Clear();
        Invalidate();
    }

    internal bool FocusPathContains(FocusId id) => CurrentFrameForQueries.FocusPath.Contains(id);

    private void ResolveFocusPath(Frame frame)
    {
        frame.FocusPath.Clear();
        if (_focusedId is not { } focused || !frame.FocusableNodes.TryGetValue(focused, out int node))
        {
            return;
        }
        while (node >= 0)
        {
            if (frame.DispatchNodes[node].FocusId is { } id)
            {
                frame.FocusPath.Add(id);
            }
            node = frame.DispatchNodes[node].Parent;
        }
    }

    // ---- Dispatch tree (built during paint) ------------------------------------------------

    /// <summary>Starts a dispatch node for an element with a key context, focus or key listeners.</summary>
    public void PushDispatchNode(KeyContext? context, FocusHandle? focus)
    {
        Frame frame = _nextFrame;
        DispatchNode node = frame.RentNode();
        node.Parent = frame.DispatchStack.Count > 0 ? frame.DispatchStack[^1] : -1;
        node.Context = context;
        node.FocusId = focus?.Id;
        int index = frame.DispatchNodes.Count;
        frame.DispatchNodes.Add(node);
        frame.DispatchStack.Add(index);
        if (focus is not null)
        {
            frame.FocusableNodes[focus.Id] = index;
        }
    }

    public void PopDispatchNode() => _nextFrame.DispatchStack.RemoveAt(_nextFrame.DispatchStack.Count - 1);

    private DispatchNode CurrentDispatchNode()
    {
        Frame frame = _nextFrame;
        if (frame.DispatchStack.Count == 0)
        {
            PushDispatchNode(null, null);
        }
        return frame.DispatchNodes[frame.DispatchStack[^1]];
    }

    /// <summary>Registers a key event listener on the current dispatch node.</summary>
    public void OnKeyEvent<TEvent>(Action<TEvent, DispatchPhase, Window, App> handler) where TEvent : PlatformInput
    {
        DispatchNode node = CurrentDispatchNode();
        (node.KeyListeners ??= []).Add((e, phase, w, cx) =>
        {
            if (e is TEvent typed)
            {
                handler(typed, phase, w, cx);
            }
        });
    }

    /// <summary>Registers an action handler on the current dispatch node.</summary>
    public void OnAction<TAction>(Action<TAction, Window, App> handler) where TAction : IAction
    {
        DispatchNode node = CurrentDispatchNode();
        (node.ActionListeners ??= []).Add((typeof(TAction), (action, phase, w, cx) =>
        {
            if (phase == DispatchPhase.Bubble)
            {
                handler((TAction)action, w, cx);
            }
        }));
    }

    private List<int> DispatchPath()
    {
        Frame frame = _renderedFrame;
        var path = new List<int>();
        int node = -1;
        if (_focusedId is { } focused && frame.FocusableNodes.TryGetValue(focused, out int focusedNode))
        {
            node = focusedNode;
        }
        else if (frame.DispatchNodes.Count > 0)
        {
            node = 0;
        }
        while (node >= 0)
        {
            path.Add(node);
            node = frame.DispatchNodes[node].Parent;
        }
        path.Reverse();
        return path;
    }

    private void DispatchKeyEvent(PlatformInput input)
    {
        Frame frame = _renderedFrame;
        List<int> path = DispatchPath();

        foreach (int index in path)
        {
            if (frame.DispatchNodes[index].KeyListeners is { } listeners)
            {
                foreach (var listener in listeners.ToArray())
                {
                    listener(input, DispatchPhase.Capture, this, _app);
                    if (!_propagateEvent)
                    {
                        return;
                    }
                }
            }
        }
        for (int i = path.Count - 1; i >= 0; i--)
        {
            if (frame.DispatchNodes[path[i]].KeyListeners is { } listeners)
            {
                foreach (var listener in listeners.ToArray())
                {
                    listener(input, DispatchPhase.Bubble, this, _app);
                    if (!_propagateEvent)
                    {
                        return;
                    }
                }
            }
        }

        if (input is not KeyDownEvent keyDown)
        {
            return;
        }
        var contexts = new List<KeyContext>(path.Count);
        foreach (int index in path)
        {
            if (frame.DispatchNodes[index].Context is { } context)
            {
                contexts.Add(context);
            }
        }
        IAction? action = _app.Keymap.Match(keyDown.Keystroke, contexts);
        if (action is not null)
        {
            DispatchAction(action, path);
        }
    }

    /// <summary>Dispatches an action through the focused element's path, then to app-level handlers.</summary>
    public void DispatchAction(IAction action) => DispatchAction(action, DispatchPath());

    private void DispatchAction(IAction action, List<int> path)
    {
        _propagateEvent = true;
        Frame frame = _renderedFrame;
        Type type = action.GetType();
        foreach (int index in path)
        {
            if (frame.DispatchNodes[index].ActionListeners is { } listeners)
            {
                foreach (var (actionType, handler) in listeners.ToArray())
                {
                    if (actionType == type)
                    {
                        handler(action, DispatchPhase.Capture, this, _app);
                        if (!_propagateEvent)
                        {
                            return;
                        }
                    }
                }
            }
        }
        for (int i = path.Count - 1; i >= 0; i--)
        {
            if (frame.DispatchNodes[path[i]].ActionListeners is { } listeners)
            {
                foreach (var (actionType, handler) in listeners.ToArray())
                {
                    if (actionType == type)
                    {
                        handler(action, DispatchPhase.Bubble, this, _app);
                        // A bubble handler consumes the action unless it calls Propagate.
                        return;
                    }
                }
            }
        }
        _app.DispatchGlobalAction(action);
    }
}
